namespace Ashgate.Online.Motion;

/// <summary>How far the dungeon's tick runs late on one of its ticks (<see cref="HitchMeter"/>).</summary>
/// <param name="BehindTicks">Ticks real time has reached that the engine hasn't run yet and will still run back to back (a hitch's catch-up).</param>
/// <param name="LostTicks">Ticks found late this tick past what the engine runs in one frame: it drops them, so the server's tick stays that much behind real time.</param>
public readonly record struct ServerLag(int BehindTicks, int LostTicks);

/// <summary>
/// Measures a real-time server's hitches from its tick and a monotonic clock: a frame that took longer than a tick makes the engine
/// run the ticks it missed back to back, at most <c>maxCatchUpTicks</c> a frame (Godot's <c>max_physics_steps_per_frame</c>; it
/// drops the time past that). A jitter of a tick either way is not a hitch; being ahead of real time re-anchors the count.
/// </summary>
public sealed class HitchMeter(int maxCatchUpTicks, int ticksPerSecond = MotionRules.TicksPerSecond)
{
    private readonly int _maxCatchUp = Math.Max(maxCatchUpTicks, 1);
    private long? _anchorUsec;
    private long _anchorTick;

    /// <summary>Ticks dropped by the engine so far.</summary>
    public long LostTotal { get; private set; }

    /// <summary>The lag on server tick <paramref name="tick"/>, read at <paramref name="nowUsec"/> (microseconds, never going back).</summary>
    public ServerLag Tick(long tick, long nowUsec)
    {
        if (_anchorUsec is not { } anchor)
        {
            _anchorUsec = nowUsec;
            _anchorTick = tick;
            return default;
        }
        var real = (long)Math.Floor((nowUsec - anchor) * (double)ticksPerSecond / 1_000_000);
        var behind = real - (tick - _anchorTick);
        // Ahead of real time by more than the engine's jitter fix allows: the count drifted, so start it again from here.
        if (behind < -1)
        {
            _anchorTick += -behind;
            behind = 0;
        }
        var lost = 0L;
        // Only the first tick of a long frame sees more than this late: the engine runs the catch-up ticks, this one included, and drops the rest.
        if (behind > _maxCatchUp - 1)
        {
            lost = behind - (_maxCatchUp - 1);
            _anchorTick -= lost;
            behind = _maxCatchUp - 1;
            LostTotal += lost;
        }
        return new ServerLag((int)Math.Max(behind, 0), (int)Math.Min(lost, int.MaxValue));
    }
}
