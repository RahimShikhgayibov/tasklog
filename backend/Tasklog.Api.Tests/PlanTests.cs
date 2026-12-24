using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Areas;
using Tasklog.Api.Features.Export;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Plans;
using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>
/// Courses and routines through the API, day after day. Every test starts on
/// a later day at 09:00 (Baku) without plans and tasks.
/// </summary>
public abstract class PlanTestBase(BotApp bot)
{
    protected BotApp Bot { get; } = bot;
    protected DateOnly Day { get; private set; }
    private Guid _areaId;
    private Guid _categoryId;

    protected async Task<HttpClient> StartAsync()
    {
        var api = await Bot.ApiAsync();
        foreach (var p in await Plans()) await api.DeleteAsync($"/api/plans/{p.Id}");
        foreach (var t in await Tasks("all")) await api.DeleteAsync($"/api/tasks/{t.Id}");
        Bot.MoveToNextDayAt(9);
        Day = Bot.TodayLocal;
        var area = (await api.GetAsync<List<AreaDto>>("/api/areas"))[0];
        (_areaId, _categoryId) = (area.Id, area.CategoryId);
        await Bot.DbAsync(db => db.ActivityEntries.ExecuteDeleteAsync());
        return api;
    }

    protected Guid AreaId => _areaId;
    protected Guid CategoryId => _categoryId;

    /// <summary>A daily course of 30 at 12:00, 5 minutes; <paramref name="change"/> replaces fields.</summary>
    protected Dictionary<string, object?> Body(params (string Key, object? Value)[] change)
    {
        var body = new Dictionary<string, object?>
        {
            ["areaId"] = _areaId, ["title"] = "Dərman kursu", ["kind"] = "Course", ["schedule"] = "Daily",
            ["timeMode"] = "Fixed", ["fixedTime"] = "12:00", ["durationMinutes"] = 5, ["length"] = 30
        };
        foreach (var (key, value) in change) body[key] = value;
        return body;
    }

    protected static readonly (string, object?)[] Water =
        [("title", "Səhər su"), ("kind", "Routine"), ("timeMode", "Anytime"), ("fixedTime", null), ("length", null)];

    protected async Task<PlanDto> New(params (string Key, object? Value)[] change)
    {
        var response = await (await Bot.ApiAsync()).PostAsJsonAsync("/api/plans", Body(change), TasklogApp.Json);
        var plan = await response.ReadAsync<PlanDto>();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return plan;
    }

    protected async Task<List<PlanDto>> Plans() => await (await Bot.ApiAsync()).GetAsync<List<PlanDto>>("/api/plans");
    protected async Task<PlanDto> Get(PlanDto plan) => await (await Bot.ApiAsync()).GetAsync<PlanDto>($"/api/plans/{plan.Id}");
    protected async Task<List<TaskDto>> Tasks(string status = "open") =>
        await (await Bot.ApiAsync()).GetAsync<List<TaskDto>>($"/api/tasks?status={status}");
    protected async Task<TaskDto> OnlyTask() => Assert.Single(await Tasks());
    protected async Task Complete(TaskDto t) => await (await Bot.ApiAsync()).PostAsync<CompleteTaskResponse>($"/api/tasks/{t.Id}/complete");
    protected async Task<PlanDto> Do(PlanDto plan, string action) =>
        await (await Bot.ApiAsync()).PostAsync<PlanDto>($"/api/plans/{plan.Id}/{action}");
    protected async Task<HttpResponseMessage> PutDue(TaskDto t, DateTime? due) => await (await Bot.ApiAsync()).PutAsJsonAsync($"/api/tasks/{t.Id}", new
    {
        title = t.Title, priority = t.Priority.ToString(), dueAt = due, categoryId = t.CategoryId, tags = t.Tags, recurrence = "None"
    }, TasklogApp.Json);

    protected static async Task RefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Bu plan işidir — başqa günə keçmir, planın 'Buraxılanda' ayarı idarə edir.",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }

    /// <summary>Morning of a later day; the first request does the day's work.</summary>
    protected async Task NextDay(int days = 1)
    {
        Bot.Clock.SetUtcNow(BotApp.Local(Bot.TodayLocal.AddDays(days), 9));
        await Tasks();
    }

    protected DateTime At(int hour, int minute = 0, int day = 0) => BotApp.Local(Day.AddDays(day), hour, minute);

    /// <summary>"0:Done 1:Missed(2)": the plan's rows by day from the start of the test, with their numbers.</summary>
    protected async Task<string> Rows(PlanDto plan) => string.Join(' ', (await Bot.DbAsync(db => db.PlanDays.AsNoTracking()
            .Where(d => d.PlanId == plan.Id).OrderBy(d => d.Date).ToListAsync()))
        .Select(d => $"{d.Date.DayNumber - Day.DayNumber}:{d.Status}{(d.Number is { } n ? $"({n})" : "")}"));

    protected Task<int> HistoryLines() => Bot.DbAsync(db => db.ActivityEntries.CountAsync());

    protected PlanDays Service => Bot.Factory.Services.GetRequiredService<PlanDays>();
}

public sealed class PlanDaysTests(BotApp bot) : PlanTestBase(bot), IClassFixture<BotApp>
{
    // ================================================================ today's task

