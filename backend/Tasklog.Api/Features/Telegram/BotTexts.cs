using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Tasklog.Api.Common;
using Tasklog.Api.Data;
using Tasklog.Api.Domain;
using Tasklog.Api.Features.Planner;

namespace Tasklog.Api.Features.Telegram;

/// <summary>
/// The open tasks due by the end of the user's day (overdue ones included),
/// in the order the bot shows them: overdue first, then by deadline, then by
/// priority (highest first).
/// </summary>
public sealed record TodayAgenda(IReadOnlyList<TaskItem> Tasks, int OverdueCount, DateTime NowUtc)
{
    public bool IsOverdue(TaskItem t) => t.DueAt < NowUtc;

    /// <param name="day">Whose end to count to; default the user's today.</param>
    public static async Task<TodayAgenda> LoadAsync(
        AppDbContext db, DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct, DateOnly? day = null)
    {
        var endOfToday = BotTexts.StartOfDayUtc((day ?? BotTexts.LocalDate(nowUtc, tz)).AddDays(1), tz);

        var tasks = await db.Tasks.AsNoTracking()
            .Where(t => !t.IsCompleted && t.DueAt != null && t.DueAt < endOfToday)
            .ToListAsync(ct);

        var ordered = tasks
            .OrderBy(t => t.DueAt < nowUtc ? 0 : 1)
            .ThenBy(t => t.DueAt)
            .ThenByDescending(t => t.Priority)
            .ThenBy(t => t.CreatedAt)
            .ToList();

        return new TodayAgenda(ordered, ordered.Count(t => t.DueAt < nowUtc), nowUtc);
    }
}

/// <summary>Everything the bot says. HTML (parse_mode HTML): user text always goes through <see cref="Escape"/>.</summary>
public static class BotTexts
{
    public const int MaxLinesPerMessage = 20;
    public const int MaxListButtons = 10;
    public const int BriefTaskCount = 5;

    public const string NothingOpenToday = "Bu gün üçün açıq iş yoxdur 🎉";

    public static readonly string Welcome =
        "Salam! 👋 Mən Tasklog botuyam.\n" +
        "• Mətn yaz — hər sətir bir tapşırıq olur, məs. <code>Hesabat hazırla sabah 15:00 !yüksək</code>\n" +
        "• <code>~dərin</code> — 🎯 dərin fokus işi, <code>~45dəq</code> / <code>~2saat</code> — nə qədər çəkəcək\n" +
        "• /bugun — bu günün işləri\n" +
        "• /plan — günün planı (saatlarla)\n" +
        "• /indi — indi nə edim?\n" +
        "• /calendar — Google Calendar";

    // ------------------------------------------------------------ building blocks

    /// <summary>The three characters Telegram's HTML mode needs escaped.</summary>
    public static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    public static DateTime ToLocal(DateTime utc, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);

    public static DateOnly LocalDate(DateTime utc, TimeZoneInfo tz) => TimeZoneResolver.LocalDate(utc, tz);

    public static DateTime StartOfDayUtc(DateOnly day, TimeZoneInfo tz) => TimeZoneResolver.StartOfDayUtc(day, tz);

