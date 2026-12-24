using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;

namespace Tasklog.Api.Features.Planner;

/// <summary>A block with its task, for showing.</summary>
public sealed record PlanEntry(TaskItem Task, DateTime StartUtc, DateTime EndUtc);

/// <param name="Meetings">The day's meetings from the calendar, for showing beside the blocks.</param>
/// <param name="CalendarFailed">A calendar is connected but could not be read: the meetings are missing.</param>
public sealed record DayPlanView(
    DateOnly Day,
    IReadOnlyList<PlanEntry> Blocks,
    IReadOnlyList<(TaskItem Task, UnplannedReason Reason)> Unplanned,
    IReadOnlyList<BusyEvent>? Meetings = null,
    bool CalendarFailed = false);

/// <summary>
/// Runs <see cref="DayPlanner"/> on the database: loads the open tasks,
/// stores each block on its task (PlannedStart/PlannedEnd) and clears the
/// blocks of tasks that no longer get one, including old days' blocks.
/// Today's locked blocks are never moved or cleared. A completed task keeps its
/// block as a record of the day; it takes no time and does not count toward the limit.
/// Runs only when asked (08:30, /plan and the web's "Planı yenilə"): there is no periodic re-planning.
/// A change to one task's kind, estimate or deadline places only that task
/// (<see cref="PlaceAsync"/>), and so does "Plana qoy" (<see cref="PlaceOnRequestAsync"/>).
/// </summary>
public sealed class DayPlanService(AppDbContext db, IBusySource busy, PlannerOptions options, CalendarSync calendar)
{
    public async Task<DayPlanView> PlanDayAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var day = TimeZoneResolver.LocalDate(nowUtc, tz);
        var endOfDay = TimeZoneResolver.StartOfDayUtc(day.AddDays(1), tz);

        // Candidates, plus every task that still holds a block (to clear the stale ones).
        var tasks = await db.Tasks
            .Where(t => !t.IsCompleted && ((t.DueAt != null && t.DueAt < endOfDay) || t.PlannedStart != null))
            .ToListAsync(ct);

        var busyDay = await busy.GetDayAsync(day, tz, ct);

        var plan = DayPlanner.Plan(new PlanInput(
            day, nowUtc, tz,
            tasks.Select(ToPlanTask).ToList(),
            busyDay.Intervals,
            options));

        var blocks = plan.Blocks.ToDictionary(b => b.TaskId);
        foreach (var task in tasks)
        {
            if (blocks.TryGetValue(task.Id, out var block))
            {
                // Today's locked blocks never move, so this lock came with an earlier day's block.
                if (task.PlannedStart != block.StartUtc) task.IsPlanLocked = false;
                task.PlannedStart = block.StartUtc;
                task.PlannedEnd = block.EndUtc;
            }
            else
            {
                task.ClearPlan();
            }
        }

        // Bookkeeping only: no history entries, UpdatedAt untouched. (Except when a
        // lock ends with its old day's block: that one is a user field.)
        await db.SaveChangesAsync(ct);
        // After the save; best effort, never throws. Blocks whose event the user deleted in Google are gone now.
        var removed = await calendar.SyncTodayAsync(nowUtc, tz, ct);

