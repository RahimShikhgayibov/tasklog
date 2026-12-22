using System.Globalization;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Planner;

/// <summary>A stretch of the user's local day, e.g. 10:00–15:00.</summary>
public readonly record struct TimeWindow(TimeOnly Start, TimeOnly End);

/// <summary>
/// The day planner's numbers. The defaults live here; any of them can be
/// overridden from the "Planner" configuration section (e.g. the environment
/// variable Planner__MaxDeepPerDay=3), but nothing has to be set.
/// </summary>
public sealed class PlannerOptions
{
    public int DeepDefaultMinutes { get; set; } = 90;
    public int QuickDefaultMinutes { get; set; } = 30;
    public int NormalDefaultMinutes { get; set; } = 30;

    public int MaxDeepPerDay { get; set; } = 2;
    public int MaxQuickPerDay { get; set; } = 3;

    /// <summary>Free time after a 🎯 block.</summary>
    public int BreakAfterDeepMinutes { get; set; } = 15;

    /// <summary>Free time after a ⚡ or an Adi block (so between two of them).</summary>
    public int BreakAfterQuickMinutes { get; set; } = 5;

    /// <summary>Kept free before and after a busy interval (a meeting).</summary>
    public int BusyMarginMinutes { get; set; } = 5;

    /// <summary>No block starts before "now" rounded up to this many minutes.</summary>
    public int RoundNowUpToMinutes { get; set; } = 15;

    /// <summary>Tried in this order. Strings ("HH:mm-HH:mm, …") so configuration replaces them instead of appending.</summary>
    public string DeepWindows { get; set; } = "10:00-15:00, 15:00-21:00, 09:00-10:00";

    /// <summary>15–18 first, so calls and the bank land in office hours; 10–15 last, in the gaps the 🎯 blocks leave.</summary>
    public string QuickWindows { get; set; } = "15:00-18:00, 09:00-10:00, 18:00-21:00, 10:00-15:00";

    public int DefaultMinutes(TaskKind kind) => kind switch
    {
        TaskKind.Deep => DeepDefaultMinutes,
        TaskKind.Normal => NormalDefaultMinutes,
        _ => QuickDefaultMinutes
    };

    /// <summary>An Adi task is only in the plan because the user put it there, so it has no limit.</summary>
    public int MaxPerDay(TaskKind kind) => kind switch
    {
        TaskKind.Deep => MaxDeepPerDay,
        TaskKind.Normal => int.MaxValue,
        _ => MaxQuickPerDay
    };

    public int BreakAfterMinutes(TaskKind kind) => kind == TaskKind.Deep ? BreakAfterDeepMinutes : BreakAfterQuickMinutes;

    public IReadOnlyList<TimeWindow> Windows(TaskKind kind) => ParseWindows(kind == TaskKind.Deep ? DeepWindows : QuickWindows);

    /// <summary>
    /// For "Plana qoy": all of the kind's hours in clock order, neighbours joined
    /// (09–10, 10–15, 15–21 → 09–21), so the nearest free time wins instead of
    /// the kind's favourite window.
    /// </summary>
    public IReadOnlyList<TimeWindow> WindowsByTime(TaskKind kind)
    {
        var joined = new List<TimeWindow>();
        foreach (var w in Windows(kind).OrderBy(w => w.Start))
        {
            if (joined.Count > 0 && w.Start <= joined[^1].End)
                joined[^1] = new TimeWindow(joined[^1].Start, w.End > joined[^1].End ? w.End : joined[^1].End);
            else
                joined.Add(w);
        }

        return joined;
    }

    public static PlannerOptions FromConfiguration(IConfiguration config) =>
        config.GetSection("Planner").Get<PlannerOptions>() ?? new PlannerOptions();

    /// <summary>"10:00-15:00, 15:00-21:00" → windows, in that order.</summary>
    public static IReadOnlyList<TimeWindow> ParseWindows(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part =>
            {
                var ends = part.Split('-', StringSplitOptions.TrimEntries);
                if (ends.Length != 2)
                    throw new FormatException($"Planner window '{part}' must look like 10:00-15:00.");
                var start = TimeOnly.ParseExact(ends[0], "HH:mm", CultureInfo.InvariantCulture);
                var end = TimeOnly.ParseExact(ends[1], "HH:mm", CultureInfo.InvariantCulture);
                if (end <= start) throw new FormatException($"Planner window '{part}' ends before it starts.");
                return new TimeWindow(start, end);
            })
            .ToList();
}
