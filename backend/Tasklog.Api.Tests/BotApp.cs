using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>
/// The real app (own throw-away database, like <see cref="TasklogApp"/>) with
/// the Telegram bot switched on and Telegram itself replaced by
/// <see cref="FakeTelegramClient"/>. The scheduler is not started here: it
/// would react to the shared fake clock; <see cref="BotSchedulerTests"/>
/// drives its own instance instead.
/// </summary>
public class BotApp : IAsyncLifetime
{
    public const long UserId = 5_550_001;
    public const long ChatId = 5_550_001; // a private chat's id is the user's id
    public const string Secret = "test_Secret-123";
    public const string Token = "123456:TEST-token";

    private long _updateId = 1000;

    public TasklogApp Base { get; } = new();
    public FakeTelegramClient Telegram { get; } = new();

    /// <summary>Every SQL command the app sends (see <see cref="SqlLog"/>).</summary>
    public SqlLog Sql { get; } = new();
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    /// <summary>13:00 in Baku today when the fixture starts (see <see cref="TasklogApp"/>).</summary>
    public FakeTimeProvider Clock => Base.Clock;

    public static TimeZoneInfo Tz { get; } = TimeZoneInfo.FindSystemTimeZoneById(TasklogApp.TimeZone);

    /// <summary>Extra settings for a subclass (e.g. Google Calendar).</summary>
    protected virtual IEnumerable<KeyValuePair<string, string?>> ExtraConfiguration => [];

    /// <summary>Extra service overrides for a subclass.</summary>
    protected virtual void ConfigureExtraServices(IServiceCollection services) { }

    public Task InitializeAsync()
    {
        Factory = Base.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telegram:BotToken"] = Token,
                ["Telegram:AllowedUserId"] = UserId.ToString(),
                ["Telegram:WebhookSecret"] = Secret,
                ["Telegram:PublicUrl"] = "https://tasklog.test",
                ["Telegram:TimeZone"] = TasklogApp.TimeZone
            }.Concat(ExtraConfiguration)));

            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<ITelegramClient>();
                s.AddSingleton<ITelegramClient>(Telegram);
                s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(Sql)); // added to the app's own interceptors

                foreach (var d in s.Where(d => d.ServiceType == typeof(IHostedService) &&
                                               d.ImplementationType == typeof(BotScheduler)).ToList())
                    s.Remove(d);

                ConfigureExtraServices(s);
            });
        });

        _ = Factory.Server; // start the app (runs the migrations)
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        try
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }
        catch
        {
            // Best effort, as in TasklogApp.
        }

        await Factory.DisposeAsync();
        await Base.DisposeAsync(); // never started, so this does not touch the database
    }

    // ------------------------------------------------------------ talking to the webhook

    public long NextUpdateId() => Interlocked.Increment(ref _updateId);

    public static object Message(long updateId, string text, long userId = UserId) => new
    {
        update_id = updateId,
        message = new
        {
            message_id = updateId,
            from = new { id = userId },
            chat = new { id = userId },
            text
        }
    };

    public static object Button(long updateId, string data, long messageId = 77, long userId = UserId) => new
    {
        update_id = updateId,
        callback_query = new
        {
            id = $"cb-{updateId}",
            from = new { id = userId },
            message = new { message_id = messageId, chat = new { id = userId }, text = "…" },
            data
        }
    };

    public async Task<HttpResponseMessage> PostUpdateAsync(object update, string? secret = Secret)
    {
        var client = Factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, TelegramWebhook.Path) { Content = JsonContent.Create(update) };
        if (secret is not null) request.Headers.Add(TelegramWebhook.SecretHeader, secret);
        return await client.SendAsync(request);
    }

    /// <summary>Sends a text message from the owner and expects 200.</summary>
    public async Task SayAsync(string text)
    {
        var response = await PostUpdateAsync(Message(NextUpdateId(), text));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Presses a button as the owner and expects 200.</summary>
    public async Task PressAsync(string data)
    {
        var response = await PostUpdateAsync(Button(NextUpdateId(), data));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ------------------------------------------------------------ looking at the result

    private HttpClient? _api;

    /// <summary>A logged-in API client, to check what the bot did the way the web app sees it.</summary>
    public async Task<HttpClient> ApiAsync()
    {
        if (_api is not null) return _api;
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Time-Zone", TasklogApp.TimeZone);
        var response = await client.PostAsJsonAsync("/api/auth/login", new { password = TasklogApp.Password }, TasklogApp.Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return _api = client;
    }

    public async Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task DbAsync(Func<AppDbContext, Task> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    // ------------------------------------------------------------ time

    public DateTime NowUtc => Clock.GetUtcNow().UtcDateTime;

    public DateOnly TodayLocal => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(NowUtc, Tz));

    /// <summary>UTC of a local (Baku) day and time.</summary>
    public static DateTime Local(DateOnly day, int hour, int minute = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, minute)), Tz);

    /// <summary>Moves the clock forward to <paramref name="hour"/>:<paramref name="minute"/> on a later day (never back).</summary>
    public void MoveToNextDayAt(int hour, int minute = 0) =>
        Clock.SetUtcNow(Local(TodayLocal.AddDays(1), hour, minute));
}

