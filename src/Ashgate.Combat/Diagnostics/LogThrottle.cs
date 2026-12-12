namespace Ashgate.Combat.Diagnostics;

/// <summary>
/// Limits a repeating log line to one per <c>intervalTicks</c>: the first
/// report is logged, reports inside the window are only counted, and the
/// next logged line carries that count.
/// </summary>
public sealed class LogThrottle(int intervalTicks)
{
    private long? _lastLogTick;
    private int _suppressed;

    public int IntervalTicks { get; } = Math.Max(intervalTicks, 1);

    /// <summary>
    /// Returns true when the report on <paramref name="tick"/> should be logged;
    /// <paramref name="suppressedBefore"/> is how many were skipped since the last logged one.
    /// </summary>
    public bool ShouldLog(long tick, out int suppressedBefore)
    {
        if (_lastLogTick is { } last && tick - last < IntervalTicks)
        {
            _suppressed++;
            suppressedBefore = 0;
            return false;
        }
        suppressedBefore = _suppressed;
        _suppressed = 0;
        _lastLogTick = tick;
        return true;
    }
}
