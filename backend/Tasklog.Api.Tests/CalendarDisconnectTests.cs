using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>"Bağlantını kəs" in the bot and POST /api/calendar/disconnect: the same rule.</summary>
public sealed class CalendarDisconnectTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    private static Dictionary<string, string> Ours(Guid taskId) => new()
    {
        [GoogleCalendarClient.ManagedBy] = GoogleCalendarClient.ManagedByValue,
        [GoogleCalendarClient.TaskIdProperty] = taskId.ToString()
    };

    /// <summary>
    /// Connected; 🎯 Hesabat planned today 10:00 (its event in the calendar),
    /// one of our events yesterday, one next week, and someone's meeting today.
    /// </summary>
    private async Task<(TaskDto Deep, string Yesterday, string NextWeek, string Meeting)> ConnectedDayAsync()
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(9, 0);
        await app.ConnectAsync();

        var deep = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Hesabat", kind = "Deep", dueAt = Today(23, 59) });
        await app.SayAsync("/plan");
        Assert.NotNull(app.Google.BlockOf(deep.Id));

        var yesterday = app.Google.AddMeeting("✅ 🎯 Dünənki iş", Today(10).AddDays(-1), Today(11).AddDays(-1), privateProps: Ours(Guid.NewGuid())).Id;
        var nextWeek = app.Google.AddMeeting("🎯 Gələn həftə", Today(10).AddDays(7), Today(11).AddDays(7), privateProps: Ours(Guid.NewGuid())).Id;
        var meeting = app.Google.AddMeeting("Komanda görüşü", Today(13), Today(14)).Id;
        app.Google.ClearCalls();
        app.Telegram.Clear();
        return (deep, yesterday, nextWeek, meeting);
    }

    private async Task AssertDisconnectedAsync(TaskDto deep, string yesterday, string meeting)
    {
        // Only yesterday's block (history) and the meeting (not ours) stay.
        Assert.Equal(new[] { yesterday, meeting }.Order(), app.Google.Events.Select(e => e.Id).Order());
        Assert.Null(app.Google.BlockOf(deep.Id));
        Assert.Contains("revoke", app.Google.Calls);

        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Null(row.ProtectedRefreshToken);
        var stored = await app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == deep.Id));
        Assert.Null(stored.CalendarEventId);
        Assert.Equal(Today(10), stored.PlannedStart); // the plan itself stays

        var status = await (await app.ApiAsync()).GetAsync<CalendarStatusDto>("/api/calendar/status");
        Assert.False(status.Connected);
    }

    [Fact]
    public async Task Calendar_command_has_the_disconnect_button_only_when_connected()
    {
        await ConnectedDayAsync();
        await app.SayAsync("/calendar");
        var button = Assert.Single(Assert.Single(app.Telegram.Sent[^1].Keyboard!.Rows));
        Assert.Equal(("🔌 Bağlantını kəs", "cal:off"), (button.Text, button.CallbackData));

        await app.DisconnectAsync();
        await app.SayAsync("/calendar");
        Assert.Null(app.Telegram.Sent[^1].Keyboard);
    }

    [Fact]
    public async Task The_button_asks_first_and_changes_nothing()
    {
        await ConnectedDayAsync();
        var before = app.Google.Events.Count;

        await app.PressAsync("cal:off");

        var edit = app.Telegram.Edits[^1];
        Assert.Contains("kəsilsin?", edit.Text);
        Assert.Equal(["Bəli", "Xeyr"], edit.Keyboard!.Rows.Single().Select(b => b.Text));
        Assert.Equal(before, app.Google.Events.Count);
        Assert.DoesNotContain(app.Google.Calls, c => c is "delete" or "revoke");
        Assert.True((await (await app.ApiAsync()).GetAsync<CalendarStatusDto>("/api/calendar/status")).Connected);
    }

    [Fact]
    public async Task No_keeps_the_connection()
    {
        await ConnectedDayAsync();
        var before = app.Google.Events.Count;

        await app.PressAsync("cal:off");
        await app.PressAsync("cal:keep");

        Assert.Contains("qoşulub ✅", app.Telegram.Edits[^1].Text);
        Assert.Equal(before, app.Google.Events.Count);
        Assert.True((await (await app.ApiAsync()).GetAsync<CalendarStatusDto>("/api/calendar/status")).Connected);
    }

    [Fact]
    public async Task Yes_removes_todays_and_later_blocks_then_disconnects()
    {
        var (deep, yesterday, _, meeting) = await ConnectedDayAsync();

        await app.PressAsync("cal:off");
        await app.PressAsync("cal:off!");

        await AssertDisconnectedAsync(deep, yesterday, meeting);
        var text = app.Telegram.Edits[^1].Text!;
        Assert.Contains("bağlantısı kəsildi", text);
        Assert.Contains("Təqvimdən 2 blok silindi", text); // today's and next week's
        Assert.Contains("https://tasklog.test/api/calendar/connect", text);
    }

    [Fact]
    public async Task The_api_uses_the_same_rule()
    {
        var (deep, yesterday, _, meeting) = await ConnectedDayAsync();

        await app.DisconnectAsync();

        await AssertDisconnectedAsync(deep, yesterday, meeting);
    }

    [Fact]
    public async Task A_google_failure_still_disconnects()
    {
        var (deep, _, _, _) = await ConnectedDayAsync();
        app.Google.ListFailure = new GoogleApiException("events.list", 503, "UNAVAILABLE");

        await app.PressAsync("cal:off");
        await app.PressAsync("cal:off!");

        Assert.Contains("silinə bilmədi", app.Telegram.Edits[^1].Text);
        Assert.NotNull(app.Google.BlockOf(deep.Id)); // left in the calendar
        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Null(row.ProtectedRefreshToken);
        Assert.Null((await app.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == deep.Id))).CalendarEventId);
    }

    [Fact]
    public async Task Yes_on_an_old_message_after_disconnecting_does_nothing()
    {
        await ConnectedDayAsync();
        await app.DisconnectAsync();
        app.Google.ClearCalls();

        await app.PressAsync("cal:off!");

        Assert.Contains("qoşulmayıb", app.Telegram.Edits[^1].Text);
        Assert.Empty(app.Google.Calls);
    }

    [Fact]
    public async Task A_new_connect_starts_clean()
    {
        var (deep, _, _, _) = await ConnectedDayAsync();
        await app.DisconnectAsync();

        await app.ConnectAsync();
        await app.SayAsync("/plan");

        Assert.Equal(Today(10), app.Google.BlockOf(deep.Id)!.StartUtc); // made again, not seen as "deleted by the user"
    }
}