/// <summary>Stands in for Telegram: records every call, answers nothing.</summary>
public sealed class FakeTelegramClient : ITelegramClient
{
    public sealed record Call(
        string Method, long? ChatId = null, long? MessageId = null, string? Text = null,
        InlineKeyboard? Keyboard = null, string? CallbackId = null);

    private readonly List<Call> _calls = [];
    private readonly List<(string Url, string Secret, IReadOnlyList<string> AllowedUpdates)> _webhooks = [];

    public IReadOnlyList<Call> Calls { get { lock (_calls) return _calls.ToList(); } }

    public IReadOnlyList<Call> Sent => Calls.Where(c => c.Method == "sendMessage").ToList();
    public IReadOnlyList<Call> Edits => Calls.Where(c => c.Method == "editMessageText").ToList();
    public IReadOnlyList<Call> Answers => Calls.Where(c => c.Method == "answerCallbackQuery").ToList();

    /// <summary>setWebhook calls; kept apart so <see cref="Clear"/> does not lose the startup call.</summary>
    public IReadOnlyList<(string Url, string Secret, IReadOnlyList<string> AllowedUpdates)> Webhooks
    {
        get { lock (_webhooks) return _webhooks.ToList(); }
    }

    public void Clear()
    {
        lock (_calls) _calls.Clear();
    }

    /// <summary>For work that happens in the background (the scheduler, startup).</summary>
    public async Task WaitUntilAsync(Func<FakeTelegramClient, bool> condition, int timeoutMs = 10_000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition(this))
        {
            if (DateTime.UtcNow > until) Assert.Fail("Timed out waiting for the Telegram call.");
            await Task.Delay(20);
        }
    }

    private Task Record(Call call)
    {
        lock (_calls) _calls.Add(call);
        return Task.CompletedTask;
    }

    public Task SendMessageAsync(long chatId, string html, InlineKeyboard? keyboard, CancellationToken ct) =>
        Record(new Call("sendMessage", chatId, Text: html, Keyboard: keyboard));

    public Task EditMessageTextAsync(long chatId, long messageId, string html, InlineKeyboard? keyboard, CancellationToken ct) =>
        Record(new Call("editMessageText", chatId, messageId, html, keyboard));

    public Task AnswerCallbackQueryAsync(string callbackQueryId, string? text, CancellationToken ct) =>
        Record(new Call("answerCallbackQuery", Text: text, CallbackId: callbackQueryId));

    public Task SetWebhookAsync(string url, string secretToken, IReadOnlyList<string> allowedUpdates, CancellationToken ct)
    {
        lock (_webhooks) _webhooks.Add((url, secretToken, allowedUpdates));
        return Task.CompletedTask;
    }
}

public static class KeyboardExtensions
{
    public static IReadOnlyList<string> Data(this InlineKeyboard? keyboard) =>
        keyboard?.Rows.SelectMany(r => r).Select(b => b.CallbackData).ToList() ?? [];
}
