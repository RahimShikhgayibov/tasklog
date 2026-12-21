using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Tasklog.Api.Features.Calendar;

namespace Tasklog.Api.Tests;

/// <summary>
/// <see cref="BotApp"/> with Google Calendar configured and Google itself
/// replaced by <see cref="FakeGoogleCalendarClient"/>.
/// </summary>
public sealed class CalendarApp : BotApp
{
    public const string PublicUrl = "https://tasklog.test";

    public FakeGoogleCalendarClient Google { get; } = new();

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfiguration =>
    [
        new("Google:ClientId", "client-123.apps.googleusercontent.com"),
        new("Google:ClientSecret", "GOCSPX-test-secret"),
        new("App:PublicUrl", PublicUrl)
    ];

    protected override void ConfigureExtraServices(IServiceCollection services)
    {
        services.RemoveAll<IGoogleCalendarClient>();
        services.AddSingleton<IGoogleCalendarClient>(Google);

        // Like the bot's scheduler: it would react to the shared fake clock. Tests run their own (Watcher()).
        foreach (var d in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) &&
                                              d.ImplementationType == typeof(CalendarConflictWatcher)).ToList())
            services.Remove(d);
    }

    /// <summary>A conflict watcher on the app's services, driven by the test (not started).</summary>
    public CalendarConflictWatcher Watcher() => ActivatorUtilities.CreateInstance<CalendarConflictWatcher>(Factory.Services);

    /// <summary>A client that does not follow redirects (to look at them), not logged in.</summary>
    public HttpClient NoRedirects()
    {
        var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Time-Zone", TasklogApp.TimeZone);
        return client;
    }

    private HttpClient? _loggedIn;

    /// <summary>A logged-in client that does not follow redirects.</summary>
    public async Task<HttpClient> LoggedInNoRedirectsAsync()
    {
        if (_loggedIn is not null) return _loggedIn;
        var client = NoRedirects();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { password = TasklogApp.Password }, TasklogApp.Json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return _loggedIn = client;
    }

    /// <summary>The state /connect puts into Google's URL.</summary>
    public async Task<string> NewStateAsync()
    {
        var response = await (await LoggedInNoRedirectsAsync()).GetAsync("/api/calendar/connect");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return QueryHelpers.ParseQuery(response.Headers.Location!.Query)["state"]!;
    }

    /// <summary>The whole connect flow, the way the browser goes through it.</summary>
    public async Task ConnectAsync()
    {
        var state = await NewStateAsync();
        var response = await (await LoggedInNoRedirectsAsync())
            .GetAsync($"/api/calendar/callback?code=4%2Ftest-code&state={Uri.EscapeDataString(state)}");
        Assert.Equal("/?calendar=connected", response.Headers.Location?.ToString());
    }

    public async Task DisconnectAsync()
    {
        var response = await (await LoggedInNoRedirectsAsync()).PostAsync("/api/calendar/disconnect", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}

/// <summary>Stands in for Google: an in-memory primary calendar, and a record of every call.</summary>
public sealed class FakeGoogleCalendarClient : IGoogleCalendarClient
{
    public const string RefreshToken = "1//fake-refresh-token-DO-NOT-STORE";

    public sealed class Event
    {
        public required string Id { get; init; }
        public string? Summary { get; set; }
        public string? ColorId { get; set; }
        public string? Description { get; set; }
        public DateTime? StartUtc { get; set; }
        public DateTime? EndUtc { get; set; }
        public bool AllDay { get; init; }
        public string? Status { get; set; } = "confirmed";
        public string? Transparency { get; init; }
        public bool Declined { get; init; }
        public Dictionary<string, string> Private { get; init; } = [];

        public Guid? TaskId => Private.TryGetValue(GoogleCalendarClient.TaskIdProperty, out var id) ? Guid.Parse(id) : null;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Event> _events = [];
    private readonly List<string> _calls = [];
    private int _nextId;

    /// <summary>Thrown by the next refresh, list or write while set.</summary>
    public Exception? RefreshFailure { get; set; }
    public Exception? ListFailure { get; set; }
    public Exception? WriteFailure { get; set; }

    /// <summary>What the token exchange answers.</summary>
    public string? ExchangeRefreshToken { get; set; } = RefreshToken;

    public IReadOnlyList<string> Calls { get { lock (_lock) return _calls.ToList(); } }

    public IReadOnlyList<Event> Events { get { lock (_lock) return _events.Values.ToList(); } }

    /// <summary>Our own blocks (managed_by = tasklog).</summary>
    public IReadOnlyList<Event> Blocks => Events.Where(e => e.TaskId is not null).ToList();

    public Event? BlockOf(Guid taskId) => Blocks.SingleOrDefault(e => e.TaskId == taskId);

    public void ClearCalls() { lock (_lock) _calls.Clear(); }

    public void Reset()
    {
        lock (_lock)
        {
            _events.Clear();
            _calls.Clear();
        }

        RefreshFailure = ListFailure = WriteFailure = null;
        ExchangeRefreshToken = RefreshToken;
    }

    /// <summary>Someone else's event in the user's calendar (a meeting).</summary>
    public Event AddMeeting(string title, DateTime startUtc, DateTime endUtc,
        bool allDay = false, string status = "confirmed", string? transparency = null, bool declined = false,
        Dictionary<string, string>? privateProps = null)
    {
        lock (_lock)
        {
            var e = new Event
            {
                Id = $"meeting-{++_nextId}",
                Summary = title,
                StartUtc = allDay ? null : startUtc,
                EndUtc = allDay ? null : endUtc,
                AllDay = allDay,
                Status = status,
                Transparency = transparency,
                Declined = declined,
                Private = privateProps ?? []
            };
            _events[e.Id] = e;
            return e;
        }
    }

    /// <summary>Deleted for good: Google answers 404.</summary>
    public void Remove(string eventId) { lock (_lock) _events.Remove(eventId); }

    /// <summary>Deleted in the calendar the usual way: kept as "cancelled", left out of lists.</summary>
    public void Cancel(string eventId) { lock (_lock) _events[eventId].Status = "cancelled"; }

    /// <summary>An event put on another day by hand.</summary>
    public void MoveTo(string eventId, DateTime startUtc, DateTime endUtc)
    {
        lock (_lock)
        {
            _events[eventId].StartUtc = startUtc;
            _events[eventId].EndUtc = endUtc;
        }
    }

    private void Record(string call) { lock (_lock) _calls.Add(call); }

    public Task<GoogleTokens> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        Record("exchange");
        return Task.FromResult(new GoogleTokens("ya29.access-from-code", 3599, ExchangeRefreshToken));
    }

    public Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        Record("refresh");
        if (RefreshFailure is { } failure) throw failure;
        Assert.Equal(RefreshToken, refreshToken);
        return Task.FromResult(new GoogleTokens("ya29.access-" + Guid.NewGuid().ToString("N")[..6], 3599, null));
    }

    public Task RevokeAsync(string token, CancellationToken ct)
    {
        Record("revoke");
        Assert.Equal(RefreshToken, token);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<GoogleEvent>> ListEventsAsync(string accessToken, DateTime fromUtc, DateTime toUtc, bool onlyOurs, CancellationToken ct)
    {
        Record(onlyOurs ? "list-ours" : "list");
        if (ListFailure is { } failure) throw failure;
        lock (_lock)
        {
            IReadOnlyList<GoogleEvent> result = _events.Values
                .Where(e => e.Status != "cancelled" || !onlyOurs) // like Google without showDeleted (meetings: to test the filter)
                .Where(e => !onlyOurs || e.Private.GetValueOrDefault(GoogleCalendarClient.ManagedBy) == GoogleCalendarClient.ManagedByValue)
                .Where(e => e.AllDay || (e.StartUtc < toUtc && e.EndUtc > fromUtc))
                .OrderBy(e => e.StartUtc)
                .Select(e => new GoogleEvent(e.Id, e.Summary, e.Status, e.Transparency, e.StartUtc, e.EndUtc, e.AllDay, e.Declined,
                    new Dictionary<string, string>(e.Private)))
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<GoogleEvent?> GetEventAsync(string accessToken, string eventId, CancellationToken ct)
    {
        Record("get");
        if (ListFailure is { } failure) throw failure;
        lock (_lock)
        {
            return Task.FromResult(_events.TryGetValue(eventId, out var e)
                ? new GoogleEvent(e.Id, e.Summary, e.Status, e.Transparency, e.StartUtc, e.EndUtc, e.AllDay, e.Declined,
                    new Dictionary<string, string>(e.Private))
                : null);
        }
    }

    public Task<string> InsertEventAsync(string accessToken, GoogleEventWrite w, CancellationToken ct)
    {
        Record("insert");
        if (WriteFailure is { } failure) throw failure;
        lock (_lock)
        {
            var e = new Event { Id = $"block-{++_nextId}", Private = Marker(w.TaskId) };
            Apply(e, w);
            _events[e.Id] = e;
            return Task.FromResult(e.Id);
        }
    }

    public Task<bool> PatchEventAsync(string accessToken, string eventId, GoogleEventWrite w, CancellationToken ct)
    {
        Record("patch");
        if (WriteFailure is { } failure) throw failure;
        lock (_lock)
        {
            if (!_events.TryGetValue(eventId, out var e)) return Task.FromResult(false);
            Apply(e, w);
            return Task.FromResult(true);
        }
    }

    public Task DeleteEventAsync(string accessToken, string eventId, CancellationToken ct)
    {
        Record("delete");
        if (WriteFailure is { } failure) throw failure;
        lock (_lock) _events.Remove(eventId);
        return Task.CompletedTask;
    }

    private static Dictionary<string, string> Marker(Guid taskId) => new()
    {
        [GoogleCalendarClient.ManagedBy] = GoogleCalendarClient.ManagedByValue,
        [GoogleCalendarClient.TaskIdProperty] = taskId.ToString()
    };

    private static void Apply(Event e, GoogleEventWrite w)
    {
        e.Summary = w.Summary;
        e.ColorId = w.ColorId;
        e.Description = w.Description;
        e.StartUtc = w.StartUtc;
        e.EndUtc = w.EndUtc;
    }
}
