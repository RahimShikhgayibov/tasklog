using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Planner;

/// <summary>What the planner needs to know about one open task.</summary>
public sealed record PlanTask(
    Guid Id,
    TaskKind Kind,
    int? EstimateMinutes,
    Priority Priority,
    DateTime? DueUtc,
    DateTime CreatedUtc,
    DateTime? PlannedStartUtc = null,
    DateTime? PlannedEndUtc = null,
    bool Locked = false,
    bool FromPlan = false);

public sealed record PlanInput(
    DateOnly Day,
    DateTime NowUtc,
    TimeZoneInfo Tz,
    IReadOnlyList<PlanTask> Tasks,
    IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> Busy,
    PlannerOptions Options,
    Guid? OnlyTaskId = null,
    bool OnRequest = false,
    bool HadBlock = false);

public sealed record PlannedBlock(Guid TaskId, DateTime StartUtc, DateTime EndUtc);

public enum UnplannedReason
{
    /// <summary>More 🎯 or ⚡ tasks than the day allows; the task stays on the list without a time.</summary>
    DailyLimit,

    /// <summary>Free time exists, but not before the task's deadline.</summary>
    NoTimeBeforeDeadline,

    /// <summary>No free window left.</summary>
    NoFreeTime,

    /// <summary>Not from the planner: the user deleted the block's event in Google Calendar.</summary>
    RemovedInCalendar
}

public sealed record UnplannedTask(Guid TaskId, UnplannedReason Reason);

/// <summary>Blocks by start time; unplanned tasks in rank order.</summary>
public sealed record DayPlan(IReadOnlyList<PlannedBlock> Blocks, IReadOnlyList<UnplannedTask> Unplanned);

/// <summary>
/// Builds the day's time plan. A pure function: no database, no clock, no HTTP.
///
/// Candidates: the open tasks due by the end of the day (overdue included);
/// tasks without a deadline are not planned. Rank: overdue first, then
/// priority (high to low), then the earlier deadline, then the older task.
/// A new block is given only while the day has fewer than 2 🎯 / 3 ⚡ blocks
/// (the rest: DailyLimit). 🎯 tries 10–15, 15–21, 09–10; ⚡ tries 15–18,
/// 09–10, 18–21, then the gaps in 10–15; in each window the earliest free time.
/// 15 minutes free after a 🎯 block, 5 after a ⚡ one, 5 around busy time.
/// No block starts before now (rounded up to 15 minutes). A block ends
/// before its task's deadline when the deadline has a clock time (not 23:59)
/// and is still ahead.
///
/// An Adi task (<see cref="TaskKind.Normal"/>) is never a candidate. One that
/// has a block today got it from the user: the block stays exactly where it
/// is, and the others are planned around it. The same goes for a block the
/// user locked, of any kind, even when it overlaps a meeting.
///
/// Stability: re-planning during the day leaves alone the blocks that have
/// started and the future ones still valid (no clash, before the deadline);
/// only tasks without a block, or whose block clashes, are placed. So the plan
/// does not jump around. A task that has a block today never loses it to the
/// limit, even when more important work waits: it only counts for new blocks.
///
/// A task of a course or a routine (<see cref="PlanTask.FromPlan"/>) is planned
/// like the others, but outside the limit: it takes nobody's place and is never over it.
///
/// With <see cref="PlanInput.OnlyTaskId"/> only that task is placed: every
/// other block of the day stays exactly as it is and counts toward the daily
/// limit, and tasks without a block are left alone (not even listed as
/// unplanned). Used when one task's kind, estimate or deadline changes.
///
/// <see cref="PlanInput.OnRequest"/> goes with it for "Plana qoy": the user
/// asked for this task, so it may be Adi (09–21) and the daily limit does not
/// apply. <see cref="PlanInput.HadBlock"/> goes with it when the task had a
/// block today that must be placed again (a new length, a meeting on it): that
/// is not a new block, so the limit does not apply either.
/// </summary>
public static class DayPlanner
{
    private static readonly TimeOnly EndOfDayMarker = new(23, 59);

