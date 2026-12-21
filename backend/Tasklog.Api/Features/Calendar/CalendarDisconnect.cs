using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Calendar;

/// <param name="RemovedEvents">How many of today's and later Tasklog events were deleted in Google.</param>
/// <param name="EventsFailed">Google could not be reached for that: the events stay in the calendar.</param>
public sealed record DisconnectResult(int RemovedEvents, bool EventsFailed);

/// <summary>
/// Disconnecting Google Calendar, the same for the bot's "Bağlantını kəs"
/// and POST /api/calendar/disconnect:
/// 1. today's and later events of this app (managed_by = tasklog) are deleted
///    in Google, best effort; earlier days' events stay (the history);
/// 2. the tasks forget their event ids (a later connect starts clean);
/// 3. the stored token goes, then Google is asked to revoke it (best effort).
/// </summary>
public sealed class CalendarDisconnect(
    AppDbContext db,
    CalendarAccess access,
    TodayBlocks todayBlocks,
    IGoogleCalendarClient google,
    ILogger<CalendarDisconnect> log)
{
    /// <summary>How far ahead to look for our events (the planner only plans today; this is plenty).</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(366);

    public async Task<DisconnectResult> RunAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var (removed, failed) = await RemoveEventsAsync(nowUtc, tz, ct);

        // Bookkeeping only (no history): the events are gone or will never be touched again.
        foreach (var task in await db.Tasks.Where(t => t.CalendarEventId != null).ToListAsync(ct))
            task.CalendarEventId = null;

        var row = await db.CalendarConnections.SingleAsync(c => c.Id == CalendarConnection.SingletonId, ct);
        var protectedToken = row.ProtectedRefreshToken;
        row.ProtectedRefreshToken = null;
        row.ConnectedAt = null;
        row.LastError = null;
        row.LastErrorNotifiedAt = null;
        await db.SaveChangesAsync(ct);
        access.Disconnected();
        todayBlocks.Forget();
        log.LogInformation("Google Calendar disconnected; {Count} event(s) removed", removed);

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

        return new DisconnectResult(removed, failed);
    }

    private async Task<(int Removed, bool Failed)> RemoveEventsAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        if (!access.IsEnabled || !await access.IsConnectedAsync(ct)) return (0, false);

        var removed = 0;
        try
        {
            var token = await access.GetAccessTokenAsync(ct);
            if (token is null) return (0, true);

            var from = TimeZoneResolver.StartOfDayUtc(TimeZoneResolver.LocalDate(nowUtc, tz), tz);
            foreach (var e in await google.ListEventsAsync(token, from, from + Ahead, onlyOurs: true, ct))
            {
                await google.DeleteEventAsync(token, e.Id, ct);
                removed++;
            }

            return (removed, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Google Calendar: removing our events on disconnect failed: {Error}", CalendarAccess.Describe(ex));
            return (removed, true);
        }
    }
}
