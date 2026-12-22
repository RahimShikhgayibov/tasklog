using System.Text;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Telegram;

namespace Tasklog.Api.Features.Calendar;

/// <summary>
/// A meeting added during the day may land on a plan block. Every 20 minutes,
/// between 08:30 and 21:00 (the user's time), while the calendar is connected
/// and today has a plan, this reads the day from Google and compares it with
/// today's blocks held in memory (<see cref="TodayBlocks"/>).
///
/// Neon's free plan: no clash means no database query at all. Only a clash
/// opens the database: the clashing blocks are cleared and each is placed
/// again on its own (the other blocks stay), then the calendar is synced.
/// A locked block stays put, without a message, and so does an Adi task's
/// block: the user placed it.
/// Telegram hears about it only when the moved block starts within two hours
/// (or should already have started); other moves are silent (see /plan).
/// </summary>
public sealed class CalendarConflictWatcher(
    IServiceScopeFactory scopes,
    GoogleCalendarSettings settings,
    TelegramSettings telegramSettings,
    CalendarAccess access,
    TodayBlocks todayBlocks,
    PlannerOptions options,
    TimeProvider clock,
    ILogger<CalendarConflictWatcher> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(20);
    public static readonly TimeOnly From = new(8, 30);
    public static readonly TimeOnly Until = new(21, 0);
    public static readonly TimeSpan NotifyWithin = TimeSpan.FromHours(2);

    /// <summary>The user's day, as the bot counts it.</summary>
    private TimeZoneInfo Tz => telegramSettings.TimeZone;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        foreach (var problem in settings.Problems) log.LogWarning("Google Calendar is off: {Problem}", problem);
        if (!settings.IsEnabled) return;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, clock, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await CheckAsync(ct);
        }
    }

    /// <summary>One round. Never throws. Returns how many blocks were moved.</summary>
    internal async Task<int> CheckAsync(CancellationToken ct)
    {
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var time = TimeOnly.FromDateTime(BotTexts.ToLocal(now, Tz));
            if (time < From || time >= Until) return 0;
            if (!await access.IsConnectedAsync(ct)) return 0;

            var today = TimeZoneResolver.LocalDate(now, Tz);
            var blocks = await TodayBlocksAsync(today, ct);
            var ahead = blocks.Where(b => b.EndUtc > now && b.Movable).ToList();
            if (ahead.Count == 0) return 0; // no plan today, or it is over

            // Google only: no database.
            BusyDay day;
            await using (var scope = scopes.CreateAsyncScope())
                day = await scope.ServiceProvider.GetRequiredService<GoogleCalendarReader>().ReadDayAsync(today, Tz, ct);
            if (day.Failed) return 0;

            var margin = TimeSpan.FromMinutes(options.BusyMarginMinutes);
            var clashes = ahead
                .Select(b => (Block: b, Meeting: day.Events.FirstOrDefault(m => b.StartUtc < m.EndUtc + margin && m.StartUtc - margin < b.EndUtc)))
                .Where(x => x.Meeting is not null)
                .Select(x => (x.Block, Meeting: x.Meeting!))
                .ToList();
            if (clashes.Count == 0) return 0;

            return await MoveAsync(clashes, now, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Google Calendar conflict check failed");
            return 0;
        }
    }

    /// <summary>From memory; after a restart, read from the database once.</summary>
    private async Task<IReadOnlyList<TodayBlock>> TodayBlocksAsync(DateOnly today, CancellationToken ct)
    {
        if (todayBlocks.Current is { } current) return current.Day == today ? current.Blocks : [];

        var start = TimeZoneResolver.StartOfDayUtc(today, Tz);
        var end = TimeZoneResolver.StartOfDayUtc(today.AddDays(1), Tz);
        await using var scope = scopes.CreateAsyncScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Tasks.AsNoTracking()
            .Where(t => !t.IsCompleted && t.PlannedStart >= start && t.PlannedStart < end && t.PlannedEnd != null)
            .Select(t => new TodayBlock(t.Id, t.Title, t.Kind, t.IsPlanLocked, t.PlannedStart!.Value, t.PlannedEnd!.Value))
            .ToListAsync(ct);
        todayBlocks.Set(today, loaded);
        return todayBlocks.Current!.Value.Blocks;
    }

    private async Task<int> MoveAsync(List<(TodayBlock Block, BusyEvent Meeting)> clashes, DateTime now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var planner = services.GetRequiredService<DayPlanService>();

        var ids = clashes.Select(c => c.Block.TaskId).ToList();
        var tasks = await db.Tasks.Where(t => ids.Contains(t.Id) && !t.IsCompleted && t.Kind != TaskKind.Normal && !t.IsPlanLocked && t.PlannedStart != null).ToListAsync(ct);
        if (tasks.Count == 0)
        {
            todayBlocks.Forget(); // memory was out of date: read again next time
            return 0;
        }

        var before = tasks.ToDictionary(t => t.Id, t => t.PlannedStart!.Value);

        // Clear them all first, so one moved block can use the place another one leaves.
        foreach (var task in tasks)
        {
            task.ClearPlan();
        }
        await db.SaveChangesAsync(ct);

        foreach (var task in tasks.OrderBy(t => before[t.Id]))
        {
            await planner.PlaceAsync(task, hadBlock: true, now, Tz, ct);
            await db.SaveChangesAsync(ct); // so the next one sees this block
        }

        await services.GetRequiredService<CalendarSync>().SyncTodayAsync(now, Tz, ct);
        log.LogInformation("Google Calendar: {Count} plan block(s) moved off a new meeting", tasks.Count);

        // Only what is about to happen is worth a message.
        var message = new StringBuilder();
        foreach (var task in tasks.Where(t => before[t.Id] <= now + NotifyWithin).OrderBy(t => before[t.Id]))
        {
            var meeting = clashes.First(c => c.Block.TaskId == task.Id).Meeting;
            if (message.Length > 0) message.Append('\n');
            message.Append($"📅 Yeni görüş: {BotTexts.Span(meeting.StartUtc, meeting.EndUtc, Tz)}. ");
            message.Append($"{BotTexts.KindPrefix(task.Kind)}{BotTexts.Escape(BotTexts.Short(task.Title, 100))} ");
            message.Append(task.PlannedStart is { } s && task.PlannedEnd is { } e
                ? $"{BotTexts.Span(s, e, Tz)}-a keçdi."
                : "üçün bu gün yer qalmadı.");
        }

        if (message.Length > 0) await CalendarAccess.TellAsync(services, db, message.ToString(), ct);
        return tasks.Count;
    }
}