    [Fact]
    public async Task A_fixed_plan_makes_todays_task_with_a_locked_block()
    {
        await StartAsync();
        var plan = await New();

        var task = await OnlyTask();

        Assert.Equal(("Dərman kursu", CategoryId, TaskKind.Quick, 5), (task.Title, task.CategoryId, task.Kind, task.EstimateMinutes));
        Assert.Equal((plan.Id, 1), (task.PlanId, task.PlanNumber));
        Assert.Equal((At(12), At(12), At(12, 5), true), (task.DueAt, task.PlannedStart, task.PlannedEnd, task.IsPlanLocked));
        Assert.Equal("0:Pending(1)", await Rows(plan));
        Assert.Equal(task.Id, plan.TodayTaskId);
        Assert.Equal(0, await HistoryLines());
    }

    [Fact]
    public async Task An_anytime_plan_is_due_at_the_end_of_the_day_without_a_block()
    {
        await StartAsync();
        var plan = await New(Water);

        var task = await OnlyTask();

        Assert.Equal((At(23, 59), null, null, false), (task.DueAt, task.PlannedStart, task.PlannedEnd, task.IsPlanLocked));
        Assert.Equal((plan.Id, null), (task.PlanId, task.PlanNumber));
    }

    [Fact]
    public async Task Each_day_gets_one_task_and_the_same_day_no_second_look_at_the_database()
    {
        await StartAsync();
        await New(Water);
        Bot.Clock.SetUtcNow(BotApp.Local(Bot.TodayLocal.AddDays(1), 9));

        await Service.EnsureTodayAsync();
        Assert.Equal(At(23, 59, day: 1), (await OnlyTask()).DueAt);

        Bot.Sql.Clear();
        await Service.EnsureTodayAsync();
        Bot.Clock.Advance(TimeSpan.FromHours(14)); // 23:00
        await Service.EnsureTodayAsync();
        Assert.Empty(Bot.Sql.Commands);
        await OnlyTask();
    }

    [Fact]
    public async Task Two_calls_at_once_make_one_task()
    {
        await StartAsync();
        var plan = await New(Water);
        Bot.Clock.SetUtcNow(BotApp.Local(Bot.TodayLocal.AddDays(1), 9));

        // The second service is another instance of the app: only the unique index stands between them.
        var other = ActivatorUtilities.CreateInstance<PlanDays>(Bot.Factory.Services);
        await Task.WhenAll(Service.EnsureTodayAsync(), Service.EnsureTodayAsync(), other.EnsureTodayAsync());

        await OnlyTask();
        Assert.Equal("0:Missed 1:Pending", await Rows(plan));
    }

    [Fact]
    public async Task The_day_begins_at_midnight_in_Baku()
    {
        await StartAsync();
        var plan = await New([.. Water, ("onMiss", "Skip")]);
        var first = await OnlyTask();

        Bot.Clock.SetUtcNow(At(23, 59));
        Assert.Equal(first.Id, (await OnlyTask()).Id);

        Bot.Clock.SetUtcNow(At(0, 0, day: 1)); // still yesterday in UTC
        Assert.NotEqual(first.Id, (await OnlyTask()).Id);
        Assert.Equal("0:Missed 1:Pending", await Rows(plan));
    }

    [Fact]
    public async Task Nothing_on_other_days_in_a_pause_after_the_end_or_before_the_start()
    {
        await StartAsync();
        var everySecond = await New([.. Water, ("schedule", "EveryNDays"), ("intervalDays", 2)]);
        var later = await New([.. Water, ("startDate", Day.AddDays(3))]);
        var paused = await Do(await New(Water), "pause");
        var finished = await Do(await New(Water), "finish");
        Assert.Equal(everySecond.Id, (await OnlyTask()).PlanId);
        Assert.Equal(Day.AddDays(3), later.Stats.NextDate);

        await NextDay();
        Assert.Empty(await Tasks());

        await NextDay();
        Assert.Equal(everySecond.Id, (await OnlyTask()).PlanId);

        await NextDay();
        Assert.Equal(later.Id, (await OnlyTask()).PlanId);
        Assert.Equal("", await Rows(paused));
        Assert.Equal("", await Rows(finished));
    }

    // ================================================================ yesterday

    [Fact]
    public async Task Skip_a_missed_task_goes_and_the_day_counts()
    {
        await StartAsync();
        var plan = await New();
        var first = await OnlyTask();

        await NextDay();

        var second = await OnlyTask();
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal((2, At(12, day: 1)), (second.PlanNumber, second.DueAt));
        Assert.Equal("0:Missed(1) 1:Pending(2)", await Rows(plan));
        Assert.Equal(0, await HistoryLines());
        var stats = (await Get(plan)).Stats;
        Assert.Equal((0, 1, 29, Day.AddDays(29)), (stats.Done, stats.Missed, stats.Remaining, stats.EndDate));
    }

