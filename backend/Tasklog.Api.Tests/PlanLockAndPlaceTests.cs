using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>
/// The Adi kind, "Plana qoy", the lock and POST /api/plan through the API.
/// Every test starts on a later day at 09:00 with no tasks.
/// </summary>
public sealed class PlanLockAndPlaceTests(BotApp bot) : IClassFixture<BotApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(bot.TodayLocal, hour, minute);
    private DateTime Day(int offset, int hour, int minute = 0) => BotApp.Local(bot.TodayLocal.AddDays(offset), hour, minute);

    private async Task<HttpClient> NewDayAsync()
    {
        var api = await bot.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        bot.MoveToNextDayAt(9, 0);
        bot.Telegram.Clear();
        return api;
    }

    private async Task<TaskDto> Create(string title, string kind, DateTime? due = null, int? minutes = null, string priority = "Medium") =>
        await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks",
            new { title, kind, priority, dueAt = due ?? Today(23, 59), estimateMinutes = minutes });

    private async Task<TaskDto> Put(TaskDto t, TaskKind? kind = null, int? minutes = null, DateTime? due = null, bool noDue = false) =>
        await (await bot.ApiAsync()).PutAsync<TaskDto>($"/api/tasks/{t.Id}", new
        {
            title = t.Title,
            priority = t.Priority.ToString(),
            dueAt = noDue ? null : due ?? t.DueAt,
            tags = t.Tags,
            recurrence = t.Recurrence.ToString(),
            kind = (kind ?? t.Kind).ToString(),
            estimateMinutes = minutes ?? t.EstimateMinutes
        });

    private async Task<HttpResponseMessage> PlaceRaw(TaskDto t) =>
        await (await bot.ApiAsync()).PostAsync($"/api/tasks/{t.Id}/place", null);

    private async Task<TaskDto> Place(TaskDto t) => await (await PlaceRaw(t)).ReadAsync<TaskDto>();

    private async Task<TaskDto> Lock(TaskDto t) =>
        await (await (await bot.ApiAsync()).PostAsync($"/api/tasks/{t.Id}/lock", null)).ReadAsync<TaskDto>();

    private async Task<TaskDto> Unlock(TaskDto t) =>
        await (await (await bot.ApiAsync()).DeleteAsync($"/api/tasks/{t.Id}/lock")).ReadAsync<TaskDto>();

    private async Task<DayPlanDto> Plan() => await (await bot.ApiAsync()).PostAsync<DayPlanDto>("/api/plan");

    private Task<TaskItem> Load(TaskDto t) => bot.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(x => x.Id == t.Id));

    private async Task AssertBlock(TaskDto t, DateTime start, DateTime end, bool locked = false)
    {
        var stored = await Load(t);
        Assert.Equal((start, end, locked), (stored.PlannedStart, stored.PlannedEnd, stored.IsPlanLocked));
    }

    private async Task AssertNoBlock(TaskDto t)
    {
        var stored = await Load(t);
        Assert.Equal((null, null, false), (stored.PlannedStart, stored.PlannedEnd, stored.IsPlanLocked));
    }

    private static async Task<(string Title, string? Reason)> ConflictOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (body.GetProperty("title").GetString()!,
            body.TryGetProperty("reason", out var r) ? r.GetString() : null);
    }

    // ── Adi: never planned automatically ────────────────────────────────────

    [Fact]
    public async Task Adi_is_not_planned_by_the_web_or_the_bot()
    {
        await NewDayAsync();
        var adi = await Create("Paltar yu", "Normal", priority: "High");
        var quick = await Create("Banka zəng", "Quick");

        var plan = await Plan();
        await bot.SayAsync("/plan");

        Assert.Equal([quick.Id], plan.Blocks.Select(b => b.TaskId));
        Assert.Empty(plan.Unplanned); // not a candidate, so not "without a time" either
        await AssertNoBlock(adi);
        await AssertBlock(quick, Today(15), Today(15, 30));
    }

    [Fact]
    public async Task Adi_is_not_placed_after_an_edit()
    {
        await NewDayAsync();
        var quick = await Create("Banka zəng", "Quick");
        var other = await Create("Forma", "Quick");
        var adi = await Create("Paltar yu", "Normal");
        await Plan();

        await Put(adi, minutes: 45);
        await Put(adi, due: Today(18));
        await AssertNoBlock(adi);

        await Put(quick, kind: TaskKind.Normal); // the automatic block goes, no new one comes
        await AssertNoBlock(quick);
        await AssertBlock(other, Today(15, 35), Today(16, 5));

        var back = await Put(adi, kind: TaskKind.Quick, due: Today(23, 59)); // a candidate again
        Assert.NotNull(back.PlannedStart);
    }

    [Fact]
    public async Task Adi_placed_by_the_user_stays_when_the_day_is_planned_again()
    {
        await NewDayAsync();
        var adi = await Create("Paltar yu", "Normal");
        await Place(adi);
        await AssertBlock(adi, Today(9), Today(9, 30));
        var deep = await Create("Hesabat", "Deep");

        await Plan();
        await AssertBlock(adi, Today(9), Today(9, 30));
        await AssertBlock(deep, Today(10), Today(11, 30));

        await Put(adi, minutes: 45); // still Adi: the start stays, the end moves
        await AssertBlock(adi, Today(9), Today(9, 45));
        await Put(adi with { EstimateMinutes = 45 }, due: Day(1, 23, 59));
        await AssertNoBlock(adi);
    }

    [Fact]
    public async Task The_bot_shows_no_kind_icon_for_adi_and_offers_deep()
    {
        await NewDayAsync();
        var adi = await Create("Paltar yu", "Normal");
        await Place(adi);

        await bot.SayAsync("/plan");
        await bot.SayAsync("/indi");
        Assert.Contains("\n09:00–09:30 Paltar yu", bot.Telegram.Sent[0].Text);
        Assert.StartsWith("👉 İndi: 09:00–09:30\n", bot.Telegram.Sent[1].Text);
        Assert.Contains("orta · ~30 dəq", bot.Telegram.Sent[1].Text);

        await bot.PressAsync($"k:{adi.Id}");
        Assert.Equal(TaskKind.Deep, (await Load(adi)).Kind);
        Assert.Contains(bot.Telegram.Edits.Last().Keyboard!.Rows.SelectMany(r => r), b => b.Text == "⚡ Vacib");
    }

    // ── Plana qoy ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Place_ignores_the_daily_limit_and_does_not_lock()
    {
        await NewDayAsync();
        for (var i = 0; i < 3; i++) await Create($"Zəng {i}", "Quick");
        await Plan(); // 15:00, 15:35, 16:10: the limit of three is full
        var fourth = await Create("Dördüncü", "Quick");
        Assert.Contains((await Plan()).Unplanned, u => u.TaskId == fourth.Id && u.Reason == UnplannedReason.DailyLimit);

        var placed = await Place(fourth);

        Assert.False(placed.IsPlanLocked);
        await AssertBlock(fourth, Today(16, 45), Today(17, 15)); // the kind's first window with room
    }

    [Fact]
    public async Task Place_starts_after_now_and_after_the_other_blocks()
    {
        await NewDayAsync();
        var deep = await Create("Hesabat", "Deep");
        await Plan();
        await Lock(deep); // 10:00–11:30
        bot.Clock.SetUtcNow(Today(9, 50));
        var second = await Create("Kod review", "Deep");
        var quick = await Create("Banka zəng", "Quick");

        await Place(second);
        await Place(quick);

        await AssertBlock(second, Today(11, 45), Today(13, 15)); // 15 minutes free after the 🎯 block
        await AssertBlock(quick, Today(15), Today(15, 30)); // its own window, like the automatic plan
        await AssertBlock(deep, Today(10), Today(11, 30), locked: true);
    }

    [Fact]
    public async Task Place_moves_an_overdue_or_undated_task_to_today()
    {
        var api = await NewDayAsync();
        var overdue = await Create("Dünənki", "Quick", Day(-1, 18));
        var allDay = await Create("Dünənki, saatsız", "Quick", Day(-1, 23, 59));
        var undated = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Tarixsiz", kind = "Normal" });

        Assert.Equal(Today(18), (await Place(overdue)).DueAt);
        Assert.Equal(Today(23, 59), (await Place(allDay)).DueAt);
        var placed = await Place(undated);
        Assert.Equal(Today(23, 59), placed.DueAt);
        Assert.NotNull(placed.PlannedStart);
    }

    [Fact]
    public async Task Place_refuses_a_future_or_finished_task()
    {
        var api = await NewDayAsync();
        var future = await Create("Sabahkı", "Quick", Day(1, 12));
        var done = await Create("Bitmiş", "Quick");
        await api.PostAsync($"/api/tasks/{done.Id}/complete", null);

        Assert.Equal("Bu iş bu günə aid deyil", (await ConflictOf(await PlaceRaw(future))).Title);
        Assert.Equal("Bu iş artıq tamamlanıb", (await ConflictOf(await PlaceRaw(done))).Title);
        await AssertNoBlock(future);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PostAsync($"/api/tasks/{Guid.NewGuid()}/place", null)).StatusCode);
    }

    [Fact]
    public async Task Place_without_room_changes_nothing()
    {
        await NewDayAsync();
        var overdue = await Create("Dünənki", "Deep", Day(-1, 23, 59));
        var soon = await Create("Tezliklə", "Deep", Today(20, 30));
        bot.Clock.SetUtcNow(Today(19, 40)); // 20:45 is too late for 90 minutes; 19:45–21:15 too
        var before = await Load(overdue);

        Assert.Equal(("Bu gün boş vaxt qalmayıb", "NoFreeTime"), await ConflictOf(await PlaceRaw(overdue)));
        await Put(soon, minutes: 60);
        Assert.Equal(("Bu gün son tarixdən əvvəl boş vaxt qalmayıb", "NoTimeBeforeDeadline"), await ConflictOf(await PlaceRaw(soon)));

        var after = await Load(overdue);
        Assert.Equal((before.DueAt, before.PlannedStart, before.UpdatedAt), (after.DueAt, after.PlannedStart, after.UpdatedAt));
    }

    [Fact]
    public async Task Place_twice_keeps_the_first_block()
    {
        await NewDayAsync();
        var quick = await Create("Banka zəng", "Quick");
        await Place(quick);
        bot.Clock.SetUtcNow(Today(15, 20));

        await Place(quick);

        await AssertBlock(quick, Today(15), Today(15, 30));
    }

    // ── Lock ────────────────────────────────────────────────────────────────

    /// <summary>🎯 Hesabat at 10:00–11:30, locked.</summary>
    private async Task<TaskDto> LockedAsync()
    {
        await NewDayAsync();
        var deep = await Create("Hesabat", "Deep");
        await Plan();
        return await Lock(deep);
    }

    [Fact]
    public async Task A_locked_block_is_not_moved_by_planning_even_when_it_would_no_longer_be_valid()
    {
        var locked = await LockedAsync();
        // 19:00–20:30 breaks its own deadline, and two High 🎯 tasks would push it out of the limit.
        await bot.DbAsync(db => db.Database.ExecuteSqlAsync(
            $"""UPDATE "Tasks" SET "PlannedStart" = {Today(19)}, "PlannedEnd" = {Today(20, 30)}, "DueAt" = {Today(18)} WHERE "Id" = {locked.Id}"""));
        await Create("Təcili 1", "Deep", priority: "High");
        await Create("Təcili 2", "Deep", priority: "High");

        var plan = await Plan();
        await bot.SayAsync("/plan");

        await AssertBlock(locked, Today(19), Today(20, 30), locked: true);
        Assert.Equal(UnplannedReason.DailyLimit, Assert.Single(plan.Unplanned).Reason); // it counts toward the limit
    }

    [Fact]
    public async Task Other_blocks_go_around_a_locked_one()
    {
        var locked = await LockedAsync();
        var other = await Create("Kod review", "Deep", priority: "High");

        await Plan();

        await AssertBlock(locked, Today(10), Today(11, 30), locked: true);
        await AssertBlock(other, Today(11, 45), Today(13, 15));
    }

    [Fact]
    public async Task A_new_kind_keeps_a_locked_block_and_a_new_estimate_moves_only_its_end()
    {
        var locked = await LockedAsync();

        await Put(locked, kind: TaskKind.Quick);
        await AssertBlock(locked, Today(10), Today(11, 30), locked: true);

        await Put(locked, kind: TaskKind.Quick, minutes: 45);
        await AssertBlock(locked, Today(10), Today(10, 45), locked: true);

        await Put(locked, kind: TaskKind.Normal, minutes: 120);
        await AssertBlock(locked, Today(10), Today(12), locked: true);
    }

    [Fact]
    public async Task A_deadline_on_the_same_day_keeps_a_locked_block_and_another_day_clears_it()
    {
        var locked = await LockedAsync();

        await Put(locked, due: Today(9, 30)); // even before the block
        await AssertBlock(locked, Today(10), Today(11, 30), locked: true);

        await Put(locked, due: Day(1, 9, 30));
        await AssertNoBlock(locked);
    }

    [Fact]
    public async Task Removing_the_deadline_or_tomorrow_in_the_bot_clears_a_locked_block()
    {
        await AssertNoBlockAfter(t => Put(t, noDue: true));
        await AssertNoBlockAfter(t => bot.PressAsync($"t:{t.Id}"));

        async Task AssertNoBlockAfter(Func<TaskDto, Task> act)
        {
            var locked = await LockedAsync();
            await act(locked);
            await AssertNoBlock(locked);
        }
    }

    [Fact]
    public async Task An_overdue_task_moved_to_today_keeps_its_locked_block()
    {
        await NewDayAsync();
        var overdue = await Create("Dünənki", "Deep", Day(-1, 23, 59));
        await Plan();
        await Lock(overdue);

        await Put(overdue, due: Today(23, 59));

        await AssertBlock(overdue, Today(10), Today(11, 30), locked: true);
    }

    // ── The daily limit is only for new blocks ──────────────────────────────

    /// <summary>Two locked 🎯 blocks and a third one from "Plana qoy": 10:00, 11:45 and 13:30.</summary>
    private async Task<TaskDto[]> ThreeDeepAsync()
    {
        await NewDayAsync();
        TaskDto[] deep = [await Create("Birinci", "Deep"), await Create("İkinci", "Deep"), await Create("Üçüncü", "Deep", minutes: 60)];
        await Plan();
        await Lock(deep[0]);
        await Lock(deep[1]);
        await Place(deep[2]);
        return deep;
    }

    [Fact]
    public async Task Planning_again_keeps_all_three_deep_blocks_and_gives_no_new_one()
    {
        var deep = await ThreeDeepAsync();
        var urgent = await Create("Təcili", "Deep", priority: "High");

        var plan = await Plan();
        await bot.SayAsync("/plan");

        await AssertBlock(deep[0], Today(10), Today(11, 30), locked: true);
        await AssertBlock(deep[1], Today(11, 45), Today(13, 15), locked: true);
        await AssertBlock(deep[2], Today(13, 30), Today(14, 30));
        await AssertNoBlock(urgent);
        Assert.Equal([(urgent.Id, UnplannedReason.DailyLimit)], plan.Unplanned.Select(u => (u.TaskId, u.Reason)));
    }

    [Fact]
    public async Task A_new_length_or_deadline_does_not_lose_a_block_over_the_limit()
    {
        var deep = await ThreeDeepAsync();

        var longer = await Put(deep[2], minutes: 90);
        await AssertBlock(deep[2], Today(13, 30), Today(15));

        await Put(longer, due: Today(20));
        await AssertBlock(deep[2], Today(13, 30), Today(15));
    }

    // ── Completed: the block stays, its time is free ────────────────────────

    [Fact]
    public async Task A_completed_block_stays_through_planning_and_reopening()
    {
        var api = await NewDayAsync();
        var locked = await LockedAsync();

        await api.PostAsync($"/api/tasks/{locked.Id}/complete", null);
        await AssertBlock(locked, Today(10), Today(11, 30), locked: true);
        await Plan();
        await AssertBlock(locked, Today(10), Today(11, 30), locked: true);

        await api.PostAsync($"/api/tasks/{locked.Id}/reopen", null);
        await AssertBlock(locked, Today(10), Today(11, 30), locked: true);
    }

    [Fact]
    public async Task A_completed_block_takes_no_time_and_no_place_in_the_limit()
    {
        var api = await NewDayAsync();
        var a = await Create("Birinci", "Deep");
        var b = await Create("İkinci", "Deep");
        await Plan();
        var waiting = await Create("Üçüncü", "Deep");

        await api.PostAsync($"/api/tasks/{a.Id}/complete", null);
        await AssertNoBlock(waiting); // finishing something plans nothing
        await Plan();

        await AssertBlock(waiting, Today(10), Today(11, 30)); // a's time and its place in the limit
        await AssertBlock(a, Today(10), Today(11, 30));
        await AssertBlock(b, Today(11, 45), Today(13, 15));
    }

    [Fact]
    public async Task Place_may_use_a_completed_blocks_time()
    {
        var api = await NewDayAsync();
        var done = await Create("Bitmiş", "Normal");
        await Place(done);
        await api.PostAsync($"/api/tasks/{done.Id}/complete", null);
        var next = await Create("Növbəti", "Normal");

        await Place(next);

        await AssertBlock(next, Today(9), Today(9, 30));
        await AssertBlock(done, Today(9), Today(9, 30));
    }

    [Fact]
    public async Task Editing_a_completed_task_leaves_its_block()
    {
        var api = await NewDayAsync();
        var task = await Create("Hesabat", "Deep");
        await Plan();
        await api.PostAsync($"/api/tasks/{task.Id}/complete", null);

        await Put(task, kind: TaskKind.Quick, minutes: 45);

        await AssertBlock(task, Today(10), Today(11, 30));
    }

    [Fact]
    public async Task Completing_keeps_the_locked_block_and_the_next_occurrence_has_none()
    {
        var api = await NewDayAsync();
        var daily = await api.PostAsync<TaskDto>("/api/tasks",
            new { title = "İngilis dili", kind = "Quick", dueAt = Today(23, 59), recurrence = "Daily" });
        await Plan();
        await Lock(daily);

        var result = await api.PostAsync<CompleteTaskResponse>($"/api/tasks/{daily.Id}/complete");

        await AssertBlock(daily, Today(15), Today(15, 30), locked: true);
        Assert.Equal((null, null, false),
            (result.NextOccurrence!.PlannedStart, result.NextOccurrence.PlannedEnd, result.NextOccurrence.IsPlanLocked));
    }

    [Fact]
    public async Task Yesterdays_lock_ends_with_its_block()
    {
        var locked = await LockedAsync();
        bot.MoveToNextDayAt(9, 0);

        Assert.Equal(HttpStatusCode.Conflict,
            (await (await bot.ApiAsync()).PostAsync($"/api/tasks/{locked.Id}/lock", null)).StatusCode);
        await Plan();

        await AssertBlock(locked, Today(10), Today(11, 30), locked: false); // overdue: planned like any other
    }

    [Fact]
    public async Task Lock_and_unlock_answer_the_task_and_are_in_the_history()
    {
        var locked = await LockedAsync();
        Assert.True(locked.IsPlanLocked);
        var stamped = (await Load(locked)).UpdatedAt;
        bot.Clock.Advance(TimeSpan.FromMinutes(1));

        var open = await Unlock(locked);

        Assert.False(open.IsPlanLocked);
        Assert.Equal(locked.PlannedStart, open.PlannedStart);
        Assert.True(open.UpdatedAt > stamped);

        var history = await (await bot.ApiAsync()).GetAsync<ActivityPageDto>($"/api/activity?taskId={locked.Id}");
        Assert.Equal([new FieldChange("IsPlanLocked", "True", "False")], history.Items[0].Changes);
        Assert.Equal([new FieldChange("IsPlanLocked", "False", "True")], history.Items[1].Changes);
        Assert.Equal(3, history.Items.Count); // with "created"
    }

    [Fact]
    public async Task Lock_without_a_block_is_a_conflict()
    {
        var api = await NewDayAsync();
        var task = await Create("Bloksuz", "Quick");

        Assert.Equal("Bu işin planda vaxtı yoxdur", (await ConflictOf(await api.PostAsync($"/api/tasks/{task.Id}/lock", null))).Title);
        Assert.Equal(HttpStatusCode.Conflict, (await api.DeleteAsync($"/api/tasks/{task.Id}/lock")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.PostAsync($"/api/tasks/{Guid.NewGuid()}/lock", null)).StatusCode);
    }
}

