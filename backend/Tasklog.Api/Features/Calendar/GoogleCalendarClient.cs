using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tasklog.Api.Features.Calendar;

/// <summary>A token answer from Google. <see cref="RefreshToken"/> only comes with a new consent.</summary>
public sealed record GoogleTokens(string AccessToken, int ExpiresInSeconds, string? RefreshToken);

/// <summary>An event as read from Google: only what the app looks at.</summary>
public sealed record GoogleEvent(
    string Id,
    string? Summary,
    string? Status,
    string? Transparency,
    DateTime? StartUtc,
    DateTime? EndUtc,
    bool IsAllDay,
    bool DeclinedByMe,
    IReadOnlyDictionary<string, string> PrivateProperties);

/// <summary>A block as written to Google.</summary>
public sealed record GoogleEventWrite(Guid TaskId, string Summary, string ColorId, string Description, DateTime StartUtc, DateTime EndUtc);

/// <summary>The Google calls the app makes. Replaced by a fake in the tests.</summary>
public interface IGoogleCalendarClient
{
    Task<GoogleTokens> ExchangeCodeAsync(string code, CancellationToken ct);

    Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken ct);

    Task RevokeAsync(string token, CancellationToken ct);

    /// <param name="onlyOurs">Only the events this app wrote (managed_by = tasklog).</param>
    Task<IReadOnlyList<GoogleEvent>> ListEventsAsync(string accessToken, DateTime fromUtc, DateTime toUtc, bool onlyOurs, CancellationToken ct);

    /// <summary>One event by id, whatever its day. Null when it is gone (404/410); a deleted event may also come back with status "cancelled".</summary>
    Task<GoogleEvent?> GetEventAsync(string accessToken, string eventId, CancellationToken ct);

    /// <returns>The new event's id.</returns>
    Task<string> InsertEventAsync(string accessToken, GoogleEventWrite e, CancellationToken ct);

    /// <returns>False when the event is gone (404/410): not an error.</returns>
    Task<bool> PatchEventAsync(string accessToken, string eventId, GoogleEventWrite e, CancellationToken ct);

    /// <summary>An event that is already gone (404/410) is not an error.</summary>
    Task DeleteEventAsync(string accessToken, string eventId, CancellationToken ct);
}

/// <summary>
/// A refusal from Google. Carries the operation, the status code and Google's
/// short error code ("invalid_grant", "NOT_FOUND"…): never a URL, a token or
/// an event's text.
/// </summary>
public sealed class GoogleApiException(string operation, int statusCode, string? error)
    : Exception($"Google {operation} failed ({statusCode}){(error is null ? "" : ": " + error)}")
{
    public int StatusCode { get; } = statusCode;
    public string? Error { get; } = error;

    /// <summary>The refresh token was revoked or expired: the user has to connect again.</summary>
    public bool IsInvalidGrant => Error == "invalid_grant";
}

/// <summary>
/// A thin client over HttpClient, no library (like the Telegram client).
/// Registered with RemoveAllLoggers(): tokens travel in bodies and headers, and
/// nothing about a request is worth logging.
/// </summary>
public sealed class GoogleCalendarClient(HttpClient http, GoogleCalendarSettings settings) : IGoogleCalendarClient
{
    public const string TokenUrl = "https://oauth2.googleapis.com/token";
    public const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
    public const string EventsUrl = "https://www.googleapis.com/calendar/v3/calendars/primary/events";

