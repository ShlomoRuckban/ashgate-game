using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>
/// One accepted report as the history keeps it: its own tick (never after the server's tick when it arrived), the pose, the
/// motor state, the taken dodge start it belongs to (null when not dodging), whether the guard was raised, and the own tick
/// of the latest guard press taken at or before it (null for none).
/// </summary>
public readonly record struct HistoryEntry(long OwnTick, PresencePose Pose, MotorKind Motor, long? DodgeStartTick, bool Guarding, long? GuardPressTick);

/// <summary>
/// A player's accepted reports by own tick, bounded to <see cref="MotionTuning.HistoryTicks"/> (one per own tick at most, a
/// later report of the same tick replacing the earlier). M8.6d judges claims, M8.6e guards and dodges, M8.6h pick-up range
/// at a player's own tick from it, instead of keeping their own. A stale or limit-breaking report is never added.
/// </summary>
public sealed class ReportHistory
{
    private readonly int _capacity;
    private readonly List<HistoryEntry> _entries = [];

    public ReportHistory(int capacityTicks) => _capacity = Math.Max(capacityTicks, 1);

    public int Count => _entries.Count;

    public HistoryEntry? Newest => _entries.Count > 0 ? _entries[^1] : null;

    /// <summary>The newest own tick dropped for age (null while none was): <see cref="At"/> can't answer for it or anything older.</summary>
    public long? ForgottenThrough { get; private set; }

    /// <summary>
    /// Adds an accepted report; one older than the newest entry is ignored (false). Entries older than the newest own tick
    /// minus the capacity are dropped.
    /// </summary>
    public bool Add(HistoryEntry entry)
    {
        if (_entries.Count > 0 && entry.OwnTick < _entries[^1].OwnTick) return false;
        if (_entries.Count > 0 && entry.OwnTick == _entries[^1].OwnTick) _entries[^1] = entry;
        else _entries.Add(entry);
        var oldest = entry.OwnTick - _capacity;
        var drop = 0;
        while (drop < _entries.Count && _entries[drop].OwnTick <= oldest) drop++;
        if (drop > 0)
        {
            ForgottenThrough = _entries[drop - 1].OwnTick;
            _entries.RemoveRange(0, drop);
        }
        return true;
    }

    /// <summary>
    /// Starts afresh (a fresh client joined, whose own ticks needn't continue the old one's): no entries and nothing forgotten, so
    /// the new client's first own tick is kept whatever the old one's were, and none of its ticks reads as past the history.
    /// </summary>
    public void Clear()
    {
        _entries.Clear();
        ForgottenThrough = null;
    }

    /// <summary>
    /// The player at own tick <paramref name="tick"/>: that tick's report, or when it was lost the nearest accepted one at or
    /// after it, never an older one. Null while no report at or after it has arrived (the caller waits within the hold).
    /// </summary>
    public HistoryEntry? At(long tick)
    {
        var i = FirstAtOrAfter(tick);
        return i < _entries.Count ? _entries[i] : null;
    }

    /// <summary>The newest entry at or before own tick <paramref name="tick"/>, or null.</summary>
    public HistoryEntry? Before(long tick)
    {
        var i = (tick == long.MaxValue ? _entries.Count : FirstAtOrAfter(tick + 1)) - 1;
        return i >= 0 ? _entries[i] : null;
    }

    /// <summary>The newest entry that <paramref name="match"/> takes, or null.</summary>
    public HistoryEntry? NewestWhere(Func<HistoryEntry, bool> match)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
            if (match(_entries[i])) return _entries[i];
        return null;
    }

    /// <summary>
    /// A hit reaction from own tick <paramref name="fromTick"/> took back the player's dodges and guards from then on: the entries
    /// from that tick keep their poses but no dodge and no raised guard.
    /// </summary>
    public void Rollback(long fromTick)
    {
        for (var i = FirstAtOrAfter(fromTick); i < _entries.Count; i++)
            _entries[i] = _entries[i] with { DodgeStartTick = null, Guarding = false };
    }

    // Binary search for the first entry at or after the tick.
    private int FirstAtOrAfter(long tick)
    {
        int lo = 0, hi = _entries.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_entries[mid].OwnTick < tick) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
