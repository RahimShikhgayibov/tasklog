using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;

namespace Tasklog.Api.Features.Calendar;

/// <summary>
/// Reads a day of the user's primary calendar from Google and keeps only real
/// busy time. Touches no database (the conflict check depends on that); the
/// sync time and error are kept in <see cref="CalendarAccess"/>.
/// </summary>
public sealed class GoogleCalendarReader(CalendarAccess access, IGoogleCalendarClient google, ILogger<GoogleCalendarReader> log)
{
    /// <summary>
    /// The day's meetings. Not connected: an empty day. A Google failure: an
    /// empty day marked <see cref="BusyDay.Failed"/>, and the error kept.
    /// </summary>
    public async Task<BusyDay> ReadDayAsync(DateOnly day, TimeZoneInfo tz, CancellationToken ct)
    {
        if (!access.IsEnabled) return BusyDay.Free;
        try
        {
            var token = await access.GetAccessTokenAsync(ct);
            if (token is null) return BusyDay.Free; // not connected

            var from = TimeZoneResolver.StartOfDayUtc(day, tz);
            var to = TimeZoneResolver.StartOfDayUtc(day.AddDays(1), tz);
            var events = await google.ListEventsAsync(token, from, to, onlyOurs: false, ct);
            access.RecordSuccess();

            return new BusyDay(events
                .Where(IsBusy)
                .Select(e => new BusyEvent(string.IsNullOrWhiteSpace(e.Summary) ? "(adsız)" : e.Summary.Trim(), e.StartUtc!.Value, e.EndUtc!.Value))
                .OrderBy(e => e.StartUtc)
                .ToList(), Failed: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (ex is GoogleApiException { StatusCode: 401 }) access.DropAccessToken();
            access.RecordFailure(ex);
            // Only the error: never an event's text.
            log.LogWarning("Google Calendar read failed: {Error}", CalendarAccess.Describe(ex));
            return new BusyDay([], Failed: true);
        }
    }

    /// <summary>
    /// Busy = a timed event the user takes part in. Not busy: this app's own
    /// blocks, cancelled events, events marked "free", all-day events, and
    /// meetings the user declined.
    /// </summary>
    public static bool IsBusy(GoogleEvent e) =>
        e.PrivateProperties.GetValueOrDefault(GoogleCalendarClient.ManagedBy) != GoogleCalendarClient.ManagedByValue
        && e.Status != "cancelled"
        && e.Transparency != "transparent"
        && !e.IsAllDay
        && e.StartUtc is { } start && e.EndUtc is { } end && end > start
        && !e.DeclinedByMe;
}

/// <summary>
/// The planner's busy time from Google Calendar. Adds the sync time and error
/// to the connection row in this scope's database context, so the planner's
/// own save writes them (no extra round trip).
/// </summary>
public sealed class GoogleBusySource(GoogleCalendarReader reader, CalendarAccess access, AppDbContext db) : IBusySource
{
    public async Task<BusyDay> GetDayAsync(DateOnly day, TimeZoneInfo tz, CancellationToken ct)
    {
        if (!await access.IsConnectedAsync(ct)) return BusyDay.Free;

        var result = await reader.ReadDayAsync(day, tz, ct);
        var row = await db.CalendarConnections.FindAsync([CalendarConnection.SingletonId], ct);
        if (row is not null) access.CopyStatusTo(row);
        return result;
    }
}
