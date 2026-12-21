using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Tasklog.Api.Features.Calendar;

namespace Tasklog.Api.Tests;

/// <summary>The real GoogleCalendarClient against a fake HTTP handler: what goes over the wire.</summary>
public sealed class GoogleCalendarClientTests
{
    private const string AccessToken = "ya29.ACCESS-secret";
    private const string RefreshToken = "1//REFRESH-secret";
    private const string ClientSecret = "GOCSPX-client-secret";

    /// <summary>Answers each request with the next canned response and records what was sent.</summary>
    private sealed class Recorder(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler
    {
        private int _next;
        public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            var (status, body) = answers[Math.Min(_next++, answers.Length - 1)];
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    public static GoogleCalendarSettings Settings(Dictionary<string, string?> values) =>
        GoogleCalendarSettings.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    private static readonly GoogleCalendarSettings Valid = Settings(new()
    {
        ["Google:ClientId"] = "123.apps.googleusercontent.com",
        ["Google:ClientSecret"] = ClientSecret,
        ["App:PublicUrl"] = "https://tasklog-id9e.onrender.com/"
    });

    private static GoogleCalendarClient Client(Recorder handler) => new(new HttpClient(handler), Valid);

    private static Dictionary<string, string> Form(string body) =>
        body.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));

    // ------------------------------------------------------------ settings

    [Fact]
    public void The_redirect_uri_is_the_public_url_plus_the_callback_path()
    {
        Assert.True(Valid.IsEnabled);
        Assert.Equal("https://tasklog-id9e.onrender.com/api/calendar/callback", Valid.RedirectUri);
    }

    [Fact]
    public void Without_a_client_id_the_calendar_is_off_and_a_bad_companion_keeps_it_off()
    {
        Assert.False(Settings(new()).IsConfigured);

        var noSecret = Settings(new() { ["Google:ClientId"] = "x", ["App:PublicUrl"] = "https://a.test" });
        Assert.False(noSecret.IsEnabled);
        Assert.Contains(noSecret.Problems, p => p.Contains("Google__ClientSecret"));

        var httpUrl = Settings(new() { ["Google:ClientId"] = "x", ["Google:ClientSecret"] = "y", ["App:PublicUrl"] = "http://a.test" });
        Assert.False(httpUrl.IsEnabled);

        // App__PublicUrl missing: Telegram__PublicUrl is used.
        var fromTelegram = Settings(new() { ["Google:ClientId"] = "x", ["Google:ClientSecret"] = "y", ["Telegram:PublicUrl"] = "https://t.test/" });
        Assert.Equal("https://t.test/api/calendar/callback", fromTelegram.RedirectUri);
    }

    // ------------------------------------------------------------ tokens

