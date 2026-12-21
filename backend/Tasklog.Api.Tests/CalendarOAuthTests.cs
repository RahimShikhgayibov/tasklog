using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;

namespace Tasklog.Api.Tests;

/// <summary>Connecting Google Calendar: /connect, the state, /callback, /status, /disconnect.</summary>
public sealed class CalendarOAuthTests(CalendarApp app) : IClassFixture<CalendarApp>
{
    private async Task FreshAsync()
    {
        await app.DisconnectAsync();
        app.Google.Reset();
        app.Telegram.Clear();
    }

    private async Task<HttpResponseMessage> Callback(string query, HttpClient? client = null) =>
        await (client ?? await app.LoggedInNoRedirectsAsync()).GetAsync("/api/calendar/callback?" + query);

    [Fact]
    public async Task Connect_sends_a_logged_in_user_to_google_with_every_parameter()
    {
        var response = await (await app.LoggedInNoRedirectsAsync()).GetAsync("/api/calendar/connect");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", location.GetLeftPart(UriPartial.Path));
        var q = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("client-123.apps.googleusercontent.com", q["client_id"]);
        Assert.Equal("https://tasklog.test/api/calendar/callback", q["redirect_uri"]);
        Assert.Equal("code", q["response_type"]);
        Assert.Equal("https://www.googleapis.com/auth/calendar.events.owned", q["scope"]);
        Assert.Equal("offline", q["access_type"]);
        Assert.Equal("consent", q["prompt"]);
        Assert.False(string.IsNullOrEmpty(q["state"]));
    }

