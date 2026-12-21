namespace Tasklog.Api.Features.Calendar;

/// <summary>
/// Google Calendar configuration (environment variables Google__ClientId,
/// Google__ClientSecret; the public address from App__PublicUrl, else
/// Telegram__PublicUrl). No client id = the calendar is off: its endpoints
/// answer 404, nothing is busy and nothing talks to Google. A client id with
/// a missing or wrong companion setting also leaves it off (see
/// <see cref="Problems"/>), so a typo cannot stop the app.
///
/// Never log <see cref="ClientSecret"/>.
/// </summary>
public sealed class GoogleCalendarSettings
{
    /// <summary>The user's own calendars: see, create, change and delete their events. Nothing else.</summary>
    public const string Scope = "https://www.googleapis.com/auth/calendar.events.owned";

    public const string CallbackPath = "/api/calendar/callback";
    public const string ConnectPath = "/api/calendar/connect";

    private GoogleCalendarSettings(string clientId, string clientSecret, string publicUrl, IReadOnlyList<string> problems)
    {
        ClientId = clientId;
        ClientSecret = clientSecret;
        PublicUrl = publicUrl;
        Problems = problems;
    }

    public string ClientId { get; }
    public string ClientSecret { get; }

    /// <summary>The app's public address without a trailing slash.</summary>
    public string PublicUrl { get; }

    /// <summary>What keeps the calendar off, by key name only (never the values).</summary>
    public IReadOnlyList<string> Problems { get; }

    public bool IsConfigured => ClientId.Length > 0;

    public bool IsEnabled => IsConfigured && Problems.Count == 0;

    /// <summary>Must match the one registered with Google character for character.</summary>
    public string RedirectUri => PublicUrl + CallbackPath;

    /// <summary>The link the user opens to connect (also sent by the bot).</summary>
    public string ConnectUrl => PublicUrl + ConnectPath;

    public static GoogleCalendarSettings FromConfiguration(IConfiguration config)
    {
        var clientId = config["Google:ClientId"]?.Trim() ?? "";
        if (clientId.Length == 0) return new GoogleCalendarSettings("", "", "", []);

        var problems = new List<string>();
        var secret = config["Google:ClientSecret"]?.Trim() ?? "";
        if (secret.Length == 0)
            problems.Add("Google__ClientSecret is missing.");

        var publicUrl = (string.IsNullOrWhiteSpace(config["App:PublicUrl"]) ? config["Telegram:PublicUrl"] : config["App:PublicUrl"])
            ?.Trim().TrimEnd('/') ?? "";
        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            problems.Add("App__PublicUrl (or Telegram__PublicUrl) must be the app's https:// address.");

        return new GoogleCalendarSettings(clientId, secret, publicUrl, problems);
    }
}
