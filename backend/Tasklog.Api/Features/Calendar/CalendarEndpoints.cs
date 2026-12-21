using System.Text.Encodings.Web;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;

namespace Tasklog.Api.Features.Calendar;

public sealed record CalendarStatusDto(bool Connected, DateTime? LastSyncAt, string? LastError);

public sealed record CalendarEventDto(string Title, DateTime Start, DateTime End);

/// <param name="Error">Why the list is empty or incomplete; null when Google was read.</param>
public sealed record CalendarEventsDto(IReadOnlyList<CalendarEventDto> Events, DateTime? LastSyncAt, string? Error);

/// <summary>
/// Connecting Google Calendar (OAuth "web server" flow) and its status.
/// Not mapped while the calendar is not configured (every address is 404).
/// </summary>
public static class CalendarEndpoints
{
    public const string GoogleAuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";

    /// <summary>Where a visitor who is not logged in is sent; the web app returns to /connect after the login.</summary>
    public const string LoginThenConnect = "/?next=" + GoogleCalendarSettings.ConnectPath;

    public static RouteGroupBuilder MapCalendarEndpoints(this RouteGroupBuilder api)
    {
        // Not configured: not mapped at all, so every /api/calendar/... is the usual 404
        // (also for a visitor who is not logged in, before any login check).
        if (!((IEndpointRouteBuilder)api).ServiceProvider.GetRequiredService<GoogleCalendarSettings>().IsEnabled) return api;

        var calendar = api.MapGroup("/calendar").WithTags("Calendar");

        // Anonymous on purpose: the link also comes from Telegram, opened in a browser that may not be
        // logged in. Then the login comes first and the web app brings the user back here.
        calendar.MapGet("/connect", Connect).AllowAnonymous();
        calendar.MapGet("/callback", CallbackAsync).AllowAnonymous();
        calendar.MapPost("/disconnect", DisconnectAsync);
        calendar.MapGet("/status", StatusAsync);
        calendar.MapGet("/events", EventsAsync);
        return api;
    }

    private static bool IsLoggedIn(HttpContext http) => http.User.Identity?.IsAuthenticated == true;

    private static IResult Connect(HttpContext http, GoogleCalendarSettings settings, CalendarOAuthState state)
    {
        if (!IsLoggedIn(http)) return Results.Redirect(LoginThenConnect);

        var url = QueryHelpers.AddQueryString(GoogleAuthUrl, new Dictionary<string, string?>
        {
            ["client_id"] = settings.ClientId,
            ["redirect_uri"] = settings.RedirectUri,
            ["response_type"] = "code",
            ["scope"] = GoogleCalendarSettings.Scope,
            ["access_type"] = "offline", // a refresh token, for planning while the user is away
            ["prompt"] = "consent",      // …every time, even on a second connect
            ["state"] = state.Create()
        });
        return Results.Redirect(url);
    }