    [Theory]
    [InlineData("Skip")]
    [InlineData("MoveToNext")]
    public async Task A_plan_task_does_not_leave_its_day(string onMiss)
    {
        await StartAsync();
        var plan = await New(("onMiss", onMiss));
        var task = await OnlyTask();

        await RefusedAsync(await PutDue(task, At(12, day: 1)));
        await RefusedAsync(await PutDue(task, At(12, day: -1)));
        await RefusedAsync(await PutDue(task, null));
        Assert.Equal((At(12), At(12)), ((await OnlyTask()).DueAt, (await OnlyTask()).PlannedStart));
        Assert.Equal(0, await HistoryLines());

        // Another hour of the day is the user's, to the last minute of the day in Baku.
        foreach (var due in new[] { At(0), At(18), At(23, 59) })
        {
            Assert.Equal(HttpStatusCode.OK, (await PutDue(task, due)).StatusCode);
            Assert.Equal(due, (await OnlyTask()).DueAt);
        }

        await NextDay(); // the plan's setting decides
        Assert.Equal(onMiss == "MoveToNext", (await OnlyTask()).Id == task.Id);
        Assert.Equal(At(12, day: 1), (await OnlyTask()).DueAt);
        Assert.Equal(onMiss == "Skip" ? "0:Missed(1) 1:Pending(2)" : "0:Missed 1:Pending(1)", await Rows(plan));
    }

    [Fact]
    public async Task A_reopened_plan_task_of_an_earlier_day_is_not_put_into_todays_plan()
    {
        var api = await StartAsync();
        var plan = await New(Water);
        var first = await OnlyTask();
        await Complete(first);
        await NextDay();
        await api.PostAsync<TaskDto>($"/api/tasks/{first.Id}/reopen");

        await RefusedAsync(await api.PostAsync($"/api/tasks/{first.Id}/place", null));
        await RefusedAsync(await api.PutAsJsonAsync($"/api/tasks/{first.Id}/block", new { start = At(10, day: 1), end = At(10, 30, day: 1) }, TasklogApp.Json));
        await RefusedAsync(await PutDue(first, At(23, 59, day: 1)));

        var kept = await api.GetAsync<TaskDto>($"/api/tasks/{first.Id}");
        Assert.Equal((At(23, 59), null, false), (kept.DueAt, kept.PlannedStart, kept.IsPlanLocked));

        await NextDay(); // still open: missed after all
        Assert.Equal("0:Missed 1:Missed 2:Pending", await Rows(plan));
        Assert.NotEqual(first.Id, (await OnlyTask()).Id);
    }

    [Fact]
    public async Task Todays_plan_task_can_be_placed_and_dragged()
    {
        var api = await StartAsync();
        await New(Water);
        var task = await OnlyTask();

        Assert.NotNull((await api.PostAsync<TaskDto>($"/api/tasks/{task.Id}/place")).PlannedStart);
        var dragged = await api.PutAsync<TaskDto>($"/api/tasks/{task.Id}/block", new { start = At(15), end = At(15, 30) });

        Assert.Equal((At(23, 59), At(15), true), (dragged.DueAt, dragged.PlannedStart, dragged.IsPlanLocked));
    }

    [Fact]
    public async Task MoveToNext_the_same_task_becomes_the_next_days()
    {
        await StartAsync();
        var plan = await New(("onMiss", "MoveToNext"));
        var first = await OnlyTask();
        var history = await HistoryLines();

        await NextDay();

        var moved = await OnlyTask();
        Assert.Equal((first.Id, 1), (moved.Id, moved.PlanNumber));
        Assert.Equal((At(12, day: 1), At(12, day: 1), At(12, 5, day: 1), true), (moved.DueAt, moved.PlannedStart, moved.PlannedEnd, moved.IsPlanLocked));
        Assert.Equal("0:Missed 1:Pending(1)", await Rows(plan));
        Assert.Equal(history, await HistoryLines());
        var stats = (await Get(plan)).Stats;
        Assert.Equal((0, 1, 30, Day.AddDays(30)), (stats.Done, stats.Missed, stats.Remaining, stats.EndDate));

        await Complete(moved);
        await NextDay();
        Assert.Equal(2, (await OnlyTask()).PlanNumber);
        Assert.Equal("0:Missed 1:Done(1) 2:Pending(2)", await Rows(plan));
    }

    [Fact]
    public async Task MoveToNext_waits_for_the_next_plan_day_with_one_open_task()
    {
        await StartAsync();
        var plan = await New(("onMiss", "MoveToNext"), ("schedule", "EveryNDays"), ("intervalDays", 3));
        var first = await OnlyTask();

        await NextDay();
        var waiting = await OnlyTask();
        Assert.Equal((first.Id, At(12, day: 3), At(12, day: 3)), (waiting.Id, waiting.DueAt, waiting.PlannedStart));
        Assert.Equal(Day.AddDays(3), (await Get(plan)).Stats.NextDate);

        // A planning clears the blocks of other days; on its own day the task has its hour again.
        await (await Bot.ApiAsync()).PostAsync<DayPlanDto>("/api/plan");
        await NextDay(2);
        var today = await OnlyTask();
        Assert.Equal((first.Id, At(12, day: 3), At(12, 5, day: 3), true), (today.Id, today.PlannedStart, today.PlannedEnd, today.IsPlanLocked));
        Assert.Equal("0:Missed 3:Pending(1)", await Rows(plan));
    }