    public static DayPlan Plan(PlanInput input)
    {
        var o = input.Options;
        var now = input.NowUtc;
        var dayStart = LocalToUtc(input.Day, TimeOnly.MinValue, input.Tz);
        var dayEnd = LocalToUtc(input.Day.AddDays(1), TimeOnly.MinValue, input.Tz);
        var earliest = RoundUp(now, o.RoundNowUpToMinutes, input.Tz);

        bool HasBlockToday(PlanTask t) =>
            t.PlannedStartUtc is { } s && t.PlannedEndUtc is { } e && s >= dayStart && s < dayEnd && e > s;

        // Fixed, whatever their state: a locked block, an Adi task's block (the user
        // put it there), and, when one task is placed, all the others' blocks.
        bool Pinned(PlanTask t) =>
            HasBlockToday(t) && (t.Locked || t.Kind == TaskKind.Normal || (input.OnlyTaskId is { } only && t.Id != only));

        bool IsCandidate(PlanTask t) =>
            (t.Kind != TaskKind.Normal || input.OnRequest) && t.DueUtc is { } due && due < dayEnd && (input.OnlyTaskId is not { } only || t.Id == only);

        var ranked = input.Tasks
            .Where(t => Pinned(t) || IsCandidate(t))
            .OrderBy(t => t.DueUtc < now ? 0 : 1)
            .ThenByDescending(t => t.Priority)
            .ThenBy(t => t.DueUtc)
            .ThenBy(t => t.CreatedUtc)
            .ToList();

        bool HasStarted(PlanTask t) => HasBlockToday(t) && t.PlannedStartUtc <= now;

        bool Kept(PlanTask t) => HasStarted(t) || Pinned(t);

        // ---- 1. Who gets a block at all. Whoever has one today counts first and is never over the limit.
        var unplanned = new List<UnplannedTask>();
        var used = Enum.GetValues<TaskKind>().ToDictionary(k => k, _ => 0);
        var selected = new HashSet<Guid>();

        void Select(PlanTask t)
        {
            selected.Add(t.Id);
            if (!t.FromPlan) used[t.Kind]++;
        }

        foreach (var t in ranked.Where(HasBlockToday)) Select(t);

        foreach (var t in ranked.Where(t => !HasBlockToday(t)))
        {
            if (input.OnRequest || input.HadBlock || t.FromPlan || used[t.Kind] < o.MaxPerDay(t.Kind)) Select(t);
            else unplanned.Add(new UnplannedTask(t.Id, UnplannedReason.DailyLimit));
        }

        // Reserved time: busy intervals with their margin, and every block with the break after it.
        var margin = TimeSpan.FromMinutes(o.BusyMarginMinutes);
        var reserved = input.Busy.Select(b => (Start: b.StartUtc - margin, End: b.EndUtc + margin)).ToList();
        var blocks = new List<PlannedBlock>();

        void Book(PlanTask t, DateTime start, DateTime end)
        {
            blocks.Add(new PlannedBlock(t.Id, start, end));
            reserved.Add((start, end + Break(t)));
        }

        TimeSpan Break(PlanTask t) => TimeSpan.FromMinutes(o.BreakAfterMinutes(t.Kind));

        bool Clashes(DateTime start, DateTime end, TimeSpan breakAfter) =>
            reserved.Any(r => start < r.End && r.Start < end + breakAfter);

        // A deadline with a clock time that is still ahead; an overdue task is planned like one without.
        DateTime? Deadline(PlanTask t) =>
            t.DueUtc is { } due && due > now && TimeOnly.FromDateTime(ToLocal(due, input.Tz)) != EndOfDayMarker
                ? due
                : null;

        // ---- 2. Started (and pinned) blocks are not touched.
        foreach (var t in ranked.Where(Kept))
            Book(t, t.PlannedStartUtc!.Value, t.PlannedEndUtc!.Value);

        // ---- 3. Future blocks that are still valid stay where they are.
        var toPlace = new List<PlanTask>();
        foreach (var t in ranked.Where(t => selected.Contains(t.Id) && !Kept(t)))
        {
            var valid = HasBlockToday(t)
                        && t.PlannedStartUtc >= earliest
                        && !Clashes(t.PlannedStartUtc!.Value, t.PlannedEndUtc!.Value, Break(t))
                        && (Deadline(t) is not { } deadline || t.PlannedEndUtc <= deadline);

            if (valid) Book(t, t.PlannedStartUtc!.Value, t.PlannedEndUtc!.Value);
            else toPlace.Add(t);
        }

        // ---- 4. Everyone else, in rank order, into the first window with room.
        foreach (var t in toPlace)
        {
            var length = TimeSpan.FromMinutes(t.EstimateMinutes ?? o.DefaultMinutes(t.Kind));
            var windows = o.Windows(t.Kind);
            var deadline = Deadline(t);

            if (FindSlot(windows, length, Break(t), deadline) is { } start)
                Book(t, start, start + length);
            else if (deadline is not null && FindSlot(windows, length, Break(t), null) is not null)
                unplanned.Add(new UnplannedTask(t.Id, UnplannedReason.NoTimeBeforeDeadline));
            else
                unplanned.Add(new UnplannedTask(t.Id, UnplannedReason.NoFreeTime));
        }

        var rank = ranked.Select((t, i) => (t.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return new DayPlan(
            blocks.OrderBy(b => b.StartUtc).ToList(),
            unplanned.OrderBy(u => rank[u.TaskId]).ToList());

        DateTime? FindSlot(IReadOnlyList<TimeWindow> windows, TimeSpan length, TimeSpan breakAfter, DateTime? mustEndBy)
        {
            foreach (var w in windows)
            {
                var windowStart = LocalToUtc(input.Day, w.Start, input.Tz);
                var windowEnd = LocalToUtc(input.Day, w.End, input.Tz);
                var latestEnd = mustEndBy is { } d && d < windowEnd ? d : windowEnd;

                var start = windowStart > earliest ? windowStart : earliest;
                while (start + length <= latestEnd)
                {
                    var end = start + length;
                    var clash = reserved
                        .Where(r => start < r.End && r.Start < end + breakAfter)
                        .Select(r => (DateTime?)r.End)
                        .Max();
                    if (clash is null) return start;
                    start = clash.Value; // jump past what is in the way and try again
                }
            }

            return null;
        }
    }

    /// <summary>Now, rounded up to the next <paramref name="minutes"/> of the local clock (13:07 → 13:15; 13:00 stays).</summary>
    internal static DateTime RoundUp(DateTime nowUtc, int minutes, TimeZoneInfo tz)
    {
        if (minutes <= 1) return nowUtc;
        var local = ToLocal(nowUtc, tz);
        var step = TimeSpan.FromMinutes(minutes).Ticks;
        var rounded = new DateTime((local.Ticks + step - 1) / step * step, DateTimeKind.Unspecified);
        return LocalToUtc(DateOnly.FromDateTime(rounded), TimeOnly.FromDateTime(rounded), tz);
    }

    private static DateTime ToLocal(DateTime utc, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);

    private static DateTime LocalToUtc(DateOnly day, TimeOnly time, TimeZoneInfo tz)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        // A clock time skipped by a daylight-saving jump does not exist; take the hour after.
        if (tz.IsInvalidTime(local)) local = local.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(local, tz);
    }
}
