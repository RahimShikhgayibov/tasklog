using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>Meetings from Google as busy time: the filters, the planner around them, failures.</summary>
public sealed class CalendarBusyTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    /// <summary>A later day at 09:00, no tasks, an empty connected calendar.</summary>
    private async Task NewDayAsync(bool connect = true)
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);
        if (connect) await app.ConnectAsync();
        app.Google.ClearCalls();
        app.Telegram.Clear();
    }

    private async Task<TaskDto> Deep(string title) =>
        await (await app.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title, kind = "Deep", dueAt = Today(23, 59) });

    private Task<TaskItem> Load(Guid id) => app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id));

    private async Task<CalendarEventsDto> EventsToday() =>
        await (await app.ApiAsync()).GetAsync<CalendarEventsDto>($"/api/calendar/events?date={app.TodayLocal:yyyy-MM-dd}");

    [Fact]
    public async Task A_plain_meeting_is_busy_time_with_its_title_and_times()
    {
        await NewDayAsync();
        app.Google.AddMeeting("Komanda görüşü", Today(11), Today(12));

        var result = await EventsToday();

        var e = Assert.Single(result.Events);
        Assert.Equal(("Komanda görüşü", Today(11), Today(12)), (e.Title, e.Start, e.End));
        Assert.Null(result.Error);
        Assert.NotNull(result.LastSyncAt);
    }

    public static TheoryData<string> NotBusy => ["ours", "cancelled", "transparent", "all-day", "declined"];

    [Theory]
    [MemberData(nameof(NotBusy))]
    public async Task These_events_are_not_busy(string kind)
    {
        await NewDayAsync();
        _ = kind switch
        {
            "ours" => app.Google.AddMeeting("🎯 Köhnə blok", Today(11), Today(12),
                privateProps: new() { ["managed_by"] = "tasklog", ["taskId"] = Guid.NewGuid().ToString() }),
            "cancelled" => app.Google.AddMeeting("Ləğv", Today(11), Today(12), status: "cancelled"),
            "transparent" => app.Google.AddMeeting("Boş kimi", Today(11), Today(12), transparency: "transparent"),
            "all-day" => app.Google.AddMeeting("Ad günü", Today(0), Today(0), allDay: true),
            "declined" => app.Google.AddMeeting("İmtina", Today(11), Today(12), declined: true),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        Assert.Empty((await EventsToday()).Events);
    }

    [Fact]
    public async Task Deep_work_is_planned_around_a_meeting()
    {
        await NewDayAsync();
        var task = await Deep("Hesabat");
        app.Google.AddMeeting("Komanda görüşü", Today(10), Today(12));

        await app.SayAsync("/plan");

        // 12:00 + the 5-minute margin after the meeting; still inside 10–15.
        var stored = await Load(task.Id);
        Assert.Equal((Today(12, 5), Today(13, 35)), (stored.PlannedStart, stored.PlannedEnd));
        Assert.Contains("list", app.Google.Calls);
    }

    [Fact]
    public async Task Our_own_blocks_in_the_calendar_are_not_busy()
    {
        await NewDayAsync();
        var task = await Deep("Hesabat");
        app.Google.AddMeeting("🎯 Hesabat", Today(10), Today(11, 30),
            privateProps: new() { ["managed_by"] = "tasklog", ["taskId"] = task.Id.ToString() });

        await app.SayAsync("/plan");

        Assert.Equal(Today(10), (await Load(task.Id)).PlannedStart);
    }

    [Fact]
    public async Task A_google_failure_does_not_stop_planning_and_is_recorded()
    {
        await NewDayAsync();
        var task = await Deep("Hesabat");
        app.Google.AddMeeting("Komanda görüşü", Today(10), Today(12));
        app.Google.ListFailure = new GoogleApiException("events.list", 500, "INTERNAL");

        await app.SayAsync("/plan");

        Assert.Equal(Today(10), (await Load(task.Id)).PlannedStart); // planned without the meetings
        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Equal("Google events.list failed (500): INTERNAL", row.LastError);

        var events = await EventsToday();
        Assert.Empty(events.Events);
        Assert.Equal("Google events.list failed (500): INTERNAL", events.Error);
    }

    [Fact]
    public async Task A_successful_read_stores_the_sync_time()
    {
        await NewDayAsync();
        await Deep("Hesabat");

        await app.SayAsync("/plan");

        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Equal(app.NowUtc, row.LastSyncAt);
        Assert.Null(row.LastError);
    }

    [Fact]
    public async Task Not_connected_planning_never_calls_google()
    {
        await NewDayAsync(connect: false);
        var task = await Deep("Hesabat");

        await app.SayAsync("/plan");

        Assert.Equal(Today(10), (await Load(task.Id)).PlannedStart);
        Assert.Empty(app.Google.Calls);
        Assert.Equal("Google Calendar qoşulmayıb.", (await EventsToday()).Error);
    }

    [Fact]
    public async Task A_wrong_date_is_refused()
    {
        var response = await (await app.ApiAsync()).GetAsync("/api/calendar/events?date=21.12.2026");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }
}
