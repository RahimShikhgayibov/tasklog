using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Calendar;
using Tasklog.Api.Features.Planner;
using Tasklog.Api.Features.Plans;
using Tasklog.Api.Features.Tasks;

namespace Tasklog.Api.Features.Telegram;

/// <summary>
/// Handles one Telegram update: a message (a command or lines of tasks) or a
/// button press. Tasks are created and changed through <see cref="TaskOperations"/>,
/// so the bot follows exactly the API's rules (and lands in the history).
/// </summary>
public sealed class TelegramBot(
    AppDbContext db,
    TaskOperations tasks,
    DayPlanService planner,
    PlannerOptions plannerOptions,
    ITelegramClient telegram,
    TelegramSettings settings,
    GoogleCalendarSettings calendarSettings,
    CalendarAccess calendar,
    CalendarDisconnect calendarDisconnect,
    PlanDays planDays,
    TimeProvider clock,
    ILogger<TelegramBot> log)
{
    private TimeZoneInfo Tz => settings.TimeZone;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task HandleAsync(TgUpdate update, CancellationToken ct)
    {
        // Only the owner. Others get no answer at all (and the database is not touched).
        var from = update.Message?.From?.Id ?? update.CallbackQuery?.From.Id;
        if (from != settings.AllowedUserId)
        {
            log.LogInformation("Telegram update {UpdateId} from another user ignored", update.UpdateId);
            return;
        }

        if (!await ClaimAsync(update.UpdateId, ct))
        {
            log.LogInformation("Telegram update {UpdateId} already handled; skipped", update.UpdateId);
            return;
        }

        await planDays.TryEnsureTodayAsync();

        try
        {
            if (update.CallbackQuery is { } callback) await OnButtonAsync(callback, ct);
            else if (update.Message is { } message) await OnMessageAsync(message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Answer Telegram with 200 anyway: a retry would be skipped as a repeat.
            log.LogError(ex, "Telegram update {UpdateId} failed", update.UpdateId);
            await TryTellAsync(update, ct);
        }
    }

    /// <summary>After this long without updates, Telegram may restart its update ids at random.</summary>
    public static readonly TimeSpan UpdateIdResetAfter = TimeSpan.FromDays(7);

    /// <summary>
    /// Marks the update as handled, atomically (one UPDATE): only the first of
    /// several copies of an update (Telegram resends while the instance wakes
    /// up) wins. The claim comes before the work, so a copy can never create
    /// tasks twice. Ids only grow, except after a week of silence, when
    /// Telegram picks the next one at random: then any id is accepted.
    /// </summary>
    private async Task<bool> ClaimAsync(long updateId, CancellationToken ct)
    {
        var now = Now;
        var silentSince = now - UpdateIdResetAfter;
        return await db.BotStates
            .Where(b => b.Id == BotState.SingletonId &&
                        (b.LastUpdateId < updateId || b.LastUpdateAt == null || b.LastUpdateAt < silentSince))
            .ExecuteUpdateAsync(s => s
                .SetProperty(b => b.LastUpdateId, updateId)
                .SetProperty(b => b.LastUpdateAt, now), ct) == 1;
    }

    // ================================================================ messages

    private async Task OnMessageAsync(TgMessage message, CancellationToken ct)
    {
        var chatId = message.Chat.Id;
        var text = message.Text?.Trim();

        if (string.IsNullOrEmpty(text))
        {
            await telegram.SendMessageAsync(chatId, "Hələlik yalnız mətn mesajlarını başa düşürəm.", null, ct);
            return;
        }

        if (text.StartsWith('/'))
        {
            await OnCommandAsync(chatId, text, ct);
            return;
        }

        await CreateTasksAsync(chatId, text, ct);
    }

    private async Task OnCommandAsync(long chatId, string text, CancellationToken ct)
    {
        // "/bugun@TasklogBot extra" → "/bugun"
        var command = text.Split([' ', '\n'], 2)[0].Split('@')[0].ToLowerInvariant();

        switch (command)
        {
            case "/start":
                var state = await db.BotStates.SingleAsync(b => b.Id == BotState.SingletonId, ct);
                state.LinkedChatId = chatId;
                await db.SaveChangesAsync(ct);
                await telegram.SendMessageAsync(chatId, BotTexts.Welcome, null, ct);
                break;

            case "/bugun" or "/bugün":
                var (listHtml, listKeyboard) = BotTexts.TodayList(await TodayAsync(ct), Tz);
                await telegram.SendMessageAsync(chatId, listHtml, listKeyboard, ct);
                break;

            case "/plan":
                // Re-plans (started and still valid blocks stay) and shows the day.
                var plan = await planner.PlanDayAsync(Now, Tz, ct);
                await telegram.SendMessageAsync(chatId, BotTexts.Plan(plan, Tz), null, ct);
                break;

            case "/indi":
                // The running block, else the next one; without a plan, the first task of the day.
                var (nowHtml, nowKeyboard) = await planner.CurrentOrNextAsync(Now, Tz, ct) is var (block, isCurrent)
                    ? BotTexts.NowBlock(block, isCurrent, Now, Tz, plannerOptions)
                    : BotTexts.Now(await TodayAsync(ct), Tz, plannerOptions);
                await telegram.SendMessageAsync(chatId, nowHtml, nowKeyboard, ct);
                break;

            case "/calendar":
                // No Google call: the status of the last read (the database only once after a restart).
                var (calendarHtml, calendarKeyboard) = await CalendarStatusAsync(ct);
                await telegram.SendMessageAsync(chatId, calendarHtml, calendarKeyboard, ct);
                break;

            default:
                await telegram.SendMessageAsync(chatId, "Bu komandanı tanımıram.\n\n" + BotTexts.Welcome, null, ct);
                break;
        }
    }

    /// <summary>Every non-empty line becomes a task, in quick-add syntax.</summary>
    private async Task CreateTasksAsync(long chatId, string text, CancellationToken ct)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count > BotTexts.MaxLinesPerMessage)
        {
            await telegram.SendMessageAsync(chatId,
                $"Bir mesajda ən çox {BotTexts.MaxLinesPerMessage} sətir ola bilər, bu mesajda {lines.Count} sətir var. " +
                "Heç nə yaradılmadı — mesajı bölüb yenidən göndər.", null, ct);
            return;
        }

        var categories = await db.Categories.AsNoTracking()
            .Select(c => new QuickAddCategory(c.Id, c.Name))
            .ToListAsync(ct);
        var names = categories.ToDictionary(c => c.Id, c => c.Name);

        foreach (var line in lines)
        {
            var parsed = QuickAddParser.Parse(line, categories, Now, Tz);
            var (task, validation) = await tasks.CreateAsync(new CreateTaskRequest(
                parsed.Title, null, parsed.Priority, parsed.DueAtUtc, parsed.CategoryId,
                [.. parsed.Tags], parsed.Recurrence, null, parsed.Kind, parsed.EstimateMinutes), ct);

            if (task is null)
            {
                await telegram.SendMessageAsync(chatId,
                    $"⚠️ Yaradılmadı: <i>{BotTexts.Escape(BotTexts.Short(line, 100))}</i>\n{BotTexts.Escape(validation.FirstError ?? "")}",
                    null, ct);
                continue;
            }

            var category = task.CategoryId is { } id ? names.GetValueOrDefault(id) : null;
            var (html, keyboard) = BotTexts.Created(task, category, Now, Tz, plannerOptions);
            await telegram.SendMessageAsync(chatId, html, keyboard, ct);
        }
    }

    // ================================================================ buttons

    private sealed record ButtonResult(string Toast, string? Html, InlineKeyboard? Keyboard = null);

    private async Task OnButtonAsync(TgCallbackQuery callback, CancellationToken ct)
    {
        ButtonResult result;
        try
        {
            result = await PressAsync(callback.Data ?? "", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Telegram button failed");
            result = new ButtonResult("Xəta baş verdi, bir az sonra yenə yoxla.", null);
        }

        // Always answer, or the button keeps spinning.
        await telegram.AnswerCallbackQueryAsync(callback.Id, result.Toast, ct);

        if (result.Html is not null && callback.Message is { } message)
            await EditAsync(message.Chat.Id, message.MessageId, result.Html, result.Keyboard, ct);
    }

    private Task<ButtonResult> PressAsync(string data, CancellationToken ct)
    {
        var colon = data.IndexOf(':');
        var (kind, arg) = colon < 0 ? (data, "") : (data[..colon], data[(colon + 1)..]);

        // "r:2026-12-21" (the summary's day); "r:today" from older messages = the day it is pressed.
        if (kind == "r" && arg == "today") return MoveRestToNextDayAsync(BotTexts.LocalDate(Now, Tz), ct);
        if (kind == "r" && DateOnly.TryParseExact(arg, BotTexts.DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return MoveRestToNextDayAsync(day, ct);
        if (kind == "cal") return CalendarButtonAsync(data, ct);
        if (!Guid.TryParse(arg, out var id)) return Task.FromResult(new ButtonResult("Bu düymə artıq işləmir.", null));

        return kind switch
        {
            "d" => DoneAsync(id, ct),
            "dl" => DoneFromListAsync(id, ct),
            "t" => TomorrowAsync(id, ct),
            "u" => UndoAsync(id, ct),
            "k" => ToggleKindAsync(id, ct),
            _ => Task.FromResult(new ButtonResult("Bu düymə artıq işləmir.", null))
        };
    }

    private async Task<(string Html, InlineKeyboard? Keyboard)> CalendarStatusAsync(CancellationToken ct)
    {
        var connected = calendarSettings.IsEnabled && await calendar.IsConnectedAsync(ct);
        return (BotTexts.CalendarStatus(calendarSettings.IsEnabled, connected, calendar.LastSyncAt, calendar.LastError,
                calendarSettings.ConnectUrl, Now, Tz),
            BotTexts.CalendarKeyboard(connected));
    }

    /// <summary>"Bağlantını kəs" under /calendar: asks first; only "Bəli" disconnects.</summary>
    private async Task<ButtonResult> CalendarButtonAsync(string data, CancellationToken ct)
    {
        var connected = calendarSettings.IsEnabled && await calendar.IsConnectedAsync(ct);
        switch (data)
        {
            case BotTexts.CalendarOffButtonData when connected:
                var (question, buttons) = BotTexts.CalendarOffQuestion();
                return new ButtonResult("", question, buttons);

            case BotTexts.CalendarOffYesData when connected:
                var result = await calendarDisconnect.RunAsync(Now, Tz, ct);
                return new ButtonResult("Bağlantı kəsildi",
                    BotTexts.CalendarDisconnected(result.RemovedEvents, result.EventsFailed, calendarSettings.ConnectUrl));

            case BotTexts.CalendarKeepData:
                var (html, keyboard) = await CalendarStatusAsync(ct);
                return new ButtonResult("Heç nə dəyişmədi", html, keyboard);

            default: // pressed on an old message: say how things are now
                var (nowHtml, nowKeyboard) = await CalendarStatusAsync(ct);
                return new ButtonResult("Google Calendar artıq qoşulu deyil", nowHtml, nowKeyboard);
        }
    }

    private static ButtonResult Gone() =>
        new("Bu tapşırıq artıq yoxdur.", "🗑 Bu tapşırıq artıq yoxdur (silinib).");

    private async Task<ButtonResult> DoneAsync(Guid id, CancellationToken ct)
    {
        var result = await tasks.CompleteAsync(id, Tz, ct);
        if (result is null) return Gone();

        var title = $"<b>{BotTexts.Escape(result.Task.Title)}</b>";
        if (result.WasAlreadyCompleted)
            return new ButtonResult("Artıq tamamlanıb.", $"✅ Artıq tamamlanıb: {title}");

        var html = $"✅ Tamamlandı: {title}";
        if (result.NextOccurrence?.DueAt is { } nextDue)
            html += $"\n🔁 Növbəti: {BotTexts.Due(nextDue, Now, Tz)}";
        return new ButtonResult("Tamamlandı ✅", html);
    }

    /// <summary>A ✅ in the /bugun list: complete, then redraw the list with what is left.</summary>
    private async Task<ButtonResult> DoneFromListAsync(Guid id, CancellationToken ct)
    {
        var done = await DoneAsync(id, ct);
        var (listHtml, keyboard) = BotTexts.TodayList(await TodayAsync(ct), Tz);
        return done with { Html = $"{done.Html}\n\n{listHtml}", Keyboard = keyboard };
    }

    private async Task<ButtonResult> TomorrowAsync(Guid id, CancellationToken ct)
    {
        var task = await tasks.FindAsync(id, ct);
        if (task is null) return Gone();

        var title = $"<b>{BotTexts.Escape(task.Title)}</b>";
        if (task.IsCompleted)
            return new ButtonResult("Artıq tamamlanıb.", $"✅ Artıq tamamlanıb: {title}");

        var due = BotTexts.TomorrowSameTime(task.DueAt, Now, Tz);
        if (await tasks.SetDueAsync(id, due, Tz, ct) is { Refused: true }) // the button of an old message
            return new ButtonResult(BotTexts.PlanTaskStays, $"{title}\n{BotTexts.PlanTaskStays}", InlineKeyboard.Row(BotTexts.DoneButton(id)));
        return new ButtonResult("Sabaha keçdi ⏭️", $"⏭️ Sabaha keçdi: {title} · {BotTexts.Due(due, Now, Tz)}");
    }

    /// <summary>"🎯 Dərin" / "⚡ Vacib" under a new task: switch the kind and redraw the message.</summary>
    private async Task<ButtonResult> ToggleKindAsync(Guid id, CancellationToken ct)
    {
        var current = await tasks.FindAsync(id, ct);
        if (current is null) return Gone();

        var task = await tasks.SetKindAsync(id, current.Kind == TaskKind.Deep ? TaskKind.Quick : TaskKind.Deep, Tz, ct);
        if (task is null) return Gone();

        var category = task.CategoryId is { } catId
            ? await db.Categories.AsNoTracking().Where(c => c.Id == catId).Select(c => c.Name).FirstOrDefaultAsync(ct)
            : null;
        var (html, keyboard) = BotTexts.Created(task, category, Now, Tz, plannerOptions);
        var toast = task.Kind == TaskKind.Deep ? "🎯 Dərin fokus" : "⚡ Vacib iş";
        return new ButtonResult(toast, html, keyboard);
    }

    private async Task<ButtonResult> UndoAsync(Guid id, CancellationToken ct)
    {
        var deleted = await tasks.DeleteAsync(id, Tz, ct);
        return deleted is null
            ? new ButtonResult("Artıq silinib.", "🗑 Bu tapşırıq artıq silinib.")
            : new ButtonResult("Geri alındı ↩️", $"↩️ Geri alındı: <s>{BotTexts.Escape(deleted.Title)}</s>");
    }

    /// <summary>
    /// "⏭️ Qalanları sabaha keçir" under the evening summary of <paramref name="day"/>:
    /// the open tasks due by the end of that day (overdue ones included) move to
    /// the day after it, at the same clock time. Pressed at 00:30, yesterday's
    /// leftovers move to today, not to tomorrow. The tasks of courses and
    /// routines stay: what happens to them is their plan's setting.
    /// </summary>
    private async Task<ButtonResult> MoveRestToNextDayAsync(DateOnly day, CancellationToken ct)
    {
        var agenda = await TodayAgenda.LoadAsync(db, Now, Tz, ct, day);
        var moving = agenda.Tasks.Where(t => t.PlanId is null).ToList();
        var staying = agenda.Tasks.Count - moving.Count;
        var stayingLine = staying > 0 ? $"\n{staying} plan işi yerində qaldı: onları planın 'Buraxılanda' ayarı idarə edir." : "";
        if (moving.Count == 0)
            return new ButtonResult("Keçiriləcək iş yoxdur.",
                staying > 0 ? $"🌙 Keçiriləcək iş yoxdur.{stayingLine}" : "🌙 Keçiriləcək açıq iş qalmayıb 🎉");

        var target = day.AddDays(1);
        foreach (var t in moving)
            await tasks.SetDueAsync(t.Id, BotTexts.SameTimeOn(target, t.DueAt, Tz), Tz, ct);

        var sb = new StringBuilder($"🌙 <b>{moving.Count} iş</b> {BotTexts.MovedTo(target, Now, Tz)} keçirildi:");
        foreach (var t in moving.Take(BotTexts.MaxListButtons))
            sb.Append($"\n• {BotTexts.Escape(BotTexts.Short(t.Title, 80))}");
        if (moving.Count > BotTexts.MaxListButtons)
            sb.Append($"\n+{moving.Count - BotTexts.MaxListButtons} daha");
        sb.Append(stayingLine);

        return new ButtonResult("Keçirildi ⏭️", sb.ToString());
    }

    // ================================================================ helpers

    private Task<TodayAgenda> TodayAsync(CancellationToken ct) => TodayAgenda.LoadAsync(db, Now, Tz, ct);

    private async Task EditAsync(long chatId, long messageId, string html, InlineKeyboard? keyboard, CancellationToken ct)
    {
        try
        {
            await telegram.EditMessageTextAsync(chatId, messageId, html, keyboard, ct);
        }
        catch (TelegramApiException ex) when (ex.IsMessageNotModified)
        {
            // Pressed twice: the message already says this.
        }
    }

    /// <summary>Best effort: tell the user something went wrong instead of staying silent.</summary>
    private async Task TryTellAsync(TgUpdate update, CancellationToken ct)
    {
        try
        {
            if (update.CallbackQuery is { } callback)
                await telegram.AnswerCallbackQueryAsync(callback.Id, "Xəta baş verdi, bir az sonra yenə yoxla.", ct);
            else if (update.Message is { } message)
                await telegram.SendMessageAsync(message.Chat.Id, "⚠️ Xəta baş verdi, bir az sonra yenə yoxla.", null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not report the failure to Telegram");
        }
    }
}
