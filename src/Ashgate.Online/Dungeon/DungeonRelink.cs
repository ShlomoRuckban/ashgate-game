using Ashgate.Online.Instances;

namespace Ashgate.Online.Dungeon;

/// <summary>
/// A dungeon's relink window (<see cref="InstanceLimits.RelinkTicks"/>): once its control link drops without the town's shutdown (the
/// town went away), the run goes on and the dungeon opens a new link every <see cref="InstanceLimits.RelinkRetryTicks"/> while none is
/// open, sending <see cref="LinkRelink"/> on each; a restarted town that adopted it answers <see cref="LinkRelinked"/>. Once the window
/// passed with no relink, the dungeon closes as it did before relinking existed (it saves everyone and exits). Engine-free; the
/// glue opens the links. Cost: one comparison per tick.
/// </summary>
public sealed class DungeonRelink(InstanceLimits? limits = null)
{
    private readonly InstanceLimits _limits = (limits ?? new InstanceLimits()).Sanitized();
    private long? _since;
    private long _lastAttempt;

    /// <summary>The link dropped and no relink was taken yet, and the window hasn't been given up.</summary>
    public bool Active => _since is not null;

    /// <summary>The tick the link dropped at, while <see cref="Active"/>.</summary>
    public long? Since => _since;

    public int WindowTicks => _limits.RelinkTicks;

    /// <summary>The link dropped at <paramref name="tick"/> (a no-op while a window is open): the first attempt is due at once.</summary>
    public void Lost(long tick)
    {
        if (_since is not null) return;
        _since = tick;
        _lastAttempt = tick - _limits.RelinkRetryTicks;
    }

    /// <summary>True when the glue should open a new link now: a window is open, no link is open, and the retry wait passed since the last attempt.</summary>
    public bool AttemptDue(long tick, bool linkOpen) => _since is not null && !linkOpen && !Expired(tick) && tick - _lastAttempt >= _limits.RelinkRetryTicks;

    /// <summary>The glue opened a new link at <paramref name="tick"/>.</summary>
    public void Attempted(long tick) => _lastAttempt = tick;

    /// <summary>The window passed with no relink: the dungeon closes.</summary>
    public bool Expired(long tick) => _since is { } since && tick - since >= _limits.RelinkTicks;

    /// <summary>The town took the relink, or the dungeon gave up on it: the window ends.</summary>
    public void End() => _since = null;
}
