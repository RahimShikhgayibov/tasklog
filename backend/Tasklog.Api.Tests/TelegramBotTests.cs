using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Activity;
using Tasklog.Api.Features.Tasks;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>Bot switched off (no token): the app behaves exactly as before.</summary>
public sealed class TelegramOffTests(TasklogApp app) : IClassFixture<TasklogApp>
{
    [Fact]
    public async Task Without_a_token_the_webhook_does_not_exist()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, TelegramWebhook.Path)
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        request.Headers.Add(TelegramWebhook.SecretHeader, "anything");

        var response = await app.Anonymous().SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(app.Services.GetRequiredService<TelegramSettings>().IsEnabled);
    }
}

public sealed class TelegramBotTests(BotApp bot) : IClassFixture<BotApp>
{
    private async Task<int> TaskCountAsync() => await bot.DbAsync(db => db.Tasks.CountAsync());

    private async Task<TaskDto> CreateViaApiAsync(object body) =>
        await (await bot.ApiAsync()).PostAsync<TaskDto>("/api/tasks", body);

    // ------------------------------------------------------------ the door

    [Fact]
    public async Task Missing_or_wrong_secret_is_401()
    {
        var update = BotApp.Message(bot.NextUpdateId(), "Gizli tapşırıq");

        Assert.Equal(HttpStatusCode.Unauthorized, (await bot.PostUpdateAsync(update, secret: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bot.PostUpdateAsync(update, secret: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bot.PostUpdateAsync(update, secret: BotApp.Secret + "x")).StatusCode);

        Assert.False(await bot.DbAsync(db => db.Tasks.AnyAsync(t => t.Title == "Gizli tapşırıq")));
    }

    [Fact]
    public async Task Another_user_gets_200_and_nothing_else()
    {
        bot.Telegram.Clear();
        var before = await TaskCountAsync();

        var response = await bot.PostUpdateAsync(BotApp.Message(bot.NextUpdateId(), "Yad adam", userId: 999));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(before, await TaskCountAsync());
        Assert.Empty(bot.Telegram.Calls);
    }

    [Fact]
    public async Task The_webhook_is_registered_at_startup()
    {
        await bot.Telegram.WaitUntilAsync(t => t.Webhooks.Count > 0);

        var (url, secret, allowed) = bot.Telegram.Webhooks[0];
        Assert.Equal("https://tasklog.test/api/telegram/webhook", url);
        Assert.Equal(BotApp.Secret, secret);
        Assert.Equal(["message", "callback_query"], allowed);
    }

    // ------------------------------------------------------------ messages

    [Fact]
    public async Task Start_links_the_chat()
    {
        bot.Telegram.Clear();

        await bot.SayAsync("/start");

        var state = await bot.DbAsync(db => db.BotStates.SingleAsync());
        Assert.Equal(BotApp.ChatId, state.LinkedChatId);
        var reply = Assert.Single(bot.Telegram.Sent);
        Assert.Contains("/bugun", reply.Text);
    }

    [Fact]
    public async Task Each_line_becomes_a_task_with_its_own_reply_and_buttons()
    {
        bot.Telegram.Clear();

        await bot.SayAsync("Hesabat hazırla sabah 15:00 !yüksək @iş #hesabat\n\n  Kitab oxu  ");

        var tasks = await bot.DbAsync(db => db.Tasks.AsNoTracking()
            .Where(t => t.Title == "Hesabat hazırla" || t.Title == "Kitab oxu").ToListAsync());
        Assert.Equal(2, tasks.Count);

        var report = tasks.Single(t => t.Title == "Hesabat hazırla");
        Assert.Equal(Priority.High, report.Priority);
        Assert.Equal(BotApp.Local(bot.TodayLocal.AddDays(1), 15), report.DueAt);
        Assert.Equal(["hesabat"], report.Tags);
        var work = await bot.DbAsync(db => db.Categories.SingleAsync(c => c.Name == "İş"));
        Assert.Equal(work.Id, report.CategoryId);

        var book = tasks.Single(t => t.Title == "Kitab oxu");
        Assert.Null(book.DueAt);
        Assert.Equal(Priority.Medium, book.Priority);

        Assert.Equal(2, bot.Telegram.Sent.Count);
        var first = bot.Telegram.Sent[0];
        Assert.Equal(BotApp.ChatId, first.ChatId);
        Assert.Contains("<b>Hesabat hazırla</b>", first.Text);
        Assert.Contains("Sabah 15:00", first.Text);
        Assert.Contains("İş", first.Text);
        Assert.Equal([$"d:{report.Id}", $"t:{report.Id}", $"u:{report.Id}", $"k:{report.Id}"], first.Keyboard.Data());
        Assert.Equal([$"d:{book.Id}", $"t:{book.Id}", $"u:{book.Id}", $"k:{book.Id}"], bot.Telegram.Sent[1].Keyboard.Data());

        // The task looks the same in the history as one made in the web app.
        var history = await (await bot.ApiAsync()).GetAsync<ActivityPageDto>($"/api/activity?taskId={report.Id}");
        Assert.Equal(ActivityAction.Created, Assert.Single(history.Items).Action);
    }

    [Fact]
    public async Task A_resent_update_is_handled_once()
    {
        bot.Telegram.Clear();
        var update = BotApp.Message(bot.NextUpdateId(), "Təkrar göndərilən");

        Assert.Equal(HttpStatusCode.OK, (await bot.PostUpdateAsync(update)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bot.PostUpdateAsync(update)).StatusCode);

        Assert.Equal(1, await bot.DbAsync(db => db.Tasks.CountAsync(t => t.Title == "Təkrar göndərilən")));
        Assert.Single(bot.Telegram.Sent);
    }

    [Fact]
    public async Task More_than_20_lines_create_nothing()
    {
        bot.Telegram.Clear();
        var before = await TaskCountAsync();

        await bot.SayAsync(string.Join('\n', Enumerable.Range(1, 21).Select(i => $"Sətir {i}")));

        Assert.Equal(before, await TaskCountAsync());
        Assert.Contains("20", Assert.Single(bot.Telegram.Sent).Text);
    }

    [Fact]
    public async Task Task_titles_are_html_escaped()
    {
        bot.Telegram.Clear();

        await bot.SayAsync("<b>Qalın</b> & yox");

        var reply = Assert.Single(bot.Telegram.Sent);
        Assert.Contains("&lt;b&gt;Qalın&lt;/b&gt; &amp; yox", reply.Text);
        Assert.True(await bot.DbAsync(db => db.Tasks.AnyAsync(t => t.Title == "<b>Qalın</b> & yox")));
    }

    [Fact]
    public async Task A_line_without_a_title_is_reported_not_created()
    {
        bot.Telegram.Clear();
        var before = await TaskCountAsync();

        await bot.SayAsync("sabah 10:00");

        Assert.Equal(before, await TaskCountAsync());
        Assert.Contains("Yaradılmadı", Assert.Single(bot.Telegram.Sent).Text);
    }

    // ------------------------------------------------------------ buttons

    [Fact]
    public async Task Done_completes_and_a_recurring_task_gets_its_next_occurrence()
    {
        var task = await CreateViaApiAsync(new
        {
            title = "Hər gün idman",
            recurrence = "Daily",
            dueAt = BotApp.Local(bot.TodayLocal, 18)
        });
        bot.Telegram.Clear();

        await bot.PressAsync($"d:{task.Id}");

        var all = await bot.DbAsync(db => db.Tasks.AsNoTracking().Where(t => t.SeriesId == task.SeriesId).ToListAsync());
        Assert.True(all.Single(t => t.Id == task.Id).IsCompleted);
        var next = all.Single(t => t.Id != task.Id);
        Assert.False(next.IsCompleted);
        Assert.Equal(BotApp.Local(bot.TodayLocal.AddDays(1), 18), next.DueAt);

        var answer = Assert.Single(bot.Telegram.Answers);
        Assert.StartsWith("cb-", answer.CallbackId);
        var edit = Assert.Single(bot.Telegram.Edits);
        Assert.Equal(77, edit.MessageId);
        Assert.Contains("Tamamlandı", edit.Text);
        Assert.Contains("Növbəti", edit.Text);
        Assert.Null(edit.Keyboard);
    }

    [Fact]
    public async Task Tomorrow_keeps_the_time_or_uses_2359()
    {
        var timed = await CreateViaApiAsync(new { title = "Saatlı", dueAt = BotApp.Local(bot.TodayLocal, 10, 15) });
        var untimed = await CreateViaApiAsync(new { title = "Saatsız" });
        var endOfDay = await CreateViaApiAsync(new { title = "Günün sonu", dueAt = BotApp.Local(bot.TodayLocal, 23, 59) });
        bot.Telegram.Clear();

        await bot.PressAsync($"t:{timed.Id}");
        await bot.PressAsync($"t:{untimed.Id}");
        await bot.PressAsync($"t:{endOfDay.Id}");

        var tomorrow = bot.TodayLocal.AddDays(1);
        var due = await bot.DbAsync(db => db.Tasks.AsNoTracking()
            .Where(t => t.Id == timed.Id || t.Id == untimed.Id || t.Id == endOfDay.Id)
            .ToDictionaryAsync(t => t.Id, t => t.DueAt));
        Assert.Equal(BotApp.Local(tomorrow, 10, 15), due[timed.Id]);
        Assert.Equal(BotApp.Local(tomorrow, 23, 59), due[untimed.Id]);
        Assert.Equal(BotApp.Local(tomorrow, 23, 59), due[endOfDay.Id]);

        Assert.Equal(3, bot.Telegram.Answers.Count);
        Assert.All(bot.Telegram.Edits, e => Assert.Contains("Sabaha keçdi", e.Text));
    }

    [Fact]
    public async Task Undo_deletes_and_the_history_keeps_it()
    {
        bot.Telegram.Clear();
        await bot.SayAsync("Səhv yazdım");
        var id = await bot.DbAsync(db => db.Tasks.Where(t => t.Title == "Səhv yazdım").Select(t => t.Id).SingleAsync());

        await bot.PressAsync($"u:{id}");

        Assert.False(await bot.DbAsync(db => db.Tasks.AnyAsync(t => t.Id == id)));
        var history = await (await bot.ApiAsync()).GetAsync<ActivityPageDto>($"/api/activity?taskId={id}");
        Assert.Equal([ActivityAction.Deleted, ActivityAction.Created], history.Items.Select(e => e.Action).ToArray());
        Assert.Contains("Geri alındı", Assert.Single(bot.Telegram.Edits).Text);
    }

    [Fact]
    public async Task A_button_for_a_deleted_task_explains_instead_of_failing()
    {
        bot.Telegram.Clear();

        await bot.PressAsync($"d:{Guid.NewGuid()}");
        await bot.PressAsync($"t:{Guid.NewGuid()}");
        await bot.PressAsync("x:nonsense");

        Assert.Equal(3, bot.Telegram.Answers.Count);
        Assert.All(bot.Telegram.Edits, e => Assert.Contains("artıq yoxdur", e.Text));
        Assert.Equal(2, bot.Telegram.Edits.Count); // the unknown button changes no message
    }
}
