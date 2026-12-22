using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Planner;

namespace Tasklog.Api.Features.Tasks;

/// <summary>
/// The task rules in one place: validation, the next occurrence of a recurring
/// task, and saving through the change tracker (so the history interceptor sees
/// every change). Used by the HTTP endpoints and by the Telegram bot.
///
/// Never use ExecuteUpdate/ExecuteDelete here: they bypass the history.
/// </summary>
public sealed class TaskOperations(
    AppDbContext db, TimeProvider clock, DayPlanService planner, PlannerOptions planOptions, CalendarSync calendar)
{
    public sealed record CreateResult(TaskItem? Task, Validation Validation);

    public sealed record CompleteResult(TaskItem Task, TaskItem? NextOccurrence, bool WasAlreadyCompleted);

    /// <summary>A tracked task with its subtasks, or null.</summary>
    public Task<TaskItem?> FindAsync(Guid id, CancellationToken ct) =>
        db.Tasks.Include(t => t.SubTasks).FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<CreateResult> CreateAsync(CreateTaskRequest req, CancellationToken ct)
    {
        var validation = Validation.Title(req.Title).Estimate(req.EstimateMinutes);
        if (req.CategoryId is { } catId)
            validation.Require(await db.Categories.AnyAsync(c => c.Id == catId, ct), "categoryId", "Kateqoriya tapılmadı.");
        if (!validation.IsValid) return new CreateResult(null, validation);

        var task = new TaskItem
        {
            Title = req.Title.Trim(),
            Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
            Priority = req.Priority ?? Priority.Medium,
            DueAt = req.DueAt?.ToUniversalTime(),
            CategoryId = req.CategoryId,
            Tags = TaskMapping.NormalizeTags(req.Tags),
            Recurrence = req.Recurrence ?? Recurrence.None,
            Kind = req.Kind ?? TaskKind.Quick,
            EstimateMinutes = req.EstimateMinutes,
            SubTasks = (req.SubTasks ?? Enumerable.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select((s, i) => new SubTask { Title = s.Trim(), Order = i })
                .ToList()
        };

        db.Tasks.Add(task);
        await db.SaveChangesAsync(ct);
        return new CreateResult(task, validation);
    }

    /// <summary>
    /// Marks the task done. A recurring task gets its next occurrence as a new
    /// task; <paramref name="tz"/> is the user's zone, so "every day at 09:00"
    /// stays at 09:00 local. Null when the task does not exist.
    /// </summary>
    public async Task<CompleteResult?> CompleteAsync(Guid id, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;
        if (task.IsCompleted) return new CompleteResult(task, null, WasAlreadyCompleted: true);

        var now = clock.GetUtcNow().UtcDateTime;
        var inCalendar = ShowsInCalendar(task);
        task.IsCompleted = true;
        task.CompletedAt = now;
        ClearPlan(task);

        TaskItem? next = null;
        if (task.Recurrence != Recurrence.None)
        {
            next = new TaskItem
            {
                Title = task.Title,
                Description = task.Description,
                Priority = task.Priority,
                CategoryId = task.CategoryId,
                Tags = [.. task.Tags],
                Recurrence = task.Recurrence,
                SeriesId = task.SeriesId,
                Kind = task.Kind,
                EstimateMinutes = task.EstimateMinutes,
                DueAt = RecurrenceCalculator.NextDueUtc(task.DueAt, task.Recurrence, now, tz),
                SubTasks = task.SubTasks
                    .OrderBy(s => s.Order)
                    .Select(s => new SubTask { Title = s.Title, Order = s.Order })
                    .ToList()
            };
            db.Tasks.Add(next);
        }

        await db.SaveChangesAsync(ct);
        if (inCalendar) await calendar.SyncTodayAsync(now, tz, ct); // its event gets ✅
        return new CompleteResult(task, next, WasAlreadyCompleted: false);
    }

    /// <summary>Null when the task does not exist.</summary>
    public async Task<TaskItem?> ReopenAsync(Guid id, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        if (task.IsCompleted)
        {
            task.IsCompleted = false;
            task.CompletedAt = null;
            await db.SaveChangesAsync(ct);
        }

        return task;
    }

    /// <summary>Moves the deadline (null = no deadline). Null when the task does not exist.</summary>
    public async Task<TaskItem?> SetDueAsync(Guid id, DateTime? dueUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        task.DueAt = dueUtc?.ToUniversalTime();
        await SaveAsync(task, tz, ct); // the interceptor logs "DueAt" in the history
        return task;
    }

    /// <summary>Changes the kind (the bot's ⚡/🎯 button); logged in the history. Null when the task does not exist.</summary>
    public async Task<TaskItem?> SetKindAsync(Guid id, TaskKind kind, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        task.Kind = kind;
        await SaveAsync(task, tz, ct);
        return task;
    }

    /// <summary>
    /// Saves changes to an existing task, with the plan rule. Every edit of a
    /// task's kind, estimate or deadline goes through here: the PUT endpoint
    /// and the bot (k:, Sabah, Qalanları keçir).
    ///
    /// When one of the three really changed, the task's block no longer fits:
    /// it is dropped and, if today already has a plan, this task alone is
    /// placed into it at once. Every other block stays as it is, and tasks
    /// without a block wait for the next planning. No plan today: nothing is
    /// planned (the plan is made at 08:30 or by /plan). Same values: just a save.
    ///
    /// A task that is not one of today's candidates any more (due after today,
    /// no deadline, or done) only loses its block: no plan query at all, so
    /// "⏭️ Sabah" and "Qalanları keçir" cost no extra database round trip.
    /// </summary>
    public async Task SaveAsync(TaskItem task, TimeZoneInfo tz, CancellationToken ct)
    {
        if (!PlanInputsChanged(task))
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var inCalendar = ShowsInCalendar(task);
        ClearPlan(task);

        // Asked before the save, so the task's own old block counts too.
        if (IsTodaysCandidate(task, now, tz) && await HasPlanTodayAsync(now, tz, ct))
            await planner.PlaceAsync(task, now, tz, ct);

        await db.SaveChangesAsync(ct); // one save: the change and the new block
        if (inCalendar || task.PlannedStart is not null) await calendar.SyncTodayAsync(now, tz, ct);
    }

    /// <summary>
    /// Kind, deadline, or the length of the block. An estimate set to the
    /// kind's default (null → 90 on a 🎯 task) is the same length: no change.
    /// </summary>
    private bool PlanInputsChanged(TaskItem task)
    {
        var entry = db.Entry(task);
        if (entry.State != EntityState.Modified && entry.State != EntityState.Unchanged) return false;

        var kind = entry.Property(t => t.Kind);
        var estimate = entry.Property(t => t.EstimateMinutes);
        var due = entry.Property(t => t.DueAt);

        return kind.OriginalValue != kind.CurrentValue
            || due.OriginalValue != due.CurrentValue
            || Minutes(kind.OriginalValue, estimate.OriginalValue) != Minutes(kind.CurrentValue, estimate.CurrentValue);
    }

    private int Minutes(TaskKind kind, int? estimate) => estimate ?? planOptions.DefaultMinutes(kind);

    /// <summary>The planner's rule for who can get a block today: open, not Adi, and due by the end of the day.</summary>
    private static bool IsTodaysCandidate(TaskItem task, DateTime nowUtc, TimeZoneInfo tz) =>
        !task.IsCompleted
        && task.Kind != TaskKind.Normal
        && task.DueAt is { } due
        && due < TimeZoneResolver.StartOfDayUtc(TimeZoneResolver.LocalDate(nowUtc, tz).AddDays(1), tz);

    /// <summary>Does any open task hold a block that starts today (the user's day)?</summary>
    private Task<bool> HasPlanTodayAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var today = TimeZoneResolver.LocalDate(nowUtc, tz);
        var start = TimeZoneResolver.StartOfDayUtc(today, tz);
        var end = TimeZoneResolver.StartOfDayUtc(today.AddDays(1), tz);
        return db.Tasks.AnyAsync(t => !t.IsCompleted && t.PlannedStart >= start && t.PlannedStart < end, ct);
    }

    /// <summary>
    /// The task has a block or a calendar event: changing it needs a calendar
    /// sync afterwards. Tasks without either never cost a Google call.
    /// </summary>
    private static bool ShowsInCalendar(TaskItem task) => task.PlannedStart is not null || task.CalendarEventId is not null;

    /// <summary>Only this task's plan; <see cref="SaveAsync"/> decides whether it gets a new one.</summary>
    private static void ClearPlan(TaskItem task)
    {
        task.PlannedStart = null;
        task.PlannedEnd = null;
    }

    /// <summary>The task stays in the history. Returns the deleted task, or null when it did not exist.</summary>
    public async Task<TaskItem?> DeleteAsync(Guid id, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        var inCalendar = ShowsInCalendar(task);
        db.Tasks.Remove(task);
        await db.SaveChangesAsync(ct);
        if (inCalendar) await calendar.SyncTodayAsync(clock.GetUtcNow().UtcDateTime, tz, ct); // its event goes
        return task;
    }
}
