using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Tests;

/// <summary>The real TelegramClient against a fake HTTP handler: what goes over the wire.</summary>
public sealed class TelegramClientTests
{
    private sealed class Recorder(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static TelegramSettings Settings(Dictionary<string, string?> values) =>
        TelegramSettings.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    private static readonly TelegramSettings Valid = Settings(new()
    {
        ["Telegram:BotToken"] = BotApp.Token,
        ["Telegram:AllowedUserId"] = "42",
        ["Telegram:WebhookSecret"] = "abc_DEF-123",
        ["Telegram:PublicUrl"] = "https://tasklog.test/"
    });

    private static TelegramClient Client(Recorder handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(TelegramClient.BaseAddress) }, Valid);

    [Fact]
    public async Task SendMessage_posts_snake_case_json_to_the_bot_url()
    {
        var handler = new Recorder(HttpStatusCode.OK, """{"ok":true,"result":{}}""");

        await Client(handler).SendMessageAsync(42, "<b>Salam</b>",
            InlineKeyboard.Row(new InlineButton("✅ Bitdi", "d:1")), CancellationToken.None);

        Assert.Equal($"https://api.telegram.org/bot{BotApp.Token}/sendMessage", handler.Request!.RequestUri!.ToString());
        using var json = JsonDocument.Parse(handler.RequestBody!);
        var root = json.RootElement;
        Assert.Equal(42, root.GetProperty("chat_id").GetInt64());
        Assert.Equal("<b>Salam</b>", root.GetProperty("text").GetString());
        Assert.Equal("HTML", root.GetProperty("parse_mode").GetString());
        var button = root.GetProperty("reply_markup").GetProperty("inline_keyboard")[0][0];
        Assert.Equal("d:1", button.GetProperty("callback_data").GetString());
    }

    [Fact]
    public async Task SetWebhook_sends_the_secret_and_one_connection()
    {
        var handler = new Recorder(HttpStatusCode.OK, """{"ok":true,"result":true}""");

        await Client(handler).SetWebhookAsync(Valid.WebhookUrl, Valid.WebhookSecret, TelegramStartup.AllowedUpdates, CancellationToken.None);

        using var json = JsonDocument.Parse(handler.RequestBody!);
        var root = json.RootElement;
        Assert.Equal("https://tasklog.test/api/telegram/webhook", root.GetProperty("url").GetString());
        Assert.Equal("abc_DEF-123", root.GetProperty("secret_token").GetString());
        Assert.Equal(1, root.GetProperty("max_connections").GetInt32());
        Assert.Equal(2, root.GetProperty("allowed_updates").GetArrayLength());
    }

    [Fact]
    public async Task An_error_carries_telegrams_description_but_never_the_token()
    {
        var handler = new Recorder(HttpStatusCode.BadRequest,
            """{"ok":false,"error_code":400,"description":"Bad Request: message is not modified"}""");

        var ex = await Assert.ThrowsAsync<TelegramApiException>(() =>
            Client(handler).EditMessageTextAsync(42, 7, "x", null, CancellationToken.None));

        Assert.True(ex.IsMessageNotModified);
        Assert.DoesNotContain(BotApp.Token, ex.ToString());
    }

    [Theory]
    [InlineData(null, "42", "s", "https://a.test", true)]          // no token: off, and no problem reported
    [InlineData("t", "42", "ok_secret-1", "https://a.test", false)] // all good
    [InlineData("t", "", "ok_secret-1", "https://a.test", true)]    // no user id
    [InlineData("t", "42", "bad secret!", "https://a.test", true)]  // secret with forbidden characters
    [InlineData("t", "42", "ok_secret-1", "http://a.test", true)]   // Telegram needs https
    public void A_token_alone_is_not_enough(string? token, string userId, string secret, string url, bool off)
    {
        var s = Settings(new()
        {
            ["Telegram:BotToken"] = token,
            ["Telegram:AllowedUserId"] = userId,
            ["Telegram:WebhookSecret"] = secret,
            ["Telegram:PublicUrl"] = url
        });

        Assert.Equal(!off, s.IsEnabled);
        Assert.Equal(token is not null && off, s.Problems.Count > 0);
        Assert.All(s.Problems, p => Assert.DoesNotContain(secret, p));
    }

    [Fact]
    public void Webhook_secret_check_is_exact()
    {
        Assert.True(TelegramWebhook.SecretMatches("abc", "abc"));
        Assert.False(TelegramWebhook.SecretMatches("abd", "abc"));
        Assert.False(TelegramWebhook.SecretMatches("", "abc"));
        Assert.False(TelegramWebhook.SecretMatches("abc ", "abc"));
    }
}
