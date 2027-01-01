using Ashgate.Online.Protocol;

namespace Ashgate.Online.Motion;

/// <summary>How a report's applied forced-state id compares with the latest one sent to its player.</summary>
public enum AppliedIdCheck
{
    /// <summary>The latest id, already acknowledged (or none sent and the report names 0).</summary>
    Current,

    /// <summary>The first report naming the latest id while it is unacknowledged: it acknowledges it.</summary>
    Acknowledges,

    /// <summary>Below the latest id: sent before its client applied the move, so it is ignored whole.</summary>
    Stale,

    /// <summary>Above the latest id sent: no client can have applied it, so the packet is refused.</summary>
    Refused,
}

/// <summary>What a request stamped with an own tick gets while a forced state is around.</summary>
public enum RequestGate
{
    Accept,

    /// <summary>Wait for the acknowledgement (or the acknowledgement limit), then ask again.</summary>
    Hold,

    Refuse,
}

/// <summary>What a forced state needs on a server tick.</summary>
public enum ForcedStep
{
    None,

    /// <summary>Unacknowledged past the limit: sent again with the same id and pose.</summary>
    Resend,

    /// <summary>Unacknowledged after the re-send cap: drop the player as a dead connection (once; its ids stay for its reconnect).</summary>
    Drop,
}

/// <summary>
/// One player's forced-state ids for a run (plan M8.6b, "Forced-state ids"). Each forced state gets the next id; a report names
/// the last id its client applied. While the latest is unacknowledged its re-send comes every <see cref="MotionTuning.ForcedAckLimitTicks"/>
/// (same id and pose), at most <see cref="MotionTuning.ForcedResendCap"/> times, then the player is dropped. A newer forced state
/// replaces an unacknowledged one: only the higher id needs acknowledging, it cancels from the earlier cancel tick when that is
/// earlier, and the drop still comes that long after the first unacknowledged one went out, or after the newest unacknowledged one
/// a report names as applied. The acknowledging own tick is the own
/// tick on which the client applied the latest id (the first report naming it says so), else that report's own tick, never later
/// than that report's and never earlier than the send tick plus <see cref="MotionTuning.MinOneWayDelayTicks"/>. Actions stamped from
/// the cancel tick up to that own tick are refused, for every forced state whose window a clamped tick can still reach.
/// </summary>
public sealed class ForcedStates
{
    private const int KeptWindows = 16;
    private readonly MotionTuning _tuning;
    private readonly List<(long From, long Until)> _windows = [];
    private readonly List<(uint Id, long SentTick)> _unacknowledged = [];
    private long _forcedTick;
    private long _pendingSince;
    private long _lastSentTick;

    public ForcedStates(MotionTuning tuning) => _tuning = tuning.Sanitized(out _);

    /// <summary>The latest id sent (0 before the first).</summary>
    public uint LatestId { get; private set; }

    /// <summary>The latest forced state sent, or null.</summary>
    public ForcedStateMessage? Latest { get; private set; }

    /// <summary>The latest forced state has not been acknowledged yet.</summary>
    public bool Pending { get; private set; }

    /// <summary>The acknowledging own tick of the latest forced state (null while pending or before the first).</summary>
    public long? AcknowledgedTick { get; private set; }

    /// <summary>Re-sends of the latest forced state so far.</summary>
    public int Resends { get; private set; }

    /// <summary>The player was dropped for an unacknowledged forced state; nothing more is due until it joins again (a newer one sent meanwhile doesn't undo it).</summary>
    public bool Dropped { get; private set; }

    /// <summary>
    /// A new forced state to <paramref name="pose"/> sent on <paramref name="serverTick"/>, cancelling the client's actions of the
    /// last <paramref name="roundTripTicks"/> (at most the view-lag cap), or from <paramref name="cancelFrom"/> when that is earlier
    /// (never before the cap). With <paramref name="reaction"/> (the hit reaction the player is in) it cancels from exactly the
    /// reaction's tick (or <paramref name="cancelFrom"/>), clamped to the cap and the send tick: what the player did before the hit stands.
    /// </summary>
    public ForcedStateMessage Force(PresencePose pose, long serverTick, int roundTripTicks, long? cancelFrom = null, ReactionState? reaction = null)
    {
        LatestId++;
        var window = Math.Clamp(roundTripTicks, 0, _tuning.ViewLagCapTicks);
        var cancel = serverTick - window;
        if (reaction is { } hit) cancel = Math.Clamp(cancelFrom ?? hit.FromTick, serverTick - _tuning.ViewLagCapTicks, serverTick);
        else if (cancelFrom is { } from) cancel = Math.Clamp(from, serverTick - _tuning.ViewLagCapTicks, cancel);
        // An unacknowledged earlier one's window is still in force: its client may never apply it, only this one.
        if (Pending && Latest is { } earlier) cancel = Math.Min(cancel, earlier.CancelFromTick);
        else
        {
            _pendingSince = serverTick;
            Resends = 0;
            _unacknowledged.Clear();
        }
        Latest = new ForcedStateMessage(LatestId, Math.Max(serverTick, 0), Math.Clamp(cancel, 0, Math.Max(serverTick, 0)), pose, reaction);
        Pending = true;
        AcknowledgedTick = null;
        _forcedTick = _lastSentTick = serverTick;
        _unacknowledged.Add((LatestId, serverTick));
        // A clamped tick is never older than the view-lag cap, so a window ending before that can refuse nothing more.
        _windows.RemoveAll(w => w.Until < serverTick - _tuning.ViewLagCapTicks);
        while (_windows.Count >= KeptWindows) _windows.RemoveAt(0);
        return Latest;
    }