/// <summary>The plan endpoints on the app without the Telegram bot and Google Calendar.</summary>
public sealed class PlannerEndpointTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    [Fact]
    public async Task Plan_answers_the_day_the_blocks_and_who_is_left_out()
    {
        var api = await app.LoggedInAsync();
        var due = app.TodayUtc.AddHours(19).AddMinutes(59); // 23:59 in Baku
        for (var i = 0; i < 4; i++) await api.PostAsync<TaskDto>("/api/tasks", new { title = $"Zəng {i}", dueAt = due });

        var response = await api.PostAsync("/api/plan", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(app.TodayUtc.ToString("yyyy-MM-dd"), body.GetProperty("day").GetString());
        var blocks = body.GetProperty("blocks").EnumerateArray().ToList();
        Assert.Equal(3, blocks.Count);
        Assert.Equal(["taskId", "start", "end"], blocks[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(app.TodayUtc.AddHours(11), blocks[0].GetProperty("start").GetDateTime()); // 15:00 in Baku
        var left = Assert.Single(body.GetProperty("unplanned").EnumerateArray());
        Assert.Equal("DailyLimit", left.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Settings_come_from_the_planner_options()
    {
        var api = await app.LoggedInAsync();
        var settings = await api.GetAsync<PlannerSettingsDto>("/api/planner/settings");
        Assert.Equal(new PlannerSettingsDto("10:00", "15:00", new DefaultMinutesDto(90, 30, 30)), settings);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anonymous().GetAsync("/api/planner/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anonymous().PostAsync("/api/plan", null)).StatusCode);
    }
}

/// <summary>The same write paths with Google Calendar connected.</summary>
public sealed class PlanLockCalendarTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    private Task<TaskItem> Load(TaskDto t) => app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(x => x.Id == t.Id));

    private async Task<HttpClient> NewDayAsync()
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);
        await app.ConnectAsync();
        await app.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, BotApp.ChatId)));
        app.Telegram.Clear();
        return api;
    }

    [Fact]
    public async Task The_web_plan_and_place_write_events()
    {
        var api = await NewDayAsync();
        app.Google.AddMeeting("Görüş", Today(9), Today(9, 40));
        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        var adi = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Paltar yu", kind = "Normal", dueAt = Today(23, 59), estimateMinutes = 15 });

        await api.PostAsync<DayPlanDto>("/api/plan");
        Assert.Equal(Today(10), app.Google.BlockOf(deep.Id)!.StartUtc);
        Assert.Null(app.Google.BlockOf(adi.Id));

        await (await api.PostAsync($"/api/tasks/{adi.Id}/place", null)).ReadAsync<TaskDto>();
        var e = app.Google.BlockOf(adi.Id)!;
        // The meeting keeps 5 minutes around it; 09:45 (+5 free after the block) is just before the 🎯 block at 10:00…
        // …so it waits until 15 minutes after that one.
        Assert.Equal((Today(11, 45), "Paltar yu", "8"), (e.StartUtc, e.Summary, e.ColorId));

        // A locked block's new length reaches the event too.
        await api.PostAsync($"/api/tasks/{deep.Id}/lock", null);
        await api.PutAsync<TaskDto>($"/api/tasks/{deep.Id}", new
        {
            title = deep.Title, priority = "Medium", dueAt = deep.DueAt, tags = Array.Empty<string>(), recurrence = "None",
            kind = "Deep", estimateMinutes = 60
        });
        Assert.Equal(Today(11), app.Google.BlockOf(deep.Id)!.EndUtc);
    }

    [Fact]
    public async Task A_new_meeting_moves_neither_a_locked_nor_an_adi_block()
    {
        var api = await NewDayAsync();
        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        var quick = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Banka zəng", kind = "Quick", dueAt = Today(23, 59) });
        var adi = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Paltar yu", kind = "Normal", dueAt = Today(23, 59) });
        await api.PostAsync<DayPlanDto>("/api/plan");                    // 🎯 10:00, ⚡ 15:00
        await api.PostAsync($"/api/tasks/{adi.Id}/place", null);         // 09:00
        await api.PostAsync($"/api/tasks/{deep.Id}/lock", null);
        app.Google.AddMeeting("Bütün gün", Today(9), Today(15, 10));
        app.Telegram.Clear();

        var moved = await app.Watcher().CheckAsync(CancellationToken.None);

        Assert.Equal(1, moved); // only the ⚡ block
        Assert.Equal((Today(10), Today(11, 30), true), ((await Load(deep)).PlannedStart, (await Load(deep)).PlannedEnd, (await Load(deep)).IsPlanLocked));
        Assert.Equal(Today(9), (await Load(adi)).PlannedStart);
        Assert.Equal(Today(15, 15), (await Load(quick)).PlannedStart);
        Assert.DoesNotContain(app.Telegram.Sent, m => m.Text!.Contains("Hesabat") || m.Text.Contains("Paltar"));

        // Planning again leaves them too, on top of the meeting.
        await api.PostAsync<DayPlanDto>("/api/plan");
        Assert.Equal(Today(10), (await Load(deep)).PlannedStart);
        Assert.Equal(Today(9), (await Load(adi)).PlannedStart);

        // Unlocked, the next check moves it.
        await api.DeleteAsync($"/api/tasks/{deep.Id}/lock");
        Assert.Equal(1, await app.Watcher().CheckAsync(CancellationToken.None));
        Assert.NotEqual(Today(10), (await Load(deep)).PlannedStart);
    }

    [Fact]
    public async Task A_meeting_moves_a_block_over_the_limit_and_leaves_a_completed_one()
    {
        var api = await NewDayAsync();
        var deep = new List<TaskDto>();
        for (var i = 0; i < 4; i++)
            deep.Add(await api.PostAsync<TaskDto>("/api/tasks", new { title = $"Fokus {i}", kind = "Deep", estimateMinutes = 60, dueAt = Today(23, 59) }));
        await api.PostAsync<DayPlanDto>("/api/plan"); // 10:00 and 11:15
        await api.PostAsync($"/api/tasks/{deep[2].Id}/place", null); // 12:30
        await api.PostAsync($"/api/tasks/{deep[3].Id}/place", null); // 13:45
        await api.PostAsync($"/api/tasks/{deep[0].Id}/complete", null);
        app.Google.AddMeeting("Görüş", Today(10), Today(11));
        app.Google.AddMeeting("Görüş 2", Today(13, 50), Today(14, 30));

        Assert.Equal(1, await app.Watcher().CheckAsync(CancellationToken.None));

        Assert.Equal(Today(10), (await Load(deep[0])).PlannedStart);
        Assert.Equal(Today(15), (await Load(deep[3])).PlannedStart); // moved, though two other 🎯 blocks are open
    }

    [Fact]
    public async Task Reopening_takes_the_tick_off_the_event()
    {
        var api = await NewDayAsync();
        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        await api.PostAsync<DayPlanDto>("/api/plan");
        var eventId = app.Google.BlockOf(deep.Id)!.Id;
        await api.PostAsync($"/api/tasks/{deep.Id}/complete", null);
        Assert.Equal("✅ 🎯 Hesabat", app.Google.BlockOf(deep.Id)!.Summary);

        await api.PostAsync($"/api/tasks/{deep.Id}/reopen", null);

        var e = app.Google.BlockOf(deep.Id)!;
        Assert.Equal((eventId, "🎯 Hesabat", Today(10), Today(11, 30)), (e.Id, e.Summary, e.StartUtc, e.EndUtc));
        Assert.Equal(eventId, (await Load(deep)).CalendarEventId);
    }

    [Fact]
    public async Task Deleting_a_locked_blocks_event_in_google_removes_the_block_and_the_lock()
    {
        var api = await NewDayAsync();
        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        await api.PostAsync<DayPlanDto>("/api/plan");
        await api.PostAsync($"/api/tasks/{deep.Id}/lock", null);
        app.Google.Cancel(app.Google.BlockOf(deep.Id)!.Id);

        await api.PostAsync<DayPlanDto>("/api/plan");

        Assert.Equal((null, false), ((await Load(deep)).PlannedStart, (await Load(deep)).IsPlanLocked));
    }
}