    [Fact]
    public async Task Days_the_server_slept_through_are_each_missed_once()
    {
        await StartAsync();
        var skip = await New();
        var move = await New(("title", "5 km"), ("onMiss", "MoveToNext"));
        var routine = await New([.. Water, ("schedule", "EveryNDays"), ("intervalDays", 2)]);

        await NextDay(3);

        Assert.Equal("0:Missed(1) 1:Missed(2) 2:Missed(3) 3:Pending(4)", await Rows(skip));
        Assert.Equal("0:Missed 1:Missed 2:Missed 3:Pending(1)", await Rows(move));
        Assert.Equal("0:Missed 2:Missed", await Rows(routine));
        Assert.Equal([(move.Id, 1), (skip.Id, 4)], (await Tasks()).OrderBy(t => t.PlanNumber).Select(t => (t.PlanId!.Value, t.PlanNumber!.Value)));

        // Looked at again (a restart): nothing is closed twice.
        await ActivatorUtilities.CreateInstance<PlanDays>(Bot.Factory.Services).EnsureTodayAsync();
        Assert.Equal("0:Missed(1) 1:Missed(2) 2:Missed(3) 3:Pending(4)", await Rows(skip));
        Assert.Equal(2, (await Tasks()).Count);
    }

    [Fact]
    public async Task Skip_a_course_ends_after_its_days_done_or_missed()
    {
        await StartAsync();
        var plan = await New(("length", 3));
        await Complete(await OnlyTask());
        await NextDay();
        await NextDay();
        Assert.Equal("0:Done(1) 1:Missed(2) 2:Pending(3)", await Rows(plan));
        Assert.Equal(PlanStatus.Active, (await Get(plan)).Status);

        await NextDay();

        var ended = await Get(plan);
        Assert.Equal((PlanStatus.Finished, 0, Day.AddDays(3)), (ended.Status, ended.Stats.Remaining, ended.Stats.EndDate));
        Assert.Equal("0:Done(1) 1:Missed(2) 2:Missed(3)", await Rows(plan));
        Assert.Empty(await Tasks());
    }

    [Fact]
    public async Task Skip_a_course_ends_while_the_server_sleeps()
    {
        await StartAsync();
        var plan = await New(("length", 3));

        await NextDay(10);

        Assert.Equal(PlanStatus.Finished, (await Get(plan)).Status);
        Assert.Equal("0:Missed(1) 1:Missed(2) 2:Missed(3)", await Rows(plan));
        Assert.Empty(await Tasks());
    }

    [Fact]
    public async Task MoveToNext_a_course_ends_only_when_all_is_done()
    {
        await StartAsync();
        var plan = await New(("length", 2), ("onMiss", "MoveToNext"));
        await NextDay(4);
        await Complete(await OnlyTask());
        Assert.Equal(PlanStatus.Active, (await Get(plan)).Status);
        await NextDay();

        await Complete(await OnlyTask());

        Assert.Equal((PlanStatus.Finished, 2, 4), ((await Get(plan)).Status, (await Get(plan)).Stats.Done, (await Get(plan)).Stats.Missed));
        await NextDay();
        Assert.Empty(await Tasks());
    }

    // ================================================================ the user's own changes

    [Fact]
    public async Task Completing_reopening_and_deleting_a_task_changes_its_day()
    {
        var api = await StartAsync();
        var plan = await New(("length", 2));
        var task = await OnlyTask();

        await Complete(task);
        Assert.Equal("0:Done(1)", await Rows(plan));
        await api.PostAsync<TaskDto>($"/api/tasks/{task.Id}/reopen");
        Assert.Equal("0:Pending(1)", await Rows(plan));
        Assert.Equal(2, await HistoryLines()); // both are the user's

        await api.DeleteAsync($"/api/tasks/{task.Id}");
        Assert.Equal("0:Missed(1)", await Rows(plan));

        // Not made again today: not by a restart, nor by a change of the plan.
        await ActivatorUtilities.CreateInstance<PlanDays>(Bot.Factory.Services).EnsureTodayAsync();
        await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body(("length", 2), ("title", "Yeni ad")));
        Assert.Empty(await Tasks());
    }

    [Fact]
    public async Task Reopening_the_last_time_of_a_course_brings_it_back()
    {
        var api = await StartAsync();
        var plan = await New(("length", 1));
        var task = await OnlyTask();

        await Complete(task);
        Assert.Equal(PlanStatus.Finished, (await Get(plan)).Status);

        await api.PostAsync<TaskDto>($"/api/tasks/{task.Id}/reopen");
        var back = await Get(plan);
        Assert.Equal((PlanStatus.Active, null), (back.Status, back.FinishedAt));
    }

    [Fact]
    public async Task Telegram_makes_the_days_tasks_too()
    {
        await StartAsync();
        await New(Water);
        Bot.Clock.SetUtcNow(BotApp.Local(Bot.TodayLocal.AddDays(1), 9));
        Bot.Telegram.Clear();

        await Bot.SayAsync("/bugun");

        Assert.Contains("Səhər su", Assert.Single(Bot.Telegram.Sent).Text);
    }

    [Fact]
    public async Task A_stranger_does_not_wake_the_plans()
    {
        await StartAsync();
        await New(Water);
        Bot.Clock.SetUtcNow(BotApp.Local(Bot.TodayLocal.AddDays(1), 9));
        Bot.Sql.Clear();

        var client = Bot.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/plans")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bot.PostUpdateAsync(BotApp.Message(Bot.NextUpdateId(), "salam"), "wrong")).StatusCode);
        await client.GetAsync("/health");

        Assert.DoesNotContain(Bot.Sql.Commands, c => c.Contains("\"Plans\""));
    }

    // ================================================================ the day planner

    [Fact]
    public async Task Plan_tasks_get_free_time_outside_the_daily_limit()
    {
        var api = await StartAsync();
        for (var i = 1; i <= 3; i++) await New([.. Water, ("title", $"Rutin {i}")]);
        await New(); // fixed at 12:00
        for (var i = 1; i <= 4; i++) await api.PostAsync<TaskDto>("/api/tasks", new { title = $"Zəng {i}", dueAt = At(23, 59) });

        await api.PostAsync<DayPlanDto>("/api/plan");

        var tasks = await Tasks();
        Assert.All(tasks.Where(t => t.PlanId is not null), t => Assert.NotNull(t.PlannedStart));
        Assert.Equal(3, tasks.Count(t => t.PlanId is null && t.PlannedStart is not null)); // the limit, as without plans
        Assert.Equal(At(12), tasks.Single(t => t.Title == "Dərman kursu").PlannedStart);
        var blocks = tasks.Where(t => t.PlannedStart is not null).OrderBy(t => t.PlannedStart).ToList();
        Assert.All(blocks.Zip(blocks.Skip(1)), pair => Assert.True(pair.First.PlannedEnd <= pair.Second.PlannedStart));
    }

    [Fact]
    public async Task A_fixed_hour_alone_is_not_a_planned_day()
    {
        var api = await StartAsync();
        await New();
        var task = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Zəng", dueAt = At(23, 59) });

        await PutDue(task, At(20)); // an edit places the task only when the day is planned

        Assert.Null((await api.GetAsync<TaskDto>($"/api/tasks/{task.Id}")).PlannedStart);
    }
}

