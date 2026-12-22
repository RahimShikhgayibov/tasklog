using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>
/// The day plan through the bot: /plan, the morning brief, /indi, the kind
/// button and clearing a task's block. Every test starts on a later day with
/// no tasks (the fake clock never goes back).
/// </summary>
public sealed class TelegramPlanTests(BotApp bot) : IClassFixture<BotApp>
{
    private DateTime Today(int hour, int minute = 0) => BotApp.Local(bot.TodayLocal, hour, minute);

    private async Task NewDayAsync(int hour, int minute = 0)
    {
        var api = await bot.ApiAsync();
        foreach (var t in await api.GetAsync<List<TaskDto>>("/api/tasks?status=all"))
            await api.DeleteAsync($"/api/tasks/{t.Id}");
        bot.MoveToNextDayAt(hour, minute);
        bot.Telegram.Clear();
    }

    private async Task<TaskDto> Create(string title, string kind = "Quick", string priority = "Medium", DateTime? dueAt = null) =>
        await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks",
            new { title, kind, priority, dueAt = dueAt ?? Today(23, 59) });

    private Task<TaskItem> Load(Guid id) => bot.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id));

    [Fact]
    public async Task Plan_command_places_the_day_and_shows_it()
    {
        await NewDayAsync(9, 0);
        var report = await Create("Hesabat hazırla", "Deep", "High");
        var review = await Create("Kod review", "Deep");
        var extra = await Create("Üçüncü dərin iş", "Deep", "Low");
        var bank = await Create("Banka zəng");

        await bot.SayAsync("/plan");

        var text = Assert.Single(bot.Telegram.Sent).Text!;
        Assert.Contains("Bu günün planı", text);
        Assert.Contains("10:00–11:30 🎯 Hesabat hazırla", text);
        Assert.Contains("11:45–13:15 🎯 Kod review", text);
        Assert.Contains("15:00–15:30 ⚡ Banka zəng", text);
        Assert.Contains("+1 iş vaxtsız qaldı: limit", text);
        Assert.DoesNotContain("Üçüncü dərin iş", text);

        var stored = await Load(report.Id);
        Assert.Equal(Today(10), stored.PlannedStart);
        Assert.Equal(Today(11, 30), stored.PlannedEnd);
        Assert.Null((await Load(extra.Id)).PlannedStart);

        // Bookkeeping: no history line, and the task does not count as edited.
        Assert.Equal(report.UpdatedAt, stored.UpdatedAt);
        var history = await (await bot.ApiAsync()).GetAsync<ActivityPageDto>($"/api/activity?taskId={report.Id}");
        Assert.Equal(ActivityAction.Created, Assert.Single(history.Items).Action);

        // The web app sees the block too.
        var dto = await (await bot.ApiAsync()).GetAsync<TaskDto>($"/api/tasks/{review.Id}");
        Assert.Equal(Today(11, 45), dto.PlannedStart);
        Assert.NotNull((await Load(bank.Id)).PlannedStart);
    }

    [Fact]
    public async Task Plan_again_keeps_the_blocks_that_are_still_valid()
    {
        await NewDayAsync(9, 0);
        var low = await Create("Az vacib fokus", "Deep", "Low");
        await bot.SayAsync("/plan");
        Assert.Equal(Today(10), (await Load(low.Id)).PlannedStart);

        var urgent = await Create("Təcili fokus", "Deep", "High");
        await bot.SayAsync("/plan");

        Assert.Equal(Today(10), (await Load(low.Id)).PlannedStart);
        Assert.Equal(Today(11, 45), (await Load(urgent.Id)).PlannedStart);
    }

    [Fact]
    public async Task The_morning_brief_plans_the_day_first_and_shows_the_plan()
    {
        await NewDayAsync(8, 40);
        await bot.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, BotApp.ChatId)));
        var task = await Create("Hesabat hazırla", "Deep");
        bot.Telegram.Clear();

        var scheduler = new BotScheduler(
            bot.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            bot.Factory.Services.GetRequiredService<TelegramSettings>(),
            bot.Clock,
            NullLogger<BotScheduler>.Instance);
        await scheduler.CatchUpAsync(CancellationToken.None);

        var brief = Assert.Single(bot.Telegram.Sent).Text!;
        Assert.Contains("Sabahın xeyir", brief);
        Assert.Contains("Bu günün planı", brief);
        Assert.Contains("10:00–11:30 🎯 Hesabat hazırla", brief);
        Assert.Equal(Today(10), (await Load(task.Id)).PlannedStart);
    }

    [Fact]
    public async Task Indi_shows_the_running_block_then_the_next_one()
    {
        await NewDayAsync(9, 0);
        var deep = await Create("Hesabat hazırla", "Deep");
        var quick = await Create("Banka zəng");
        await bot.SayAsync("/plan");

        bot.Clock.SetUtcNow(Today(10, 15));
        await bot.SayAsync("/indi");
        var now = bot.Telegram.Sent[^1];
        Assert.Contains("İndi: 10:00–11:30 🎯", now.Text);
        Assert.Contains("Hesabat hazırla", now.Text);
        Assert.Equal([$"d:{deep.Id}", $"t:{deep.Id}"], now.Keyboard.Data());

        bot.Clock.SetUtcNow(Today(12, 0));
        await bot.SayAsync("/indi");
        var next = bot.Telegram.Sent[^1];
        Assert.Contains("Növbəti: 15:00–15:30 ⚡", next.Text);
        Assert.Contains("Banka zəng", next.Text);
        Assert.Equal([$"d:{quick.Id}", $"t:{quick.Id}"], next.Keyboard.Data());
    }

    [Fact]
    public async Task Kind_button_switches_the_kind_and_redraws_the_message()
    {
        await NewDayAsync(9, 0);

        await bot.SayAsync("Kod yaz");
        var created = Assert.Single(bot.Telegram.Sent);
        Assert.Contains("⚡ · ~30 dəq", created.Text);
        var task = await bot.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Title == "Kod yaz"));
        var button = created.Keyboard!.Rows.SelectMany(r => r).Single(b => b.CallbackData == $"k:{task.Id}");
        Assert.Equal("🎯 Dərin", button.Text);

        await bot.PressAsync($"k:{task.Id}");

        Assert.Equal(TaskKind.Deep, (await Load(task.Id)).Kind);
        var edit = Assert.Single(bot.Telegram.Edits);
        Assert.Contains("🎯 · ~90 dəq", edit.Text);
        Assert.Equal("⚡ Vacib", edit.Keyboard!.Rows.SelectMany(r => r).Single(b => b.CallbackData == $"k:{task.Id}").Text);
        Assert.Equal("🎯 Dərin fokus", bot.Telegram.Answers[^1].Text);

        var history = await (await bot.ApiAsync()).GetAsync<ActivityPageDto>($"/api/activity?taskId={task.Id}");
        Assert.Contains(new FieldChange("Kind", "Quick", "Deep"), history.Items[0].Changes);

        await bot.PressAsync($"k:{task.Id}");
        Assert.Equal(TaskKind.Quick, (await Load(task.Id)).Kind);
    }

    [Fact]
    public async Task Quick_add_tokens_work_in_the_bot()
    {
        await NewDayAsync(9, 0);

        await bot.SayAsync("Hesabat yaz ~dərin ~2saat");

        var task = await bot.DbAsync(db => db.Tasks.AsNoTracking().SingleAsync(t => t.Title == "Hesabat yaz"));
        Assert.Equal(TaskKind.Deep, task.Kind);
        Assert.Equal(120, task.EstimateMinutes);
        Assert.Contains("🎯 · ~120 dəq", Assert.Single(bot.Telegram.Sent).Text);
    }

    [Fact]
    public async Task Done_keeps_the_block_and_tomorrow_and_move_rest_clear_only_that_tasks_block()
    {
        await NewDayAsync(9, 0);
        var a = await Create("Birinci");
        var b = await Create("İkinci");
        var c = await Create("Üçüncü");
        await bot.SayAsync("/plan");
        foreach (var t in new[] { a, b, c }) Assert.NotNull((await Load(t.Id)).PlannedStart);

        await bot.PressAsync($"d:{a.Id}");
        Assert.NotNull((await Load(a.Id)).PlannedStart);
        Assert.NotNull((await Load(b.Id)).PlannedStart);
        Assert.NotNull((await Load(c.Id)).PlannedStart);

        await bot.PressAsync($"t:{b.Id}");
        Assert.Null((await Load(b.Id)).PlannedStart);
        Assert.Null((await Load(b.Id)).PlannedEnd);
        Assert.NotNull((await Load(c.Id)).PlannedStart);

        await bot.PressAsync($"r:{bot.TodayLocal:yyyy-MM-dd}");
        Assert.Null((await Load(c.Id)).PlannedStart);
        Assert.NotNull((await Load(a.Id)).PlannedStart); // the finished one stays today's
    }

    [Fact]
    public void Start_text_mentions_the_plan_and_the_new_tokens()
    {
        Assert.Contains("/plan", BotTexts.Welcome);
        Assert.Contains("~dərin", BotTexts.Welcome);
        Assert.Contains("~45dəq", BotTexts.Welcome);
    }
}
