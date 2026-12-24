using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Features.Plans;

/// <summary>
/// Keeps the plans' days: closes the past ones and makes today's tasks. Tasks
/// are made for today only, never ahead.
///
/// Neon's free plan: nothing runs on a timer. The first request of the day (or
/// Telegram update, or the morning brief) does the work; the day done is kept
/// in memory, so every other request costs no query. "Today" is
/// Telegram__TimeZone's.
///
/// The tasks go through the change tracker like everywhere, but not into the
/// history: these are not the user's changes.
/// </summary>
public sealed class PlanDays(
    IServiceScopeFactory scopes,
    TelegramSettings settings,
    TodayBlocks todayBlocks,
    TimeProvider clock,
    ILogger<PlanDays> log)
{
    /// <summary>One change of the plans at a time; the unique index (plan, date) is the second guard.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile int _doneDay; // DateOnly.DayNumber

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public DateOnly Today => TimeZoneResolver.LocalDate(Now, settings.TimeZone);

    /// <summary>The first call of a day does the day's work; later ones do nothing.</summary>
    public async Task EnsureTodayAsync(CancellationToken ct = default)
    {
        if (_doneDay == Today.DayNumber) return;

        await _gate.WaitAsync(ct);
        try
        {
            var today = Today;
            if (_doneDay == today.DayNumber) return;

            try
            {
                await ProcessAllAsync(today, ct);
            }
            catch (DbUpdateException)
            {
                // Another instance (a deploy) was faster: with its rows there, the second look finds nothing to do.
                await ProcessAllAsync(today, ct);
            }

            _doneDay = today.DayNumber;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>For the callers that must go on without it: a failure is logged, and the next call tries again.</summary>
    public async Task TryEnsureTodayAsync()
    {
        try
        {
            await EnsureTodayAsync();
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Today's plan tasks could not be made");
        }
    }

    private async Task ProcessAllAsync(DateOnly today, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.WritesHistory = false;

        var plans = await db.Plans.Include(p => p.Area).Include(p => p.Days)
            .Where(p => p.Status == PlanStatus.Active || p.Days.Any(d => d.Status == PlanDayStatus.Pending && d.Date < today))
            .AsSplitQuery()
            .ToListAsync(ct);
        if (plans.Count == 0) return;

        await LoadOpenTasksAsync(db, plans, ct);
        foreach (var plan in plans) Process(db, plan, today);
        await db.SaveChangesAsync(ct);
        todayBlocks.Forget();
    }

    /// <summary>
    /// A change of one plan by the user, and what it means for today, in one
    /// save. <paramref name="change"/> returns an error to answer with, or null.
    /// Null when the plan does not exist.
    /// </summary>
    public async Task<T?> ChangeAsync<T>(
        Func<AppDbContext, Task<Plan?>> load, Func<AppDbContext, Plan, T?> change, Func<Plan, T> result, CancellationToken ct)
        where T : class
    {
        await EnsureTodayAsync(ct);
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.WritesHistory = false;

            var plan = await load(db);
            if (plan is null) return null;
            await LoadOpenTasksAsync(db, [plan], ct);

            if (change(db, plan) is { } refused) return refused;
            if (db.Entry(plan).State != EntityState.Deleted) Process(db, plan, Today);

            await db.SaveChangesAsync(ct);
            todayBlocks.Forget();
            return result(plan);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The open days get their <see cref="PlanDay.Task"/> (fixed up by EF); the closed ones do not need it.</summary>
    private static async Task LoadOpenTasksAsync(AppDbContext db, IReadOnlyList<Plan> plans, CancellationToken ct)
    {
        var ids = plans.SelectMany(p => p.Days).Where(d => d.Status == PlanDayStatus.Pending).Select(d => d.TaskId).OfType<Guid>().ToList();
        if (ids.Count > 0) await db.Tasks.Where(t => ids.Contains(t.Id)).LoadAsync(ct);
    }

    // ================================================================ one plan, one day

    private void Process(AppDbContext db, Plan plan, DateOnly today)
    {
        var moving = ClosePastDays(db, plan, today);
        if (plan.Status != PlanStatus.Active || TryFinish(plan)) return;

        // The days nobody was here for: each is missed once, and gets no task.
        for (var date = Later(plan.ProcessedOn?.AddDays(1), plan.StartDate); date < today; date = date.AddDays(1))
        {
            if (!PlanRules.IsPlanDay(plan, date) || RowOf(plan, date) is not null) continue;
            AddDay(plan, date, PlanDayStatus.Missed, plan.OnMiss == PlanMiss.Skip ? NextNumber(plan) : null);
            if (TryFinish(plan)) return;
        }

        if (moving is not null) MoveOn(db, plan, moving, today);

        if (RowOf(plan, today) is { } row)
        {
            // Moved here on an earlier day: a planning in between clears the blocks of other days.
            if (row is { Status: PlanDayStatus.Pending, Task: { PlannedStart: null } task } && plan.ProcessedOn != today && IsDueOn(task, today))
                Schedule(plan, task, today);
        }
        else if (PlanRules.IsPlanDay(plan, today) && !(plan.OnMiss == PlanMiss.MoveToNext && HasOpenDay(plan)))
        {
            AddTask(db, plan, today);
        }

        plan.ProcessedOn = today;
    }

    /// <summary>
    /// Every open day before today becomes missed. Skip: its task goes, unless
    /// the user has given it a later deadline. MoveToNext: returns the task,
    /// which moves on.
    /// </summary>
    private TaskItem? ClosePastDays(AppDbContext db, Plan plan, DateOnly today)
    {
        TaskItem? moving = null;
        foreach (var day in plan.Days.Where(d => d.Status == PlanDayStatus.Pending && d.Date < today).OrderBy(d => d.Date).ToList())
        {
            var task = day.Task;
            day.Status = PlanDayStatus.Missed;

            if (plan.OnMiss == PlanMiss.MoveToNext)
            {
                day.Number = null;
                if (plan.Status == PlanStatus.Active && task is not null)
                {
                    day.Task = null;
                    day.TaskId = null;
                    // One open task at a time; a second one can only be an old day the user reopened.
                    if (moving is null) moving = task;
                    else db.Tasks.Remove(task);
                    continue;
                }
            }

            if (task is { DueAt: { } due } && LocalDate(due) <= day.Date) db.Tasks.Remove(task);
        }

        return moving;
    }

    /// <summary>The missed task becomes the next plan day's: today's or a later one's, not before the deadline the user gave it.</summary>
    private void MoveOn(AppDbContext db, Plan plan, TaskItem task, DateOnly today)
    {
        var from = task.DueAt is { } due ? Later(LocalDate(due), today) : today;
        var date = PlanRules.PlanDaysFrom(plan, from).First();
        if (HasOpenDay(plan) || RowOf(plan, date) is not null)
        {
            db.Tasks.Remove(task);
            return;
        }

        Schedule(plan, task, date);
        AddDay(plan, date, PlanDayStatus.Pending, task.PlanNumber).Task = task;
    }

    private void AddTask(AppDbContext db, Plan plan, DateOnly date)
    {
        var number = NextNumber(plan);
        var task = new TaskItem
        {
            Title = plan.Title,
            CategoryId = plan.Area!.CategoryId,
            Kind = TaskKind.Quick,
            EstimateMinutes = plan.DurationMinutes,
            PlanId = plan.Id,
            PlanNumber = number
        };
        Schedule(plan, task, date);
        db.Tasks.Add(task);
        AddDay(plan, date, PlanDayStatus.Pending, number).Task = task;
    }

    /// <summary>Fixed: the deadline and a locked block at the plan's time. Anytime: the end of the day, and no block.</summary>
    public void Schedule(Plan plan, TaskItem task, DateOnly date)
    {
        if (plan.TimeMode == PlanTimeMode.Anytime)
        {
            task.DueAt = BotTexts.LocalToUtc(date, BotTexts.EndOfDay, settings.TimeZone);
            task.ClearPlan();
            return;
        }

        var start = BotTexts.LocalToUtc(date, plan.FixedTime!.Value, settings.TimeZone);
        task.DueAt = start;
        task.PlannedStart = start;
        task.PlannedEnd = BlockEnd(start, plan.DurationMinutes);
        task.IsPlanLocked = true;
    }

    /// <summary>A block does not go past midnight.</summary>
    public DateTime BlockEnd(DateTime startUtc, int minutes)
    {
        var end = startUtc.AddMinutes(minutes);
        var midnight = TimeZoneResolver.StartOfDayUtc(LocalDate(startUtc).AddDays(1), settings.TimeZone);
        return end < midnight ? end : midnight;
    }

    /// <summary>Is the task still on this day, or has the user moved it?</summary>
    public bool IsDueOn(TaskItem task, DateOnly date) => task.DueAt is { } due && LocalDate(due) == date;

    /// <summary>Pause, finish, delete: the open day goes with its task. What is done stays.</summary>
    public static void RemoveOpenDays(AppDbContext db, Plan plan)
    {
        foreach (var day in plan.Days.Where(d => d.Status == PlanDayStatus.Pending).ToList())
        {
            if (day.Task is { } task) db.Tasks.Remove(task);
            plan.Days.Remove(day);
            db.PlanDays.Remove(day);
        }
    }

    /// <summary>The course is over when all its times are used up.</summary>
    public bool TryFinish(Plan plan) => TryFinish(plan, Now);

    private static bool TryFinish(Plan plan, DateTime now)
    {
        if (plan.Status != PlanStatus.Active || !PlanRules.IsComplete(plan)) return false;
        plan.Status = PlanStatus.Finished;
        plan.FinishedAt = now;
        return true;
    }

    /// <summary>
    /// The user completed (Done), reopened (Pending) or deleted (Missed) a task:
    /// its plan day follows. Changes tracked entities only; the caller saves.
    /// No query for a task that is not a plan's.
    /// </summary>
    public static async Task RecordAsync(AppDbContext db, TaskItem task, PlanDayStatus status, DateTime now, CancellationToken ct)
    {
        if (task.PlanId is not { } planId) return;

        var plan = await db.Plans.Include(p => p.Days).FirstOrDefaultAsync(p => p.Id == planId, ct);
        var day = plan?.Days.FirstOrDefault(d => d.TaskId == task.Id);
        if (plan is null || day is null) return;
        // Deleting what is done, or a task the user kept after its day was closed, changes nothing.
        if (status == PlanDayStatus.Missed && day.Status != PlanDayStatus.Pending) return;

        var wasComplete = PlanRules.IsComplete(plan);
        day.Status = status;
        day.Number = status == PlanDayStatus.Missed && plan.OnMiss == PlanMiss.MoveToNext ? null : task.PlanNumber;

        if (TryFinish(plan, now)) return;
        if (plan.Status == PlanStatus.Finished && wasComplete && !PlanRules.IsComplete(plan))
        {
            plan.Status = PlanStatus.Active; // the last time was reopened
            plan.FinishedAt = null;
        }
    }

    private static PlanDay AddDay(Plan plan, DateOnly date, PlanDayStatus status, int? number)
    {
        var day = new PlanDay { PlanId = plan.Id, Date = date, Status = status, Number = number };
        plan.Days.Add(day);
        return day;
    }

    private static int? NextNumber(Plan plan) => plan.Kind == PlanKind.Course ? PlanRules.Used(plan) + 1 : null;

    private static PlanDay? RowOf(Plan plan, DateOnly date) => plan.Days.FirstOrDefault(d => d.Date == date);

    private static bool HasOpenDay(Plan plan) => plan.Days.Any(d => d.Status == PlanDayStatus.Pending);

    private DateOnly LocalDate(DateTime utc) => TimeZoneResolver.LocalDate(utc, settings.TimeZone);

    private static DateOnly Later(DateOnly? a, DateOnly b) => a > b ? a.Value : b;
}
