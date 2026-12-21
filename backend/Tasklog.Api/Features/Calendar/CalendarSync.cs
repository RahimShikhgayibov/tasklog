using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Calendar;

/// <summary>
/// Puts today's plan blocks into Google Calendar, after the database has been
/// saved. It compares today's blocks with this app's own events
/// (managed_by = tasklog) and fixes the difference:
/// a block without an event → create; an event at the wrong time → PATCH;
/// an event whose task has no block any more → delete, except for a completed
/// task, whose event stays with "✅ " in front (the day's history).
///
/// Best effort: a Google failure is recorded and the database change stays;
/// the next sync compares again and repairs what is missing. Never throws.
/// </summary>
public sealed class CalendarSync(
    AppDbContext db,
    CalendarAccess access,
    IGoogleCalendarClient google,
    GoogleCalendarSettings settings,
    TodayBlocks todayBlocks,
    ILogger<CalendarSync> log)
{
    public const string DeepColor = "9";  // blueberry
    public const string QuickColor = "5"; // banana
    public const string DonePrefix = "✅ ";

    /// <summary>One sync at a time, so two can never create the same event twice.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task SyncTodayAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        if (!access.IsEnabled) return;

        await Gate.WaitAsync(ct);
        try
        {
            if (!await access.IsConnectedAsync(ct)) return;
            await SyncAsync(nowUtc, tz, ct);
            access.RecordSuccess();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (ex is GoogleApiException { StatusCode: 401 }) access.DropAccessToken();
            access.RecordFailure(ex);
            log.LogWarning("Google Calendar sync failed: {Error}", CalendarAccess.Describe(ex));
        }
        finally
        {
            Gate.Release();
        }

        await SaveAsync(ct);
    }

    private async Task SyncAsync(DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var day = TimeZoneResolver.LocalDate(nowUtc, tz);
        var start = TimeZoneResolver.StartOfDayUtc(day, tz);
        var end = TimeZoneResolver.StartOfDayUtc(day.AddDays(1), tz);

        // The database first: it is the truth, and the conflict check keeps today's blocks in memory.
        var tasks = await db.Tasks
            .Where(t => (t.PlannedStart >= start && t.PlannedStart < end) || t.CalendarEventId != null)
            .ToListAsync(ct);
        bool HasBlockToday(TaskItem t) =>
            !t.IsCompleted && t.PlannedStart >= start && t.PlannedStart < end && t.PlannedEnd > t.PlannedStart;
        todayBlocks.Set(day, tasks.Where(HasBlockToday).Select(t => new TodayBlock(t.Id, t.Title, t.Kind, t.PlannedStart!.Value, t.PlannedEnd!.Value)));

        var token = await access.GetAccessTokenAsync(ct);
        if (token is null) return; // the connection just broke (handled by CalendarAccess)

        var ours = await google.ListEventsAsync(token, start, end, onlyOurs: true, ct);

        // Events of tasks not loaded yet (completed or moved): load those tasks; deleted ones stay unknown.
        var unknown = ours.Select(TaskIdOf).OfType<Guid>().Where(id => tasks.All(t => t.Id != id)).Distinct().ToList();
        if (unknown.Count > 0) tasks.AddRange(await db.Tasks.Where(t => unknown.Contains(t.Id)).ToListAsync(ct));
        var byId = tasks.ToDictionary(t => t.Id);
        var handled = new HashSet<string>();

        // 1. Every block today has its event, at the right time.
        foreach (var task in tasks.Where(HasBlockToday))
        {
            var write = ToWrite(task);
            var existing = ours.FirstOrDefault(e => e.Id == task.CalendarEventId)
                           ?? ours.FirstOrDefault(e => TaskIdOf(e) == task.Id && !handled.Contains(e.Id));

            if (existing is not null)
            {
                handled.Add(existing.Id);
                if (Differs(existing, write) && !await google.PatchEventAsync(token, existing.Id, write, ct))
                    existing = null; // deleted in between: create it again
            }
            else if (task.CalendarEventId is { } linked && await google.PatchEventAsync(token, linked, write, ct))
            {
                // Its event was outside today (moved by hand to another day): brought back.
                handled.Add(linked);
                continue;
            }

            task.CalendarEventId = existing?.Id ?? await google.InsertEventAsync(token, write, ct);
        }

        // 2. Our events today without a block: ✅ for a completed task, otherwise gone.
        foreach (var e in ours.Where(e => !handled.Contains(e.Id)))
        {
            var task = TaskIdOf(e) is { } id ? byId.GetValueOrDefault(id) : null;
            if (task is { IsCompleted: true } && e.StartUtc is { } s && e.EndUtc is { } f)
            {
                if (e.Summary?.StartsWith(DonePrefix, StringComparison.Ordinal) != true)
                    await google.PatchEventAsync(token, e.Id, ToWrite(task, s, f, done: true), ct);
            }
            else
            {
                await google.DeleteEventAsync(token, e.Id, ct);
            }

            if (task is not null && task.CalendarEventId == e.Id) task.CalendarEventId = null;
        }

        // 3. Links to events outside today (a block from an earlier day, cleared since): gone, unless done.
        foreach (var task in tasks.Where(t => t.CalendarEventId is not null && !HasBlockToday(t) && !handled.Contains(t.CalendarEventId)))
        {
            if (!task.IsCompleted) await google.DeleteEventAsync(token, task.CalendarEventId!, ct);
            task.CalendarEventId = null;
        }
    }

    /// <summary>
    /// One save for the event links (bookkeeping: no history, UpdatedAt stays)
    /// and the sync time / error. Also after a failure, so the links already
    /// made are kept. Never throws.
    /// </summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            var row = await db.CalendarConnections.FindAsync([CalendarConnection.SingletonId], ct);
            if (row is not null) access.CopyStatusTo(row);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Google Calendar: could not store the sync result: {Error}", ex.GetType().Name);
        }
    }

    private GoogleEventWrite ToWrite(TaskItem task) => ToWrite(task, task.PlannedStart!.Value, task.PlannedEnd!.Value, done: false);

    private GoogleEventWrite ToWrite(TaskItem task, DateTime startUtc, DateTime endUtc, bool done) => new(
        task.Id,
        (done ? DonePrefix : "") + (task.Kind == TaskKind.Deep ? "🎯 " : "⚡ ") + task.Title,
        task.Kind == TaskKind.Deep ? DeepColor : QuickColor,
        settings.PublicUrl + "/",
        startUtc,
        endUtc);

    private static bool Differs(GoogleEvent e, GoogleEventWrite w) =>
        e.Summary != w.Summary || e.StartUtc != w.StartUtc || e.EndUtc != w.EndUtc;

    private static Guid? TaskIdOf(GoogleEvent e) =>
        e.PrivateProperties.TryGetValue(GoogleCalendarClient.TaskIdProperty, out var raw) && Guid.TryParse(raw, out var id) ? id : null;
}
