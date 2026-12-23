using Ashgate.Combat.Diagnostics;
using Ashgate.Combat.Players;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Diagnostics;

/// <summary>
/// Counts everything refused from peers, per reason, and logs at most one line per second (the rest counted and
/// named on the next line), so a flood of bad packets can't flood the log.
/// </summary>
public sealed class RefusedPacketLog(Action<string> sink, int intervalTicks = MpTuning.TicksPerSecond)
{
    private readonly LogThrottle _throttle = new(intervalTicks);
    // One slot per possible byte value, so any reason (even an undefined one) has its own count.
    private readonly long[] _counts = new long[256];

    public long Total { get; private set; }

    public long Count(RefusalReason reason) => _counts[(byte)reason];

    public void Report(RefusalReason reason, int peerId, long tick)
    {
        _counts[(byte)reason]++;
        Total++;
        if (!_throttle.ShouldLog(tick, out var skipped)) return;
        sink($"[online] refused {reason} from peer {peerId} at tick {tick} ({skipped} more not logged since the last line, {Total} in all)");
    }
}
