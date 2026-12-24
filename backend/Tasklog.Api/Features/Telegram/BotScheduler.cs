using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Plans;

namespace Tasklog.Api.Features.Telegram;

public enum BotMessageKind
{
    MorningBrief,
    EveningSummary
}

/// <summary>
/// Sends the morning brief (08:30) and the evening summary (21:00), in the
/// user's time zone.
///
/// Neon's free plan: the database must be able to sleep. So this service waits
/// in memory until the next send time and opens the database only then — no
/// polling. When the instance was asleep at send time and wakes up later the
/// same morning (before 12:00) or evening (before midnight), the message goes
/// out late, once: a startup check looks at the database a single time, and
/// only inside those windows.
/// </summary>
public sealed class BotScheduler(
    IServiceScopeFactory scopes,
    TelegramSettings settings,
    TimeProvider clock,
    ILogger<BotScheduler> log) : BackgroundService
{
    private sealed record Slot(BotMessageKind Kind, TimeOnly At, TimeOnly Until);

    // "Until" is exclusive; TimeOnly.MaxValue = until midnight.
    private static readonly Slot[] Slots =
    [
        new(BotMessageKind.MorningBrief, new TimeOnly(8, 30), new TimeOnly(12, 0)),
        new(BotMessageKind.EveningSummary, new TimeOnly(21, 0), TimeOnly.MaxValue)
    ];

    private TimeZoneInfo Tz => settings.TimeZone;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!settings.IsEnabled) return;

        // The cursor is "the last moment already looked at". Each round waits
        // for the first send time after it, so no slot is skipped even if the
        // clock moves on while this code runs.
        var cursor = clock.GetUtcNow().UtcDateTime;
        await CatchUpAsync(ct);

        while (!ct.IsCancellationRequested)
        {
            var (atUtc, kind) = NextSlotAfter(cursor);
            // A loop, because a timer may fire a moment early, before the window opens.
            TimeSpan wait;
            while ((wait = atUtc - clock.GetUtcNow().UtcDateTime) > TimeSpan.Zero)
            {
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var delay = Task.Delay(wait, clock, timer.Token);

                // A timer counts from when it is set, not from when "wait" was measured. If the
                // clock passed the send time in between, it would wait a whole "wait" too long.
                if (clock.GetUtcNow().UtcDateTime >= atUtc)
                {
                    timer.Cancel();
                    break;
                }

                try
                {
                    await delay;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            await SendIfDueAsync(kind, ct);
            cursor = atUtc;
        }
    }

    /// <summary>
    /// Startup: inside a send window (08:30–12:00 or 21:00–24:00) a message
    /// not sent yet today goes out now. Outside the windows the database is
    /// not touched.
    /// </summary>
    internal async Task CatchUpAsync(CancellationToken ct)
    {
        var time = TimeOnly.FromDateTime(BotTexts.ToLocal(clock.GetUtcNow().UtcDateTime, Tz));
        foreach (var slot in Slots.Where(s => InWindow(s, time)))
            await SendIfDueAsync(slot.Kind, ct);
    }

    /// <summary>
    /// Sends the message if it is inside its window, the chat is linked
    /// (/start) and it has not gone out today. Never throws: a failure is
    /// logged and the scheduler carries on.
    /// </summary>
    internal async Task SendIfDueAsync(BotMessageKind kind, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var slot = Slots.Single(s => s.Kind == kind);
        if (!InWindow(slot, TimeOnly.FromDateTime(BotTexts.ToLocal(now, Tz)))) return;

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var telegram = scope.ServiceProvider.GetRequiredService<ITelegramClient>();

            var state = await db.BotStates.SingleAsync(b => b.Id == BotState.SingletonId, ct);
            if (state.LinkedChatId is not { } chatId) return; // /start not written yet

            var today = BotTexts.LocalDate(now, Tz);
            var lastSent = kind == BotMessageKind.MorningBrief ? state.LastMorningBriefOn : state.LastEveningSummaryOn;
            if (lastSent == today) return;

            // Nobody may have opened the site yet today: the plans' tasks belong in the message.
            await scope.ServiceProvider.GetRequiredService<PlanDays>().TryEnsureTodayAsync();

            if (kind == BotMessageKind.MorningBrief)
            {
                // Plan the day first, in the same scope (one database opening). A failed plan
                // must not cost the brief: it then goes out without the plan.
                var plan = await TryPlanAsync(scope.ServiceProvider, now, ct);
                var agenda = await TodayAgenda.LoadAsync(db, now, Tz, ct);
                await telegram.SendMessageAsync(chatId, BotTexts.MorningBrief(agenda, Tz, plan), null, ct);
                state.LastMorningBriefOn = today;
            }
            else
            {
                var agenda = await TodayAgenda.LoadAsync(db, now, Tz, ct);
                var startOfToday = BotTexts.StartOfDayUtc(today, Tz);
                var completedToday = await db.Tasks.CountAsync(t => t.IsCompleted && t.CompletedAt >= startOfToday, ct);
                var (html, keyboard) = BotTexts.EveningSummary(
                    today, completedToday, agenda.Tasks.Count, agenda.Tasks.Count(t => t.PlanId is not null));
                await telegram.SendMessageAsync(chatId, html, keyboard, ct);
                state.LastEveningSummaryOn = today;
            }

            // The message is out: record that even if shutdown has begun, or it goes out twice.
            await db.SaveChangesAsync(CancellationToken.None);
            log.LogInformation("Telegram {Kind} sent", kind);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Telegram {Kind} failed", kind);
        }
    }

    private async Task<DayPlanView?> TryPlanAsync(IServiceProvider services, DateTime now, CancellationToken ct)
    {
        try
        {
            return await services.GetRequiredService<DayPlanService>().PlanDayAsync(now, Tz, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Day plan failed; the morning brief goes out without it");
            // Drop the half-made plan, but keep BotState tracked: its "sent today" date is saved after the brief.
            foreach (var entry in services.GetRequiredService<AppDbContext>().ChangeTracker.Entries<TaskItem>().ToList())
                entry.State = EntityState.Detached;
            return null;
        }
    }

    private static bool InWindow(Slot slot, TimeOnly time) => time >= slot.At && time < slot.Until;

    /// <summary>The first send time strictly after <paramref name="afterUtc"/>.</summary>
    internal (DateTime AtUtc, BotMessageKind Kind) NextSlotAfter(DateTime afterUtc)
    {
        var day = BotTexts.LocalDate(afterUtc, Tz);
        for (var offset = 0; offset <= 2; offset++)
        {
            foreach (var slot in Slots)
            {
                var at = BotTexts.LocalToUtc(day.AddDays(offset), slot.At, Tz);
                if (at > afterUtc) return (at, slot.Kind);
            }
        }

        throw new InvalidOperationException("No send time in the next two days."); // cannot happen
    }
}
