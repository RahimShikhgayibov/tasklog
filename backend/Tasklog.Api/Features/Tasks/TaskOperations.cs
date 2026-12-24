using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Plans;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Features.Tasks;

/// <summary>
/// The task rules in one place: validation, the next occurrence of a recurring
/// task, and saving through the change tracker (so the history interceptor sees
/// every change). Used by the HTTP endpoints and by the Telegram bot.
///
/// Never use ExecuteUpdate/ExecuteDelete here: they bypass the history.
/// </summary>
public sealed class TaskOperations(
    AppDbContext db, TimeProvider clock, DayPlanService planner, PlannerOptions planOptions, CalendarSync calendar,
    TelegramSettings settings)
{
    /// <summary>The 409 of every way to move a plan's task: see <see cref="LeavesPlanDay"/>.</summary>
    public const string PlanDayRefusal = "Bu plan işidir — başqa günə keçmir, planın 'Buraxılanda' ayarı idarə edir.";

    public sealed record CreateResult(TaskItem? Task, Validation Validation);

    public sealed record CompleteResult(TaskItem Task, TaskItem? NextOccurrence, bool WasAlreadyCompleted);

    /// <param name="Task">Null: the task has no block.</param>
    public sealed record LockResult(TaskItem? Task);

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
    /// stays at 09:00 local. Its plan block stays, locked or not, as a record of
    /// the day (other tasks may use the time); nothing is planned. The next
    /// occurrence starts without a block. Null when the task does not exist.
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

        await PlanDays.RecordAsync(db, task, PlanDayStatus.Done, now, ct);
        await db.SaveChangesAsync(ct);
        if (inCalendar) await calendar.SyncTodayAsync(now, tz, ct); // its event gets ✅
        return new CompleteResult(task, next, WasAlreadyCompleted: false);
    }

    /// <summary>
    /// The block it had stays; if other work took the time meanwhile, the next
    /// planning sorts it out. Null when the task does not exist.
    /// </summary>
    public async Task<TaskItem?> ReopenAsync(Guid id, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        if (task.IsCompleted)
        {
            task.IsCompleted = false;
            task.CompletedAt = null;
            var now = clock.GetUtcNow().UtcDateTime;
            await PlanDays.RecordAsync(db, task, PlanDayStatus.Pending, now, ct);
            await db.SaveChangesAsync(ct);

            if (HasBlockToday(task, now, tz)) await calendar.SyncTodayAsync(now, tz, ct); // its event loses the ✅
        }

        return task;
    }

    /// <summary>
    /// Would this deadline take a course's or a routine's task off its day? That
    /// is never allowed: what happens to a day not done is the plan's setting
    /// ("Buraxılanda"). Another hour of the same day is fine. The day is the
    /// plans' day (Telegram__TimeZone), wherever the browser is.
    /// </summary>
    public bool LeavesPlanDay(TaskItem task, DateTime? dueUtc) =>
        task.PlanId is not null && DayOf(task.DueAt) != DayOf(dueUtc?.ToUniversalTime());

    private DateOnly? DayOf(DateTime? utc) => utc is { } at ? TimeZoneResolver.LocalDate(at, settings.TimeZone) : null;

    /// <param name="Refused">Nothing was changed: see <see cref="LeavesPlanDay"/>.</param>
    public sealed record DueResult(TaskItem Task, bool Refused);

    /// <summary>Moves the deadline (null = no deadline). Null when the task does not exist.</summary>
    public async Task<DueResult?> SetDueAsync(Guid id, DateTime? dueUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;
        if (LeavesPlanDay(task, dueUtc)) return new DueResult(task, Refused: true);

        task.DueAt = dueUtc?.ToUniversalTime();
        await SaveAsync(task, tz, ct); // the interceptor logs "DueAt" in the history
        return new DueResult(task, Refused: false);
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
    /// A block the user fixed (locked, or an Adi task's) or a completed task's is not dropped: see
    /// <see cref="KeepsBlock"/>.
    ///
    /// A task that is not one of today's candidates any more (due after today,
    /// no deadline, or done) only loses its block: no plan query at all, so
    /// "⏭️ Sabah" and "Qalanları keçir" cost no extra database round trip.
    /// </summary>
    public async Task SaveAsync(TaskItem task, TimeZoneInfo tz, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (KeepsBlock(task, now, tz))
        {
            // The start stays; a new estimate moves only the end (a completed task's block is a record: as it was).
            var estimate = db.Entry(task).Property(t => t.EstimateMinutes);
            if (!task.IsCompleted && estimate.OriginalValue != estimate.CurrentValue)
                task.PlannedEnd = task.PlannedStart!.Value.AddMinutes(Minutes(task.Kind, task.EstimateMinutes));
            var changed = PlanInputsChanged(task) || db.Entry(task).Property(t => t.PlannedEnd).IsModified;

            await db.SaveChangesAsync(ct);
            if (changed) await calendar.SyncTodayAsync(now, tz, ct);
            return;
        }

        if (!PlanInputsChanged(task))
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        var inCalendar = ShowsInCalendar(task);
        // Its block only moves. Under a new kind it is a new block, and that kind's limit applies.
        var hadBlock = HasBlockToday(task, now, tz) && !db.Entry(task).Property(t => t.Kind).IsModified;
        task.ClearPlan();

        // Asked before the save, so the task's own old block counts too.
        if (IsTodaysCandidate(task, now, tz) && await HasPlanTodayAsync(now, tz, ct))
            await planner.PlaceAsync(task, hadBlock, now, tz, ct);

        await db.SaveChangesAsync(ct); // one save: the change and the new block
        if (inCalendar || task.PlannedStart is not null) await calendar.SyncTodayAsync(now, tz, ct);
    }

    /// <summary>
    /// Does today's block stay where it is after this edit? A completed task's
    /// and a locked one through any change of kind and estimate, an Adi task's
    /// as long as it stays Adi (the planner would not place it again). A new
    /// deadline keeps it on the same day or when the task becomes today's;
    /// moved to another day (or removed), the block goes and the lock with it.
    /// </summary>
    private bool KeepsBlock(TaskItem task, DateTime nowUtc, TimeZoneInfo tz)
    {
        var entry = db.Entry(task);
        if (entry.State != EntityState.Modified && entry.State != EntityState.Unchanged) return false;

        if (!HasBlockToday(task, nowUtc, tz)) return false;

        var stillAdi = task.Kind == TaskKind.Normal && entry.Property(t => t.Kind).OriginalValue == TaskKind.Normal;
        if (!task.IsCompleted && !task.IsPlanLocked && !stillAdi) return false;

        var due = entry.Property(t => t.DueAt);
        if (due.OriginalValue == due.CurrentValue) return true;
        var today = TimeZoneResolver.LocalDate(nowUtc, tz);
        return due.CurrentValue is { } d
            && (TimeZoneResolver.LocalDate(d, tz) == today
                || (due.OriginalValue is { } old && TimeZoneResolver.LocalDate(old, tz) == TimeZoneResolver.LocalDate(d, tz)));
    }

    private static bool HasBlockToday(TaskItem task, DateTime nowUtc, TimeZoneInfo tz) =>
        task.PlannedStart is { } start && task.PlannedEnd is not null
        && TimeZoneResolver.LocalDate(start, tz) == TimeZoneResolver.LocalDate(nowUtc, tz);

    public enum PlaceOutcome { Placed, Completed, NotToday, PlanDay, NoRoom }

    /// <param name="Reason">Why there is no room (<see cref="PlaceOutcome.NoRoom"/> only).</param>
    public sealed record PlaceResult(PlaceOutcome Outcome, TaskItem Task, UnplannedReason? Reason = null);

    /// <summary>
    /// "Plana qoy": the user puts one task into today's plan (see
    /// <see cref="DayPlanService.PlaceOnRequestAsync"/>). A task without a
    /// deadline, or due before today, becomes today's: at the same clock time,
    /// or 23:59. The block is not locked. No room: nothing is saved. A task
    /// that already has a block today keeps it. A plan's task of an earlier day
    /// (reopened) stays there. Null when it does not exist.
    /// </summary>
    public async Task<PlaceResult?> PlaceOnRequestAsync(Guid id, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;
        if (task.IsCompleted) return new PlaceResult(PlaceOutcome.Completed, task);

        var now = clock.GetUtcNow().UtcDateTime;
        if (HasBlockToday(task, now, tz)) return new PlaceResult(PlaceOutcome.Placed, task);

        if (DueForToday(task, now, tz) is not { } due) return new PlaceResult(PlaceOutcome.NotToday, task);
        if (LeavesPlanDay(task, due)) return new PlaceResult(PlaceOutcome.PlanDay, task);

        var wasLocked = task.IsPlanLocked;
        if (await planner.PlaceOnRequestAsync(task, due, now, tz, ct) is { } reason)
            return new PlaceResult(PlaceOutcome.NoRoom, task, reason);
        if (wasLocked) task.IsPlanLocked = false; // left over from an earlier day's block

        await db.SaveChangesAsync(ct);
        await calendar.SyncTodayAsync(now, tz, ct);
        return new PlaceResult(PlaceOutcome.Placed, task);
    }

    /// <summary>
    /// The user put the block at this place by hand (the caller has checked the
    /// times). It is locked, so no planning or meeting moves it. The deadline
    /// becomes today's as with "Plana qoy". Null when the task does not exist.
    /// </summary>
    public async Task<PlaceResult?> SetBlockAsync(Guid id, DateTime startUtc, DateTime endUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;
        if (task.IsCompleted) return new PlaceResult(PlaceOutcome.Completed, task);

        var now = clock.GetUtcNow().UtcDateTime;
        if (DueForToday(task, now, tz) is not { } due) return new PlaceResult(PlaceOutcome.NotToday, task);
        if (LeavesPlanDay(task, due)) return new PlaceResult(PlaceOutcome.PlanDay, task);

        task.DueAt = due;
        task.PlannedStart = startUtc;
        task.PlannedEnd = endUtc;
        task.IsPlanLocked = true;
        await db.SaveChangesAsync(ct);
        await calendar.SyncTodayAsync(now, tz, ct);
        return new PlaceResult(PlaceOutcome.Placed, task);
    }

    /// <summary>
    /// The deadline of a task put into today's plan: as it is when it is
    /// today; none or an earlier day becomes today, at the same clock time or
    /// 23:59. Null when the task is for a later day.
    /// </summary>
    private static DateTime? DueForToday(TaskItem task, DateTime nowUtc, TimeZoneInfo tz)
    {
        var today = TimeZoneResolver.LocalDate(nowUtc, tz);
        if (task.DueAt is { } due)
        {
            var day = TimeZoneResolver.LocalDate(due, tz);
            if (day > today) return null;
            if (day == today) return due;
        }

        return BotTexts.SameTimeOn(today, task.DueAt, tz);
    }

    /// <summary>
    /// "Kilidlə" / "Kilidi aç": fixes the task's block at its time, or lets the
    /// planner move it again; logged in the history. Null when the task does
    /// not exist; <c>Task</c> is null when it has no block to lock.
    /// </summary>
    public async Task<LockResult?> SetPlanLockAsync(Guid id, bool locked, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        if (task.IsCompleted || !HasBlockToday(task, now, tz)) return new LockResult(null);

        if (task.IsPlanLocked != locked)
        {
            task.IsPlanLocked = locked;
            await db.SaveChangesAsync(ct);
            // The event does not change, but the sync keeps the conflict check's memory of today's blocks fresh.
            await calendar.SyncTodayAsync(now, tz, ct);
        }

        return new LockResult(task);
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

    /// <summary>
    /// Does any open task hold a block that starts today (the user's day)? The
    /// fixed hours of courses and routines do not count: they are there before the day is planned.
    /// </summary>
    private Task<bool> HasPlanTodayAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var today = TimeZoneResolver.LocalDate(nowUtc, tz);
        var start = TimeZoneResolver.StartOfDayUtc(today, tz);
        var end = TimeZoneResolver.StartOfDayUtc(today.AddDays(1), tz);
        return db.Tasks.AnyAsync(t => !t.IsCompleted && t.PlannedStart >= start && t.PlannedStart < end && !(t.PlanId != null && t.IsPlanLocked), ct);
    }

    /// <summary>
    /// The task has a block or a calendar event: changing it needs a calendar
    /// sync afterwards. Tasks without either never cost a Google call.
    /// </summary>
    private static bool ShowsInCalendar(TaskItem task) => task.PlannedStart is not null || task.CalendarEventId is not null;

    /// <summary>The task stays in the history. Returns the deleted task, or null when it did not exist.</summary>
    public async Task<TaskItem?> DeleteAsync(Guid id, TimeZoneInfo tz, CancellationToken ct)
    {
        var task = await FindAsync(id, ct);
        if (task is null) return null;

        var inCalendar = ShowsInCalendar(task);
        var now = clock.GetUtcNow().UtcDateTime;
        await PlanDays.RecordAsync(db, task, PlanDayStatus.Missed, now, ct);
        db.Tasks.Remove(task);
        await db.SaveChangesAsync(ct);
        if (inCalendar) await calendar.SyncTodayAsync(now, tz, ct); // its event goes
        return task;
    }
}