public sealed class PlanEndpointTests(BotApp bot) : PlanTestBase(bot), IClassFixture<BotApp>
{
    [Fact]
    public async Task Plans_need_a_login()
    {
        var client = Bot.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/plans")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/plans", new { })).StatusCode);
    }

    [Fact]
    public async Task What_is_created_is_what_is_listed()
    {
        var api = await StartAsync();

        var plan = await New(("title", " 5 km-ə hazırlıq "), ("schedule", "Weekdays"), ("weekdays", 127), ("intervalDays", 4),
            ("fixedTime", "07:30"), ("durationMinutes", 30), ("length", 24), ("onMiss", "MoveToNext"));

        Assert.Equal(("5 km-ə hazırlıq", PlanKind.Course, PlanSchedule.Weekdays, 127, null),
            (plan.Title, plan.Kind, plan.Schedule, plan.Weekdays, plan.IntervalDays));
        Assert.Equal((PlanTimeMode.Fixed, "07:30", 30, 24, Day, PlanMiss.MoveToNext, PlanStatus.Active),
            (plan.TimeMode, plan.FixedTime, plan.DurationMinutes, plan.Length, plan.StartDate, plan.OnMiss, plan.Status));
        Assert.Equal(24, plan.Strip!.Count);
        Assert.Equal(PlanCell.Today, plan.Strip[0]);
        Assert.Equal(PlanMiss.Skip, (await New(Water)).OnMiss); // the default

        var other = (await api.GetAsync<List<AreaDto>>("/api/areas"))[1].Id;
        Assert.Equal(2, (await api.GetAsync<List<PlanDto>>($"/api/plans?areaId={AreaId}")).Count);
        Assert.Empty(await api.GetAsync<List<PlanDto>>($"/api/plans?areaId={other}"));
        Assert.Equal(2, (await Plans()).Count);

        var raw = await api.GetAsync<JsonElement>($"/api/plans/{plan.Id}");
        Assert.Equal("today", raw.GetProperty("strip")[0].GetString());
        Assert.Equal("today", raw.GetProperty("days")[0].GetProperty("status").GetString());
        Assert.Equal(23, raw.GetProperty("upcoming").GetArrayLength());
        Assert.False((await api.GetAsync<JsonElement>("/api/plans"))[0].TryGetProperty("days", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/plans/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Bad_plans_are_refused()
    {
        var api = await StartAsync();

        await Refused("title", "Ad boş ola bilməz.", ("title", " "));
        await Refused("title", "Ad 100 simvoldan", ("title", new string('a', 101)));
        await Refused("areaId", "Sahə seçilməyib.", ("areaId", null));
        await Refused("areaId", "Sahə tapılmadı.", ("areaId", Guid.NewGuid()));
        await Refused("kind", "Növ seçilməyib.", ("kind", null));
        await Refused("schedule", "Günlər seçilməyib.", ("schedule", null));
        await Refused("weekdays", "Ən azı bir həftə günü seç.", ("schedule", "Weekdays"));
        await Refused("weekdays", "Ən azı bir həftə günü seç.", ("schedule", "Weekdays"), ("weekdays", 0));
        await Refused("weekdays", "Ən azı bir həftə günü seç.", ("schedule", "Weekdays"), ("weekdays", 128));
        await Refused("intervalDays", "Aralıq 2–7 gün", ("schedule", "EveryNDays"));
        await Refused("intervalDays", "Aralıq 2–7 gün", ("schedule", "EveryNDays"), ("intervalDays", 1));
        await Refused("intervalDays", "Aralıq 2–7 gün", ("schedule", "EveryNDays"), ("intervalDays", 8));
        await Refused("timeMode", "Saat seçilməyib.", ("timeMode", null));
        await Refused("fixedTime", "Saatı yaz", ("fixedTime", null));
        await Refused("fixedTime", "Saatı yaz", ("fixedTime", "25:00"));
        await Refused("durationMinutes", "Müddət 5–240", ("durationMinutes", 4));
        await Refused("durationMinutes", "Müddət 5–240", ("durationMinutes", 241));
        await Refused("length", "Kursun uzunluğu 1–365", ("length", null));
        await Refused("length", "Kursun uzunluğu 1–365", ("length", 0));
        await Refused("length", "Kursun uzunluğu 1–365", ("length", 366));
        await Refused("startDate", "Başlanğıc bu gündən", ("startDate", Day.AddDays(-1)));
        await Refused("startDate", "Başlanğıc bu gündən", ("startDate", Day.AddDays(61)));

        Assert.Empty(await Plans());
        Assert.Empty(await Tasks());
        await New(("startDate", Day.AddDays(60)), ("length", 365), ("durationMinutes", 240)); // the edges are fine

        async Task Refused(string field, string message, params (string, object?)[] change)
        {
            var response = await api.PostAsJsonAsync("/api/plans", Body(change), TasklogApp.Json);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
            Assert.StartsWith(message, errors.GetProperty(field)[0].GetString());
        }
    }

    [Fact]
    public async Task A_pause_takes_todays_task_away_and_its_days_do_not_count()
    {
        await StartAsync();
        var plan = await New();
        await Complete(await OnlyTask());
        await NextDay();

        var paused = await Do(plan, "pause");

        Assert.Equal((PlanStatus.Paused, 29), (paused.Status, paused.Stats.Remaining));
        Assert.Empty(await Tasks());
        Assert.Single(await Tasks("completed"));

        await NextDay(5);
        Assert.Empty(await Tasks());
        var resumed = await Do(plan, "resume");

        Assert.Equal(PlanStatus.Active, resumed.Status);
        Assert.Equal(2, (await OnlyTask()).PlanNumber);
        Assert.Equal("0:Done(1) 6:Pending(2)", await Rows(plan));
    }

    [Fact]
    public async Task Resumed_on_another_day_the_pause_stays_uncounted()
    {
        await StartAsync();
        var plan = await New(("schedule", "EveryNDays"), ("intervalDays", 3));
        await Do(plan, "pause");
        await NextDay(4); // the days 0 and 3 were plan days
        await Do(plan, "resume");
        Assert.Empty(await Tasks());

        await NextDay(2);

        Assert.Equal("6:Pending(1)", await Rows(plan));
    }

    [Fact]
    public async Task Finish_ends_the_plan_at_once()
    {
        var api = await StartAsync();
        var plan = await New();
        var history = await HistoryLines();

        var finished = await Do(plan, "finish");

        Assert.Equal((PlanStatus.Finished, Day), (finished.Status, finished.Stats.EndDate));
        Assert.Empty(await Tasks());
        Assert.Equal(history, await HistoryLines());
        foreach (var action in new[] { "pause", "resume" })
            await AssertConflict(await api.PostAsync($"/api/plans/{plan.Id}/{action}", null), "Plan artıq bitib.");
        await AssertConflict(await api.PutAsJsonAsync($"/api/plans/{plan.Id}", Body()), "Bitmiş plan dəyişmir.");
    }

    [Fact]
    public async Task Delete_keeps_what_was_done_as_ordinary_tasks()
    {
        var api = await StartAsync();
        var plan = await New();
        var done = await OnlyTask();
        await Complete(done);
        await NextDay();
        var open = await OnlyTask();

        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/plans/{plan.Id}")).StatusCode);

        Assert.Empty(await Plans());
        var left = Assert.Single(await Tasks("all"));
        Assert.Equal((done.Id, null), (left.Id, left.PlanId));
        Assert.NotEqual(open.Id, left.Id);
        Assert.Equal(0, await Bot.DbAsync(db => db.PlanDays.CountAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await api.DeleteAsync($"/api/plans/{plan.Id}")).StatusCode);
    }

    [Fact]
    public async Task An_edit_reaches_todays_open_task()
    {
        var api = await StartAsync();
        var plan = await New();
        var task = await OnlyTask();
        var history = await HistoryLines();

        await Put(("title", "Vitamin"), ("fixedTime", "18:30"), ("durationMinutes", 10));
        var edited = await OnlyTask();
        Assert.Equal((task.Id, "Vitamin", 10), (edited.Id, edited.Title, edited.EstimateMinutes));
        Assert.Equal((At(18, 30), At(18, 30), At(18, 40), true), (edited.DueAt, edited.PlannedStart, edited.PlannedEnd, edited.IsPlanLocked));

        await Put(("title", "Vitamin"), ("timeMode", "Anytime"), ("durationMinutes", 10));
        edited = await OnlyTask();
        Assert.Equal((At(23, 59), null, false), (edited.DueAt, edited.PlannedStart, edited.IsPlanLocked));

        // Today stays, tomorrow is made by the new rules.
        await Put(("schedule", "EveryNDays"), ("intervalDays", 2), ("fixedTime", "08:00"));
        Assert.Equal(task.Id, (await OnlyTask()).Id);
        await NextDay();
        Assert.Empty(await Tasks());
        await NextDay();
        Assert.Equal(At(8, day: 2), (await OnlyTask()).DueAt);
        Assert.Equal(history, await HistoryLines());

        async Task Put(params (string, object?)[] change) => await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body(change));
    }

    [Fact]
    public async Task An_edit_leaves_a_done_task()
    {
        var api = await StartAsync();
        var plan = await New();
        await Complete(await OnlyTask());

        await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body(("title", "Başqa ad"), ("fixedTime", "18:00")));

        var done = Assert.Single(await Tasks("all"));
        Assert.Equal(("Dərman kursu", At(12)), (done.Title, done.DueAt));
    }

    [Fact]
    public async Task What_cannot_be_edited()
    {
        var api = await StartAsync();
        var plan = await New(("length", 5));
        await Complete(await OnlyTask());
        await NextDay();
        await NextDay(); // one done, one missed

        await Refused("length", "Kursun artıq 2 dəfəsi istifadə olunub", ("length", 1));
        await Refused("startDate", "Başlamış planın", ("length", 5), ("startDate", Day.AddDays(5)));
        await Refused("title", "Ad boş", ("title", ""));

        // The kind and the area are not changed, whatever is sent.
        var other = (await api.GetAsync<List<AreaDto>>("/api/areas"))[1].Id;
        var same = await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body(("length", 5), ("kind", "Routine"), ("areaId", other)));
        Assert.Equal((PlanKind.Course, AreaId, 5), (same.Kind, same.AreaId, same.Length));

        // When a missed day no longer counts, one time is enough; the same length as used ends the course.
        var longer = await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body(("length", 2), ("onMiss", "MoveToNext")));
        Assert.Equal((PlanStatus.Active, 1), (longer.Status, longer.Stats.Remaining));
        var ended = await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body(("length", 1), ("onMiss", "MoveToNext")));
        Assert.Equal(PlanStatus.Finished, ended.Status);
        Assert.Empty(await Tasks());

        async Task Refused(string field, string message, params (string, object?)[] change)
        {
            var response = await api.PutAsJsonAsync($"/api/plans/{plan.Id}", Body(change), TasklogApp.Json);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
            Assert.StartsWith(message, errors.GetProperty(field)[0].GetString());
        }
    }

    [Fact]
    public async Task The_start_can_be_edited_until_it_comes()
    {
        var api = await StartAsync();
        var plan = await New([.. Water, ("startDate", Day.AddDays(5))]);

        var today = await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body([.. Water, ("startDate", Day)]));

        Assert.Equal(Day, today.StartDate);
        Assert.Equal(plan.Id, (await OnlyTask()).PlanId);
    }

    [Fact]
    public async Task A_task_that_waits_for_a_later_day_follows_the_new_schedule()
    {
        var api = await StartAsync();
        (string, object?)[] move = [("onMiss", "MoveToNext"), ("intervalDays", 5)];
        var plan = await New([.. move, ("schedule", "EveryNDays")]);
        var task = await OnlyTask();
        await NextDay();
        Assert.Equal(At(12, day: 5), (await OnlyTask()).DueAt);

        await api.PutAsync<PlanDto>($"/api/plans/{plan.Id}", Body([.. move, ("schedule", "Daily")]));

        var now = await OnlyTask();
        Assert.Equal((task.Id, At(12, day: 1)), (now.Id, now.DueAt));
        Assert.Equal("0:Missed 1:Pending(1)", await Rows(plan));
    }

    [Fact]
    public async Task An_area_with_plans_cannot_be_taken_away()
    {
        var api = await StartAsync();
        var area = await api.PostAsync<AreaDto>("/api/areas", new { name = "Bağ", color = "#123456", icon = "heart" });
        var plan = await New(("areaId", area.Id));

        await AssertConflict(await api.DeleteAsync($"/api/areas/{area.Id}"), "Bu sahədə planlar var. Əvvəl planları sil.");

        await api.DeleteAsync($"/api/plans/{plan.Id}");
        Assert.Equal(HttpStatusCode.NoContent, (await api.DeleteAsync($"/api/areas/{area.Id}")).StatusCode);
    }

    [Fact]
    public async Task Plans_and_their_days_are_in_the_backup()
    {
        var api = await StartAsync();
        var plan = await New();

        var export = await api.GetAsync<ExportDto>("/api/export");

        Assert.Equal((plan.Id, "Dərman kursu", "12:00"), (Assert.Single(export.Plans).Id, export.Plans[0].Title, export.Plans[0].FixedTime));
        var day = Assert.Single(export.PlanDays);
        Assert.Equal((plan.Id, Day, PlanDayStatus.Pending, plan.TodayTaskId, 1), (day.PlanId, day.Date, day.Status, day.TaskId, day.Number));
    }

    private static async Task AssertConflict(HttpResponseMessage response, string message)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(message, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }
}

