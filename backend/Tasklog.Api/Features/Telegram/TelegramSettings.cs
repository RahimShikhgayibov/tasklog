using System.Text.RegularExpressions;

namespace Tasklog.Api.Features.Telegram;

/// <summary>
/// The bot's configuration (environment variables Telegram__BotToken, …).
/// No token = the bot is off: the webhook answers 404 and nothing talks to
/// Telegram. A token with a missing or wrong companion setting also leaves the
/// bot off (see <see cref="Problems"/>), so a typo cannot stop the whole app.
///
/// Never log <see cref="BotToken"/> or <see cref="WebhookSecret"/>.
/// </summary>
public sealed partial class TelegramSettings
{
    public const string DefaultTimeZone = "Asia/Baku";

    private TelegramSettings(
        string botToken, long allowedUserId, string webhookSecret, string publicUrl,
        TimeZoneInfo timeZone, IReadOnlyList<string> problems, IReadOnlyList<string> warnings)
    {
        Warnings = warnings;
        BotToken = botToken;
        AllowedUserId = allowedUserId;
        WebhookSecret = webhookSecret;
        PublicUrl = publicUrl;
        TimeZone = timeZone;
        Problems = problems;
    }

    public string BotToken { get; }
    public long AllowedUserId { get; }
    public string WebhookSecret { get; }

    /// <summary>The app's public address without a trailing slash, e.g. https://tasklog.onrender.com.</summary>
    public string PublicUrl { get; }

    /// <summary>The user's day: "today", the 08:30 brief and the 21:00 summary are counted in it.</summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>What keeps the bot off, by key name only (never the values).</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>Settings that were wrong but had a fallback.</summary>
    public IReadOnlyList<string> Warnings { get; }

    public bool IsConfigured => BotToken.Length > 0;

    public bool IsEnabled => IsConfigured && Problems.Count == 0;

    public string WebhookUrl => PublicUrl + TelegramWebhook.Path;

    public static TelegramSettings FromConfiguration(IConfiguration config)
    {
        var section = config.GetSection("Telegram");
        var token = section["BotToken"]?.Trim() ?? "";
        var problems = new List<string>();
        var warnings = new List<string>();

        var timeZone = ResolveTimeZone(section["TimeZone"], warnings);
        if (token.Length == 0)
            return new TelegramSettings("", 0, "", "", timeZone, [], []);

        if (!long.TryParse(section["AllowedUserId"], out var userId) || userId <= 0)
            problems.Add("Telegram__AllowedUserId must be your Telegram user id (a number).");

        var secret = section["WebhookSecret"]?.Trim() ?? "";
        if (!SecretFormat().IsMatch(secret))
            problems.Add("Telegram__WebhookSecret must be 1–256 characters of A-Z, a-z, 0-9, _ and -.");

        var publicUrl = section["PublicUrl"]?.Trim().TrimEnd('/') ?? "";
        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            problems.Add("Telegram__PublicUrl must be the app's https:// address, e.g. https://tasklog.onrender.com.");

        return new TelegramSettings(token, userId, secret, publicUrl, timeZone, problems, warnings);
    }

    private static TimeZoneInfo ResolveTimeZone(string? id, List<string> warnings)
    {
        id = string.IsNullOrWhiteSpace(id) ? DefaultTimeZone : id.Trim();
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var tz)) return tz;

        // A wrong zone is not worth switching the bot off for: fall back.
        var fallback = TimeZoneInfo.TryFindSystemTimeZoneById(DefaultTimeZone, out var baku) ? baku : TimeZoneInfo.Utc;
        warnings.Add($"Telegram__TimeZone '{id}' is unknown; using {fallback.Id}.");
        return fallback;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,256}$")]
    private static partial Regex SecretFormat();
}
