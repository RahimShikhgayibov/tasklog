using System.Text.Encodings.Web;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Calendar;

public sealed record CalendarStatusDto(bool Connected, DateTime? LastSyncAt, string? LastError);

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
        log.LogInformation("Google Calendar connected");

        await CalendarAccess.TellAsync(http.RequestServices, db, "✅ Google Calendar qoşuldu", ct);
        return Results.Redirect("/?calendar=connected");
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

    private static async Task<IResult> DisconnectAsync(
        AppDbContext db, CalendarAccess access, IGoogleCalendarClient google, ILogger<CalendarAccess> log, CancellationToken ct)
    {
        var row = await db.CalendarConnections.SingleAsync(c => c.Id == CalendarConnection.SingletonId, ct);
        var protectedToken = row.ProtectedRefreshToken;

        row.ProtectedRefreshToken = null;
        row.ConnectedAt = null;
        row.LastError = null;
        row.LastErrorNotifiedAt = null;
        await db.SaveChangesAsync(ct);
        access.Disconnected();
        log.LogInformation("Google Calendar disconnected");

        // Best effort: the token is gone here either way.
        if (protectedToken is not null)
        {
            try
            {
                await google.RevokeAsync(access.Unprotect(protectedToken), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Google Calendar: revoke failed: {Error}", CalendarAccess.Describe(ex));
            }
        }

        return Results.NoContent();
    }

    private static async Task<IResult> StatusAsync(CalendarAccess access, CancellationToken ct)
    {
        var connected = await access.IsConnectedAsync(ct);
        return Results.Ok(new CalendarStatusDto(connected, access.LastSyncAt, access.LastError));
    }
}