    [Fact]
    public async Task The_code_is_exchanged_with_the_exact_redirect_uri()
    {
        var handler = new Recorder((HttpStatusCode.OK, $$"""{"access_token":"{{AccessToken}}","expires_in":3599,"refresh_token":"{{RefreshToken}}"}"""));

        var tokens = await Client(handler).ExchangeCodeAsync("4/CODE", CancellationToken.None);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri!.ToString());
        var form = Form(body!);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal("4/CODE", form["code"]);
        Assert.Equal("https://tasklog-id9e.onrender.com/api/calendar/callback", form["redirect_uri"]);
        Assert.Equal(ClientSecret, form["client_secret"]);
        Assert.Equal((AccessToken, 3599, RefreshToken), (tokens.AccessToken, tokens.ExpiresInSeconds, tokens.RefreshToken));
    }

    [Fact]
    public async Task A_revoked_refresh_token_is_invalid_grant_and_the_error_holds_no_secret()
    {
        var handler = new Recorder((HttpStatusCode.BadRequest,
            $$"""{"error":"invalid_grant","error_description":"Token has been expired or revoked. {{RefreshToken}}"}"""));

        var ex = await Assert.ThrowsAsync<GoogleApiException>(() => Client(handler).RefreshAsync(RefreshToken, CancellationToken.None));

        Assert.True(ex.IsInvalidGrant);
        Assert.Equal("refresh_token", Form(handler.Requests[0].Body!)["grant_type"]);
        Assert.DoesNotContain(RefreshToken, ex.Message);
        Assert.DoesNotContain(ClientSecret, ex.Message);
        Assert.DoesNotContain("oauth2", ex.Message);
    }

    // ------------------------------------------------------------ events

    [Fact]
    public async Task Listing_sends_the_window_the_bearer_token_and_follows_pages()
    {
        var handler = new Recorder(
            (HttpStatusCode.OK, """
                {"items":[{"id":"a","summary":"Komanda","status":"confirmed",
                  "start":{"dateTime":"2026-12-21T11:00:00+04:00"},"end":{"dateTime":"2026-12-21T12:00:00+04:00"},
                  "attendees":[{"self":true,"responseStatus":"declined"}]}],
                 "nextPageToken":"P2"}
                """),
            (HttpStatusCode.OK, """
                {"items":[{"id":"b","start":{"date":"2026-12-21"},"end":{"date":"2026-12-22"},"transparency":"transparent",
                  "extendedProperties":{"private":{"managed_by":"tasklog","taskId":"t1"}}}]}
                """));
        var from = new DateTime(2026, 12, 20, 20, 0, 0, DateTimeKind.Utc);

        var events = await Client(handler).ListEventsAsync(AccessToken, from, from.AddDays(1), onlyOurs: true, CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        var first = handler.Requests[0].Request;
        Assert.Equal("Bearer", first.Headers.Authorization!.Scheme);
        Assert.Equal(AccessToken, first.Headers.Authorization.Parameter);
        var url = Uri.UnescapeDataString(first.RequestUri!.ToString());
        Assert.StartsWith("https://www.googleapis.com/calendar/v3/calendars/primary/events?", url);
        Assert.Contains("timeMin=2026-12-20T20:00:00Z", url);
        Assert.Contains("timeMax=2026-12-21T20:00:00Z", url);
        Assert.Contains("singleEvents=true", url);
        Assert.Contains("orderBy=startTime", url);
        Assert.Contains("maxResults=250", url);
        Assert.Contains("privateExtendedProperty=managed_by=tasklog", url);
        Assert.DoesNotContain(AccessToken, url);
        Assert.Contains("pageToken=P2", handler.Requests[1].Request.RequestUri!.ToString());

        var a = events[0];
        Assert.Equal(("a", "Komanda"), (a.Id, a.Summary));
        Assert.Equal(new DateTime(2026, 12, 21, 7, 0, 0, DateTimeKind.Utc), a.StartUtc);
        Assert.True(a.DeclinedByMe);
        Assert.False(a.IsAllDay);
        var b = events[1];
        Assert.True(b.IsAllDay);
        Assert.Equal("transparent", b.Transparency);
        Assert.Equal("tasklog", b.PrivateProperties["managed_by"]);
    }

    [Fact]
    public async Task Insert_writes_our_marker_no_reminders_and_utc_times()
    {
        var handler = new Recorder((HttpStatusCode.OK, """{"id":"new-event"}"""));
        var taskId = Guid.NewGuid();
        var start = new DateTime(2026, 12, 21, 6, 0, 0, DateTimeKind.Utc);

        var id = await Client(handler).InsertEventAsync(AccessToken,
            new GoogleEventWrite(taskId, "🎯 Hesabat", "9", "https://x.test/", start, start.AddMinutes(90)), CancellationToken.None);

        Assert.Equal("new-event", id);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        using var json = JsonDocument.Parse(body!);
        var root = json.RootElement;
        Assert.Equal("🎯 Hesabat", root.GetProperty("summary").GetString());
        Assert.Equal("9", root.GetProperty("colorId").GetString());
        Assert.Equal("2026-12-21T06:00:00Z", root.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("2026-12-21T07:30:00Z", root.GetProperty("end").GetProperty("dateTime").GetString());
        var props = root.GetProperty("extendedProperties").GetProperty("private");
        Assert.Equal("tasklog", props.GetProperty("managed_by").GetString());
        Assert.Equal(taskId.ToString(), props.GetProperty("taskId").GetString());
        var reminders = root.GetProperty("reminders");
        Assert.False(reminders.GetProperty("useDefault").GetBoolean());
        Assert.Equal(0, reminders.GetProperty("overrides").GetArrayLength());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task A_gone_event_is_not_an_error_for_patch_and_delete(HttpStatusCode status)
    {
        var handler = new Recorder((status, """{"error":{"code":404,"status":"NOT_FOUND"}}"""));
        var client = Client(handler);
        var e = new GoogleEventWrite(Guid.NewGuid(), "⚡ x", "5", "", DateTime.UtcNow, DateTime.UtcNow.AddMinutes(30));

        Assert.False(await client.PatchEventAsync(AccessToken, "gone/id", e, CancellationToken.None));
        await client.DeleteEventAsync(AccessToken, "gone/id", CancellationToken.None);

        Assert.Equal(HttpMethod.Patch, handler.Requests[0].Request.Method);
        Assert.EndsWith("/events/gone%2Fid", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.Equal(HttpMethod.Delete, handler.Requests[1].Request.Method);
    }

    [Fact]
    public async Task Other_failures_carry_only_googles_short_code()
    {
        var handler = new Recorder((HttpStatusCode.Forbidden,
            """{"error":{"code":403,"status":"PERMISSION_DENIED","message":"Komanda görüşü is private"}}"""));

        var ex = await Assert.ThrowsAsync<GoogleApiException>(() =>
            Client(handler).ListEventsAsync(AccessToken, DateTime.UtcNow, DateTime.UtcNow.AddDays(1), false, CancellationToken.None));

        Assert.Equal("Google events.list failed (403): PERMISSION_DENIED", ex.Message);
    }
}