        var byId = tasks.ToDictionary(t => t.Id);
        return new DayPlanView(
            day,
            plan.Blocks.Where(b => !removed.Contains(b.TaskId)).Select(b => new PlanEntry(byId[b.TaskId], b.StartUtc, b.EndUtc)).ToList(),
            plan.Unplanned.Select(u => (byId[u.TaskId], u.Reason))
                .Concat(plan.Blocks.Where(b => removed.Contains(b.TaskId)).Select(b => (byId[b.TaskId], UnplannedReason.RemovedInCalendar)))
                .ToList(),
            busyDay.Events,
            busyDay.Failed);
    }

    /// <summary>
    /// Gives one task a block in today's plan, if it fits, and changes
    /// nothing else: the other blocks stay as they are and count toward the
    /// daily limit; tasks without a block are not placed. Sets the fields on
    /// the tracked <paramref name="task"/>; the caller saves.
    /// </summary>
    /// <param name="hadBlock">The task had a block of this kind today, just cleared: the limit cannot take its place.</param>
    public async Task PlaceAsync(TaskItem task, bool hadBlock, DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var (block, _) = await FindPlaceAsync(ToPlanTask(task), onRequest: false, hadBlock, nowUtc, tz, ct);
        task.PlannedStart = block?.StartUtc;
        task.PlannedEnd = block?.EndUtc;
    }

    /// <summary>
    /// "Plana qoy": a place today for this one task, whatever its kind and past
    /// the daily limit, in its kind's windows like the automatic plan. Meetings, the other blocks, the time gone
    /// by and the deadline <paramref name="dueUtc"/> still count. Sets the block
    /// and the deadline on the tracked <paramref name="task"/> (the caller
    /// saves) and returns null, or changes nothing and returns why there is no room.
    /// </summary>
    public async Task<UnplannedReason?> PlaceOnRequestAsync(
        TaskItem task, DateTime dueUtc, DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var wanted = ToPlanTask(task) with { DueUtc = dueUtc, PlannedStartUtc = null, PlannedEndUtc = null, Locked = false };
        var (block, reason) = await FindPlaceAsync(wanted, onRequest: true, hadBlock: false, nowUtc, tz, ct);
        if (block is null) return reason ?? UnplannedReason.NoFreeTime;

        task.DueAt = dueUtc;
        task.PlannedStart = block.StartUtc;
        task.PlannedEnd = block.EndUtc;
        return null;
    }

    private async Task<(PlannedBlock? Block, UnplannedReason? Reason)> FindPlaceAsync(
        PlanTask task, bool onRequest, bool hadBlock, DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var day = TimeZoneResolver.LocalDate(nowUtc, tz);
        var startOfDay = TimeZoneResolver.StartOfDayUtc(day, tz);
        var endOfDay = TimeZoneResolver.StartOfDayUtc(day.AddDays(1), tz);

        var others = await db.Tasks.AsNoTracking()
            .Where(t => !t.IsCompleted && t.Id != task.Id && t.PlannedStart >= startOfDay && t.PlannedStart < endOfDay)
            .ToListAsync(ct);

        var busyDay = await busy.GetDayAsync(day, tz, ct);

        var plan = DayPlanner.Plan(new PlanInput(
            day, nowUtc, tz,
            [.. others.Select(ToPlanTask), task],
            busyDay.Intervals,
            options,
            OnlyTaskId: task.Id,
            OnRequest: onRequest,
            HadBlock: hadBlock));

        return (plan.Blocks.SingleOrDefault(b => b.TaskId == task.Id),
            plan.Unplanned.SingleOrDefault(u => u.TaskId == task.Id)?.Reason);
    }

    private static PlanTask ToPlanTask(TaskItem t) =>
        new(t.Id, t.Kind, t.EstimateMinutes, t.Priority, t.DueAt, t.CreatedAt, t.PlannedStart, t.PlannedEnd, t.IsPlanLocked, t.PlanId is not null);

    /// <summary>
    /// For /indi: the block running at <paramref name="nowUtc"/>, else the next
    /// one today. Reads the stored plan; does not plan.
    /// </summary>
    public async Task<(PlanEntry Entry, bool IsCurrent)?> CurrentOrNextAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var endOfDay = TimeZoneResolver.StartOfDayUtc(TimeZoneResolver.LocalDate(nowUtc, tz).AddDays(1), tz);

        var task = await db.Tasks.AsNoTracking()
            .Where(t => !t.IsCompleted && t.PlannedStart != null && t.PlannedEnd > nowUtc && t.PlannedStart < endOfDay)
            .OrderBy(t => t.PlannedStart)
            .FirstOrDefaultAsync(ct);

        if (task is null) return null;
        return (new PlanEntry(task, task.PlannedStart!.Value, task.PlannedEnd!.Value), task.PlannedStart <= nowUtc);
    }
}
