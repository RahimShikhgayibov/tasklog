using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>The bot and the calendar: /calendar, meeting lines in /plan and the brief, the error line.</summary>
public sealed class CalendarTelegramTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(app.TodayLocal, hour, minute);

    private async Task NewDayAsync(int hour, int minute, bool connect = true)
    {
        var api = await app.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        await app.DisconnectAsync();
        app.Google.Reset();
        app.MoveToNextDayAt(hour, minute);
        if (connect) await app.ConnectAsync();
        app.Google.ClearCalls();
        app.Telegram.Clear();
    }

    private async Task<TaskDto> Deep(string title) =>
        await (await app.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title, kind = "Deep", dueAt = Today(23, 59) });

    [Fact]
    public async Task Calendar_command_not_connected_gives_the_connect_link()
    {
        await NewDayAsync(9, 0, connect: false);

        await app.SayAsync("/calendar");

        var text = app.Telegram.Sent[^1].Text!;
        Assert.Contains("Google Calendar qoşulmayıb", text);
        Assert.Contains("https://tasklog.test/api/calendar/connect", text);
        Assert.Empty(app.Google.Calls);
    }

    [Fact]
    public async Task Calendar_command_connected_shows_the_last_read_and_the_last_error()
    {
        await NewDayAsync(9, 0);
        await Deep("Hesabat");
        await app.SayAsync("/plan"); // a read at 09:00

        await app.SayAsync("/calendar");
        var text = app.Telegram.Sent[^1].Text!;
        Assert.Contains("Google Calendar qoşulub ✅", text);
        Assert.Contains("Son oxunma: 09:00", text);
        Assert.DoesNotContain("xəta", text);

        app.Google.ListFailure = new GoogleApiException("events.list", 500, "INTERNAL");
        await app.SayAsync("/plan");
        await app.SayAsync("/calendar");
        Assert.Contains("⚠️ Son xəta: Google events.list failed (500): INTERNAL", app.Telegram.Sent[^1].Text);
    }

    [Fact]
    public async Task Plan_shows_meetings_between_the_blocks_in_time_order()
    {
        await NewDayAsync(9, 0);
        await Deep("Hesabat");
        app.Google.AddMeeting("Komanda <görüşü>", Today(13), Today(13, 30));
        app.Google.AddMeeting("Səhər zəngi", Today(9, 15), Today(9, 30));

        await app.SayAsync("/plan");

        var lines = app.Telegram.Sent[^1].Text!.Split('\n');
        Assert.Equal(
        [
            "🗓 <b>Bu günün planı</b>",
            "09:15–09:30 📅 Səhər zəngi",
            "10:00–11:30 🎯 Hesabat",
            "13:00–13:30 📅 Komanda &lt;görüşü&gt;"
        ], lines);
    }

    [Fact]
    public async Task Plan_says_in_one_line_that_the_calendar_was_not_read()
    {
        await NewDayAsync(9, 0);
        await Deep("Hesabat");
        app.Google.ListFailure = new GoogleApiException("events.list", 500, "INTERNAL");

        await app.SayAsync("/plan");

        var text = app.Telegram.Sent[^1].Text!;
        Assert.Contains("10:00–11:30 🎯 Hesabat", text);
        Assert.EndsWith("\n⚠️ Google Calendar oxunmadı, görüşlər nəzərə alınmayıb", text);
        Assert.DoesNotContain("INTERNAL", text);
    }

    [Fact]
    public async Task Without_tasks_the_plan_still_lists_the_meetings()
    {
        await NewDayAsync(9, 0);
        app.Google.AddMeeting("Komanda görüşü", Today(11), Today(12));

        await app.SayAsync("/plan");

        Assert.EndsWith("\n11:00–12:00 📅 Komanda görüşü", app.Telegram.Sent[^1].Text);
    }

    [Fact]
    public async Task The_morning_brief_shows_the_meetings()
    {
        await NewDayAsync(8, 40);
        await app.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, BotApp.ChatId)));
        await Deep("Hesabat");
        app.Google.AddMeeting("Komanda görüşü", Today(10), Today(11));
        app.Telegram.Clear();

        var scheduler = new BotScheduler(
            app.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            app.Factory.Services.GetRequiredService<TelegramSettings>(),
            app.Clock,
            NullLogger<BotScheduler>.Instance);
        await scheduler.CatchUpAsync(CancellationToken.None);

        var brief = Assert.Single(app.Telegram.Sent).Text!;
        Assert.Contains("10:00–11:00 📅 Komanda görüşü\n11:05–12:35 🎯 Hesabat", brief);
        Assert.Equal(Today(11, 5), app.Google.Blocks.Single().StartUtc); // and the block is in the calendar
    }

    [Fact]
    public void Start_lists_the_calendar_command()
    {
        Assert.Contains("/calendar — Google Calendar", BotTexts.Welcome);
    }
}

/// <summary>/calendar on a server without the Google keys.</summary>
public sealed class CalendarTelegramOffTests(BotApp bot) : IClassFixture<BotApp>
{
    [Fact]
    public async Task Calendar_command_says_it_is_not_set_up()
    {
        await bot.SayAsync("/calendar");

        var text = bot.Telegram.Sent[^1].Text!;
        Assert.Contains("qurulmayıb", text);
        Assert.Contains("Google__ClientId", text);
        Assert.DoesNotContain("/api/calendar/connect", text);
    }
}
