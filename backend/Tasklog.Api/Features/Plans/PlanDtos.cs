using System.Globalization;
using System.Text.Json.Serialization;
using Tasklog.Api.Common;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Plans;

/// <summary>
/// For POST and PUT. PUT ignores the area and the kind: they do not change.
/// What does not go with the chosen schedule, time or kind is ignored too.
/// </summary>
/// <param name="Weekdays">Monday = 1 … Sunday = 64, added up.</param>
/// <param name="FixedTime">"HH:mm", local.</param>
public sealed record SavePlanRequest(
    Guid? AreaId,
    string? Title,
    PlanKind? Kind,
    PlanSchedule? Schedule,
    int? Weekdays,
    int? IntervalDays,
    PlanTimeMode? TimeMode,
    string? FixedTime,
    int? DurationMinutes,
    int? Length,
    DateOnly? StartDate,
    PlanMiss? OnMiss);

/// <summary>One square of a plan's strip, or one day.</summary>
public enum PlanCell
{
    [JsonStringEnumMemberName("done")] Done,
    [JsonStringEnumMemberName("missed")] Missed,
    [JsonStringEnumMemberName("today")] Today,
    [JsonStringEnumMemberName("upcoming")] Upcoming,

    /// <summary>Not a day of the plan.</summary>
    [JsonStringEnumMemberName("off")] Off
}

/// <param name="Remaining">Course: how many times are left, today's included.</param>
/// <param name="EndDate">Course: the last day; a forecast when a missed day makes the course longer.</param>
/// <param name="Streak">Routine.</param>
/// <param name="NextDate">The next plan day, when today is not one. The hour is the plan's own.</param>
public sealed record PlanStatsDto(int Done, int Missed, int? Remaining, DateOnly? EndDate, int? Streak, DateOnly? NextDate);

public sealed record PlanDayDto(DateOnly Date, PlanCell Status);

/// <param name="Strip">Course: a cell for each time, at most 60 around the current one.</param>
/// <param name="Last14">Routine: the last 14 calendar days, today last.</param>
/// <param name="TodayTaskId">The task of today's plan day.</param>
/// <param name="Days">Only for one plan: every past day and today.</param>
/// <param name="Upcoming">Only for one plan: the plan days to come.</param>
public sealed record PlanDto(
    Guid Id,
    Guid AreaId,
    string Title,
    PlanKind Kind,
    PlanSchedule Schedule,
    int? Weekdays,
    int? IntervalDays,
    PlanTimeMode TimeMode,
    string? FixedTime,
    int DurationMinutes,
    int? Length,
    DateOnly StartDate,
    PlanMiss OnMiss,
    PlanStatus Status,
    DateTime? FinishedAt,
    PlanStatsDto Stats,
    IReadOnlyList<PlanCell>? Strip,
    IReadOnlyList<PlanCell>? Last14,
    Guid? TodayTaskId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PlanDayDto>? Days = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DateOnly>? Upcoming = null);

/// <summary>A day a plan will have, if all goes as planned. Not a task yet.</summary>
/// <param name="Time">"HH:mm" local; null = any time of the day.</param>
/// <param name="Number">Course: which of its times it will be, when none before it is missed.</param>
public sealed record UpcomingPlanDto(
    Guid PlanId, Guid AreaId, string Title, DateOnly Date, string? Time, int DurationMinutes, PlanKind Kind, int? Number, int? Length);

