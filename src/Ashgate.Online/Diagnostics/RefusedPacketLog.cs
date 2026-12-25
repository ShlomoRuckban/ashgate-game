using Ashgate.Combat.Players;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Diagnostics;

/// <summary>
/// Counts everything refused from peers, per reason, and logs at most one line per second (the rest counted and
/// named on the next line), so a flood of bad packets can't flood the log. <see cref="Flush"/>, called once per
/// tick, logs the last window of a flood that no later refusal reports.
/// </summary>
public sealed class RefusedPacketLog(Action<string> sink, int intervalTicks = MpTuning.TicksPerSecond)
{
    private readonly int _interval = Math.Max(intervalTicks, 1);
    // One slot per possible byte value, so any reason (even an undefined one) has its own count.
    private readonly long[] _counts = new long[256];
    private long? _lastLineTick;
    private long _skipped;

    public long Total { get; private set; }

    public long Count(RefusalReason reason) => _counts[(byte)reason];

    public void Report(RefusalReason reason, int peerId, long tick)
    {
        _counts[(byte)reason]++;
        Total++;
        if (!WindowOver(tick))
        {
            _skipped++;
            return;
        }
        var skipped = _skipped;
        _skipped = 0;
        _lastLineTick = tick;
        sink($"[online] refused {reason} from peer {peerId} at tick {tick} ({skipped} more not logged since the last line, {Total} in all)");
    }

    /// <summary>Logs the refusals skipped since the last line once its window is over; nothing when none were skipped.</summary>
    public void Flush(long tick)
    {
        if (_skipped == 0 || !WindowOver(tick)) return;
        var skipped = _skipped;
        _skipped = 0;
        _lastLineTick = tick;
        sink($"[online] {skipped} more refusals not logged since the last line, at tick {tick} ({Total} in all)");
    }

    private bool WindowOver(long tick) => _lastLineTick is not { } last || tick - last >= _interval;
}