/// <summary>The bot's buttons leave the tasks of courses and routines on their day.</summary>
public sealed class PlanBotTests(BotApp bot) : PlanTestBase(bot), IClassFixture<BotApp>
{
    private const string Stays = "Bu plan işidir — sabaha keçmir, planın 'Buraxılanda' ayarı idarə edir.";

    [Fact]
    public async Task Move_the_rest_leaves_plan_tasks()
    {
        var api = await StartAsync();
        await New();
        await New(Water);
        await api.PostAsync<TaskDto>("/api/tasks", new { title = "Zəng", dueAt = At(18) });
        Bot.Telegram.Clear();

        await Bot.PressAsync($"r:{Day:yyyy-MM-dd}");

        var due = (await Tasks()).ToDictionary(t => t.Title, t => t.DueAt);
        Assert.Equal((At(18, day: 1), At(12), At(23, 59)), (due["Zəng"], due["Dərman kursu"], due["Səhər su"]));
        var text = Assert.Single(Bot.Telegram.Edits).Text;
        Assert.Contains("<b>1 iş</b> sabaha keçirildi", text);
        Assert.Contains("2 plan işi yerində qaldı", text);
        Assert.DoesNotContain("Səhər su", text);

        // Pressed again, only the plans' tasks are left: nothing is moved, and it says why.
        Bot.Telegram.Clear();
        await Bot.PressAsync("r:today");
        Assert.Contains("2 plan işi yerində qaldı", Assert.Single(Bot.Telegram.Edits).Text);
        Assert.Equal(At(12), (await Tasks()).Single(t => t.Title == "Dərman kursu").DueAt);
    }

