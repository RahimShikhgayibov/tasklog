using System.Globalization;
using Tasklog.Api.Common;
using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Planner;

public sealed record PlanBlockDto(Guid TaskId, DateTime Start, DateTime End);

public sealed record UnplannedDto(Guid TaskId, UnplannedReason Reason);

public sealed record DayPlanDto(DateOnly Day, IReadOnlyList<PlanBlockDto> Blocks, IReadOnlyList<UnplannedDto> Unplanned);

public sealed record DefaultMinutesDto(int Deep, int Quick, int Normal);

/// <param name="FocusStart">The first 🎯 window, "HH:mm" local.</param>
public sealed record PlannerSettingsDto(string FocusStart, string FocusEnd, DefaultMinutesDto DefaultMinutes);

/// <summary>The day plan for the web. The planner itself does not need the Telegram bot.</summary>
public static class PlannerEndpoints
{
    public static RouteGroupBuilder MapPlannerEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/plan", PlanToday).WithTags("Planner");
        api.MapGet("/planner/settings", GetSettings).WithTags("Planner");
        return api;
    }

    /// <summary>
    /// "Planı yenilə" / "Günü planla": the same as the bot's /plan. Meeting
    /// titles are not sent (this response is only about tasks).
    /// </summary>
    private static async Task<IResult> PlanToday(
        DayPlanService planner, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var plan = await planner.PlanDayAsync(clock.GetUtcNow().UtcDateTime, TimeZoneResolver.Resolve(http), ct);
        return Results.Ok(new DayPlanDto(
            plan.Day,
            plan.Blocks.Select(b => new PlanBlockDto(b.Task.Id, b.StartUtc, b.EndUtc)).ToList(),
            plan.Unplanned.Select(u => new UnplannedDto(u.Task.Id, u.Reason)).ToList()));
    }

    private static IResult GetSettings(PlannerOptions options)
    {
        var focus = options.Windows(TaskKind.Deep)[0];
        return Results.Ok(new PlannerSettingsDto(
            Clock(focus.Start),
            Clock(focus.End),
            new DefaultMinutesDto(options.DeepDefaultMinutes, options.QuickDefaultMinutes, options.NormalDefaultMinutes)));
    }

    private static string Clock(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
}
