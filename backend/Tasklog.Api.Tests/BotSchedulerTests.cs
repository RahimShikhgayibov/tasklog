using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>
/// The morning brief and the evening summary, with the fake clock. Every test
/// first moves the clock to a later day (the clock never goes back), so the
/// tests do not depend on each other's order.
/// </summary>
public sealed class BotSchedulerTests(BotApp bot) : IClassFixture<BotApp>
{
    /// <summary>A fresh scheduler = the app starting (again).</summary>
    private BotScheduler NewScheduler() => new(
        bot.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
        bot.Factory.Services.GetRequiredService<TelegramSettings>(),
        bot.Clock,
        NullLogger<BotScheduler>.Instance);

    private async Task LinkChatAsync(long? chatId = BotApp.ChatId) =>
        await bot.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, chatId)));

    private Task<BotState> StateAsync() => bot.DbAsync(db => db.BotStates.AsNoTracking().SingleAsync());

    [Fact]
    public async Task The_brief_goes_out_at_0830_and_a_restart_does_not_send_it_again()
    {
        await LinkChatAsync();
        bot.MoveToNextDayAt(8, 0);
        await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks",
            new { title = "Səhər planı", dueAt = BotApp.Local(bot.TodayLocal, 11) });
        bot.Telegram.Clear();

        using var stop = new CancellationTokenSource();
        var scheduler = NewScheduler();
        await scheduler.StartAsync(stop.Token);
        try
        {
            Assert.Empty(bot.Telegram.Sent); // 08:00: nothing yet

            bot.Clock.SetUtcNow(BotApp.Local(bot.TodayLocal, 8, 31));
            await bot.Telegram.WaitUntilAsync(t => t.Sent.Count > 0);
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
        }

        var brief = Assert.Single(bot.Telegram.Sent);
        Assert.Equal(BotApp.ChatId, brief.ChatId);
        Assert.Contains("Sabahın xeyir", brief.Text);
        Assert.Contains("Səhər planı", brief.Text);
        Assert.Contains("/indi", brief.Text);
        Assert.Equal(bot.TodayLocal, (await StateAsync()).LastMorningBriefOn);

        // The instance restarts at 08:40: the brief already went out today.
        bot.Clock.SetUtcNow(BotApp.Local(bot.TodayLocal, 8, 40));
        await NewScheduler().CatchUpAsync(CancellationToken.None);
        Assert.Single(bot.Telegram.Sent);
    }

    [Fact]
    public async Task Waking_up_at_1100_sends_the_missed_brief()
    {
        await LinkChatAsync();
        bot.MoveToNextDayAt(11, 0);
        bot.Telegram.Clear();

        await NewScheduler().CatchUpAsync(CancellationToken.None);

        Assert.Contains("Sabahın xeyir", Assert.Single(bot.Telegram.Sent).Text);
    }

    [Fact]
    public async Task Waking_up_at_1300_sends_nothing()
    {
        await LinkChatAsync();
        bot.MoveToNextDayAt(13, 0);
        bot.Telegram.Clear();

        await NewScheduler().CatchUpAsync(CancellationToken.None);

        Assert.Empty(bot.Telegram.Sent);
    }

    [Fact]
    public async Task Nothing_is_sent_before_start_links_a_chat()
    {
        await LinkChatAsync(null);
        bot.MoveToNextDayAt(9, 0);
        bot.Telegram.Clear();

        await NewScheduler().CatchUpAsync(CancellationToken.None);

        Assert.Empty(bot.Telegram.Sent);
        Assert.NotEqual(bot.TodayLocal, (await StateAsync()).LastMorningBriefOn);
    }

    [Fact]
    public async Task The_evening_summary_counts_the_day_and_its_button_moves_the_rest_to_tomorrow()
    {
        await LinkChatAsync();
        bot.MoveToNextDayAt(10, 0);
        var api = await bot.ApiAsync();
        var done = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Edilən", dueAt = BotApp.Local(bot.TodayLocal, 12) });
        await api.PostAsync<CompleteTaskResponse>($"/api/tasks/{done.Id}/complete");
        var open = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Qalan", dueAt = BotApp.Local(bot.TodayLocal, 18) });

        bot.Clock.SetUtcNow(BotApp.Local(bot.TodayLocal, 21, 30)); // woke up late: still before midnight
        bot.Telegram.Clear();
        await NewScheduler().CatchUpAsync(CancellationToken.None);

        var summary = Assert.Single(bot.Telegram.Sent);
        Assert.Contains("<b>1 iş</b> tamamlandı", summary.Text);
        Assert.Contains("Açıq qalan: <b>", summary.Text);
        var button = Assert.Single(summary.Keyboard.Data());
        Assert.Equal($"r:{bot.TodayLocal:yyyy-MM-dd}", button);
        Assert.Equal(bot.TodayLocal, (await StateAsync()).LastEveningSummaryOn);

        // Nothing moves by itself; the button does it.
        Assert.Equal(BotApp.Local(bot.TodayLocal, 18), (await api.GetAsync<TaskDto>($"/api/tasks/{open.Id}")).DueAt);
        await bot.PressAsync(button);
        Assert.Equal(BotApp.Local(bot.TodayLocal.AddDays(1), 18), (await api.GetAsync<TaskDto>($"/api/tasks/{open.Id}")).DueAt);
        Assert.Contains("sabaha keçirildi", Assert.Single(bot.Telegram.Edits).Text);
    }

    [Fact]
    public async Task Pressed_after_midnight_the_button_moves_its_own_days_leftovers_to_today()
    {
        bot.MoveToNextDayAt(10, 0);
        var day = bot.TodayLocal; // the summary's day D
        var api = await bot.ApiAsync();
        var evening = await api.PostAsync<TaskDto>("/api/tasks", new { title = "D axşamı", dueAt = BotApp.Local(day, 18) });
        var overdue = await api.PostAsync<TaskDto>("/api/tasks", new { title = "D-2 səhəri", dueAt = BotApp.Local(day.AddDays(-2), 10) });
        var untimed = await api.PostAsync<TaskDto>("/api/tasks", new { title = "D saatsız", dueAt = BotApp.Local(day, 23, 59) });
        var nextDay = await api.PostAsync<TaskDto>("/api/tasks", new { title = "D+1 işi", dueAt = BotApp.Local(day.AddDays(1), 9) });

        bot.MoveToNextDayAt(0, 30); // D+1, 00:30
        bot.Telegram.Clear();
        await bot.PressAsync($"r:{day:yyyy-MM-dd}");

        Task<DateTime?> Due(TaskDto t) => api.GetAsync<TaskDto>($"/api/tasks/{t.Id}").ContinueWith(r => r.Result.DueAt);
        Assert.Equal(BotApp.Local(day.AddDays(1), 18), await Due(evening));     // D+1, not D+2
        Assert.Equal(BotApp.Local(day.AddDays(1), 10), await Due(overdue));     // same clock time
        Assert.Equal(BotApp.Local(day.AddDays(1), 23, 59), await Due(untimed));
        Assert.Equal(BotApp.Local(day.AddDays(1), 9), await Due(nextDay));      // not D's: untouched

        Assert.Contains("bu günə keçirildi", Assert.Single(bot.Telegram.Edits).Text);
    }

    [Fact]
    public async Task The_old_r_today_button_means_the_day_it_is_pressed()
    {
        bot.MoveToNextDayAt(21, 30);
        var api = await bot.ApiAsync();
        var open = await api.PostAsync<TaskDto>("/api/tasks", new { title = "Köhnə düymə", dueAt = BotApp.Local(bot.TodayLocal, 20) });
        bot.Telegram.Clear();

        await bot.PressAsync("r:today");

        Assert.Equal(BotApp.Local(bot.TodayLocal.AddDays(1), 20), (await api.GetAsync<TaskDto>($"/api/tasks/{open.Id}")).DueAt);
        Assert.Contains("sabaha keçirildi", Assert.Single(bot.Telegram.Edits).Text);
    }

    [Fact]
    public async Task A_broken_day_in_the_button_changes_nothing()
    {
        bot.MoveToNextDayAt(22, 0);
        bot.Telegram.Clear();

        await bot.PressAsync("r:2026-13-45");

        Assert.Equal("Bu düymə artıq işləmir.", Assert.Single(bot.Telegram.Answers).Text);
        Assert.Empty(bot.Telegram.Edits);
    }

    [Fact]
    public void The_next_send_time_is_0830_or_2100_local()
    {
        var scheduler = NewScheduler();
        var day = new DateOnly(2026, 12, 21);

        Assert.Equal((BotApp.Local(day, 8, 30), BotMessageKind.MorningBrief), scheduler.NextSlotAfter(BotApp.Local(day, 3)));
        Assert.Equal((BotApp.Local(day, 21), BotMessageKind.EveningSummary), scheduler.NextSlotAfter(BotApp.Local(day, 8, 30)));
        Assert.Equal((BotApp.Local(day.AddDays(1), 8, 30), BotMessageKind.MorningBrief), scheduler.NextSlotAfter(BotApp.Local(day, 22)));
    }
}