    public AppliedIdCheck Check(uint appliedId) =>
        appliedId > LatestId ? AppliedIdCheck.Refused
        : appliedId < LatestId ? AppliedIdCheck.Stale
        : Pending ? AppliedIdCheck.Acknowledges
        : AppliedIdCheck.Current;

    /// <summary>
    /// The first report naming the latest id arrived, stamped <paramref name="ownTick"/>; <paramref name="appliedTick"/> is the own tick on
    /// which its client applied the id, when the report says (an earlier report naming it may have been lost).
    /// </summary>
    public void Acknowledge(long ownTick, long? appliedTick = null)
    {
        if (!Pending || Latest is null) return;
        var applied = appliedTick is { } at ? Math.Min(at, ownTick) : ownTick;
        AcknowledgedTick = Math.Max(applied, Latest.ServerTick + _tuning.MinOneWayDelayTicks);
        Pending = false;
        _unacknowledged.Clear();
        _windows.Add((Latest.CancelFromTick, AcknowledgedTick.Value));
    }

    /// <summary>
    /// A report named <paramref name="appliedId"/>, an unacknowledged id below the latest: its client is alive and applying, so the
    /// drop and the re-send cap count again from that forced state's send (a client applying nothing is still dropped on time).
    /// </summary>
    public void AppliedEarlier(uint appliedId)
    {
        if (!Pending) return;
        var at = _unacknowledged.FindIndex(u => u.Id == appliedId);
        if (at < 0) return;
        _pendingSince = Math.Max(_pendingSince, _unacknowledged[at].SentTick);
        Resends = 0;
        _unacknowledged.RemoveRange(0, at + 1);
    }

    /// <summary>
    /// A fresh client process joined on <paramref name="serverTick"/>: its welcome carries <see cref="LatestId"/> and the pose, so it
    /// starts acknowledged, and actions stamped before the join inside the cancel window stay refused.
    /// </summary>
    public uint Welcomed(long serverTick)
    {
        if (Pending) Acknowledge(serverTick);
        Dropped = false;
        return LatestId;
    }

    /// <summary>The re-send or drop due on <paramref name="serverTick"/>, if any.</summary>
    public ForcedStep Step(long serverTick)
    {
        if (!Pending || Dropped) return ForcedStep.None;
        // Timed from the first unacknowledged send (or the newest one a report names): newer forced states alone don't put it off.
        var dropAfter = (long)(_tuning.ForcedResendCap + 1) * _tuning.ForcedAckLimitTicks;
        if (serverTick - _pendingSince >= dropAfter || (Resends >= _tuning.ForcedResendCap && serverTick - _lastSentTick >= _tuning.ForcedAckLimitTicks))
        {
            Dropped = true;
            return ForcedStep.Drop;
        }
        if (serverTick - _lastSentTick < _tuning.ForcedAckLimitTicks) return ForcedStep.None;
        _lastSentTick = serverTick;
        Resends++;
        return ForcedStep.Resend;
    }

    /// <summary>
    /// A request (a claim, a pick-up, an interaction) stamped with own tick <paramref name="ownTick"/>, seen on <paramref name="serverTick"/>:
    /// one inside an acknowledged forced state's window (from its cancel tick to its acknowledging own tick) is refused; one from the
    /// latest's cancel tick on is held while it is unacknowledged (refused once the acknowledgement limit after its send has passed),
    /// so an interaction in that window is never judged at a pose the client is taking back; anything else is accepted. A request
    /// stamped before the cancel tick stands, as the client's actions from then do (<see cref="ForcedStateMessage"/>).
    /// </summary>
    public RequestGate Judge(long ownTick, long serverTick)
    {
        if (Latest is null) return RequestGate.Accept;
        if (Refuses(ownTick)) return RequestGate.Refuse;
        if (Pending && ownTick >= Latest.CancelFromTick)
            return serverTick - _forcedTick >= _tuning.ForcedAckLimitTicks ? RequestGate.Refuse : RequestGate.Hold;
        return RequestGate.Accept;
    }

    /// <summary>
    /// An action (a press, a start) carried by an accepted report and stamped <paramref name="ownTick"/> is refused: stamped inside an
    /// acknowledged forced state's window, from its cancel tick to its acknowledging own tick.
    /// </summary>
    public bool Refuses(long ownTick)
    {
        foreach (var (from, until) in _windows)
            if (ownTick >= from && ownTick < until) return true;
        return false;
    }

    /// <summary>Whether an acknowledged forced state's window overlaps own ticks <paramref name="from"/> to <paramref name="to"/> (both included).</summary>
    public bool Overlaps(long from, long to)
    {
        foreach (var w in _windows)
            if (w.From <= to && from < w.Until) return true;
        return false;
    }
}
