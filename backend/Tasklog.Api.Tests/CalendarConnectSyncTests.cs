using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Tests;

/// <summary>Connecting while today already has a plan: the blocks go into the calendar at once.</summary>
public sealed class CalendarConnectSyncTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    /// <summary>Not connected; 🎯 Hesabat, planned 10:00 when <paramref name="plan"/>.</summary>
    private async Task<TaskDto> DayAsync(bool plan)
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);

        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        if (plan) await app.SayAsync("/plan");
        app.Google.ClearCalls();
        return deep;
    }

    [Fact]
    public async Task With_a_plan_today_the_blocks_are_written_at_once()
    {
        var deep = await DayAsync(plan: true);

        await app.ConnectAsync(); // asserts the redirect to /?calendar=connected

        var e = app.Google.BlockOf(deep.Id)!;
        Assert.Equal((Today(10), Today(11, 30)), (e.StartUtc, e.EndUtc));
        Assert.Equal(e.Id, (await app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == deep.Id))).CalendarEventId);
    }

    [Fact]
    public async Task Without_a_plan_today_nothing_is_written()
    {
        await DayAsync(plan: false);

        await app.ConnectAsync();

        Assert.Equal(["exchange"], app.Google.Calls);
        Assert.Empty(app.Google.Events);
    }

    [Fact]
    public async Task A_google_failure_does_not_stop_the_connect()
    {
        var deep = await DayAsync(plan: true);
        app.Google.WriteFailure = new GoogleApiException("events.insert", 503, "UNAVAILABLE");

        await app.ConnectAsync(); // still redirected to /?calendar=connected

        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.NotNull(row.ProtectedRefreshToken);
        Assert.Equal("Google events.insert failed (503): UNAVAILABLE", row.LastError);
        Assert.Equal(Today(10), (await app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == deep.Id))).PlannedStart);
    }
}
