using Microsoft.Extensions.Configuration;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;

namespace Tasklog.Api.Tests;

/// <summary>The pure planner. Baku is UTC+4 all year, so 10:00 local = 06:00 UTC.</summary>
public sealed class DayPlannerTests
{
    private static readonly TimeZoneInfo Baku = TimeZoneInfo.FindSystemTimeZoneById("Asia/Baku");
    private static readonly DateOnly Day = new(2026, 11, 4);

    private static DateTime At(int hour, int minute = 0, int dayOffset = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(Day.AddDays(dayOffset).ToDateTime(new TimeOnly(hour, minute)), Baku);

    private static int _seq;

    private static PlanTask Deep(Priority priority = Priority.Medium, DateTime? due = null, int? minutes = null,
        DateTime? start = null, DateTime? end = null) =>
        Make(TaskKind.Deep, priority, due, minutes, start, end);

    private static PlanTask Quick(Priority priority = Priority.Medium, DateTime? due = null, int? minutes = null,
        DateTime? start = null, DateTime? end = null) =>
        Make(TaskKind.Quick, priority, due, minutes, start, end);

    private static PlanTask Make(TaskKind kind, Priority priority, DateTime? due, int? minutes, DateTime? start, DateTime? end) =>
        new(Guid.NewGuid(), kind, minutes, priority, due ?? At(23, 59), At(0, dayOffset: -1).AddSeconds(++_seq), start, end);

    private static DayPlan Plan(DateTime now, IEnumerable<PlanTask> tasks,
        IEnumerable<(DateTime, DateTime)>? busy = null, PlannerOptions? options = null, Guid? only = null) =>
        DayPlanner.Plan(new PlanInput(Day, now, Baku, tasks.ToList(), (busy ?? []).ToList(), options ?? new PlannerOptions(), only));

    private static PlannedBlock BlockOf(DayPlan plan, PlanTask task) => Assert.Single(plan.Blocks, b => b.TaskId == task.Id);

    private static UnplannedReason ReasonOf(DayPlan plan, PlanTask task) =>
        Assert.Single(plan.Unplanned, u => u.TaskId == task.Id).Reason;

    // ---- windows and lengths

    [Fact]
    public void Deep_work_starts_at_ten_and_the_second_block_waits_for_the_break()
    {
        var first = Deep(Priority.High);
        var second = Deep();

        var plan = Plan(At(8, 30), [second, first]);

        Assert.Equal((At(10), At(11, 30)), (BlockOf(plan, first).StartUtc, BlockOf(plan, first).EndUtc));
        // 15 minutes free after a 🎯 block
        Assert.Equal((At(11, 45), At(13, 15)), (BlockOf(plan, second).StartUtc, BlockOf(plan, second).EndUtc));
    }

    [Fact]
    public void Quick_tasks_land_in_15_to_18_with_five_minutes_between()
    {
        var a = Quick(Priority.High);
        var b = Quick(Priority.Medium);
        var c = Quick(Priority.Low, minutes: 45);

        var plan = Plan(At(8, 30), [c, b, a]);

        Assert.Equal(At(15), BlockOf(plan, a).StartUtc);
        Assert.Equal(At(15, 35), BlockOf(plan, b).StartUtc);
        Assert.Equal((At(16, 10), At(16, 55)), (BlockOf(plan, c).StartUtc, BlockOf(plan, c).EndUtc));
    }

    [Fact]
    public void Deep_work_moves_to_the_next_window_when_ten_to_fifteen_is_taken()
    {
        var task = Deep();

        var plan = Plan(At(8, 30), [task], busy: [(At(10), At(15))]);

        // 15:00 + the 5-minute margin after the busy time
        Assert.Equal(At(15, 5), BlockOf(plan, task).StartUtc);
    }

    [Fact]
    public void Deep_work_uses_nine_to_ten_last()
    {
        // 09:00–09:40 plus the 15-minute break ends at 09:55, where the margin before 10:00 begins.
        var task = Deep(minutes: 40);

        var plan = Plan(At(8, 30), [task], busy: [(At(10), At(21))]);

        Assert.Equal((At(9), At(9, 40)), (BlockOf(plan, task).StartUtc, BlockOf(plan, task).EndUtc));
    }

    [Fact]
    public void Quick_tasks_fill_gaps_in_ten_to_fifteen_when_the_other_windows_are_full()
    {
        var task = Quick();

        var plan = Plan(At(8, 30), [task], busy: [(At(9), At(10)), (At(15), At(21)), (At(10, 5), At(12))]);

        Assert.Equal(At(12, 5), BlockOf(plan, task).StartUtc);
    }

    [Fact]
    public void Busy_time_is_kept_free_with_five_minutes_on_both_sides()
    {
        var task = Deep();

        // 10:25–11:05 is reserved, so 10:00–11:30 does not fit; the block starts after the margin.
        var plan = Plan(At(8, 30), [task], busy: [(At(10, 30), At(11))]);

        Assert.Equal((At(11, 5), At(12, 35)), (BlockOf(plan, task).StartUtc, BlockOf(plan, task).EndUtc));
    }

    [Fact]
    public void A_block_ends_before_the_break_reaches_busy_time()
    {
        var task = Deep(minutes: 60);

        // Busy at 11:20 (reserved from 11:15): 10:00–11:00 plus the 15-minute break ends 11:15, which fits.
        var plan = Plan(At(8, 30), [task], busy: [(At(11, 20), At(12))]);

        Assert.Equal(At(10), BlockOf(plan, task).StartUtc);
    }

    // ---- limits and order

    [Fact]
    public void At_most_two_deep_and_three_quick_blocks()
    {
        var deeps = Enumerable.Range(0, 3).Select(_ => Deep()).ToList();
        var quicks = Enumerable.Range(0, 4).Select(_ => Quick()).ToList();

        var plan = Plan(At(8, 30), [.. deeps, .. quicks]);

        Assert.Equal(5, plan.Blocks.Count);
        // the newest of each kind (created last) is the one left out
        Assert.Equal(UnplannedReason.DailyLimit, ReasonOf(plan, deeps[2]));
        Assert.Equal(UnplannedReason.DailyLimit, ReasonOf(plan, quicks[3]));
    }

    [Fact]
    public void Overdue_comes_first_then_priority_then_the_earlier_deadline()
    {
        var overdueLow = Deep(Priority.Low, due: At(18, dayOffset: -1));
        var highLate = Deep(Priority.High, due: At(23, 59));
        var mediumEarly = Deep(Priority.Medium, due: At(20));

        var plan = Plan(At(8, 30), [mediumEarly, highLate, overdueLow]);

        Assert.Equal(At(10), BlockOf(plan, overdueLow).StartUtc);
        Assert.Equal(At(11, 45), BlockOf(plan, highLate).StartUtc);
        Assert.Equal(UnplannedReason.DailyLimit, ReasonOf(plan, mediumEarly));
    }

    [Fact]
    public void Tasks_without_a_deadline_or_due_later_are_not_planned()
    {
        var noDue = Deep() with { DueUtc = null };
        var tomorrow = Deep(due: At(10, dayOffset: 1));

        var plan = Plan(At(8, 30), [noDue, tomorrow]);

        Assert.Empty(plan.Blocks);
        Assert.Empty(plan.Unplanned);
    }

    [Fact]
    public void A_full_day_leaves_tasks_without_free_time()
    {
        var task = Quick();

        var plan = Plan(At(8, 30), [task], busy: [(At(8), At(22))]);

        Assert.Equal(UnplannedReason.NoFreeTime, ReasonOf(plan, task));
    }

    // ---- not in the past

    [Fact]
    public void Planning_at_13_07_starts_no_earlier_than_13_15()
    {
        var task = Deep();

        var plan = Plan(At(13, 7), [task]);

        Assert.Equal((At(13, 15), At(14, 45)), (BlockOf(plan, task).StartUtc, BlockOf(plan, task).EndUtc));
    }

    [Fact]
    public void Planning_late_in_the_evening_skips_the_windows_that_have_passed()
    {
        var quick = Quick();
        var deep = Deep();

        var plan = Plan(At(19, 50), [quick, deep]);

        Assert.All(plan.Blocks, b => Assert.True(b.StartUtc >= At(20)));
        Assert.Equal(At(20), BlockOf(plan, quick).StartUtc); // 18–21 still has 20:00–20:30
        Assert.Equal(UnplannedReason.NoFreeTime, ReasonOf(plan, deep)); // 90 minutes do not fit before 21:00
    }

    [Fact]
    public void A_clock_time_on_the_quarter_is_not_rounded_further()
    {
        Assert.Equal(At(13), DayPlanner.RoundUp(At(13), 15, Baku));
        Assert.Equal(At(13, 15), DayPlanner.RoundUp(At(13).AddSeconds(1), 15, Baku));
    }

    // ---- deadlines

    [Fact]
    public void A_block_must_end_before_an_explicit_deadline()
    {
        var fits = Deep(due: At(12));
        var tooEarly = Deep(due: At(10, 30));

        var plan = Plan(At(8, 30), [fits, tooEarly]);

        Assert.True(BlockOf(plan, fits).EndUtc <= At(12));
        Assert.Equal(UnplannedReason.NoTimeBeforeDeadline, ReasonOf(plan, tooEarly));
    }

    [Fact]
    public void An_explicit_deadline_can_pull_a_quick_task_into_an_earlier_window()
    {
        var task = Quick(due: At(10));

        var plan = Plan(At(8, 30), [task]);

        Assert.Equal((At(9), At(9, 30)), (BlockOf(plan, task).StartUtc, BlockOf(plan, task).EndUtc));
    }

    [Fact]
    public void Due_at_23_59_means_no_clock_time()
    {
        var task = Quick(due: At(23, 59));

        var plan = Plan(At(8, 30), [task]);

        Assert.Equal(At(15), BlockOf(plan, task).StartUtc);
    }

    // ---- stability

    [Fact]
    public void A_valid_future_block_stays_when_a_more_important_task_arrives()
    {
        var existing = Deep(Priority.Low, start: At(12), end: At(13, 30));
        var urgent = Deep(Priority.High);

        var plan = Plan(At(9), [existing, urgent]);

        Assert.Equal((At(12), At(13, 30)), (BlockOf(plan, existing).StartUtc, BlockOf(plan, existing).EndUtc));
        Assert.Equal(At(10), BlockOf(plan, urgent).StartUtc); // 10:00–11:30 + break ends before 12:00
    }

    [Fact]
    public void A_started_block_stays_even_though_its_start_is_in_the_past()
    {
        var running = Deep(Priority.Low, start: At(10), end: At(11, 30));
        var other = Deep(Priority.High);

        var plan = Plan(At(10, 40), [running, other]);

        Assert.Equal(At(10), BlockOf(plan, running).StartUtc);
        // the started block keeps its place in the limit, and the next block waits for its break
        Assert.Equal(At(11, 45), BlockOf(plan, other).StartUtc);
    }

    [Fact]
    public void A_started_block_keeps_its_place_in_the_daily_limit()
    {
        var running = Deep(Priority.Low, start: At(10), end: At(11, 30));
        var high1 = Deep(Priority.High);
        var high2 = Deep(Priority.High);

        var plan = Plan(At(10, 40), [running, high1, high2]);

        Assert.Equal(At(10), BlockOf(plan, running).StartUtc);
        Assert.Single(plan.Blocks, b => b.TaskId == high1.Id || b.TaskId == high2.Id);
    }

    [Fact]
    public void A_block_that_now_clashes_with_busy_time_is_moved()
    {
        var task = Deep(start: At(10), end: At(11, 30));

        var plan = Plan(At(9), [task], busy: [(At(10, 30), At(11))]);

        Assert.Equal(At(11, 5), BlockOf(plan, task).StartUtc);
    }

    [Fact]
    public void A_block_from_another_day_is_planned_again()
    {
        var task = Deep(start: At(10, dayOffset: -1), end: At(11, 30, dayOffset: -1));

        var plan = Plan(At(8, 30), [task]);

        Assert.Equal(At(10), BlockOf(plan, task).StartUtc);
    }

    [Fact]
    public void A_future_block_never_gives_way_to_the_limit_even_for_more_important_work()
    {
        var low1 = Deep(Priority.Low, start: At(10), end: At(11, 30));
        var low2 = Deep(Priority.Low, start: At(15), end: At(16, 30));
        var low3 = Deep(Priority.Low, start: At(18), end: At(19, 30)); // over the limit: the user put it there
        var high = Deep(Priority.High);

        var plan = Plan(At(9), [low1, low2, low3, high]);

        Assert.Equal([At(10), At(15), At(18)], plan.Blocks.Select(b => b.StartUtc));
        Assert.Equal(UnplannedReason.DailyLimit, ReasonOf(plan, high)); // they count for a new block
    }

    [Fact]
    public void A_block_over_the_limit_that_clashes_is_moved_not_dropped()
    {
        var a = Deep(start: At(10), end: At(11, 30));
        var b = Deep(start: At(11, 45), end: At(13, 15));
        var c = Deep(start: At(15), end: At(16, 30));

        var plan = Plan(At(9), [a, b, c], busy: [(At(15, 30), At(16))]);

        Assert.Equal(At(13, 30), BlockOf(plan, c).StartUtc);
        Assert.Empty(plan.Unplanned);
    }

    // ---- "Plana qoy": the kind's windows in their order

    [Theory]
    [InlineData(TaskKind.Deep, "10-15 15-21 9-10")]
    [InlineData(TaskKind.Quick, "15-18 9-10 18-21 10-15")]
    [InlineData(TaskKind.Normal, "9-21")]
    public void On_request_tries_the_kinds_windows_in_order(TaskKind kind, string windows)
    {
        var task = Make(kind, Priority.Medium, null, 30, null, null);
        var busy = new List<(DateTime, DateTime)>();

        // Fill the windows one after another: the block goes to the start of the next one each time.
        foreach (var hours in windows.Split(' ').Select(w => w.Split('-').Select(int.Parse).ToArray()))
        {
            Assert.Equal(At(hours[0]), BlockOf(OnRequest(task, busy), task).StartUtc);
            busy.Add((At(hours[0], 5), At(hours[1]).AddMinutes(-20))); // the last 15 minutes are too short, breaks included
        }

        Assert.Equal(UnplannedReason.NoFreeTime, ReasonOf(OnRequest(task, busy), task));
    }

    private static DayPlan OnRequest(PlanTask task, List<(DateTime, DateTime)> busy) =>
        DayPlanner.Plan(new PlanInput(Day, At(8, 30), Baku, [task], busy, new PlannerOptions(), task.Id, OnRequest: true));

    // ---- time zone

    [Fact]
    public void The_day_is_the_users_local_day_in_Baku()
    {
        // 01:00 Baku on the 4th is still the 3rd in UTC; 02:00 Baku on the 5th is the 4th in UTC.
        var earlyToday = Quick(due: At(1));
        var earlyTomorrow = Quick(due: At(2, dayOffset: 1));

        var plan = Plan(At(8, 30), [earlyToday, earlyTomorrow]);

        Assert.Equal(new DateTime(2026, 11, 4, 11, 0, 0, DateTimeKind.Utc), BlockOf(plan, earlyToday).StartUtc); // 15:00 Baku
        Assert.DoesNotContain(plan.Blocks, b => b.TaskId == earlyTomorrow.Id);
        Assert.DoesNotContain(plan.Unplanned, u => u.TaskId == earlyTomorrow.Id);
    }

    // ---- configuration

    [Fact]
    public void Every_number_can_come_from_the_Planner_section()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Planner:MaxDeepPerDay"] = "1",
            ["Planner:DeepDefaultMinutes"] = "60",
            ["Planner:DeepWindows"] = "08:00-12:00"
        }).Build();
        var options = PlannerOptions.FromConfiguration(config);
        var a = Deep(Priority.High);
        var b = Deep();

        var plan = Plan(At(7), [a, b], options: options);

        Assert.Equal((At(8), At(9)), (BlockOf(plan, a).StartUtc, BlockOf(plan, a).EndUtc));
        Assert.Equal(UnplannedReason.DailyLimit, ReasonOf(plan, b));
        Assert.Equal(3, options.MaxQuickPerDay); // untouched numbers keep their defaults
    }

    [Fact]
    public void No_Planner_section_means_the_defaults()
    {
        var options = PlannerOptions.FromConfiguration(new ConfigurationBuilder().Build());

        Assert.Equal(2, options.MaxDeepPerDay);
        Assert.Equal([new TimeWindow(new(10, 0), new(15, 0)), new TimeWindow(new(15, 0), new(21, 0)), new TimeWindow(new(9, 0), new(10, 0))],
            options.Windows(TaskKind.Deep));
    }

    // ---- placing one task (its kind, estimate or deadline changed)

    [Fact]
    public void Placing_one_task_leaves_every_other_task_as_it_is()
    {
        var planned = Deep(Priority.Low, start: At(10), end: At(11, 30));
        var notPlanned = Deep(Priority.High);      // would win a full re-plan
        var changed = Quick(minutes: 45);

        var plan = Plan(At(9), [planned, notPlanned, changed], only: changed.Id);

        Assert.Equal((At(10), At(11, 30)), (BlockOf(plan, planned).StartUtc, BlockOf(plan, planned).EndUtc));
        Assert.Equal((At(15), At(15, 45)), (BlockOf(plan, changed).StartUtc, BlockOf(plan, changed).EndUtc));
        Assert.DoesNotContain(plan.Blocks, b => b.TaskId == notPlanned.Id);
        Assert.DoesNotContain(plan.Unplanned, u => u.TaskId == notPlanned.Id);
    }

    [Fact]
    public void Placing_one_task_counts_the_other_blocks_toward_the_limit_and_never_moves_them()
    {
        var low1 = Deep(Priority.Low, start: At(10), end: At(11, 30));
        var low2 = Deep(Priority.Low, start: At(11, 45), end: At(13, 15));
        var changed = Deep(Priority.High);

        var plan = Plan(At(9), [low1, low2, changed], only: changed.Id);

        Assert.Equal(UnplannedReason.DailyLimit, ReasonOf(plan, changed));
        Assert.Equal(At(10), BlockOf(plan, low1).StartUtc);
        Assert.Equal(At(11, 45), BlockOf(plan, low2).StartUtc);
    }
}
