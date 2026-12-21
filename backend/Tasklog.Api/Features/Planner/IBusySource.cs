namespace Tasklog.Api.Features.Planner;

/// <summary>
/// Busy time on a day (meetings), which the planner keeps free.
/// Part 2 adds a Google Calendar implementation; until then nothing is busy.
/// </summary>
public interface IBusySource
{
    /// <param name="day">The user's local day.</param>
    /// <param name="tz">The user's time zone.</param>
    Task<IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>> GetBusyAsync(DateOnly day, TimeZoneInfo tz, CancellationToken ct);
}

/// <summary>No calendar connected: the whole day is free.</summary>
public sealed class NoBusySource : IBusySource
{
    public Task<IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>> GetBusyAsync(DateOnly day, TimeZoneInfo tz, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)>>([]);
}
