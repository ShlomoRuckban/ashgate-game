namespace Ashgate.Online.Motion;

/// <summary>A tick after the clamp: the tick to judge at, and whether the clamp moved it.</summary>
public readonly record struct ClampedTick(long Tick, bool Clamped);

/// <summary>
/// The server's mapping of a client's own or view tick (plan Decisions, "One view-lag number"): a tick older than the view-lag
/// cap is judged at the cap, one ahead of the server at the server's tick; neither is refused.
/// </summary>
public static class TickClamp
{
    public static ClampedTick Clamp(long tick, long serverTick, int capTicks)
    {
        var oldest = serverTick - Math.Max(capTicks, 0);
        if (tick > serverTick) return new ClampedTick(serverTick, true);
        if (tick < oldest) return new ClampedTick(oldest, true);
        return new ClampedTick(tick, false);
    }
}

/// <summary>
/// The client's estimate of the server's tick (its own tick, question 1), from the welcome's tick and each ping's round trip.
/// A ping sample is the server's reply tick plus half the round trip; the estimate eases toward each sample by
/// <see cref="MotionTuning.ClockSmoothing"/>, or takes it whole when it is further than <see cref="MotionTuning.ClockSnapTicks"/>
/// (a stall, a restart). Local ticks are the client's physics ticks; pings carry them as their sent tick.
/// The client stamps its inputs and reports with <see cref="OwnTick"/>, which <see cref="Step"/> moves 1 per local tick and slews
/// toward the estimate (<see cref="MotionTuning.ClockSlewIntervalTicks"/>): it never goes back, and jumps forward to the estimate
/// only outside a dodge or an attack, whose lengths the server counts in own ticks.
/// </summary>
public sealed class ServerTickEstimate
{
    private readonly MotionTuning _tuning;
    private double? _offset;
    private double? _roundTrip;

    public ServerTickEstimate(MotionTuning tuning) => _tuning = tuning.Sanitized(out _);

    /// <summary>False until the welcome or a pong gave a first sample.</summary>
    public bool Ready => _offset is not null;

    /// <summary>The smoothed round trip in ticks (0 before the first pong).</summary>
    public double RoundTripTicks => _roundTrip ?? 0;

    /// <summary>Snaps taken so far (samples too far from the estimate to ease in).</summary>
    public int Snaps { get; private set; }

    /// <summary>The welcome named <paramref name="serverTick"/> and arrived on <paramref name="localTick"/> (its delay is unknown yet).</summary>
    public void Welcome(long serverTick, long localTick)
    {
        _offset = null;
        _roundTrip = null;
        // A new connection starts its own ticks afresh from the estimate.
        _lastLocal = null;
        Take(serverTick - (double)localTick, snap: true);
    }

    /// <summary>A pong for a ping sent on local tick <paramref name="pingSentLocalTick"/>, answered on server tick <paramref name="replyTick"/>, arrived on <paramref name="localTick"/>.</summary>
    public void Pong(long pingSentLocalTick, long replyTick, long localTick)
    {
        var roundTrip = localTick - pingSentLocalTick;
        if (roundTrip < 0 || replyTick < 0) return;
        // The welcome's sample misses its one-way delay, so the first pong replaces it.
        var first = _roundTrip is null;
        _roundTrip = _roundTrip is { } rt ? rt + _tuning.ClockSmoothing * (roundTrip - rt) : roundTrip;
        if (first) _offset = null;
        Take(replyTick + roundTrip / 2.0 - localTick, snap: false);
    }

    /// <summary>
    /// Takes the pong's sample whole, as the estimate (no snap counted): for a sample the client checked against others, which a
    /// wrong earlier sample easing in would otherwise keep off for a while.
    /// </summary>
    public void Settle(long pingSentLocalTick, long replyTick, long localTick)
    {
        var roundTrip = localTick - pingSentLocalTick;
        if (roundTrip < 0 || replyTick < 0) return;
        _offset = replyTick + roundTrip / 2.0 - localTick;
    }

    /// <summary>
    /// Raises the estimate on local tick <paramref name="localTick"/> to at least <paramref name="serverTick"/>, a tick the server has
    /// surely reached (no snap counted): the client lost local ticks, which easing in pongs would catch up only slowly.
    /// </summary>
    public void CatchUpTo(double serverTick, long localTick)
    {
        if (_offset is { } offset && serverTick - localTick > offset) _offset = serverTick - localTick;
    }

    /// <summary>The estimated server tick on local tick <paramref name="localTick"/> (the local tick itself before any sample).</summary>
    public long TargetTick(long localTick) => Math.Max((long)Math.Round(localTick + (_offset ?? 0)), 0);

    /// <summary>The own tick of the last <see cref="Step"/> (0 before the first).</summary>
    public long OwnTick { get; private set; }

    /// <summary>Forward jumps of <see cref="OwnTick"/> to the estimate so far.</summary>
    public int Jumps { get; private set; }

    private long? _lastLocal;
    private long _lastSlew;

    /// <summary>
    /// The own tick for local tick <paramref name="localTick"/>, called once per local tick: the last one plus the local ticks since,
    /// with one tick more or less at most every <see cref="MotionTuning.ClockSlewIntervalTicks"/> while the estimate is a tick or more
    /// away. Further than <see cref="MotionTuning.OwnTickToleranceTicks"/> behind it, it jumps to the estimate. While
    /// <paramref name="timedAction"/> (a dodge, an attack or a skill is running) it neither slews nor jumps. Until the first
    /// sample, and on the first step after a welcome, it is the estimate itself.
    /// </summary>
    public long Step(long localTick, bool timedAction)
    {
        if (!Ready || _lastLocal is not { } last)
        {
            OwnTick = TargetTick(localTick);
            if (Ready) { _lastLocal = localTick; _lastSlew = localTick; }
            return OwnTick;
        }
        var next = OwnTick + Math.Max(localTick - last, 0);
        _lastLocal = Math.Max(localTick, last);
        var error = localTick + _offset!.Value - next;
        if (!timedAction && error > _tuning.OwnTickToleranceTicks)
        {
            next = TargetTick(localTick);
            Jumps++;
            _lastSlew = localTick;
        }
        else if (!timedAction && Math.Abs(error) >= 1 && localTick - _lastSlew >= _tuning.ClockSlewIntervalTicks && localTick > last)
        {
            next += error > 0 ? 1 : -1;
            _lastSlew = localTick;
        }
        OwnTick = Math.Max(next, OwnTick);
        return OwnTick;
    }

    private void Take(double sample, bool snap)
    {
        if (snap || _offset is not { } offset || Math.Abs(sample - offset) > _tuning.ClockSnapTicks)
        {
            if (_offset is not null) Snaps++;
            _offset = sample;
            return;
        }
        _offset = offset + _tuning.ClockSmoothing * (sample - offset);
    }
}
