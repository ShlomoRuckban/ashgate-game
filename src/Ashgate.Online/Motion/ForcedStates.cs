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
/// replaces an unacknowledged one: only the higher id needs acknowledging. The acknowledging own tick is the own tick of the
/// first report naming the latest id, never earlier than its send tick plus <see cref="MotionTuning.MinOneWayDelayTicks"/>.
/// Actions stamped from the cancel tick up to that own tick are refused.
/// </summary>
public sealed class ForcedStates
{
    private readonly MotionTuning _tuning;
    private long _firstSentTick;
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

    /// <summary>The player was dropped for the latest forced state; nothing more is due until it joins again or a new one is sent.</summary>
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
        Latest = new ForcedStateMessage(LatestId, Math.Max(serverTick, 0), Math.Clamp(cancel, 0, Math.Max(serverTick, 0)), pose, reaction);
        Pending = true;
        AcknowledgedTick = null;
        Resends = 0;
        Dropped = false;
        _firstSentTick = _lastSentTick = serverTick;
        return Latest;
    }

    public AppliedIdCheck Check(uint appliedId) =>
        appliedId > LatestId ? AppliedIdCheck.Refused
        : appliedId < LatestId ? AppliedIdCheck.Stale
        : Pending ? AppliedIdCheck.Acknowledges
        : AppliedIdCheck.Current;

    /// <summary>The first report naming the latest id arrived, stamped <paramref name="ownTick"/>.</summary>
    public void Acknowledge(long ownTick)
    {
        if (!Pending || Latest is null) return;
        AcknowledgedTick = Math.Max(ownTick, Latest.ServerTick + _tuning.MinOneWayDelayTicks);
        Pending = false;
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
        if (!Pending || Dropped || serverTick - _lastSentTick < _tuning.ForcedAckLimitTicks) return ForcedStep.None;
        _lastSentTick = serverTick;
        if (Resends >= _tuning.ForcedResendCap)
        {
            Dropped = true;
            return ForcedStep.Drop;
        }
        Resends++;
        return ForcedStep.Resend;
    }

    /// <summary>
    /// A request (a claim, a pick-up, an interaction) stamped with own tick <paramref name="ownTick"/>, seen on <paramref name="serverTick"/>:
    /// one from before the cancel tick is accepted; one inside the window is held while the forced state is unacknowledged (refused
    /// once the acknowledgement limit has passed) and refused after the acknowledgement when stamped before it.
    /// </summary>
    public RequestGate Judge(long ownTick, long serverTick)
    {
        if (Latest is null || ownTick < Latest.CancelFromTick) return RequestGate.Accept;
        if (Pending) return serverTick - _firstSentTick >= _tuning.ForcedAckLimitTicks ? RequestGate.Refuse : RequestGate.Hold;
        return ownTick < AcknowledgedTick ? RequestGate.Refuse : RequestGate.Accept;
    }

    /// <summary>
    /// An action (a press, a start) carried by an accepted report and stamped <paramref name="ownTick"/> is refused: stamped inside the
    /// cancel window, before the acknowledging own tick.
    /// </summary>
    public bool Refuses(long ownTick) =>
        Latest is not null && !Pending && ownTick >= Latest.CancelFromTick && ownTick < AcknowledgedTick;
}