    [Fact]
    public async Task Tomorrow_is_not_offered_for_a_plan_task()
    {
        var api = await StartAsync();
        await New();
        var plan = await OnlyTask();
        var other = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Zəng", dueAt = At(18) });

        Assert.Equal([$"d:{plan.Id}"], await Now(12)); // its block is running
        await Complete(plan);
        Assert.Equal([$"d:{other.Id}", $"t:{other.Id}"], await Now(12, 10));

        // Without a block too, and in the message the kind button draws again.
        await New(Water);
        var water = (await Tasks()).Single(t => t.PlanId is not null);
        await Complete(other);
        Assert.Equal([$"d:{water.Id}"], await Now(12, 15));
        Bot.Telegram.Clear();
        await Bot.PressAsync($"k:{water.Id}");
        Assert.DoesNotContain($"t:{water.Id}", Assert.Single(Bot.Telegram.Edits).Keyboard.Data());

        async Task<IReadOnlyList<string>> Now(int hour, int minute = 0)
        {
            Bot.Clock.SetUtcNow(At(hour, minute));
            Bot.Telegram.Clear();
            await Bot.SayAsync("/indi");
            return Assert.Single(Bot.Telegram.Sent).Keyboard.Data();
        }
    }

    [Fact]
    public async Task Tomorrow_on_an_old_message_changes_nothing_and_says_why()
    {
        await StartAsync();
        await New();
        var task = await OnlyTask();
        Bot.Telegram.Clear();

        await Bot.PressAsync($"t:{task.Id}");

        Assert.Equal((At(12), At(12)), ((await OnlyTask()).DueAt, (await OnlyTask()).PlannedStart));
        Assert.Equal(Stays, Assert.Single(Bot.Telegram.Answers).Text);
        var edit = Assert.Single(Bot.Telegram.Edits);
        Assert.Contains(Stays, edit.Text);
        Assert.Equal([$"d:{task.Id}"], edit.Keyboard.Data()); // the button is gone
        Assert.Equal(0, await HistoryLines());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_evening_summary_offers_to_move_only_when_something_can(bool withOther)
    {
        var api = await StartAsync();
        await Bot.SayAsync("/start");
        await New(Water);
        if (withOther) await api.PostAsync<TaskDto>("/api/tasks", new { title = "Zəng", dueAt = At(18) });
        Bot.Clock.SetUtcNow(At(21, 30));
        Bot.Telegram.Clear();

        await ActivatorUtilities.CreateInstance<BotScheduler>(Bot.Factory.Services).SendIfDueAsync(BotMessageKind.EveningSummary, CancellationToken.None);

        var summary = Assert.Single(Bot.Telegram.Sent);
        Assert.Contains($"Açıq qalan: <b>{(withOther ? 2 : 1)}</b>", summary.Text);
        Assert.Equal(withOther ? [$"r:{Day:yyyy-MM-dd}"] : Array.Empty<string>(), summary.Keyboard.Data());
    }
}

public sealed class PlanCalendarTests(CalendarApp calendar) : PlanTestBase(calendar), IClassFixture<CalendarApp>
{
    [Fact]
    public async Task Plan_tasks_get_no_event_in_Google_but_the_conflict_check_sees_them()
    {
        var api = await StartAsync();
        await calendar.ConnectAsync();
        await New(); // 12:00, locked
        await New(Water);
        var own = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Zəng", dueAt = At(23, 59) });

        await api.PostAsync<DayPlanDto>("/api/plan");

        Assert.Equal(own.Id, Assert.Single(calendar.Google.Blocks).TaskId);
        var known = calendar.Factory.Services.GetRequiredService<Features.Calendar.TodayBlocks>().Current!.Value.Blocks;
        Assert.Equal(["Dərman kursu", "Səhər su", "Zəng"], known.Select(b => b.Title).Order());

        await Complete((await Tasks()).Single(t => t.Title == "Dərman kursu"));
        Assert.Single(calendar.Google.Blocks);
    }
}