    /// <summary>
    /// Google sends the browser back here. The login cookie is SameSite=Strict,
    /// so on that cross-site arrival the browser leaves it out. The first
    /// visit without it gets a tiny page that opens the same address again from
    /// this site, which brings the cookie (bounce=1). Still no login then: the
    /// user logs in and starts again.
    /// </summary>
    private static async Task<IResult> CallbackAsync(
        HttpContext http,
        string? code,
        string? state,
        string? error,
        string? bounce,
        CalendarOAuthState states,
        IGoogleCalendarClient google,
        CalendarAccess access,
        TodayBlocks todayBlocks,
        AppDbContext db,
        TimeProvider clock,
        ILogger<CalendarAccess> log,
        CancellationToken ct)
    {
        if (!IsLoggedIn(http))
            return bounce == "1" ? Results.Redirect(LoginThenConnect) : BouncePage(http);

        if (!states.IsValid(state))
            return Results.Problem(
                title: "Qoşulma linkinin vaxtı keçib və ya link səhvdir. Google Calendar-ı yenidən qoş (/calendar).",
                statusCode: StatusCodes.Status400BadRequest);

        if (error == "access_denied") return Results.Redirect("/?calendar=denied");
        if (error is not null || string.IsNullOrEmpty(code))
            return Results.Problem(title: "Google qoşulmanı tamamlamadı. Yenidən yoxla.", statusCode: StatusCodes.Status400BadRequest);

        GoogleTokens tokens;
        try
        {
            tokens = await google.ExchangeCodeAsync(code, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Google Calendar: code exchange failed: {Error}", CalendarAccess.Describe(ex));
            return Results.Problem(title: "Google ilə əlaqə alınmadı. Yenidən yoxla.", statusCode: StatusCodes.Status502BadGateway);
        }

        // Without a refresh token the app could only work for an hour.
        if (string.IsNullOrEmpty(tokens.RefreshToken))
            return Results.Problem(title: "Google refresh token vermədi. Yenidən qoş.", statusCode: StatusCodes.Status502BadGateway);

        var row = await db.CalendarConnections.SingleAsync(c => c.Id == CalendarConnection.SingletonId, ct);
        row.ProtectedRefreshToken = access.Protect(tokens.RefreshToken);
        row.ConnectedAt = clock.GetUtcNow().UtcDateTime;
        row.LastError = null;
        row.LastErrorNotifiedAt = null;
        await db.SaveChangesAsync(ct);
        access.Connected(tokens.RefreshToken, tokens.AccessToken, tokens.ExpiresInSeconds);
        todayBlocks.Forget(); // not kept up to date while disconnected: read again at the first check
        log.LogInformation("Google Calendar connected");

        await CalendarAccess.TellAsync(http.RequestServices, db, "✅ Google Calendar qoşuldu", ct);
        await SyncTodayIfPlannedAsync(http.RequestServices, db, clock, log, ct);
        return Results.Redirect("/?calendar=connected");
    }

    /// <summary>
    /// Right after connecting: if today already has a plan, its blocks go into
    /// the calendar now, not at the next planning. "Today" is the bot's day
    /// (Telegram__TimeZone), as for the conflict check: Google's redirect
    /// carries no time zone. Best effort: nothing here stops the redirect.
    /// </summary>
    private static async Task SyncTodayIfPlannedAsync(
        IServiceProvider services, AppDbContext db, TimeProvider clock, ILogger log, CancellationToken ct)
    {
        try
        {
            var tz = services.GetRequiredService<Telegram.TelegramSettings>().TimeZone;
            var now = clock.GetUtcNow().UtcDateTime;
            var today = Common.TimeZoneResolver.LocalDate(now, tz);
            var start = Common.TimeZoneResolver.StartOfDayUtc(today, tz);
            var end = Common.TimeZoneResolver.StartOfDayUtc(today.AddDays(1), tz);
            if (await db.Tasks.AnyAsync(t => !t.IsCompleted && t.PlannedStart >= start && t.PlannedStart < end, ct))
                await services.GetRequiredService<CalendarSync>().SyncTodayAsync(now, tz, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Google Calendar: first sync after connecting failed: {Error}", ex.GetType().Name);
        }
    }

    /// <summary>Opens the same callback again from this site (a meta refresh, no script).</summary>
    private static IResult BouncePage(HttpContext http)
    {
        var again = GoogleCalendarSettings.CallbackPath + QueryString.Create(
            http.Request.Query.Where(q => q.Key != "bounce").SelectMany(q => q.Value.Select(v => new KeyValuePair<string, string?>(q.Key, v)))
                .Append(new KeyValuePair<string, string?>("bounce", "1")));
        var url = HtmlEncoder.Default.Encode(again.ToString());

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        return Results.Content($"""
            <!DOCTYPE html>
            <html lang="az">
            <head>
              <meta charset="utf-8">
              <meta name="referrer" content="no-referrer">
              <meta http-equiv="refresh" content="0;url={url}">
              <title>Tasklog</title>
            </head>
            <body><p>Google Calendar qoşulur… <a href="{url}">Davam et</a></p></body>
            </html>
            """, "text/html; charset=utf-8");
    }

    /// <summary>Today's and later Tasklog events leave the calendar, then the connection goes (<see cref="CalendarDisconnect"/>).</summary>
    private static async Task<IResult> DisconnectAsync(CalendarDisconnect disconnect, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        await disconnect.RunAsync(clock.GetUtcNow().UtcDateTime, Common.TimeZoneResolver.Resolve(http), ct);
        return Results.NoContent();
    }

    /// <summary>
    /// GET /api/calendar/events?date=yyyy-MM-dd: the day's meetings (the same
    /// ones the planner keeps free), for the web's day view. Read live from
    /// Google, never stored.
    /// </summary>
    private static async Task<IResult> EventsAsync(
        string? date, HttpContext http, IBusySource busy, CalendarAccess access, AppDbContext db, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day))
            return new Common.Validation().Require(false, "date", "Tarix yyyy-MM-dd formatında olmalıdır.").ToResult();

        if (!await access.IsConnectedAsync(ct))
            return Results.Ok(new CalendarEventsDto([], access.LastSyncAt, access.LastError ?? "Google Calendar qoşulmayıb."));

        var result = await busy.GetDayAsync(day, Common.TimeZoneResolver.Resolve(http), ct);
        await db.SaveChangesAsync(ct); // the sync time / error
        return Results.Ok(new CalendarEventsDto(
            result.Events.Select(e => new CalendarEventDto(e.Title, e.StartUtc, e.EndUtc)).ToList(),
            access.LastSyncAt,
            result.Failed ? access.LastError : null));
    }

    private static async Task<IResult> StatusAsync(CalendarAccess access, CancellationToken ct)
    {
        var connected = await access.IsConnectedAsync(ct);
        return Results.Ok(new CalendarStatusDto(connected, access.LastSyncAt, access.LastError));
    }
}
