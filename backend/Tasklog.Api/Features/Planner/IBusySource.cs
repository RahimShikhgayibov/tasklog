namespace Tasklog.Api.Features.Planner;

/// <summary>A busy stretch of the day (a meeting). The title is for showing only: never stored or logged.</summary>
public sealed record BusyEvent(string Title, DateTime StartUtc, DateTime EndUtc);

/// <summary>
/// The day's busy time. <see cref="Failed"/>: a calendar is connected but
/// could not be read, so meetings are missing from the plan.
/// </summary>
public sealed record BusyDay(IReadOnlyList<BusyEvent> Events, bool Failed)
{
    public static readonly BusyDay Free = new([], false);

    public IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> Intervals => Events.Select(e => (e.StartUtc, e.EndUtc)).ToList();
}

/// <summary>Busy time on a day (meetings), which the planner keeps free.</summary>
public interface IBusySource
{
    /// <param name="day">The user's local day.</param>
    /// <param name="tz">The user's time zone.</param>
    /// <remarks>Never throws for a calendar problem: planning goes on without the meetings.</remarks>
    Task<BusyDay> GetDayAsync(DateOnly day, TimeZoneInfo tz, CancellationToken ct);
}

/// <summary>No calendar configured: the whole day is free.</summary>
public sealed class NoBusySource : IBusySource
{
    public Task<BusyDay> GetDayAsync(DateOnly day, TimeZoneInfo tz, CancellationToken ct) => Task.FromResult(BusyDay.Free);
}
