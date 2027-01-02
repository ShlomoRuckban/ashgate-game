namespace Ashgate.Online.Motion;

/// <summary>
/// How an aerial attack moves its owner down from its start (<c>CharacterMotor.StepAttack</c>): it hangs in place for
/// <see cref="HangTicks"/>, drops at <see cref="DropSpeed"/> for <see cref="DropTicks"/>, and until <see cref="SlowTicks"/> after its
/// start falls at <see cref="GravityFactor"/> of gravity and at most <see cref="MaxFallSpeed"/> (rising keeps full gravity). After
/// that its owner falls as usual. The aerial chain only slows the fall; the slam hangs through its startup, then drops.
/// </summary>
public readonly record struct AirFall(int HangTicks, int DropTicks, float DropSpeed, int SlowTicks, float GravityFactor, float MaxFallSpeed);

/// <summary>
/// One piece of a fall span's envelope: from judged own tick <see cref="From"/> at height <see cref="Y"/>, with upward speed at most
/// <see cref="V"/> (held unslowed for <see cref="RoundingTicks"/>). <see cref="LateTicks"/>: its start may be that many ticks late (a
/// landing the server didn't see, a take-off anywhere in the gap after it). <see cref="Air"/>: the aerial start at <see cref="AirFrom"/>
/// that governs it.
/// </summary>
public readonly record struct FallSegment(long From, float Y, float V, int RoundingTicks, int LateTicks, long AirFrom, AirFall? Air);

/// <summary>
/// The highest a body off the floor may be at a tick (engine-free): under the movement data's gravity, no faster down than its fall
/// cap, starting at the upward speed cap, and through an aerial start's hang, drop or slowed fall. Past the envelope's apex a hang of
/// some ticks anywhere in the span (the hit-stop its dodge deals, a late take-off) is the envelope that many ticks earlier.
/// </summary>
public sealed class FallEnvelope(float gravity, float maxFallSpeed, float upwardSpeedCap, int slackTicks)
{
    private const float TicksPerSecond = MotionRules.TicksPerSecond;

    /// <summary>A span from its first report: the upward speed cap, held for the slack's rounding ticks.</summary>
    public FallSegment Start(long tick, float y, int lateTicks = 0, long airFrom = 0, AirFall? air = null) =>
        new(tick, y, upwardSpeedCap, slackTicks, lateTicks, airFrom, air);

    /// <summary>The highest height and upward speed at <paramref name="tick"/>, with a hang of <paramref name="hangTicks"/> anywhere in it.</summary>
    public (float Y, float V) At(in FallSegment seg, long tick, int hangTicks)
    {
        var hang = hangTicks + seg.LateTicks;
        var apex = Apex(seg);
        var at = tick <= apex ? tick : Math.Max(apex, tick - hang);
        var y = Raw(seg, at).Y;
        // The fastest upward speed in the window: the earliest tick a hang may have shifted the envelope to.
        var v = Raw(seg, tick <= apex ? tick : Math.Max(seg.From, tick - hang)).V;
        return (y, v);
    }

    /// <summary>A new segment at an aerial start's tick, from the envelope there: the aerial governs it.</summary>
    public FallSegment Rebase(in FallSegment seg, long tick, AirFall air, int hangTicks)
    {
        var (y, v) = At(seg, Math.Max(tick, seg.From), hangTicks);
        return new FallSegment(Math.Max(tick, seg.From), y, v, 0, 0, tick, air);
    }

    /// <summary>The tick the envelope stops rising (it only falls or holds after it).</summary>
    private long Apex(in FallSegment seg)
    {
        var t = seg.From + seg.RoundingTicks;
        if (seg.V <= 0) return seg.From;
        if (seg.Air is { } air && t < HangEnd(seg.AirFrom, air) + air.DropTicks && (air.HangTicks > 0 || air.DropTicks > 0)) return t;
        return t + (long)Math.Ceiling(seg.V / gravity * TicksPerSecond);
    }

    private long HangEnd(long from, AirFall air) => air.HangTicks > 0 ? from + air.HangTicks + slackTicks : from;

    private (float Y, float V) Raw(in FallSegment seg, long tick)
    {
        var y = seg.Y;
        var v = seg.V;
        var t = seg.From;
        if (tick <= t) return (y, v);
        var rounding = Math.Min(seg.RoundingTicks, tick - t);
        y += v * rounding / TicksPerSecond;
        t += rounding;
        if (tick <= t) return (y, v);
        if (seg.Air is { } air)
        {
            // The schedule runs the slack's ticks late: a hang or slowed fall held longer only raises the envelope.
            var hangEnd = HangEnd(seg.AirFrom, air);
            var dropEnd = hangEnd + Math.Max(air.DropTicks, 0);
            var slowEnd = air.SlowTicks > 0 ? Math.Max(seg.AirFrom + air.SlowTicks + slackTicks, dropEnd) : dropEnd;
            if (t < hangEnd)
            {
                // A hang that took hold a few ticks late while rising: up to the slack's ticks more of the rise.
                if (v > 0) y += v * slackTicks / TicksPerSecond;
                v = 0;
                t = Math.Min(tick, hangEnd);
                if (tick <= hangEnd) return (y, v);
            }
            if (t < dropEnd)
            {
                var d = Math.Min(tick, dropEnd) - t;
                y -= air.DropSpeed * d / TicksPerSecond;
                v = -air.DropSpeed;
                t += d;
                if (tick <= dropEnd) return (y, v);
            }
            if (t < slowEnd)
            {
                var d = Math.Min(tick, slowEnd) - t;
                (y, v) = Free(y, v, d, gravity * air.GravityFactor, air.MaxFallSpeed);
                t += d;
                if (tick <= slowEnd) return (y, v);
            }
        }
        return Free(y, v, tick - t, gravity, maxFallSpeed);
    }

    // Rising slowed by the gravity, falling by gravityDown to at most maxDown.
    private (float Y, float V) Free(float y, float v, long ticks, float gravityDown, float maxDown)
    {
        var t = ticks / TicksPerSecond;
        v = Math.Max(v, -maxDown);
        if (v > 0)
        {
            var up = v / gravity;
            if (t <= up) return (y + v * t - gravity * t * t / 2, v - gravity * t);
            y += v * up / 2;
            t -= up;
            v = 0;
        }
        if (gravityDown <= 0) return (y + v * t, v);
        var reach = (maxDown + v) / gravityDown;
        if (t <= reach) return (y + v * t - gravityDown * t * t / 2, v - gravityDown * t);
        return (y + v * reach - gravityDown * reach * reach / 2 - maxDown * (t - reach), -maxDown);
    }
}