    public const string ManagedBy = "managed_by";
    public const string ManagedByValue = "tasklog";
    public const string TaskIdProperty = "taskId";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public Task<GoogleTokens> ExchangeCodeAsync(string code, CancellationToken ct) =>
        TokenAsync("token exchange", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
            ["redirect_uri"] = settings.RedirectUri
        }, ct);

    public Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken ct) =>
        TokenAsync("token refresh", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret
        }, ct);

    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        using var response = await http.PostAsync(RevokeUrl,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }), ct);
        if (!response.IsSuccessStatusCode) throw await FailureAsync("revoke", response, ct);
    }

    public async Task<IReadOnlyList<GoogleEvent>> ListEventsAsync(
        string accessToken, DateTime fromUtc, DateTime toUtc, bool onlyOurs, CancellationToken ct)
    {
        var events = new List<GoogleEvent>();
        string? pageToken = null;
        do
        {
            var query = new List<string>
            {
                "timeMin=" + Uri.EscapeDataString(Rfc3339(fromUtc)),
                "timeMax=" + Uri.EscapeDataString(Rfc3339(toUtc)),
                "singleEvents=true",
                "orderBy=startTime",
                "maxResults=250"
            };
            if (onlyOurs) query.Add("privateExtendedProperty=" + Uri.EscapeDataString($"{ManagedBy}={ManagedByValue}"));
            if (pageToken is not null) query.Add("pageToken=" + Uri.EscapeDataString(pageToken));

            using var request = Authorized(HttpMethod.Get, EventsUrl + "?" + string.Join('&', query), accessToken);
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) throw await FailureAsync("events.list", response, ct);

            var page = await response.Content.ReadFromJsonAsync<EventsPage>(Json, ct)
                       ?? throw new GoogleApiException("events.list", (int)response.StatusCode, "empty answer");
            events.AddRange((page.Items ?? []).Select(ToEvent));
            pageToken = page.NextPageToken;
        } while (pageToken is not null);

        return events;
    }

    public async Task<GoogleEvent?> GetEventAsync(string accessToken, string eventId, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, EventsUrl + "/" + Uri.EscapeDataString(eventId), accessToken);
        using var response = await http.SendAsync(request, ct);
        if (IsGone(response.StatusCode)) return null;
        if (!response.IsSuccessStatusCode) throw await FailureAsync("events.get", response, ct);

        var found = await response.Content.ReadFromJsonAsync<EventJson>(Json, ct);
        return found is null ? null : ToEvent(found);
    }

    public async Task<string> InsertEventAsync(string accessToken, GoogleEventWrite e, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Post, EventsUrl, accessToken);
        request.Content = JsonContent.Create(ToBody(e), options: Json);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw await FailureAsync("events.insert", response, ct);

        var created = await response.Content.ReadFromJsonAsync<EventJson>(Json, ct);
        return created?.Id ?? throw new GoogleApiException("events.insert", (int)response.StatusCode, "no event id");
    }

    public async Task<bool> PatchEventAsync(string accessToken, string eventId, GoogleEventWrite e, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Patch, EventsUrl + "/" + Uri.EscapeDataString(eventId), accessToken);
        request.Content = JsonContent.Create(ToBody(e), options: Json);
        using var response = await http.SendAsync(request, ct);
        if (IsGone(response.StatusCode)) return false;
        if (!response.IsSuccessStatusCode) throw await FailureAsync("events.patch", response, ct);
        return true;
    }

    public async Task DeleteEventAsync(string accessToken, string eventId, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Delete, EventsUrl + "/" + Uri.EscapeDataString(eventId), accessToken);
        using var response = await http.SendAsync(request, ct);
        if (IsGone(response.StatusCode)) return;
        if (!response.IsSuccessStatusCode) throw await FailureAsync("events.delete", response, ct);
    }

    // ------------------------------------------------------------ helpers

    private async Task<GoogleTokens> TokenAsync(string operation, Dictionary<string, string> form, CancellationToken ct)
    {
        using var response = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode) throw await FailureAsync(operation, response, ct);

        var token = await response.Content.ReadFromJsonAsync<TokenJson>(Json, ct);
        if (string.IsNullOrEmpty(token?.AccessToken))
            throw new GoogleApiException(operation, (int)response.StatusCode, "no access token");
        return new GoogleTokens(token.AccessToken, token.ExpiresIn ?? 3600, token.RefreshToken);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string accessToken)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private static bool IsGone(HttpStatusCode code) => code is HttpStatusCode.NotFound or HttpStatusCode.Gone;

    /// <summary>Only Google's short error code: OAuth's "error", or the API's error.status.</summary>
    private static async Task<GoogleApiException> FailureAsync(string operation, HttpResponseMessage response, CancellationToken ct)
    {
        string? code = null;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var error = doc.RootElement.GetProperty("error");
            code = error.ValueKind == JsonValueKind.String
                ? error.GetString()
                : error.TryGetProperty("status", out var status) ? status.GetString() : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Not Google's JSON (a proxy page, an empty body): the status code is enough.
        }

        // Keep it short and plain: it may be stored as the connection's LastError.
        if (code is not null && (code.Length > 60 || code.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))))
            code = null;
        return new GoogleApiException(operation, (int)response.StatusCode, code);
    }

    private static string Rfc3339(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static object ToBody(GoogleEventWrite e) => new
    {
        summary = e.Summary,
        description = e.Description,
        colorId = e.ColorId,
        start = new { dateTime = Rfc3339(e.StartUtc) },
        end = new { dateTime = Rfc3339(e.EndUtc) },
        extendedProperties = new
        {
            @private = new Dictionary<string, string>
            {
                [ManagedBy] = ManagedByValue,
                [TaskIdProperty] = e.TaskId.ToString()
            }
        },
        // The bot already reminds; a calendar popup on top would be a double alert.
        reminders = new { useDefault = false, overrides = Array.Empty<object>() }
    };

    private static GoogleEvent ToEvent(EventJson e) => new(
        e.Id ?? "",
        e.Summary,
        e.Status,
        e.Transparency,
        e.Start?.DateTime?.UtcDateTime,
        e.End?.DateTime?.UtcDateTime,
        IsAllDay: e.Start?.DateTime is null && e.Start?.Date is not null,
        DeclinedByMe: e.Attendees?.Any(a => a.Self == true && a.ResponseStatus == "declined") == true,
        (IReadOnlyDictionary<string, string>?)e.ExtendedProperties?.Private ?? new Dictionary<string, string>());

    // ------------------------------------------------------------ Google's JSON

    private sealed record TokenJson(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("expires_in")] int? ExpiresIn,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken);

    private sealed record EventsPage(List<EventJson>? Items, string? NextPageToken);

    private sealed record EventJson(
        string? Id,
        string? Summary,
        string? Status,
        string? Transparency,
        EventTimeJson? Start,
        EventTimeJson? End,
        List<AttendeeJson>? Attendees,
        ExtendedPropertiesJson? ExtendedProperties);

    private sealed record EventTimeJson(DateTimeOffset? DateTime, string? Date);

    private sealed record AttendeeJson(bool? Self, string? ResponseStatus);

    private sealed record ExtendedPropertiesJson(Dictionary<string, string>? Private);
}
