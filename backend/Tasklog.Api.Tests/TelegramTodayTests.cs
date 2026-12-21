using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>
/// /bugun and /indi. Own database; each test starts from no tasks.
/// The fixture clock is 13:00 in Baku.
/// </summary>
public sealed class TelegramTodayTests(BotApp bot) : IClassFixture<BotApp>
{
    private sealed record Day(TaskDto OverdueYesterday, TaskDto OverdueMorning, TaskDto HighAt15, TaskDto LowAt15, TaskDto Tonight);

    private async Task<TaskDto> Create(string title, DateTime? dueAt, string priority = "Medium") =>
        await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks", new { title, dueAt, priority });

    private async Task<Day> ArrangeAsync()
    {
        var api = await bot.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");

        var today = bot.TodayLocal;
        var day = new Day(
            OverdueYesterday: await Create("Dünənki", BotApp.Local(today.AddDays(-1), 18)),
            OverdueMorning: await Create("Səhərki", BotApp.Local(today, 10), "Low"),
            HighAt15: await Create("Vacib görüş", BotApp.Local(today, 15), "High"),
            LowAt15: await Create("Kiçik iş", BotApp.Local(today, 15), "Low"),
            Tonight: await Create("Axşama qədər", BotApp.Local(today, 23, 59)));

        // Not today: left out.
        await Create("Sabahkı", BotApp.Local(today.AddDays(1), 9));
        await Create("Tarixsiz", null);

        bot.Telegram.Clear();
        return day;
    }

    [Fact]
    public async Task Bugun_lists_overdue_first_then_by_time_then_by_priority()
    {
        var d = await ArrangeAsync();

        await bot.SayAsync("/bugun");

        var reply = Assert.Single(bot.Telegram.Sent);
        Assert.Contains("Bu gün: 5 iş", reply.Text);
        Assert.Contains("(2 gecikən)", reply.Text);
        Assert.DoesNotContain("Sabahkı", reply.Text);
        Assert.DoesNotContain("Tarixsiz", reply.Text);

        Assert.Equal(
            new[] { d.OverdueYesterday, d.OverdueMorning, d.HighAt15, d.LowAt15, d.Tonight }.Select(t => $"dl:{t.Id}"),
            reply.Keyboard.Data());
        Assert.StartsWith("✅ ", reply.Keyboard!.Rows[0][0].Text);
    }

    [Fact]
    public async Task Bugun_shows_at_most_ten_buttons()
    {
        await ArrangeAsync();
        for (var i = 1; i <= 7; i++) await Create($"Əlavə {i}", BotApp.Local(bot.TodayLocal, 20));
        bot.Telegram.Clear();

        await bot.SayAsync("/bugun");

        var reply = Assert.Single(bot.Telegram.Sent);
        Assert.Equal(10, reply.Keyboard.Data().Count);
        Assert.Contains("+2 daha", reply.Text);
    }

    [Fact]
    public async Task Indi_picks_the_first_overdue_then_the_earliest_with_the_higher_priority()
    {
        var d = await ArrangeAsync();
        var api = await bot.ApiAsync();

        await bot.SayAsync("/indi");
        Assert.Equal([$"d:{d.OverdueYesterday.Id}", $"t:{d.OverdueYesterday.Id}"], bot.Telegram.Sent[^1].Keyboard.Data());

        await api.PostAsync<CompleteTaskResponse>($"/api/tasks/{d.OverdueYesterday.Id}/complete");
        await api.PostAsync<CompleteTaskResponse>($"/api/tasks/{d.OverdueMorning.Id}/complete");
        await bot.SayAsync("/indi");
        Assert.Equal([$"d:{d.HighAt15.Id}", $"t:{d.HighAt15.Id}"], bot.Telegram.Sent[^1].Keyboard.Data());

        foreach (var t in new[] { d.HighAt15, d.LowAt15, d.Tonight })
            await api.PostAsync<CompleteTaskResponse>($"/api/tasks/{t.Id}/complete");
        await bot.SayAsync("/indi");
        Assert.Equal(BotTexts.NothingOpenToday, bot.Telegram.Sent[^1].Text);
        Assert.Null(bot.Telegram.Sent[^1].Keyboard);
    }

    [Fact]
    public async Task A_tick_in_the_list_completes_and_redraws_the_list()
    {
        var d = await ArrangeAsync();

        await bot.PressAsync($"dl:{d.HighAt15.Id}");

        var edit = Assert.Single(bot.Telegram.Edits);
        Assert.Contains("Tamamlandı: <b>Vacib görüş</b>", edit.Text);
        Assert.Contains("Bu gün: 4 iş", edit.Text);
        Assert.DoesNotContain($"dl:{d.HighAt15.Id}", edit.Keyboard.Data());
        Assert.Equal(4, edit.Keyboard.Data().Count);
    }
}
