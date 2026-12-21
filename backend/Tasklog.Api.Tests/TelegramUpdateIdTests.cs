using Microsoft.EntityFrameworkCore;

namespace Tasklog.Api.Tests;

/// <summary>
/// Which update ids count as repeats. Telegram's ids grow, except after a week
/// without updates, when the next one is picked at random (possibly smaller).
/// Own database and clock: these tests move the clock days ahead.
/// </summary>
public sealed class TelegramUpdateIdTests(BotApp bot) : IClassFixture<BotApp>
{
    private Task<bool> TaskExistsAsync(string title) => bot.DbAsync(db => db.Tasks.AnyAsync(t => t.Title == title));

    private async Task SendAsync(long updateId, string text) =>
        Assert.Equal(System.Net.HttpStatusCode.OK, (await bot.PostUpdateAsync(BotApp.Message(updateId, text))).StatusCode);

    [Fact]
    public async Task After_8_days_of_silence_a_smaller_id_is_handled()
    {
        var id = bot.NextUpdateId();
        await SendAsync(id, "Məzuniyyətdən əvvəl");

        bot.Clock.Advance(TimeSpan.FromDays(8));
        await SendAsync(id - 900, "Məzuniyyətdən sonra");

        Assert.True(await TaskExistsAsync("Məzuniyyətdən sonra"));
        var state = await bot.DbAsync(db => db.BotStates.AsNoTracking().SingleAsync());
        Assert.Equal(id - 900, state.LastUpdateId);
        Assert.Equal(bot.NowUtc, state.LastUpdateAt);
    }

    [Fact]
    public async Task One_day_later_a_smaller_id_is_still_a_repeat()
    {
        var id = bot.NextUpdateId();
        await SendAsync(id, "Bir gün əvvəl");

        bot.Clock.Advance(TimeSpan.FromDays(1));
        await SendAsync(id - 500, "Köhnə nüsxə");

        Assert.False(await TaskExistsAsync("Köhnə nüsxə"));
    }

    [Fact]
    public async Task The_same_id_twice_is_handled_once()
    {
        var id = bot.NextUpdateId();
        await SendAsync(id, "Bir dəfə");
        await SendAsync(id, "Bir dəfə");

        Assert.Equal(1, await bot.DbAsync(db => db.Tasks.CountAsync(t => t.Title == "Bir dəfə")));
    }
}