    public static DateTime LocalToUtc(DateOnly day, TimeOnly time, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time, DateTimeKind.Unspecified), tz);

    /// <summary>23:59 is how a deadline "some time that day" is stored (quick-add's day without a time).</summary>
    public static readonly TimeOnly EndOfDay = new(23, 59);

    /// <summary>"bu gün 15:00", "sabah", "dünən 10:00", "05.01", "05.01.2027 10:00".</summary>
    public static string Due(DateTime dueUtc, DateTime nowUtc, TimeZoneInfo tz)
    {
        var local = ToLocal(dueUtc, tz);
        var day = DateOnly.FromDateTime(local);
        var today = LocalDate(nowUtc, tz);

        var dayText = (day.DayNumber - today.DayNumber) switch
        {
            0 => "bu gün",
            1 => "sabah",
            -1 => "dünən",
            _ when day.Year == today.Year => day.ToString("dd.MM", CultureInfo.InvariantCulture),
            _ => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
        };

        var time = TimeOnly.FromDateTime(local);
        return time == EndOfDay ? dayText : $"{dayText} {time:HH\\:mm}";
    }

    public static string Priority(Priority p) => p switch
    {
        Domain.Priority.High => "🔴 yüksək",
        Domain.Priority.Low => "aşağı",
        _ => "orta"
    };

    public static string? Recurrence(Recurrence r) => r switch
    {
        Domain.Recurrence.Daily => "🔁 hər gün",
        Domain.Recurrence.Weekdays => "🔁 iş günləri",
        Domain.Recurrence.Weekly => "🔁 hər həftə",
        Domain.Recurrence.Monthly => "🔁 hər ay",
        _ => null
    };

    /// <summary>"🎯 " or "⚡ ", with the space after it; nothing for an Adi task.</summary>
    public static string KindPrefix(TaskKind kind) => kind switch
    {
        TaskKind.Deep => "🎯 ",
        TaskKind.Normal => "",
        _ => "⚡ "
    };

    /// <summary>"🎯 · ~90 dəq": the kind and the estimate (the kind's default when none is set). Adi: "~30 dəq".</summary>
    public static string KindAndEstimate(TaskItem t, PlannerOptions options) =>
        $"{(t.Kind == TaskKind.Normal ? "" : KindPrefix(t.Kind) + "· ")}~{t.EstimateMinutes ?? options.DefaultMinutes(t.Kind)} dəq";

    /// <summary>"10:00–11:30" in the user's clock.</summary>
    public static string Span(DateTime startUtc, DateTime endUtc, TimeZoneInfo tz) =>
        $"{ToLocal(startUtc, tz):HH\\:mm}–{ToLocal(endUtc, tz):HH\\:mm}";

    private static string Capitalize(string s) =>
        s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];

    /// <summary>"<b>Hesabat</b> · Sabah 15:00 · 🔴 yüksək · 🎯 · ~90 dəq · İş · 🔁 hər gün · #iş"</summary>
    public static string TaskLine(TaskItem t, string? categoryName, DateTime nowUtc, TimeZoneInfo tz, PlannerOptions options, int maxTitle = 300)
    {
        var parts = new List<string> { $"<b>{Escape(Short(t.Title, maxTitle))}</b>" };
        if (t.DueAt is { } due) parts.Add(Capitalize(Due(due, nowUtc, tz)));
        parts.Add(Priority(t.Priority));
        parts.Add(KindAndEstimate(t, options));
        if (categoryName is not null) parts.Add(Escape(categoryName));
        if (Recurrence(t.Recurrence) is { } r) parts.Add(r);
        if (t.Tags.Count > 0) parts.Add(Escape(string.Join(" ", t.Tags.Select(tag => "#" + tag))));
        return string.Join(" · ", parts);
    }

    // ------------------------------------------------------------ buttons (callback_data ≤ 64 bytes)

    public static InlineButton DoneButton(Guid id) => new("✅ Bitdi", $"d:{id}");
    public static InlineButton TomorrowButton(Guid id) => new("⏭️ Sabah", $"t:{id}");

    /// <summary>"⏭️ Sabah" is not for the task of a course or a routine: it does not leave its day.</summary>
    private static InlineButton[] DoneOrTomorrow(TaskItem t) =>
        t.PlanId is null ? [DoneButton(t.Id), TomorrowButton(t.Id)] : [DoneButton(t.Id)];

    public const string PlanTaskStays = "Bu plan işidir — sabaha keçmir, planın 'Buraxılanda' ayarı idarə edir.";
    public static InlineButton UndoButton(Guid id) => new("↩️ Geri al", $"u:{id}");
    /// <summary>Switches the kind: a ⚡ or an Adi task offers "🎯 Dərin", a 🎯 one "⚡ Vacib".</summary>
    public static InlineButton KindButton(TaskItem t) =>
        new(t.Kind == TaskKind.Deep ? "⚡ Vacib" : "🎯 Dərin", $"k:{t.Id}");
    /// <summary>Carries the summary's own day, so a press after midnight still moves that day's tasks.</summary>
    public static InlineButton MoveRestButton(DateOnly day) =>
        new("⏭️ Qalanları sabaha keçir", $"r:{day.ToString(DayFormat, CultureInfo.InvariantCulture)}");

    public const string DayFormat = "yyyy-MM-dd";

    /// <summary>A ✅ button in the /bugun list: completes the task and redraws the list.</summary>
    public static InlineButton ListDoneButton(TaskItem t) => new($"✅ {Short(t.Title, 28)}", $"dl:{t.Id}");

    // ------------------------------------------------------------ messages

    public static (string Html, InlineKeyboard Keyboard) Created(
        TaskItem t, string? categoryName, DateTime nowUtc, TimeZoneInfo tz, PlannerOptions options) =>
        ($"🆕 {TaskLine(t, categoryName, nowUtc, tz, options)}",
         new InlineKeyboard([[.. DoneOrTomorrow(t), UndoButton(t.Id)], [KindButton(t)]]));

    /// <summary>/bugun: the list plus one ✅ button per task (at most 10).</summary>
    public static (string Html, InlineKeyboard? Keyboard) TodayList(TodayAgenda agenda, TimeZoneInfo tz)
    {
        if (agenda.Tasks.Count == 0) return (NothingOpenToday, null);

        var sb = new StringBuilder($"📋 <b>Bu gün: {agenda.Tasks.Count} iş</b>");
        if (agenda.OverdueCount > 0) sb.Append($" ({agenda.OverdueCount} gecikən)");
        sb.Append('\n');

        var shown = agenda.Tasks.Take(MaxListButtons).ToList();
        foreach (var t in shown) sb.Append('\n').Append(ListItem(agenda, t, tz));

        var rest = agenda.Tasks.Count - shown.Count;
        if (rest > 0) sb.Append($"\n+{rest} daha");

        return (sb.ToString(), InlineKeyboard.Column(shown.Select(ListDoneButton)));
    }

    private static string ListItem(TodayAgenda agenda, TaskItem t, TimeZoneInfo tz)
    {
        var marker = agenda.IsOverdue(t) ? "⚠️" : "•";
        var line = $"{marker} {Escape(Short(t.Title, 80))}";
        var due = Due(t.DueAt!.Value, agenda.NowUtc, tz);
        if (due != "bu gün") line += $" — {due.Replace("bu gün ", "")}";
        if (t.Priority == Domain.Priority.High) line += " 🔴";
        return line;
    }

    /// <summary>/indi: the one task to do now, or null when there is none.</summary>
    public static TaskItem? PickNow(TodayAgenda agenda) => agenda.Tasks.FirstOrDefault();

    public static (string Html, InlineKeyboard? Keyboard) Now(TodayAgenda agenda, TimeZoneInfo tz, PlannerOptions options)
    {
        if (PickNow(agenda) is not { } t) return (NothingOpenToday, null);

        var head = agenda.IsOverdue(t) ? "👉 İndi bunu et (gecikir):" : "👉 İndi bunu et:";
        return ($"{head}\n{TaskLine(t, null, agenda.NowUtc, tz, options)}", InlineKeyboard.Row(DoneOrTomorrow(t)));
    }

    /// <summary>/indi with a plan: "İndi: 10:00–11:30 🎯 …", or the next block of the day.</summary>
    public static (string Html, InlineKeyboard Keyboard) NowBlock(PlanEntry block, bool isCurrent, DateTime nowUtc, TimeZoneInfo tz, PlannerOptions options)
    {
        var head = isCurrent ? "👉 İndi" : "⏳ Növbəti";
        return ($"{head}: {$"{Span(block.StartUtc, block.EndUtc, tz)} {KindPrefix(block.Task.Kind)}".TrimEnd()}\n{TaskLine(block.Task, null, nowUtc, tz, options)}",
            InlineKeyboard.Row(DoneOrTomorrow(block.Task)));
    }

    public const string PlanHeading = "🗓 <b>Bu günün planı</b>";

    /// <summary>
    /// "🗓 Bu günün planı" with one line per block ("10:00–11:30 🎯 Hesabat hazırla"),
    /// then the tasks left without a time, briefly ("+2 iş vaxtsız qaldı: limit").
    /// </summary>
    public static string Plan(DayPlanView plan, TimeZoneInfo tz)
    {
        if (plan.Blocks.Count == 0 && plan.Unplanned.Count == 0)
            return $"{PlanHeading}\nBu gün üçün planlanacaq iş yoxdur (son tarixi bu gün olan açıq iş yoxdur)." + CalendarLines(plan, tz);

        // Blocks and the calendar's meetings, in time order.
        var lines = plan.Blocks
            .Select(b => (b.StartUtc, Text: $"{Span(b.StartUtc, b.EndUtc, tz)} {KindPrefix(b.Task.Kind)}{Escape(Short(b.Task.Title, 60))}"))
            .Concat((plan.Meetings ?? []).Select(m => (m.StartUtc, Text: MeetingLine(m, tz))))
            .OrderBy(l => l.StartUtc);

        var sb = new StringBuilder(PlanHeading);
        foreach (var line in lines) sb.Append('\n').Append(line.Text);
        if (plan.CalendarFailed) sb.Append('\n').Append(CalendarReadFailed);

        if (plan.Unplanned.Count > 0)
        {
            var reasons = plan.Unplanned.GroupBy(u => u.Reason).Select(g =>
                plan.Unplanned.Count == g.Count() ? ReasonText(g.Key) : $"{ReasonText(g.Key)} ({g.Count()})");
            sb.Append($"\n+{plan.Unplanned.Count} iş vaxtsız qaldı: {string.Join(", ", reasons)}");
        }

        return sb.ToString();
    }

    public const string CalendarReadFailed = "⚠️ Google Calendar oxunmadı, görüşlər nəzərə alınmayıb";

    /// <summary>"11:00–12:00 📅 Komanda görüşü". The title comes from Google each time; it is never stored.</summary>
    public static string MeetingLine(BusyEvent meeting, TimeZoneInfo tz) =>
        $"{Span(meeting.StartUtc, meeting.EndUtc, tz)} 📅 {Escape(Short(meeting.Title, 60))}";

    /// <summary>The meetings alone (a day without plan blocks), and the read failure, each on its own line.</summary>
    private static string CalendarLines(DayPlanView plan, TimeZoneInfo tz)
    {
        var sb = new StringBuilder();
        foreach (var m in (plan.Meetings ?? []).OrderBy(m => m.StartUtc)) sb.Append('\n').Append(MeetingLine(m, tz));
        if (plan.CalendarFailed) sb.Append('\n').Append(CalendarReadFailed);
        return sb.ToString();
    }

    public static string ReasonText(UnplannedReason reason) => reason switch
    {
        UnplannedReason.DailyLimit => "limit",
        UnplannedReason.NoTimeBeforeDeadline => "son tarixdən əvvəl vaxt yoxdur",
        UnplannedReason.RemovedInCalendar => "bloku təqvimdə silinib",
        _ => "boş vaxt yoxdur"
    };

    public static string MorningBrief(TodayAgenda agenda, TimeZoneInfo tz, DayPlanView? plan = null)
    {
        if (agenda.Tasks.Count == 0)
            return "Sabahın xeyir ☀️ Bu gün üçün planlanmış iş yoxdur." + (plan is null ? "" : CalendarLines(plan, tz));

        var sb = new StringBuilder($"Sabahın xeyir ☀️ Bu gün <b>{agenda.Tasks.Count} iş</b>");
        if (agenda.OverdueCount > 0) sb.Append($" ({agenda.OverdueCount} gecikən)");
        sb.Append('\n');

        foreach (var t in agenda.Tasks.Take(BriefTaskCount)) sb.Append('\n').Append(ListItem(agenda, t, tz));
        if (agenda.Tasks.Count > BriefTaskCount) sb.Append($"\n+{agenda.Tasks.Count - BriefTaskCount} daha");

        if (plan is not null) sb.Append("\n\n").Append(Plan(plan, tz));

        sb.Append("\n\n/indi — nədən başlayım?");
        return sb.ToString();
    }

    /// <summary>The answer to /calendar.</summary>
    public static string CalendarStatus(
        bool configured, bool connected, DateTime? lastSyncAt, string? lastError, string connectUrl, DateTime nowUtc, TimeZoneInfo tz)
    {
        if (!configured)
            return "📅 Google Calendar bu serverdə qurulmayıb: Render-də <code>Google__ClientId</code> və " +
                   "<code>Google__ClientSecret</code> lazımdır (README → Google Calendar).";

        var sb = new StringBuilder();
        if (connected)
        {
            sb.Append("📅 Google Calendar qoşulub ✅");
            if (lastSyncAt is { } sync)
                sb.Append($"\nSon oxunma: {(LocalDate(sync, tz) == LocalDate(nowUtc, tz) ? $"{ToLocal(sync, tz):HH\\:mm}" : $"{ToLocal(sync, tz):dd.MM HH\\:mm}")}");
        }
        else
        {
            sb.Append("📅 Google Calendar qoşulmayıb.");
        }

        if (lastError is not null) sb.Append($"\n⚠️ Son xəta: {Escape(lastError)}");
        sb.Append(connected ? $"\n\nYenidən qoşmaq: {connectUrl}" : $"\n\nQoşmaq üçün aç: {connectUrl}\n(Tasklog-a daxil olmamısansa, əvvəl giriş soruşulacaq.)");
        return sb.ToString();
    }

    public const string CalendarOffButtonData = "cal:off";
    public const string CalendarOffYesData = "cal:off!";
    public const string CalendarKeepData = "cal:keep";

    /// <summary>Under /calendar, only when connected.</summary>
    public static InlineKeyboard? CalendarKeyboard(bool connected) =>
        connected ? InlineKeyboard.Row(new InlineButton("🔌 Bağlantını kəs", CalendarOffButtonData)) : null;

    public static (string Html, InlineKeyboard Keyboard) CalendarOffQuestion() =>
        ("🔌 Google Calendar bağlantısı kəsilsin?\n" +
         "Bu günün və gələcəyin Tasklog blokları təqvimdən silinəcək. Keçmiş günlərin hadisələri qalır.",
         InlineKeyboard.Row(new InlineButton("Bəli", CalendarOffYesData), new InlineButton("Xeyr", CalendarKeepData)));

    public static string CalendarDisconnected(int removedEvents, bool eventsFailed, string connectUrl) =>
        "🔌 Google Calendar bağlantısı kəsildi." +
        (eventsFailed
            ? "\n⚠️ Təqvimdəki bloklar silinə bilmədi (Google xətası). İstəsən, əllə sil."
            : removedEvents > 0 ? $"\nTəqvimdən {removedEvents} blok silindi." : "") +
        $"\n\nYenidən qoşmaq: {connectUrl}";

    public static (string Html, InlineKeyboard? Keyboard) EveningSummary(DateOnly day, int completedToday, int stillOpen, int planTasks) =>
        ($"🌙 Bu gün <b>{completedToday} iş</b> tamamlandı. Açıq qalan: <b>{stillOpen}</b>",
         stillOpen > planTasks ? InlineKeyboard.Row(MoveRestButton(day)) : null);

    /// <summary>"sabaha", "bu günə", "dünənə" or "24.12 tarixinə" — where tasks were moved to.</summary>
    public static string MovedTo(DateOnly target, DateTime nowUtc, TimeZoneInfo tz) =>
        (target.DayNumber - LocalDate(nowUtc, tz).DayNumber) switch
        {
            0 => "bu günə",
            1 => "sabaha",
            -1 => "dünənə",
            _ => $"{target.ToString("dd.MM", CultureInfo.InvariantCulture)} tarixinə"
        };

    /// <summary>
    /// "⏭️ Sabah": tomorrow (in the user's day) at the same clock time; a task
    /// with no time (or no deadline) moves to tomorrow 23:59.
    /// </summary>
    public static DateTime TomorrowSameTime(DateTime? dueUtc, DateTime nowUtc, TimeZoneInfo tz) =>
        SameTimeOn(LocalDate(nowUtc, tz).AddDays(1), dueUtc, tz);

    /// <summary><paramref name="day"/> at the deadline's clock time; 23:59 when there is none.</summary>
    public static DateTime SameTimeOn(DateOnly day, DateTime? dueUtc, TimeZoneInfo tz)
    {
        var time = dueUtc is { } due ? TimeOnly.FromDateTime(ToLocal(due, tz)) : EndOfDay;
        return LocalToUtc(day, time, tz);
    }
}
