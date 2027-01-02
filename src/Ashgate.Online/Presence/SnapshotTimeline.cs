using Ashgate.Online.Protocol;

namespace Ashgate.Online.Presence;

/// <summary>
/// The client's clock for showing the others (engine-free): the server tick it renders them at. Each client tick it
/// moves on by about one, aiming at the newest snapshot's tick plus the client ticks since it came, minus the
/// interpolation delay. Off that aim it runs up to <c>ease</c> faster or slower until it is back (a late or lost snapshot
/// bends the pace instead of holding the picture), and jumps only when it fell more than <see cref="SnapTicks"/> behind
/// (a hitch), or below a floor its caller gives (the oldest tick a dungeon judges as shown). It never goes back and never
/// passes the newest snapshot (no extrapolation), so a client running faster than the server (a scenario) holds at the
/// newest snapshot between them.
/// </summary>
public sealed class SnapshotTimeline(int delayTicks, float ease = 0.1f)
{
    /// <summary>The pace change per tick of distance from the aim, before the ease's bound.</summary>
    private const double Gain = 0.1;

    private long _ticksSinceNewest;

    public int DelayTicks { get; } = Math.Max(delayTicks, 0);

    /// <summary>The most the pace may differ from one tick per client tick.</summary>
    public double Ease { get; } = Math.Clamp(ease, 0, 0.5);

    /// <summary>Behind the aim by more than this, the render tick jumps to it.</summary>
    public double SnapTicks => 4.0 * Math.Max(DelayTicks, 1) + 4;

    /// <summary>The newest snapshot's server tick, or null before the first.</summary>
    public long? NewestTick { get; private set; }

    /// <summary>The server tick the others are shown at; meaningless before the first snapshot.</summary>
    public double RenderTick { get; private set; }

    /// <summary>Snapshots ignored because one at least as new had come (reordered or repeated).</summary>
    public long Stale { get; private set; }

    /// <summary>A snapshot of <paramref name="serverTick"/> came; false (and counted) when it isn't newer than the newest.</summary>
    public bool Arrive(long serverTick)
    {
        if (NewestTick is { } newest && serverTick <= newest)
        {
            Stale++;
            return false;
        }
        if (NewestTick is null) RenderTick = serverTick - DelayTicks;
        NewestTick = serverTick;
        _ticksSinceNewest = 0;
        return true;
    }

    /// <summary>
    /// One client tick passed. Below <paramref name="floorTick"/> the render tick jumps to its aim (at most the newest snapshot):
    /// a dungeon client's frame hitch leaves it behind by the hitch, which easing back would show for ten times as long.
    /// </summary>
    public void Advance(double? floorTick = null)
    {
        if (NewestTick is not { } newest) return;
        _ticksSinceNewest++;
        var aim = newest + _ticksSinceNewest - DelayTicks;
        var next = aim - RenderTick > SnapTicks || RenderTick < floorTick
            ? aim
            : RenderTick + 1 + Math.Clamp((aim - (RenderTick + 1)) * Gain, -Ease, Ease);
        RenderTick = Math.Max(RenderTick, Math.Min(next, newest));
    }
}

/// <summary>
/// One other player's poses from the snapshots (engine-free), sampled at the timeline's render tick: the position and
/// facing are interpolated between the two snapshots around it (the facing the short way round), the state and flags
/// are the earlier snapshot's. Before the first it shows the first, after the last the last. Holds at most
/// <see cref="MaxSamples"/>.
/// </summary>
public sealed class RemoteTrack
{
    public const int MaxSamples = 32;

    private readonly List<(long Tick, PresencePose Pose)> _samples = [];

    public int Count => _samples.Count;

    /// <summary>Adds the pose of a snapshot at <paramref name="tick"/>; one not newer than the last is ignored.</summary>
    public void Add(long tick, PresencePose pose)
    {
        if (_samples.Count > 0 && tick <= _samples[^1].Tick) return;
        _samples.Add((tick, pose));
        if (_samples.Count > MaxSamples) _samples.RemoveAt(0);
    }

    /// <summary>The pose at <paramref name="renderTick"/>; null with no sample yet. Drops samples no later render needs.</summary>
    public PresencePose? Sample(double renderTick)
    {
        if (_samples.Count == 0) return null;
        // Keeps the last sample at or before the render tick: the timeline never goes back.
        var firstNeeded = 0;
        while (firstNeeded + 1 < _samples.Count && _samples[firstNeeded + 1].Tick <= renderTick) firstNeeded++;
        if (firstNeeded > 0) _samples.RemoveRange(0, firstNeeded);
        var (aTick, a) = _samples[0];
        if (renderTick <= aTick || _samples.Count == 1) return a;
        var (bTick, b) = _samples[1];
        var t = (float)((renderTick - aTick) / (bTick - aTick));
        return a with
        {
            X = a.X + (b.X - a.X) * t,
            Y = a.Y + (b.Y - a.Y) * t,
            Z = a.Z + (b.Z - a.Z) * t,
            Yaw = a.Yaw + ShortAngle(a.Yaw, b.Yaw) * t,
        };
    }

    private static float ShortAngle(float from, float to)
    {
        var d = (to - from) % (2 * MathF.PI);
        if (d > MathF.PI) d -= 2 * MathF.PI;
        else if (d < -MathF.PI) d += 2 * MathF.PI;
        return d;
    }
}
