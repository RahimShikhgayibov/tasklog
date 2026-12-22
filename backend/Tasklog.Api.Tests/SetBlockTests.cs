using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>
/// PUT /api/tasks/{id}/block: the block dragged to a place by hand, with Google
/// Calendar connected. Every test starts on a later day at 09:00 with no tasks.
/// </summary>
public sealed class SetBlockTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Day(int offset, int hour, int minute = 0) => BotApp.Local(app.TodayLocal.AddDays(offset), hour, minute);
    private DateTime Today(int hour, int minute = 0) => Day(0, hour, minute);

    private async Task<HttpClient> NewDayAsync()
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);
        await app.ConnectAsync();
        app.Google.ClearCalls();
        return api;
    }

    private async Task<TaskDto> Create(string title = "Hesabat", string kind = "Deep", DateTime? due = null, bool noDue = false) =>
        await (await app.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title, kind, dueAt = noDue ? (DateTime?)null : due ?? Today(23, 59) });

    private async Task<HttpResponseMessage> PutRaw(Guid id, DateTime start, DateTime end) =>
        await (await app.ApiAsync()).PutAsJsonAsync($"/api/tasks/{id}/block", new { start, end }, TasklogApp.Json);

    private async Task<TaskDto> Put(TaskDto t, DateTime start, DateTime end) => await (await PutRaw(t.Id, start, end)).ReadAsync<TaskDto>();

    private Task<TaskItem> Load(TaskDto t) => app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(x => x.Id == t.Id));

    private static async Task AssertMessage(HttpStatusCode status, string message, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(message, body.TryGetProperty("errors", out var errors)
            ? errors.EnumerateObject().Single().Value[0].GetString()
            : body.GetProperty("title").GetString());
    }

    [Fact]
    public async Task The_block_is_put_there_locked_and_planning_leaves_it()
    {
        var api = await NewDayAsync();
        var task = await Create();

        var answer = await Put(task, Today(16, 5), Today(17, 35));

        Assert.Equal((Today(16, 5), Today(17, 35), true), (answer.PlannedStart, answer.PlannedEnd, answer.IsPlanLocked));
        await api.PostAsync<DayPlanDto>("/api/plan");
        var stored = await Load(task);
        Assert.Equal((Today(16, 5), Today(17, 35), true), (stored.PlannedStart, stored.PlannedEnd, stored.IsPlanLocked));
    }

    [Fact]
    public async Task The_history_has_the_lock_but_not_the_times()
    {
        var api = await NewDayAsync();
        var task = await Create();

        await Put(task, Today(10), Today(11));
        await Put(task, Today(12), Today(13)); // locked already: nothing new

        var history = await api.GetAsync<ActivityPageDto>($"/api/activity?taskId={task.Id}");
        Assert.Equal(2, history.Items.Count); // with "created"
        Assert.Equal([new FieldChange("IsPlanLocked", "False", "True")], history.Items[0].Changes);
    }

    [Fact]
    public async Task An_overdue_or_undated_task_becomes_todays_and_todays_deadline_stays()
    {
        await NewDayAsync();
        var overdue = await Create(due: Day(-2, 18));
        var overdueAllDay = await Create(due: Day(-1, 23, 59));
        var undated = await Create(noDue: true);
        var today = await Create(due: Today(12));

        Assert.Equal(Today(18), (await Put(overdue, Today(10), Today(11))).DueAt);
        Assert.Equal(Today(23, 59), (await Put(overdueAllDay, Today(10), Today(11))).DueAt);
        Assert.Equal(Today(23, 59), (await Put(undated, Today(10), Today(11))).DueAt);
        Assert.Equal(Today(12), (await Put(today, Today(15), Today(16))).DueAt); // even a block after the deadline
    }

    [Fact]
    public async Task Overlapping_a_meeting_and_another_block_is_allowed()
    {
        await NewDayAsync();
        app.Google.AddMeeting("Görüş", Today(10), Today(11));
        var first = await Create();
        var second = await Create("Kod review");

        await Put(first, Today(10, 30), Today(11, 30));
        await Put(second, Today(10, 30), Today(11, 30));

        Assert.Equal(0, await app.Watcher().CheckAsync(CancellationToken.None)); // locked: the meeting check leaves them too
        Assert.Equal(Today(10, 30), (await Load(first)).PlannedStart);
        Assert.Equal(Today(10, 30), (await Load(second)).PlannedStart);
    }

    [Fact]
    public async Task The_calendar_event_is_created_and_then_moved()
    {
        await NewDayAsync();
        var task = await Create();

        await Put(task, Today(10), Today(11));
        var created = app.Google.BlockOf(task.Id)!;
        Assert.Equal((Today(10), Today(11)), (created.StartUtc, created.EndUtc));

        await Put(task, Today(14, 20), Today(15, 20));
        var moved = app.Google.BlockOf(task.Id)!;
        Assert.Equal((created.Id, Today(14, 20), Today(15, 20)), (moved.Id, moved.StartUtc, moved.EndUtc));
        Assert.Single(app.Google.Calls, c => c == "insert");
    }

    [Fact]
    public async Task Times_off_the_five_minute_step_are_refused()
    {
        await NewDayAsync();
        var task = await Create();
        const string message = "Vaxt 5 dəqiqəlik addımla olmalıdır.";

        await AssertMessage(HttpStatusCode.BadRequest, message, await PutRaw(task.Id, Today(10, 3), Today(11, 3)));
        await AssertMessage(HttpStatusCode.BadRequest, message, await PutRaw(task.Id, Today(10), Today(11, 1)));
        await AssertMessage(HttpStatusCode.BadRequest, message, await PutRaw(task.Id, Today(10).AddSeconds(1), Today(11).AddSeconds(1)));
        Assert.Null((await Load(task)).PlannedStart);
    }

    [Fact]
    public async Task The_length_is_5_to_480_minutes_and_the_start_comes_first()
    {
        await NewDayAsync();
        var task = await Create();

        await AssertMessage(HttpStatusCode.BadRequest, "Müddət 5–480 dəqiqə olmalıdır.", await PutRaw(task.Id, Today(10), Today(18, 5)));
        await AssertMessage(HttpStatusCode.BadRequest, "Müddət 5–480 dəqiqə olmalıdır.", await PutRaw(task.Id, Today(10), Today(10, 4)));
        await AssertMessage(HttpStatusCode.BadRequest, "Başlanğıc sondan əvvəl olmalıdır.", await PutRaw(task.Id, Today(10), Today(10)));
        await AssertMessage(HttpStatusCode.BadRequest, "Başlanğıc sondan əvvəl olmalıdır.", await PutRaw(task.Id, Today(11), Today(10)));
        await Put(task, Today(10), Today(10, 5));
        await Put(task, Today(10), Today(18));
    }

    [Fact]
    public async Task Both_ends_must_be_inside_the_local_day()
    {
        await NewDayAsync();
        var task = await Create();
        const string message = "Blok yalnız bu günə qoyula bilər.";

        await AssertMessage(HttpStatusCode.BadRequest, message, await PutRaw(task.Id, Day(1, 10), Day(1, 11)));
        await AssertMessage(HttpStatusCode.BadRequest, message, await PutRaw(task.Id, Day(-1, 23, 30), Today(0, 30)));
        await AssertMessage(HttpStatusCode.BadRequest, message, await PutRaw(task.Id, Today(23, 30), Day(1, 0, 30)));

        // The day is the one in Baku: 00:00 there is still yesterday in UTC. It ends at 24:00.
        await Put(task, Today(0), Today(1));
        await Put(task, Today(23), Day(1, 0));
    }

    [Fact]
    public async Task A_completed_or_later_or_missing_task_is_refused()
    {
        var api = await NewDayAsync();
        var done = await Create();
        await api.PostAsync($"/api/tasks/{done.Id}/complete", null);
        var later = await Create(due: Day(1, 12));

        await AssertMessage(HttpStatusCode.Conflict, "Bu iş artıq tamamlanıb", await PutRaw(done.Id, Today(10), Today(11)));
        await AssertMessage(HttpStatusCode.Conflict, "Bu iş bu günə aid deyil", await PutRaw(later.Id, Today(10), Today(11)));
        Assert.Equal(HttpStatusCode.NotFound, (await PutRaw(Guid.NewGuid(), Today(10), Today(11))).StatusCode);
        Assert.Null((await Load(done)).PlannedStart);
        Assert.Null((await Load(later)).PlannedStart);
    }
}
