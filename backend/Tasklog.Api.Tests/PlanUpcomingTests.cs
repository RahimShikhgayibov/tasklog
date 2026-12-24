using System.Net;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Plans;

namespace Tasklog.Api.Tests;

/// <summary>GET /api/plans/upcoming: what the plans will bring, without making it.</summary>
public sealed class PlanUpcomingTests(BotApp bot) : PlanTestBase(bot), IClassFixture<BotApp>
{
    private async Task<List<UpcomingPlanDto>> Upcoming(int? days = null) =>
        await (await Bot.ApiAsync()).GetAsync<List<UpcomingPlanDto>>($"/api/plans/upcoming{(days is { } d ? $"?days={d}" : "")}");

    /// <summary>The days from the start of the test, in the order of the answer.</summary>
    private int[] DaysOf(IEnumerable<UpcomingPlanDto> list) => [.. list.Select(u => u.Date.DayNumber - Day.DayNumber)];

    private static void Same(int[] expected, int[] actual) => Assert.Equal(expected, actual);

    [Fact]
    public async Task Needs_a_login() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bot.Factory.CreateClient().GetAsync("/api/plans/upcoming")).StatusCode);

    [Fact]
    public async Task A_daily_course_from_tomorrow_on()
    {
        await StartAsync();
        var plan = await New(); // today's is number 1

        var list = await Upcoming();

        Same([1, 2, 3, 4, 5, 6, 7], DaysOf(list));
        Assert.Equal(new UpcomingPlanDto(plan.Id, AreaId, "Dərman kursu", Day.AddDays(1), "12:00", 5, PlanKind.Course, 2, 30), list[0]);
        Assert.Equal(8, list[^1].Number);

        await Complete(await OnlyTask()); // today's time stays counted
        Same([2, 3, 4, 5, 6, 7, 8], (await Upcoming()).Select(u => u.Number!.Value).ToArray());
    }

    [Fact]
    public async Task Weekdays_and_every_few_days_follow_their_schedule()
    {
        await StartAsync();
        const int mondayAndThursday = 1 | 8;
        await New([.. Water, ("schedule", "Weekdays"), ("weekdays", mondayAndThursday)]);
        var expected = Enumerable.Range(1, 14).Where(i => Day.AddDays(i).DayOfWeek is DayOfWeek.Monday or DayOfWeek.Thursday).ToArray();
        var list = await Upcoming(14);
        Same(expected, DaysOf(list));
        Assert.All(list, u => Assert.Equal((PlanKind.Routine, null, null, null), (u.Kind, u.Time, u.Number, u.Length)));

        await StartAsync();
        await New(("schedule", "EveryNDays"), ("intervalDays", 3));
        Same([3, 6], DaysOf(await Upcoming()));
        Same([2, 3], (await Upcoming()).Select(u => u.Number!.Value).ToArray());
    }

    [Fact]
    public async Task Paused_and_finished_plans_are_not_in_it()
    {
        await StartAsync();
        var paused = await New(Water);
        await Do(await New(), "finish");
        Assert.Equal(7, (await Upcoming()).Count);

        await Do(paused, "pause");
        Assert.Empty(await Upcoming());
        await Do(paused, "resume");
        Assert.Equal(7, (await Upcoming()).Count);
    }

    [Fact]
    public async Task Nothing_before_the_start()
    {
        await StartAsync();
        await New(("startDate", Day.AddDays(5)));

        var list = await Upcoming();

        Same([5, 6, 7], DaysOf(list));
        Same([1, 2, 3], list.Select(u => u.Number!.Value).ToArray());
    }

    [Theory]
    [InlineData("Skip")]
    [InlineData("MoveToNext")]
    public async Task A_course_shows_no_more_than_its_times_left(string onMiss)
    {
        await StartAsync();
        await New(("length", 4), ("onMiss", onMiss));
        Same([1, 2, 3], DaysOf(await Upcoming()));

        await NextDay(); // the first day was missed: used up, or done later
        var list = await Upcoming();
        Same(onMiss == "Skip" ? [2, 3] : new[] { 2, 3, 4 }, DaysOf(list));
        Same(onMiss == "Skip" ? [3, 4] : new[] { 2, 3, 4 }, list.Select(u => u.Number!.Value).ToArray());
    }

    [Fact]
    public async Task A_missed_task_waiting_on_a_later_day_is_not_shown_twice()
    {
        await StartAsync();
        await New(("onMiss", "MoveToNext"), ("schedule", "EveryNDays"), ("intervalDays", 3), ("length", 3));
        await NextDay(); // its task is due on day 3 already

        var list = await Upcoming(14);

        Assert.Equal(At(12, day: 3), (await OnlyTask()).DueAt);
        Same([6, 9], DaysOf(list));
        Same([2, 3], list.Select(u => u.Number!.Value).ToArray());
    }

    [Fact]
    public async Task By_day_then_by_hour_and_without_an_hour_last()
    {
        await StartAsync();
        await New(Water);
        await New(("title", "Axşam"), ("fixedTime", "21:00"));
        await New(("title", "Səhər"), ("fixedTime", "08:00"));

        Assert.Equal(
            ["1 Səhər", "1 Axşam", "1 Səhər su", "2 Səhər", "2 Axşam", "2 Səhər su"],
            (await Upcoming(2)).Select(u => $"{u.Date.DayNumber - Day.DayNumber} {u.Title}"));
    }

    [Fact]
    public async Task Tomorrow_begins_at_midnight_in_Baku()
    {
        await StartAsync();
        await New(Water);

        Bot.Clock.SetUtcNow(At(23, 59));
        Same([1], DaysOf(await Upcoming(1)));
        Bot.Clock.SetUtcNow(At(0, 0, day: 1)); // 20:00 UTC of the same UTC day
        Same([2], DaysOf(await Upcoming(1)));
    }

    [Theory]
    [InlineData(0, HttpStatusCode.BadRequest)]
    [InlineData(1, HttpStatusCode.OK)]
    [InlineData(14, HttpStatusCode.OK)]
    [InlineData(15, HttpStatusCode.BadRequest)]
    public async Task One_to_fourteen_days(int days, HttpStatusCode expected) =>
        Assert.Equal(expected, (await (await Bot.ApiAsync()).GetAsync($"/api/plans/upcoming?days={days}")).StatusCode);

    [Fact]
    public async Task It_writes_nothing()
    {
        await StartAsync();
        var plan = await New();
        var rows = await Rows(plan);
        Bot.Sql.Clear();

        await Upcoming(14);

        Assert.NotEmpty(Bot.Sql.Commands);
        Assert.DoesNotContain(Bot.Sql.Commands, c => c.Contains("INSERT") || c.Contains("UPDATE") || c.Contains("DELETE"));
        Assert.Equal(rows, await Rows(plan));
        Assert.Single(await Tasks("all"));
    }
}
