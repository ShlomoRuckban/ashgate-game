using Ashgate.Combat.Movement;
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

    /// <summary>The ticks an honest own tick may be off the server's (<see cref="MotionTuning.OwnTickToleranceTicks"/>).</summary>
    public int OwnTickTolerance => _tuning.OwnTickToleranceTicks;

    /// <summary>
    /// A pong came back (<see cref="ServerTickEstimate.Pong"/>). The welcome's tick alone can be far behind after a scene load's
    /// hitch, and a pong that comes while the client's ticks still catch up on that hitch overstates the server's lead, which the
    /// own tick, never going back, would keep. So reports wait until the samples over at least <see cref="MotionTuning.SyncSpanTicks"/>
    /// local ticks agree within <see cref="MotionTuning.SyncToleranceTicks"/>, and the estimate then takes the lowest of them whole:
    /// an estimate too high stays in the own tick (it only slows down to lose it), one too low is caught up at once. If none agree
    /// within <see cref="MotionTuning.SyncTimeoutTicks"/> local ticks of the first pong, it takes the lowest of those kept and reports
    /// start anyway (<see cref="SyncTimedOut"/>).
    /// </summary>
    public void Pong(long pingSentLocalTick, long replyTick, long localTick)
    {
        Clock.Pong(pingSentLocalTick, replyTick, localTick);
        var roundTrip = localTick - pingSentLocalTick;
        if (roundTrip < 0 || replyTick < 0) return;
        Pongs++;
        if (_resyncPing == pingSentLocalTick) _resyncPing = null;
        if (Synced) return;
        _firstPong ??= localTick;
        var sample = new SyncSample(pingSentLocalTick, replyTick, localTick);
        _samples.Add(sample);
        _samples.RemoveAll(s => s.Local < localTick - 2 * _tuning.SyncSpanTicks);
        for (var i = _samples.Count - 2; i >= 0; i--)
        {
            if (Math.Abs(_samples[i].Offset - sample.Offset) > _tuning.SyncToleranceTicks) break;
            if (localTick - _samples[i].Local < _tuning.SyncSpanTicks) continue;
            Settle(_samples.GetRange(i, _samples.Count - i));
            return;
        }
        if (localTick - _firstPong.Value < _tuning.SyncTimeoutTicks) return;
        SyncTimedOut = true;
        Settle(_samples);
    }

    private void Settle(List<SyncSample> agreeing)
    {
        var best = agreeing.OrderBy(s => s.Offset).ThenByDescending(s => s.Local).First();
        Synced = true;
        Clock.Settle(best.PingSent, best.Reply, best.Local);
        _samples.Clear();
    }

    /// <summary>A ping's sample: sent and answered on these ticks, back on <see cref="Local"/>; the server's tick less the local one it shows.</summary>
    private readonly record struct SyncSample(long PingSent, long Reply, long Local)
    {
        public long RoundTrip => Local - PingSent;
        public double Offset => Reply + RoundTrip / 2.0 - Local;
    }

    private readonly List<SyncSample> _samples = [];
    private long? _firstPong;

    /// <summary>Reports started because no samples agreed within <see cref="MotionTuning.SyncTimeoutTicks"/> of the first pong.</summary>
    public bool SyncTimedOut { get; private set; }

    /// <summary>Pongs taken so far.</summary>
    public int Pongs { get; private set; }

    /// <summary>The samples over <see cref="MotionTuning.SyncSpanTicks"/> agreed on the server's tick: reports may go.</summary>
    public bool Synced { get; private set; }

    /// <summary>A report was built.</summary>
    public bool Started => _sequence > 0;

    /// <summary>
    /// Whether a report goes this tick: once <see cref="Synced"/>, and the first only while no dodge, attack or skill runs
    /// (<paramref name="timedAction"/>), since the server judges an action from its start and one begun before the reports has none.
    /// </summary>
    public bool ReportDue(bool timedAction) => Synced && (Started || !timedAction);

    /// <summary>The last forced state applied, which every report names.</summary>
    public uint AppliedForcedId { get; private set; }

    /// <summary>Forced states applied so far (a re-send of the one applied doesn't count).</summary>
    public int ForcedApplied { get; private set; }

    /// <summary>The own tick of the first report built after the last forced state applied (0 before any), which every report names.</summary>
    public long AppliedTick { get; private set; }

    private bool _appliedUnstamped;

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
        if (_appliedUnstamped)
        {
            AppliedTick = own;
            _appliedUnstamped = false;
        }
        var stamped = frame with { Tick = own };
        if (_frames.Count > 0 && _frames[^1].Tick == own)
            stamped = stamped with { Presses = new ValueList<ReportedPress>(_frames[^1].Presses.Concat(frame.Presses).Take(ReportedInput.MaxPresses)) };
        if (_frames.Count > 0 && _frames[^1].Tick == own) _frames[^1] = stamped;
        else _frames.Add(stamped);
        while (_frames.Count > _tuning.RedundantInputFrames) _frames.RemoveAt(0);
        _lastOwn = own;
        foreach (var (kind, id) in started)
        {
            _starts.Add(new ReportedStart(own, kind, kind == StartKind.Dodge ? "" : id));
            if (kind == StartKind.Dodge) _lastDodge = own;
            else _lastAction = (own, id);
        }
        _starts.RemoveAll(s => s.OwnTick < _frames[0].Tick);
        while (_starts.Count > PlayerReportMessage.MaxStarts) _starts.RemoveAt(0);
        var view = viewTick is { } v ? (long)Math.Floor(v) : own - Math.Max(interpolationDelayTicks, 0);
        return new PlayerReportMessage(++_sequence, own, Math.Clamp(view, 0, own), AppliedForcedId, pose, motor, flags,
            new ValueList<ReportedInput>(_frames.ToArray()), new ValueList<ReportedStart>(_starts.ToArray()), AppliedTick);
    }

    private long? _lastPing;

    /// <summary>
    /// Whether a ping is due on local tick <paramref name="localTick"/> (the first at once, then every
    /// <see cref="MotionTuning.SyncPingIntervalTicks"/> until <see cref="Synced"/>, every <see cref="MotionTuning.PingIntervalTicks"/>
    /// after); true marks it sent.
    /// </summary>
    public bool PingDue(long localTick)
    {
        var interval = Synced ? _tuning.PingIntervalTicks : _tuning.SyncPingIntervalTicks;
        if (_lastPing is { } last && localTick - last < interval) return false;
        _lastPing = localTick;
        return true;
    }

    /// <summary>
    /// The oldest render tick whose reports the server takes unclamped, with a tick to spare, given the newest snapshot's server tick:
    /// a report reaches the server about a round trip after that snapshot left it, and a view tick older than the view-lag cap then
    /// is clamped. Null before the reports start or the first snapshot.
    /// </summary>
    public double? ViewFloor(long? newestSnapshotTick) =>
        Started && newestSnapshotTick is { } newest ? newest + Math.Ceiling(Clock.RoundTripTicks) - _tuning.ViewLagCapTicks + 1 : null;

    private long? _resyncPing;

    /// <summary>Resync pings sent so far (<see cref="ResyncDue"/>).</summary>
    public int Resyncs { get; private set; }

    /// <summary>
    /// Whether a resync goes on local tick <paramref name="localTick"/>: once reports started, on a tick that came at a steady pace
    /// (<paramref name="steady"/>: no more than <see cref="MotionTuning.OwnTickToleranceTicks"/> missed ticks can still be caught up
    /// back to back after it), when the last report's own tick is further than that tolerance behind <paramref name="newestSnapshotTick"/>
    /// (the server tick of the newest snapshot), which an honest own tick never is: the client lost local ticks (a frame stall past the
    /// engine's catch-up, a client that can't keep real time). The estimate then catches up at once to the snapshot's tick plus half
    /// the round trip (the server sent it at least a one-way delay ago, so this never overshoots), the own tick follows on its next step
    /// outside a timed action, and a ping goes (true) so the next pong corrects the rest. One at a time: none until its pong, or
    /// <see cref="MotionTuning.PingIntervalTicks"/> when it is lost. It counts as the regular ping too.
    /// </summary>
    public bool ResyncDue(long localTick, long? newestSnapshotTick, bool steady)
    {
        if (!steady || !Started || _lastOwn is not { } own || newestSnapshotTick is not { } newest) return false;
        if (_resyncPing is { } sent && localTick - sent < _tuning.PingIntervalTicks) return false;
        if (own >= newest - _tuning.OwnTickToleranceTicks) return false;
        Clock.CatchUpTo(newest + Math.Floor(Clock.RoundTripTicks / 2), localTick);
        _resyncPing = localTick;
        _lastPing = localTick;
        Resyncs++;
        return true;
    }

    private long? _lastOwn;
    private long? _lastDodge;
    private (long Tick, string Id)? _lastAction;

    /// <summary>
    /// After a forced state: the own ticks from the last report's until a dodge start, and until an attack or skill start, is outside the
    /// spacing the server carries over a limit break (<see cref="DungeonMotion"/> refuses a start inside it, with no i-frames or hits),
    /// counted from this client's newest starts, taken back or not (the server's spacing is never newer). 0 when none holds.
    /// </summary>
    /// <param name="actions">The attack and skill frame data by id, as the server's lookup has it (<see cref="ActionTimings"/>).</param>
    public StartHold CarriedHold(DodgeTuning dodge, Func<string, ActionTiming?> actions)
    {
        if (_lastOwn is not { } now) return default;
        var dodgeLeft = _lastDodge is { } d ? d + dodge.Sanitized(out _).TotalTicks - _tuning.DodgeSlackTicks - now : 0;
        var actionLeft = _lastAction is { } a
            ? a.Tick + (actions(a.Id)?.SpacingTicks ?? _tuning.MinAttackSpacingTicks) - _tuning.AttackSlackTicks - now
            : 0;
        return new StartHold((int)Math.Clamp(dodgeLeft, 0, int.MaxValue), (int)Math.Clamp(actionLeft, 0, int.MaxValue));
    }

    /// <summary>A forced state arrived; true when it is new and the player must be moved to its pose (a re-send of the one applied isn't).</summary>
    public bool Apply(ForcedStateMessage forced)
    {
        if (forced.Id <= AppliedForcedId) return false;
        AppliedForcedId = forced.Id;
        ForcedApplied++;
        _appliedUnstamped = true;
        _starts.RemoveAll(s => s.OwnTick >= forced.CancelFromTick);
        return true;
    }
}

/// <summary>Own ticks a client holds back its dodge starts and its attack and skill starts after a forced state (<see cref="ReportBuilder.CarriedHold"/>).</summary>
public readonly record struct StartHold(int DodgeTicks, int ActionTicks);
