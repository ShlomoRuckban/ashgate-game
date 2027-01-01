using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>
/// The client's side of its dungeon reports (question 1, answer (B)): its estimate of the server's tick (<see cref="Clock"/>), the
/// report numbers, the last <see cref="MotionTuning.RedundantInputFrames"/> input frames and the starts of those ticks, all stamped
/// with own ticks, and the last forced state it applied. A tick whose own tick repeats the last one (the clock slewed back) folds its
/// frame into that one, keeping both frames' presses. A forced state takes back the starts from its cancel tick on, so they are
/// never sent again.
/// </summary>
public sealed class ReportBuilder
{
    private readonly MotionTuning _tuning;
    private readonly List<ReportedInput> _frames = [];
    private readonly List<ReportedStart> _starts = [];
    private uint _sequence;

    /// <param name="appliedForcedId">The latest forced state the join's start pose stands for (0 for none).</param>
    public ReportBuilder(MotionTuning tuning, uint appliedForcedId)
    {
        _tuning = tuning.Sanitized(out _);
        Clock = new ServerTickEstimate(_tuning);
        AppliedForcedId = appliedForcedId;
    }

    public ServerTickEstimate Clock { get; }

    /// <summary>
    /// A pong came back (<see cref="ServerTickEstimate.Pong"/>). The welcome's tick alone can be far behind after a scene load's
    /// hitch, and a pong that comes while the client's ticks still catch up on that hitch overstates the server's lead, which the
    /// own tick, never going back, would keep. So reports wait until two pongs in a row agree within
    /// <see cref="MotionTuning.OwnTickToleranceTicks"/>.
    /// </summary>
    public void Pong(long pingSentLocalTick, long replyTick, long localTick)
    {
        Clock.Pong(pingSentLocalTick, replyTick, localTick);
        var roundTrip = localTick - pingSentLocalTick;
        if (roundTrip < 0 || replyTick < 0) return;
        var sample = replyTick + roundTrip / 2.0 - localTick;
        if (_lastSample is { } last && Math.Abs(sample - last) <= _tuning.OwnTickToleranceTicks) Synced = true;
        _lastSample = sample;
    }

    private double? _lastSample;

    /// <summary>Two pongs in a row agreed on the server's tick: reports may go.</summary>
    public bool Synced { get; private set; }

    /// <summary>The last forced state applied, which every report names.</summary>
    public uint AppliedForcedId { get; private set; }

    /// <summary>Forced states applied so far (a re-send of the one applied doesn't count).</summary>
    public int ForcedApplied { get; private set; }

    /// <summary>
    /// The report for local tick <paramref name="localTick"/>: the pose and motor state after the player's step, the tick's input frame
    /// (its tick replaced by the own tick) and the actions started on it. <paramref name="timedAction"/>: a dodge, an attack or a skill
    /// is running, so the own tick neither slews nor jumps. <paramref name="viewTick"/> is the server tick of the snapshot shown, or null
    /// before any: then the own tick less <paramref name="interpolationDelayTicks"/>.
    /// </summary>
    public PlayerReportMessage Next(long localTick, bool timedAction, double? viewTick, int interpolationDelayTicks, PresencePose pose, MotorKind motor,
        MotionFlags flags, ReportedInput frame, IEnumerable<(StartKind Kind, string ActionId)> started)
    {
        var own = Clock.Step(localTick, timedAction);
        var stamped = frame with { Tick = own };
        if (_frames.Count > 0 && _frames[^1].Tick == own)
            stamped = stamped with { Presses = new ValueList<ReportedPress>(_frames[^1].Presses.Concat(frame.Presses).Take(ReportedInput.MaxPresses)) };
        if (_frames.Count > 0 && _frames[^1].Tick == own) _frames[^1] = stamped;
        else _frames.Add(stamped);
        while (_frames.Count > _tuning.RedundantInputFrames) _frames.RemoveAt(0);
        foreach (var (kind, id) in started) _starts.Add(new ReportedStart(own, kind, kind == StartKind.Dodge ? "" : id));
        _starts.RemoveAll(s => s.OwnTick < _frames[0].Tick);
        while (_starts.Count > PlayerReportMessage.MaxStarts) _starts.RemoveAt(0);
        var view = viewTick is { } v ? (long)Math.Floor(v) : own - Math.Max(interpolationDelayTicks, 0);
        return new PlayerReportMessage(++_sequence, own, Math.Clamp(view, 0, own), AppliedForcedId, pose, motor, flags,
            new ValueList<ReportedInput>(_frames.ToArray()), new ValueList<ReportedStart>(_starts.ToArray()));
    }

    private long? _lastPing;

    /// <summary>Whether a ping is due on local tick <paramref name="localTick"/> (the first at once, then every <see cref="MotionTuning.PingIntervalTicks"/>); true marks it sent.</summary>
    public bool PingDue(long localTick)
    {
        if (_lastPing is { } last && localTick - last < _tuning.PingIntervalTicks) return false;
        _lastPing = localTick;
        return true;
    }

    /// <summary>A forced state arrived; true when it is new and the player must be moved to its pose (a re-send of the one applied isn't).</summary>
    public bool Apply(ForcedStateMessage forced)
    {
        if (forced.Id <= AppliedForcedId) return false;
        AppliedForcedId = forced.Id;
        ForcedApplied++;
        _starts.RemoveAll(s => s.OwnTick >= forced.CancelFromTick);
        return true;
    }
}
