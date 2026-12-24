using System.Text.Json;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Plans;

namespace Tasklog.Api.Tests;

/// <summary>Counting plan days and what the web shows of them. No database.</summary>
public sealed class PlanRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 22); // a Tuesday
    private static readonly TimeZoneInfo Baku = TimeZoneInfo.FindSystemTimeZoneById("Asia/Baku");

    public sealed record Case(
        string Name, PlanSchedule Schedule, int? Weekdays, int? IntervalDays, DateOnly StartDate, DateOnly Today,
        int Length, DateOnly[] Days, DateOnly End);

    private sealed record CaseFile(Case[] Cases);

    private static readonly Case[] Cases = JsonSerializer.Deserialize<CaseFile>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "plan-schedule-cases.json")), TasklogApp.Json)!.Cases;

    public static TheoryData<string> CaseNames => [.. Cases.Select(c => c.Name)];

    [Theory, MemberData(nameof(CaseNames))]
    public void Shared_cases(string name)
    {
        var c = Cases.Single(x => x.Name == name);
        var plan = Course(c.Length, start: c.StartDate);
        (plan.Schedule, plan.Weekdays, plan.IntervalDays) = (c.Schedule, c.Weekdays, c.IntervalDays);

        var ahead = PlanRules.Ahead(plan, c.Today);

        Assert.Equal(c.Days, ahead.Take(c.Days.Length));
        Assert.Equal(c.Length, ahead.Count);
        Assert.Equal(c.End, ahead[^1]);
    }

    [Fact]
    public void The_strip_of_a_course_has_a_cell_for_each_time()
    {
        var plan = Course(6, start: Today.AddDays(-3));
        Add(plan, -3, "done");
        Add(plan, -2, "missed");
        Add(plan, -1, "done");
        Add(plan, 0, "open");

        var dto = plan.ToDto(Today, Baku);

        Assert.Equal("done missed done today upcoming upcoming", Text(dto.Strip!));
        Assert.Equal(new PlanStatsDto(Done: 2, Missed: 1, Remaining: 3, EndDate: Today.AddDays(2), Streak: null, NextDate: null), dto.Stats);
        Assert.Null(dto.Last14);
    }

    [Fact]
    public void When_the_task_moves_on_a_missed_day_is_no_time_of_the_course()
    {
        var plan = Course(4, start: Today.AddDays(-3), onMiss: PlanMiss.MoveToNext);
        Add(plan, -3, "done");
        Add(plan, -2, "missed");
        Add(plan, -1, "missed");
        Add(plan, 0, "open");

        var dto = plan.ToDto(Today, Baku);

        Assert.Equal("done today upcoming upcoming", Text(dto.Strip!));
        Assert.Equal(new PlanStatsDto(Done: 1, Missed: 2, Remaining: 3, EndDate: Today.AddDays(2), Streak: null, NextDate: null), dto.Stats);
    }

    [Theory]
    [InlineData(0, 0)]    // at the start: the first 60
    [InlineData(100, 30)] // in the middle: the current one in the middle
    [InlineData(195, 55)] // near the end: the last 60
    public void A_long_course_shows_60_cells_around_the_current_one(int done, int currentAt)
    {
        var plan = Course(200, start: Today.AddDays(-done));
        for (var i = done; i > 0; i--) Add(plan, -i, "done");
        Add(plan, 0, "open");

        var strip = plan.ToDto(Today, Baku).Strip!;

        Assert.Equal(60, strip.Count);
        Assert.Equal(PlanCell.Today, strip[currentAt]);
        Assert.All(strip.Take(currentAt), c => Assert.Equal(PlanCell.Done, c));
        Assert.All(strip.Skip(currentAt + 1), c => Assert.Equal(PlanCell.Upcoming, c));
    }

    [Fact]
    public void A_course_of_60_is_shown_whole()
    {
        Assert.Equal(60, Course(60).ToDto(Today, Baku).Strip!.Count);
        Assert.Equal(7, Course(7).ToDto(Today, Baku).Strip!.Count);
    }

    [Fact]
    public void The_last_14_days_of_a_routine_with_the_days_that_are_not_its_own()
    {
        var plan = Routine(start: Today.AddDays(-8));
        (plan.Schedule, plan.IntervalDays) = (PlanSchedule.EveryNDays, 2);
        foreach (var (offset, status) in new[] { (-8, "done"), (-6, "missed"), (-4, "done"), (-2, "done"), (0, "open") }) Add(plan, offset, status);

        var dto = plan.ToDto(Today, Baku);

        Assert.Equal("off off off off off done off missed off done off done off today", Text(dto.Last14!));
        Assert.Null(dto.Strip);
        Assert.Equal((null, null, 2), (dto.Stats.Remaining, dto.Stats.EndDate, dto.Stats.Streak));
    }

    [Theory]
    [InlineData("done done done open", 3)]   // today is still open: it does not break it
    [InlineData("done done done done", 4)]
    [InlineData("done missed done done", 2)]
    [InlineData("done done missed open", 0)]
    [InlineData("done done done missed", 0)] // today's task was deleted
    [InlineData("done - - done", 2)]         // not plan days, or a pause
    [InlineData("open", 0)]
    public void The_streak_goes_back_from_today_over_done_plan_days(string days, int streak)
    {
        var plan = Routine(start: Today.AddDays(-30));
        var statuses = days.Split(' ');
        for (var i = 0; i < statuses.Length; i++)
            if (statuses[i] != "-")
                Add(plan, i - statuses.Length + 1, statuses[i]);

        Assert.Equal(streak, plan.ToDto(Today, Baku).Stats.Streak);
    }

    [Fact]
    public void The_next_day_is_told_only_when_today_is_not_a_plan_day()
    {
        var plan = Routine(start: Today.AddDays(-1));
        (plan.Schedule, plan.Weekdays) = (PlanSchedule.Weekdays, 8); // Thursdays

        Assert.Equal(Today.AddDays(2), plan.ToDto(Today, Baku).Stats.NextDate);

        plan.Weekdays = 2 + 8; // and Tuesdays: today
        Add(plan, 0, "done");
        Assert.Null(plan.ToDto(Today, Baku).Stats.NextDate);

        plan.Status = PlanStatus.Paused;
        plan.Days.Clear();
        Assert.Null(plan.ToDto(Today, Baku).Stats.NextDate);
    }

    [Fact]
    public void The_days_of_one_plan_past_and_to_come()
    {
        var routine = Routine(start: Today.AddDays(-2));
        Add(routine, -2, "done");
        Add(routine, -1, "missed");
        Add(routine, 0, "open");

        var dto = routine.ToDto(Today, Baku, withDays: true);

        Assert.Equal([PlanCell.Done, PlanCell.Missed, PlanCell.Today], dto.Days!.Select(d => d.Status));
        Assert.Equal((Today.AddDays(1), Today.AddDays(42), 42), (dto.Upcoming![0], dto.Upcoming[^1], dto.Upcoming.Count));

        var course = Course(5);
        Add(course, 0, "done");
        Assert.Equal(Enumerable.Range(1, 4).Select(i => Today.AddDays(i)), course.ToDto(Today, Baku, withDays: true).Upcoming);
    }

    private static Plan Course(int length, DateOnly? start = null, PlanMiss onMiss = PlanMiss.Skip) =>
        new() { Title = "Dərman", Kind = PlanKind.Course, Length = length, StartDate = start ?? Today, OnMiss = onMiss, DurationMinutes = 5 };

    private static Plan Routine(DateOnly start) => new() { Title = "Su", Kind = PlanKind.Routine, StartDate = start, DurationMinutes = 5 };

    private static void Add(Plan plan, int offset, string status) => plan.Days.Add(new PlanDay
    {
        PlanId = plan.Id,
        Date = Today.AddDays(offset),
        Status = status switch { "done" => PlanDayStatus.Done, "missed" => PlanDayStatus.Missed, _ => PlanDayStatus.Pending }
    });

    private static string Text(IEnumerable<PlanCell> cells) => string.Join(' ', cells.Select(c => c.ToString().ToLowerInvariant()));
}
