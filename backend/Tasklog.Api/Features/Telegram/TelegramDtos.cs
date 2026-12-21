using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tasklog.Api.Features.Telegram;

// Only the parts of the Telegram Bot API this app uses, with Telegram's own
// snake_case names. Read and written with TelegramJson.Options, never with the
// app's JSON settings (camelCase, enums as text), which stay untouched.

public static class TelegramJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

// ------------------------------------------------------------------ incoming

public sealed class TgUpdate
{
    [JsonPropertyName("update_id")] public long UpdateId { get; init; }
    [JsonPropertyName("message")] public TgMessage? Message { get; init; }
    [JsonPropertyName("callback_query")] public TgCallbackQuery? CallbackQuery { get; init; }
}

public sealed class TgMessage
{
    [JsonPropertyName("message_id")] public long MessageId { get; init; }
    [JsonPropertyName("from")] public TgUser? From { get; init; }
    [JsonPropertyName("chat")] public TgChat Chat { get; init; } = new();
    [JsonPropertyName("text")] public string? Text { get; init; }
}

public sealed class TgUser
{
    [JsonPropertyName("id")] public long Id { get; init; }
}

public sealed class TgChat
{
    [JsonPropertyName("id")] public long Id { get; init; }
}

public sealed class TgCallbackQuery
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("from")] public TgUser From { get; init; } = new();

    /// <summary>The bot's message the button was on (missing if it is too old).</summary>
    [JsonPropertyName("message")] public TgMessage? Message { get; init; }

    [JsonPropertyName("data")] public string? Data { get; init; }
}

// ------------------------------------------------------------------ outgoing

public sealed record InlineButton(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("callback_data")] string CallbackData);

public sealed record InlineKeyboard(
    [property: JsonPropertyName("inline_keyboard")] IReadOnlyList<IReadOnlyList<InlineButton>> Rows)
{
    public static InlineKeyboard Row(params InlineButton[] buttons) => new([buttons]);

    public static InlineKeyboard Column(IEnumerable<InlineButton> buttons) =>
        new(buttons.Select(b => (IReadOnlyList<InlineButton>)[b]).ToList());
}

internal sealed record LinkPreviewOptions([property: JsonPropertyName("is_disabled")] bool IsDisabled);

internal sealed record SendMessageRequest(
    [property: JsonPropertyName("chat_id")] long ChatId,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("parse_mode")] string ParseMode,
    [property: JsonPropertyName("reply_markup")] InlineKeyboard? ReplyMarkup,
    [property: JsonPropertyName("link_preview_options")] LinkPreviewOptions LinkPreview);

internal sealed record EditMessageTextRequest(
    [property: JsonPropertyName("chat_id")] long ChatId,
    [property: JsonPropertyName("message_id")] long MessageId,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("parse_mode")] string ParseMode,
    [property: JsonPropertyName("reply_markup")] InlineKeyboard? ReplyMarkup,
    [property: JsonPropertyName("link_preview_options")] LinkPreviewOptions LinkPreview);

internal sealed record AnswerCallbackQueryRequest(
    [property: JsonPropertyName("callback_query_id")] string CallbackQueryId,
    [property: JsonPropertyName("text")] string? Text);

internal sealed record SetWebhookRequest(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("secret_token")] string SecretToken,
    [property: JsonPropertyName("allowed_updates")] IReadOnlyList<string> AllowedUpdates,
    [property: JsonPropertyName("max_connections")] int MaxConnections);

internal sealed class TgErrorResponse
{
    [JsonPropertyName("description")] public string? Description { get; init; }
}