/// <summary>For the backup: the plan as it is stored, without what is counted from its days.</summary>
public sealed record PlanExportDto(
    Guid Id, Guid AreaId, string Title, PlanKind Kind, PlanSchedule Schedule, int? Weekdays, int? IntervalDays,
    PlanTimeMode TimeMode, string? FixedTime, int DurationMinutes, int? Length, DateOnly StartDate, PlanMiss OnMiss,
    PlanStatus Status, DateTime? FinishedAt, DateOnly? ProcessedOn, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record PlanDayExportDto(Guid Id, Guid PlanId, DateOnly Date, PlanDayStatus Status, Guid? TaskId, int? Number);

public static class PlanMapping
{
    public const int MaxStrip = 60;

    public static string? Clock(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static PlanDto ToDto(this Plan p, DateOnly today, TimeZoneInfo tz, bool withDays = false)
    {
        var course = p.Kind == PlanKind.Course;
        var ahead = PlanRules.Ahead(p, today);
        var row = p.Days.FirstOrDefault(d => d.Date == today);

        var stats = new PlanStatsDto(
            p.Days.Count(d => d.Status == PlanDayStatus.Done),
            p.Days.Count(d => d.Status == PlanDayStatus.Missed),
            course ? Math.Max(0, p.Length!.Value - PlanRules.Used(p)) : null,
            course ? p.FinishedAt is { } finished ? TimeZoneResolver.LocalDate(finished, tz) : ahead.Select(d => (DateOnly?)d).LastOrDefault() : null,
            course ? null : PlanRules.Streak(p),
            p.Status == PlanStatus.Active && row is null ? ahead.Where(d => d > today).Select(d => (DateOnly?)d).FirstOrDefault() : null);

        return new PlanDto(
            p.Id, p.AreaId, p.Title, p.Kind, p.Schedule, p.Weekdays, p.IntervalDays, p.TimeMode, Clock(p.FixedTime),
            p.DurationMinutes, p.Length, p.StartDate, p.OnMiss, p.Status, p.FinishedAt,
            stats,
            course ? Strip(p, today) : null,
            course ? null : Enumerable.Range(-13, 14).Select(i => CellOn(p, today.AddDays(i), today)).ToList(),
            row?.TaskId,
            withDays ? p.Days.Where(d => d.Date <= today).OrderBy(d => d.Date).Select(d => new PlanDayDto(d.Date, Cell(d, today))).ToList() : null,
            withDays ? ahead.Where(d => p.Days.All(x => x.Date != d || x.Date > today)).ToList() : null);
    }

    /// <summary>
    /// The plan's days from tomorrow on, up to <paramref name="days"/> of them on the calendar. A missed
    /// task that already waits on a later day is a task, not a forecast: it is left out, but counted.
    /// </summary>
    public static IEnumerable<UpcomingPlanDto> ToUpcoming(this Plan p, DateOnly today, int days)
    {
        var used = PlanRules.Used(p);
        return PlanRules.Ahead(p, today)
            .Select((date, i) => new UpcomingPlanDto(
                p.Id, p.AreaId, p.Title, date, Clock(p.FixedTime), p.DurationMinutes, p.Kind,
                p.Kind == PlanKind.Course ? used + 1 + i : null, p.Length))
            .Where(u => u.Date > today && u.Date <= today.AddDays(days) && p.Days.All(d => d.Date != u.Date));
    }

    private static PlanCell Cell(PlanDay day, DateOnly today) => day.Status switch
    {
        PlanDayStatus.Done => PlanCell.Done,
        PlanDayStatus.Missed => PlanCell.Missed,
        _ => day.Date == today ? PlanCell.Today : PlanCell.Upcoming
    };

    private static PlanCell CellOn(Plan p, DateOnly date, DateOnly today) =>
        p.Days.FirstOrDefault(d => d.Date == date) is { } day ? Cell(day, today) : PlanCell.Off;

    /// <summary>A missed day whose task moved on is not one of the course's times, so it has no cell.</summary>
    private static List<PlanCell> Strip(Plan p, DateOnly today)
    {
        var length = p.Length!.Value;
        var cells = p.Days
            .Where(d => d.Status != PlanDayStatus.Missed || p.OnMiss == PlanMiss.Skip)
            .OrderBy(d => d.Date)
            .Select(d => Cell(d, today))
            .Take(length)
            .ToList();
        cells.AddRange(Enumerable.Repeat(PlanCell.Upcoming, length - cells.Count));

        if (length <= MaxStrip) return cells;
        var current = cells.FindIndex(c => c is PlanCell.Today or PlanCell.Upcoming);
        var first = Math.Clamp((current < 0 ? length : current) - MaxStrip / 2, 0, length - MaxStrip);
        return cells.GetRange(first, MaxStrip);
    }

    public static PlanExportDto ToExport(Plan p) => new(
        p.Id, p.AreaId, p.Title, p.Kind, p.Schedule, p.Weekdays, p.IntervalDays, p.TimeMode, Clock(p.FixedTime),
        p.DurationMinutes, p.Length, p.StartDate, p.OnMiss, p.Status, p.FinishedAt, p.ProcessedOn, p.CreatedAt, p.UpdatedAt);

    public static PlanDayExportDto ToExport(PlanDay d) => new(d.Id, d.PlanId, d.Date, d.Status, d.TaskId, d.Number);
}
