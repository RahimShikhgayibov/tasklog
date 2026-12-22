using Tasklog.Api.Domain;

namespace Tasklog.Api.Features.Calendar;

/// <summary>A plan block as the conflict check needs it.</summary>
public sealed record TodayBlock(Guid TaskId, string Title, TaskKind Kind, bool Locked, DateTime StartUtc, DateTime EndUtc)
{
    /// <summary>May the conflict check move it? Not a locked one, and not an Adi task's: the user put it there.</summary>
    public bool Movable => !Locked && Kind != TaskKind.Normal;
}

/// <summary>
/// Today's plan blocks, in memory. Refreshed by every calendar sync (after each
/// planning, placing or clearing); after a restart it is empty until the first
/// need, when the conflict check reads the database once. This is what lets
/// the check every 20 minutes run without any database query.
/// </summary>
public sealed class TodayBlocks
{
    private readonly object _lock = new();
    private DateOnly? _day;
    private IReadOnlyList<TodayBlock> _blocks = [];

    /// <summary>Null until the first sync or load.</summary>
    public (DateOnly Day, IReadOnlyList<TodayBlock> Blocks)? Current
    {
        get { lock (_lock) return _day is { } day ? (day, _blocks) : null; }
    }

    public void Set(DateOnly day, IEnumerable<TodayBlock> blocks)
    {
        var list = blocks.OrderBy(b => b.StartUtc).ToList();
        lock (_lock)
        {
            _day = day;
            _blocks = list;
        }
    }

    public void Forget()
    {
        lock (_lock)
        {
            _day = null;
            _blocks = [];
        }
    }
}
