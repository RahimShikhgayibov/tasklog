using System.Text.RegularExpressions;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Tasks;

public sealed record QuickAddCategory(Guid Id, string Name);

public sealed record QuickAddResult(
    string Title,
    IReadOnlyList<string> Tags,
    Priority? Priority,
    Guid? CategoryId,
    DateTime? DueAtUtc,
    Recurrence? Recurrence,
    TaskKind? Kind = null,
    int? EstimateMinutes = null);

/// <summary>
/// The server-side twin of frontend/src/lib/quickAdd.ts (used by the Telegram
/// bot). Parses "Hesabat hazırla sabah 15:00 #iş !yüksək @İş hər gün" into a
/// title plus fields; everything recognized is removed from the title.
///
/// Both parsers are tested against the same cases in
/// shared/quick-add-cases.json, so keep them in step: a change here needs the
/// same change in quickAdd.ts (and a new case in that file).
/// </summary>
public static class QuickAddParser
{
    // \b does not work for letters like ə, ş, ı: Unicode-aware boundaries instead.
    private const string B = @"(?<![\p{L}\p{N}_])";
    private const string E = @"(?![\p{L}\p{N}_])";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static Regex Re(string body) => new(B + body + E, Options);

    private static readonly (Regex Pattern, Priority Value)[] PriorityWords =
    [
        (Re("!(?:yüksək|yuksek|high|1)"), Priority.High),
        (Re("!(?:orta|medium|2)"), Priority.Medium),
        (Re("!(?:aşağı|asagi|low|3)"), Priority.Low)
    ];

    private static readonly (Regex Pattern, Recurrence Value)[] RecurrenceWords =
    [
        (Re(@"hər\s+gün"), Recurrence.Daily),
        (Re(@"iş\s+günləri"), Recurrence.Weekdays),
        (Re(@"hər\s+həftə"), Recurrence.Weekly),
        (Re(@"hər\s+ay"), Recurrence.Monthly)
    ];

    private static readonly (Regex Pattern, int Offset)[] DayWords =
    [
        (Re(@"bu\s*gün"), 0),
        (Re("sabah"), 1),
        (Re("birigün"), 2)
    ];

    private static readonly Regex KindRe = Re("~(?:dərin|derin)");

    // Minutes: ~45dəq ~45deq ~45d; hours: ~2saat ~2s ~1.5saat ~1,5saat; both: ~1s30dəq ~1saat30deq ~2s15d.
    private static readonly Regex EstimateRe = Re("~(?:([0-9]+)(?:saat|s)([0-5]?[0-9])(?:dəq|deq|d)|([0-9]+(?:[.,][0-9]+)?)(dəq|deq|saat|d|s))");

    // [0-9], not \d: .NET's \d also matches other scripts' digits, JavaScript's doesn't.
    private static readonly Regex DateRe = Re(@"([0-9]{1,2})\.([0-9]{1,2})(?:\.([0-9]{4}))?");
    private static readonly Regex TimeRe = Re("([01]?[0-9]|2[0-3]):([0-5][0-9])");
    private static readonly Regex TagRe = new(B + @"#([\p{L}\p{N}_-]+)", RegexOptions.CultureInvariant);
    private static readonly Regex CategoryRe = new(B + @"@([\p{L}\p{N}_-]+)", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+");

    /// <param name="input">One line, as typed.</param>
    /// <param name="categories">Existing categories, matched by name.</param>
    /// <param name="nowUtc">Now; "today" and "tomorrow" are counted in <paramref name="tz"/>.</param>
    /// <param name="tz">The user's time zone.</param>
    public static QuickAddResult Parse(
        string input, IReadOnlyCollection<QuickAddCategory> categories, DateTime nowUtc, TimeZoneInfo tz)
    {
        var text = $" {input} ";

        Match? Take(Regex pattern)
        {
            var m = pattern.Match(text);
            if (!m.Success) return null;
            text = text[..m.Index] + " " + text[(m.Index + m.Length)..];
            return m;
        }

        // Recurrence before days: "hər gün" must not leave a stray "gün".
        Recurrence? recurrence = null;
        foreach (var (pattern, value) in RecurrenceWords)
            if (Take(pattern) is not null) { recurrence = value; break; }

        Priority? priority = null;
        foreach (var (pattern, value) in PriorityWords)
            if (Take(pattern) is not null) { priority = value; break; }

        TaskKind? kind = Take(KindRe) is not null ? TaskKind.Deep : null;

        // Before dates, so "~1.5saat" is not read as a date. Only a valid length is taken out.
        int? estimate = null;
        if (EstimateRe.Match(text) is { Success: true } est)
        {
            static double Number(Group g) =>
                double.Parse(g.Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
            var minutes = est.Groups[1].Success
                ? Number(est.Groups[1]) * 60 + Number(est.Groups[2])
                : Math.Round(
                    AzLower(est.Groups[4].Value) is "saat" or "s" ? Number(est.Groups[3]) * 60 : Number(est.Groups[3]),
                    MidpointRounding.AwayFromZero);
            if (minutes is >= Common.Validation.MinEstimateMinutes and <= Common.Validation.MaxEstimateMinutes)
            {
                estimate = (int)minutes;
                text = text[..est.Index] + " " + text[(est.Index + est.Length)..];
            }
        }

        Guid? categoryId = null;
        if (Take(CategoryRe) is { } cat)
        {
            var wanted = AzLower(cat.Groups[1].Value);
            var match = categories.FirstOrDefault(c => AzLower(c.Name) == wanted);
            if (match is not null) categoryId = match.Id;
            else text += $" @{cat.Groups[1].Value}"; // unknown category: keep the text
        }

        var tags = TagRe.Matches(text).Select(m => m.Groups[1].Value).Where(t => t.Length > 0).ToList();
        text = TagRe.Replace(text, " ");

        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), tz);
        var today = nowLocal.Date;

        DateTime? day = null;
        foreach (var (pattern, offset) in DayWords)
            if (Take(pattern) is not null) { day = today.AddDays(offset); break; }

        if (day is null && Take(DateRe) is { } date)
        {
            var d = int.Parse(date.Groups[1].Value);
            var mo = int.Parse(date.Groups[2].Value);
            var y = date.Groups[3].Success ? int.Parse(date.Groups[3].Value) : today.Year;
            if (y is >= 1 and <= 9999 && mo is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, mo))
                day = new DateTime(y, mo, d);
        }

        DateTime? dueLocal = null;
        if (Take(TimeRe) is { } time)
            dueLocal = (day ?? today).AddHours(int.Parse(time.Groups[1].Value)).AddMinutes(int.Parse(time.Groups[2].Value));
        else if (day is { } onlyDay)
            dueLocal = onlyDay.AddHours(23).AddMinutes(59);

        return new QuickAddResult(
            Spaces.Replace(text, " ").Trim(),
            tags,
            priority,
            categoryId,
            dueLocal is { } local ? ToUtc(local, tz) : null,
            recurrence,
            kind,
            estimate);
    }

    /// <summary>Azerbaijani lower case without depending on the server's culture data: İ → i, I → ı.</summary>
    public static string AzLower(string s) => s.Replace('İ', 'i').Replace('I', 'ı').ToLowerInvariant();

    private static DateTime ToUtc(DateTime local, TimeZoneInfo tz)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // A clock time skipped by a daylight-saving jump does not exist; take the hour after.
        if (tz.IsInvalidTime(unspecified)) unspecified = unspecified.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
    }
}
