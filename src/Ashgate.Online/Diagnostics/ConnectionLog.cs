using Ashgate.Combat.Players;

namespace Ashgate.Online.Diagnostics;

/// <summary>
/// The server's join and leave lines, throttled: at most <c>linesPerWindow</c> lines per window (one second), the rest counted
/// and the count logged once the window is over, so connect-and-leave spam can't flood the log. <see cref="Flush"/>, called once
/// per tick, logs the count of a window no later line reports.
/// </summary>
public sealed class ConnectionLog(Action<string> sink, int linesPerWindow, int windowTicks = MpTuning.TicksPerSecond)
{
    private readonly int _max = Math.Max(linesPerWindow, 1);
    private readonly int _window = Math.Max(windowTicks, 1);
    private long? _windowStart;
    private int _lines;
    private long _skipped;

    /// <summary>Lines counted instead of logged, in all.</summary>
    public long SkippedTotal { get; private set; }

    public void Line(string text, long tick)
    {
        Flush(tick);
        _windowStart ??= tick;
        if (_lines < _max)
        {
            _lines++;
            sink(text);
            return;
        }
        _skipped++;
        SkippedTotal++;
    }

    /// <summary>Starts a new window once the current one is over, logging how many of its lines were skipped (nothing when none).</summary>
    public void Flush(long tick)
    {
        if (_windowStart is not { } start || tick - start < _window) return;
        if (_skipped > 0) sink($"{_skipped} more join and leave lines not logged since tick {start} ({SkippedTotal} in all)");
        _windowStart = null;
        _lines = 0;
        _skipped = 0;
    }
}
