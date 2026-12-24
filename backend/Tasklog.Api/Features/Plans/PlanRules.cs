using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Plans;

/// <summary>
/// The calendar of a plan: pure functions over the plan and its days. The web
/// counts the same way (frontend/src/lib/plans.ts); both are tested with
/// shared/plan-schedule-cases.json.
/// </summary>
public static class PlanRules
{
    /// <summary>How far ahead a routine's days are listed.</summary>
    public const int RoutineForecastDays = 42;

    public static bool IsPlanDay(Plan plan, DateOnly date) =>
        date >= plan.StartDate && plan.Schedule switch
        {
            PlanSchedule.Weekdays => ((plan.Weekdays ?? 0) & Bit(date.DayOfWeek)) != 0,
            PlanSchedule.EveryNDays => (date.DayNumber - plan.StartDate.DayNumber) % (plan.IntervalDays ?? 1) == 0,
            _ => true
        };

    /// <summary>Monday = 1 … Sunday = 64.</summary>
    private static int Bit(DayOfWeek day) => 1 << (((int)day + 6) % 7);

    /// <summary>The plan days from <paramref name="from"/> on (itself included). Endless.</summary>
    public static IEnumerable<DateOnly> PlanDaysFrom(Plan plan, DateOnly from)
    {
        for (var date = from > plan.StartDate ? from : plan.StartDate; ; date = date.AddDays(1))
            if (IsPlanDay(plan, date))
                yield return date;
    }

    /// <summary>The times of the course already used up: a missed one too, unless its task moves on.</summary>
    public static int Used(Plan plan, PlanMiss onMiss) => plan.Days.Count(d =>
        d.Status == PlanDayStatus.Done || (d.Status == PlanDayStatus.Missed && onMiss == PlanMiss.Skip));

    public static int Used(Plan plan) => Used(plan, plan.OnMiss);

    public static bool IsComplete(Plan plan) => plan.Kind == PlanKind.Course && Used(plan) >= plan.Length;

    /// <summary>
    /// The days still to come, today included while it is open: all of them
    /// for a course (exact when a missed day is skipped, else if none is
    /// missed), the next six weeks for a routine.
    /// </summary>
    public static List<DateOnly> Ahead(Plan plan, DateOnly today)
    {
        if (plan.Status == PlanStatus.Finished) return [];

        var open = plan.Days.Where(d => d.Status == PlanDayStatus.Pending && d.Date >= today).Select(d => d.Date).ToList();
        // A task that has moved to a later day: nothing comes before it.
        var from = open.Count > 0 ? open.Min()
            : plan.Days.Any(d => d.Date == today) ? today.AddDays(1)
            : today;
        // An open day stays the plan's even when an edit took it out of the schedule.
        var days = open.Concat(PlanDaysFrom(plan, from).Where(d => !open.Contains(d)));

        return plan.Kind == PlanKind.Course
            ? days.Take(Math.Max(0, plan.Length!.Value - Used(plan))).ToList()
            : days.TakeWhile(d => d <= today.AddDays(RoutineForecastDays)).ToList();
    }

    /// <summary>
    /// Done plan days in a row, back from today. Days that are not the plan's
    /// (or were in a pause) have no row; an open day does not break it.
    /// </summary>
    public static int Streak(Plan plan) => plan.Days
        .Where(d => d.Status != PlanDayStatus.Pending)
        .OrderByDescending(d => d.Date)
        .TakeWhile(d => d.Status == PlanDayStatus.Done)
        .Count();
}
