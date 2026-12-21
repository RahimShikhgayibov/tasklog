using System.Net.Http.Json;

namespace Tasklog.Api.Features.Telegram;

/// <summary>The four Bot API calls the app makes. Replaced by a fake in the tests.</summary>
public interface ITelegramClient
{
    /// <param name="html">Text with parse_mode HTML: escape user text with <see cref="BotTexts.Escape"/>.</param>
    Task SendMessageAsync(long chatId, string html, InlineKeyboard? keyboard, CancellationToken ct);

    /// <param name="keyboard">Null removes the buttons.</param>
    Task EditMessageTextAsync(long chatId, long messageId, string html, InlineKeyboard? keyboard, CancellationToken ct);

    /// <summary>Stops the spinner on a pressed button; <paramref name="text"/> shows as a short toast.</summary>
    Task AnswerCallbackQueryAsync(string callbackQueryId, string? text, CancellationToken ct);

    Task SetWebhookAsync(string url, string secretToken, IReadOnlyList<string> allowedUpdates, CancellationToken ct);
}

/// <summary>A refusal from the Bot API. Carries Telegram's description, never the URL (it holds the token).</summary>
public sealed class TelegramApiException(string method, int statusCode, string? description)
    : Exception($"Telegram {method} failed ({statusCode}): {description}")
{
    public string? Description { get; } = description;

    /// <summary>Editing a message to the text it already has: harmless.</summary>
    public bool IsMessageNotModified => Description?.Contains("message is not modified", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// A thin client over HttpClient, no library. The token is part of the URL
/// path (/bot&lt;token&gt;/sendMessage), which .NET's HTTP logging does not
/// hide, so this client is registered with RemoveAllLoggers() (see
/// TelegramSetup) and its errors never include the URL.
/// </summary>
public sealed class TelegramClient(HttpClient http, TelegramSettings settings) : ITelegramClient
{
    public const string BaseAddress = "https://api.telegram.org/";

    public Task SendMessageAsync(long chatId, string html, InlineKeyboard? keyboard, CancellationToken ct) =>
        CallAsync("sendMessage", new SendMessageRequest(chatId, html, "HTML", keyboard, new LinkPreviewOptions(true)), ct);

    public Task EditMessageTextAsync(long chatId, long messageId, string html, InlineKeyboard? keyboard, CancellationToken ct) =>
        CallAsync("editMessageText",
            new EditMessageTextRequest(chatId, messageId, html, "HTML", keyboard, new LinkPreviewOptions(true)), ct);

    public Task AnswerCallbackQueryAsync(string callbackQueryId, string? text, CancellationToken ct) =>
        CallAsync("answerCallbackQuery", new AnswerCallbackQueryRequest(callbackQueryId, text), ct);

    /// <remarks>
    /// max_connections = 1: Telegram sends one update at a time, so updates
    /// arrive in order and are never handled side by side.
    /// </remarks>
    public Task SetWebhookAsync(string url, string secretToken, IReadOnlyList<string> allowedUpdates, CancellationToken ct) =>
        CallAsync("setWebhook", new SetWebhookRequest(url, secretToken, allowedUpdates, MaxConnections: 1), ct);

    private async Task CallAsync<T>(string method, T body, CancellationToken ct)
    {
        // "./" matters: a token looks like "123:ABC", so "bot123:ABC/…" alone
        // would parse as an absolute URI with the scheme "bot123".
        using var response = await http.PostAsJsonAsync($"./bot{settings.BotToken}/{method}", body, TelegramJson.Options, ct);
        if (response.IsSuccessStatusCode) return;

        string? description = null;
        try
        {
            description = (await response.Content.ReadFromJsonAsync<TgErrorResponse>(TelegramJson.Options, ct))?.Description;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Not Telegram's JSON error (e.g. a proxy page): the status code is enough.
        }

        throw new TelegramApiException(method, (int)response.StatusCode, description);
    }
}