    [Fact]
    public async Task Connect_without_a_login_goes_to_the_login_with_next()
    {
        var response = await app.NoRedirects().GetAsync("/api/calendar/connect");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/?next=/api/calendar/connect", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Callback_stores_the_refresh_token_only_encrypted()
    {
        await FreshAsync();
        await app.DbAsync(db => db.BotStates.ExecuteUpdateAsync(s => s.SetProperty(b => b.LinkedChatId, BotApp.ChatId)));

        await app.ConnectAsync();

        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.NotNull(row.ProtectedRefreshToken);
        Assert.DoesNotContain(FakeGoogleCalendarClient.RefreshToken, row.ProtectedRefreshToken);
        Assert.NotNull(row.ConnectedAt);
        var protector = app.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Tasklog.GoogleCalendar.Token");
        Assert.Equal(FakeGoogleCalendarClient.RefreshToken, protector.Unprotect(row.ProtectedRefreshToken));

        Assert.Equal("✅ Google Calendar qoşuldu", Assert.Single(app.Telegram.Sent).Text);

        var status = await (await app.LoggedInNoRedirectsAsync()).GetAsync("/api/calendar/status");
        var body = await status.Content.ReadAsStringAsync();
        Assert.DoesNotContain(FakeGoogleCalendarClient.RefreshToken, body);
        Assert.DoesNotContain("ya29", body);
        Assert.True((await status.ReadAsync<CalendarStatusDto>()).Connected);
    }

    [Fact]
    public async Task A_denied_consent_goes_back_with_denied()
    {
        await FreshAsync();
        var state = Uri.EscapeDataString(await app.NewStateAsync());

        var response = await Callback($"error=access_denied&state={state}");

        Assert.Equal("/?calendar=denied", response.Headers.Location!.ToString());
        Assert.DoesNotContain("exchange", app.Google.Calls);
    }

    [Fact]
    public async Task An_expired_or_forged_state_is_refused()
    {
        await FreshAsync();
        var state = Uri.EscapeDataString(await app.NewStateAsync());

        var forged = await Callback("code=x&state=not-a-real-state");
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Contains("yenidən qoş", await forged.Content.ReadAsStringAsync());

        var missing = await Callback("code=x");
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        // A state for another purpose (here: an encrypted token) is not a state either.
        var other = app.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Tasklog.GoogleCalendar.Token").Protect("1.abc");
        Assert.Equal(HttpStatusCode.BadRequest, (await Callback($"code=x&state={Uri.EscapeDataString(other)}")).StatusCode);

        app.Clock.Advance(TimeSpan.FromMinutes(11));
        var expired = await Callback($"code=x&state={state}");
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.DoesNotContain("exchange", app.Google.Calls);
    }

    [Fact]
    public async Task A_valid_state_is_accepted_within_ten_minutes()
    {
        await FreshAsync();
        var state = Uri.EscapeDataString(await app.NewStateAsync());
        app.Clock.Advance(TimeSpan.FromMinutes(9));

        var response = await Callback($"code=x&state={state}");

        Assert.Equal("/?calendar=connected", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Without_the_cookie_the_callback_bounces_once_then_sends_to_the_login()
    {
        await FreshAsync();
        var state = await app.NewStateAsync();
        var anonymous = app.NoRedirects();

        // The cross-site arrival from Google: no cookie (SameSite=Strict). A page that opens it again from this site.
        var first = await Callback($"code=4%2Fabc&state={Uri.EscapeDataString(state)}", anonymous);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("text/html", first.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", first.Headers.CacheControl!.ToString());
        var html = await first.Content.ReadAsStringAsync();
        Assert.Contains("http-equiv=\"refresh\"", html);
        var target = WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(html, "url=([^\"]+)\"").Groups[1].Value);
        Assert.StartsWith("/api/calendar/callback?", target);
        var q = QueryHelpers.ParseQuery(new Uri("https://x" + target).Query);
        Assert.Equal(("4/abc", state, "1"), (q["code"].ToString(), q["state"].ToString(), q["bounce"].ToString()));

        // Still no cookie on the second visit: log in first.
        var second = await anonymous.GetAsync(target);
        Assert.Equal("/?next=/api/calendar/connect", second.Headers.Location!.ToString());

        // With the cookie, the bounced address completes the connection.
        var done = await (await app.LoggedInNoRedirectsAsync()).GetAsync(target);
        Assert.Equal("/?calendar=connected", done.Headers.Location!.ToString());
    }

    [Fact]
    public async Task No_refresh_token_from_google_is_an_error_not_a_half_connection()
    {
        await FreshAsync();
        app.Google.ExchangeRefreshToken = null;
        var state = Uri.EscapeDataString(await app.NewStateAsync());

        var response = await Callback($"code=x&state={state}");

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Null(await app.DbAsync(db => db.CalendarConnections.Select(c => c.ProtectedRefreshToken).SingleAsync()));
    }

    [Fact]
    public async Task Disconnect_deletes_the_token_and_revokes_it_at_google()
    {
        await FreshAsync();
        await app.ConnectAsync();

        await app.DisconnectAsync();

        Assert.Contains("revoke", app.Google.Calls);
        var row = await app.DbAsync(db => db.CalendarConnections.AsNoTracking().SingleAsync());
        Assert.Null(row.ProtectedRefreshToken);
        var status = await (await app.LoggedInNoRedirectsAsync()).GetAsync("/api/calendar/status");
        Assert.False((await status.ReadAsync<CalendarStatusDto>()).Connected);
    }

    [Fact]
    public async Task Status_and_disconnect_need_a_login()
    {
        var anonymous = app.NoRedirects();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/calendar/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/calendar/disconnect", null)).StatusCode);
    }
}

/// <summary>Google not configured: the calendar does not exist.</summary>
public sealed class CalendarOffTests(BotApp bot) : IClassFixture<BotApp>
{
    [Theory]
    [InlineData("/api/calendar/connect")]
    [InlineData("/api/calendar/callback?code=x&state=y")]
    [InlineData("/api/calendar/status")]
    [InlineData("/api/calendar/events?date=2026-12-21")]
    public async Task Every_calendar_endpoint_is_404(string url)
    {
        var api = await bot.ApiAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bot.Factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Disconnect_is_404_too()
    {
        var api = await bot.ApiAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await api.PostAsync("/api/calendar/disconnect", null)).StatusCode);
    }
}
