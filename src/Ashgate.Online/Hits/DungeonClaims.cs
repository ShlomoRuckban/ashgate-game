using Ashgate.Combat.Damage;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Hits;

/// <summary>An activation the server opened for a taken start: pass it to <c>HitResolver.BeginActivation</c> under the player's id.</summary>
public readonly record struct OpenedActivation(long PlayerId, long ActivationId, string AttackId, long StartTick, int Hit);

/// <summary>An activation whose claims are all decided: pass it to <c>HitResolver.EndActivation</c> after this step's resolve.</summary>
public readonly record struct EndedActivation(long PlayerId, long ActivationId);

/// <summary>One dropped claim, for its attacker (<see cref="ClaimsRefusedMessage"/>).</summary>
public readonly record struct ClaimDrop(long PlayerId, RefusedClaim Claim);

/// <summary>
/// A claim on one target that passed every check, ready for the resolver: the attacker, the server's activation, the start and hit
/// the client named, the attack, the target, its own and view ticks as read on the activation's timeline, the posture the client saw and the server's
/// posture at the view tick, and the attacker's accepted report it was judged against.
/// </summary>
public sealed record ReadyClaim(
    long PlayerId,
    long ActivationId,
    long StartTick,
    int Hit,
    string AttackId,
    EnemyRef Target,
    long OwnTick,
    long ViewTick,
    TargetPosture SeenPosture,
    TargetPosture PostureAtView,
    HistoryEntry AttackerAt)
{
    /// <summary>
    /// The target's state the claim is resolved with: the server's current state (HP, guard, resistances) with the posture it had at
    /// the view tick, except that death is final.
    /// </summary>
    public TargetSnapshot StateFor(TargetSnapshot current) =>
        current.Posture == TargetPosture.Dead ? current : current with { Posture = PostureAtView };

    /// <summary>
    /// The resolver's claim: ticked at the view tick (claims resolve in view-tick order), and seeing the state it is resolved with,
    /// since online claims count their mismatch apart from solo's (<see cref="DungeonClaims.StateMismatches"/>).
    /// </summary>
    public HitClaim ToHitClaim(ulong targetId, TargetSnapshot current) =>
        new((ulong)PlayerId, targetId, AttackId, ActivationId, ViewTick, StateFor(current));

    /// <summary>The event for every client.</summary>
    public HitEventEntry ToEntry(in HitEvent hit) =>
        new(PlayerId, StartTick, Hit, Target.Room, Target.EnemyId, AttackId, hit.Tick, Math.Max(hit.Damage, 0), hit.Outcome, hit.Kind,
            Math.Clamp(hit.Reaction.HitStopTicks, 0, HitReaction.MaxHitStopTicks),
            (hit.StopsAttacker ? HitEventFlags.StopsAttacker : 0) | (hit.SuperArmored ? HitEventFlags.SuperArmored : 0)
            | (hit.TargetHadNoHp ? HitEventFlags.TargetHadNoHp : 0));

    /// <summary>The claim dropped after the checks (the resolver passed over it), for its attacker.</summary>
    public ClaimDrop Refused(ClaimVerdict verdict) => new(PlayerId, new RefusedClaim(StartTick, Hit, Target.Room, Target.EnemyId, verdict));
}

/// <summary>A server tick's claim work: the claims to resolve (in view-tick order), the claims dropped, and the activations to end after the resolve.</summary>
public sealed record ClaimStep(IReadOnlyList<ReadyClaim> Ready, IReadOnlyList<ClaimDrop> Dropped, IReadOnlyList<EndedActivation> Ended);

/// <summary>
/// The dungeon server's activations and claims for players' hits on enemies (plan M8.6d, ADR 0004), engine-free.
/// <para>
/// <b>Activations.</b> Only a start <see cref="DungeonMotion"/> took opens any (<see cref="Reported"/>): an attack's or skill's hits,
/// each one activation, from the server's own data for that player (a client never names an attack's numbers). The client names an
/// activation by its start's own tick as it sent it and the hit's index, so starts a stall bunched onto one clamped tick keep
/// apart; their spacing was judged by <see cref="DungeonMotion"/> and isn't judged again, and their activations may be open together.
/// An activation closes when its owner reports it closed (<see cref="Close"/>, after its claims on the same ordered channel), or at
/// its cap: its start's clamped tick plus its window, the hold and <see cref="HitTuning.ResendAllowanceTicks"/>, in server ticks. A
/// forced state closes every activation whose start's clamped tick is at or after its cancel tick (the client takes those starts back),
/// and drops their waiting claims; the player's older activations end at its cancel tick, as does one opened later for a start from
/// before it; a leave or a fresh join closes all of the player's. A closed activation ends (for the resolver) once no claim accepted
/// before the close is still waiting.
/// </para>
/// <para>
/// <b>Claims.</b> A claim names an open activation and its attack, and its own tick as sent lies within the activation's window (its
/// start's tick as sent plus the length, the hit-stop allowance and <see cref="HitTuning.WindowSlackTicks"/>). Starts ride on unreliable
/// reports and claims on a reliable channel, so a claim naming a start at or after the player's newest judged report waits for it, within the
/// hold. The claim's own tick is read on its activation's timeline (from the start's clamped tick, at most the window on and never after
/// the server's tick), not against its arrival, so a claim re-sent late is judged where it happened; its view tick is kept to at most the
/// view-lag cap before that own tick. It then waits, at most the hold (<see cref="MotionTuning.ViewLagCapTicks"/> server ticks from its
/// arrival), for the forced-state gate to let it through (<see cref="ForcedStates.Judge"/>) and for the attacker's accepted report at or
/// after its own tick (<see cref="ReportHistory.At"/>: a lost report reads the nearest later one, never an older pose). A claim stamped
/// at or after the cancel tick of a forced state that came after its start is dropped, also once the forced state is acknowledged. A
/// claim whose own or view tick the attacker's or the target's history no longer keeps is dropped as
/// <see cref="ClaimVerdict.PastHistory"/> rather than read from a wrong entry (<see cref="HistoryProblem"/> says when the histories
/// are shorter than the claims on the longest action need). A claim made after
/// the player's next taken start (a dodge, an attack, a skill; by the starts' ticks as sent, or on the server's clock for a start stamped ahead) is dropped, since that start ended the swing,
/// unless the action's data keeps its hits (<see cref="ActionHits.OutlivesLaterStarts"/>); hit-stop is no start. Its target must have
/// existed at its view tick (<see cref="TargetHistory"/>) and stood within the action's reach of the attacker's pose. A claim whose
/// seen posture differs from the server's at its view tick counts as a state mismatch and is resolved with the server's. Every drop is
/// counted by verdict; a drop other than <see cref="ClaimVerdict.Cancelled"/> is also logged, one line per
/// <see cref="HitTuning.LogIntervalTicks"/> with a count of the rest.
/// </para>
/// Cost per step: one pass over the waiting claims and the activations (estimate, unmeasured; at most
/// <see cref="HitTuning.MaxWaitingClaims"/> claims per player).
/// </summary>
public sealed class DungeonClaims
{
    private enum Phase
    {
        Open,

        /// <summary>No new claim; ends once its waiting claims are decided.</summary>
        Closed,

        /// <summary>Its start was taken back: no new claim, its waiting ones dropped.</summary>
        Cancelled,
    }

    private sealed class Activation(long playerId, long id, string attackId, long startTick, int hit, long startAt, int windowTicks, long capTick,
        float reach, bool outlivesLaterStarts)
    {
        public long PlayerId { get; } = playerId;
        public long Id { get; } = id;
        public string AttackId { get; } = attackId;
        public long StartTick { get; } = startTick;
        public int Hit { get; } = hit;

        /// <summary>The start's clamped tick, which a forced state's cancel tick is compared with, and its claims' timeline starts from.</summary>
        public long StartAt { get; } = startAt;

        /// <summary>Own ticks after its start a claim may carry (the data's length, the hit-stop allowance and the slack).</summary>
        public int WindowTicks { get; } = windowTicks;

        /// <summary>The last own tick (as sent) a claim may carry.</summary>
        public long WindowEnd => StartTick + WindowTicks;

        /// <summary>The server tick it closes on unless its owner closed it first; once ended, it is forgotten after this tick.</summary>
        public long CapTick { get; } = capTick;
        public float Reach { get; } = reach;
        public bool OutlivesLaterStarts { get; } = outlivesLaterStarts;
        public Phase Phase { get; set; }
        public int Waiting { get; set; }
        public bool EndSent { get; set; }

        /// <summary>The cancel tick of a forced state that ended its swing (the start came before it): no claim from then on counts.</summary>
        public long? EndedAt { get; set; }

        /// <summary>The own tick an enemy's hit put its player in a reaction (or killed it), the start came before it: no claim from then on counts.</summary>
        public long? StunnedAt { get; set; }
    }

    /// <summary>A claim on one target: unbound while it waits for its start's activation, then on that activation's timeline.</summary>
    private sealed class Waiting(long playerId, HitClaimMessage claim, ClaimTarget target, long arrivalTick)
    {
        public long PlayerId { get; } = playerId;
        public HitClaimMessage Claim { get; } = claim;
        public ClaimTarget Target { get; } = target;
        public long ArrivalTick { get; } = arrivalTick;
        public Activation? Activation { get; set; }
        public long OwnTick { get; set; }
        public long ViewTick { get; set; }
    }

    /// <summary>
    /// A player's taken starts by their ticks as sent and as clamped (the newest few), and the newest report tick (as sent) whose starts
    /// were judged: no start before it is still on its way.
    /// </summary>
    private sealed class Starts
    {
        public const int Kept = 32;
        public List<(long Sent, long Clamped)> Taken { get; } = [];
        public long? Judged { get; set; }
    }

    private readonly HitTuning _tuning;
    private readonly DungeonMotion _motion;
    private readonly Func<long, long, long, bool>? _hitPending;
    private readonly TargetHistory _targets;
    private readonly Func<long, StartKind, string, ActionHits?> _actions;
    private readonly Action<string> _log;
    private readonly Dictionary<(long Player, long StartTick, int Hit), Activation> _activations = [];
    private readonly Dictionary<long, Starts> _starts = [];
    private readonly List<Waiting> _waiting = [];
    private readonly List<ClaimDrop> _dropped = [];
    private readonly Dictionary<ClaimVerdict, long> _drops = [];
    private readonly Dictionary<long, long> _dropsByPlayer = [];
    private readonly Dictionary<long, long> _mismatchesByPlayer = [];
    private readonly Dictionary<long, long> _openedByPlayer = [];
    private long _nextActivationId = 1;
    private long _dropsSinceLine;
    private long? _lastDropLine;

    /// <param name="actions">
    /// What a taken start of a player opens, from the server's own data and its record of that player; null for a start that opens
    /// nothing (an unknown id, or a skill the player can't use).
    /// </param>
    /// <param name="hitPending">Whether a held enemy hit on the player may come before its claim at (own tick, view tick)
    /// (<see cref="HeldHits.HitPendingBefore"/>): the claim waits for it. Null: none.</param>
    public DungeonClaims(HitTuning tuning, DungeonMotion motion, TargetHistory targets, Func<long, StartKind, string, ActionHits?> actions, Action<string> log,
        Func<long, long, long, bool>? hitPending = null)
    {
        _hitPending = hitPending;
        _tuning = tuning.Sanitized(out _);
        _motion = motion;
        _targets = targets;
        _actions = actions;
        _log = log;
    }

    public const string DropLine = "dropped a claim";

    public HitTuning Tuning => _tuning;

    /// <summary>
    /// Own ticks the attackers' report history must keep for claims on an action <paramref name="lengthTicks"/> long: a claim on its
    /// start counts until the cap (the window, the hold and the resend allowance after the start). The target history needs the
    /// view-lag cap more, since a view tick may lie that far before the own tick.
    /// </summary>
    public int ReportHistoryNeeded(int lengthTicks) =>
        Math.Max(lengthTicks, 0) + _tuning.HitStopAllowanceTicks + _tuning.WindowSlackTicks + _motion.Tuning.ViewLagCapTicks + _tuning.ResendAllowanceTicks;

    /// <summary>
    /// One line when a history is shorter than claims on the longest action (<paramref name="longestLengthTicks"/>) need, else null.
    /// Claims past a history are dropped as <see cref="ClaimVerdict.PastHistory"/>, so a short one drops late claims that should count.
    /// </summary>
    public string? HistoryProblem(int longestLengthTicks)
    {
        var report = ReportHistoryNeeded(longestLengthTicks);
        var target = report + _motion.Tuning.ViewLagCapTicks;
        if (_motion.Tuning.HistoryTicks >= report && _targets.CapacityTicks >= target) return null;
        return $"hit claims: the report history keeps {_motion.Tuning.HistoryTicks} ticks (needs {report}) and the target history " +
               $"{_targets.CapacityTicks} (needs {target}) for actions up to {longestLengthTicks} ticks long; later claims are dropped";
    }

    /// <summary>Activations open or closing (not yet ended or forgotten).</summary>
    public int ActivationCount => _activations.Values.Count(a => !a.EndSent);

    /// <summary>Activations of the player opened so far (taken starts only).</summary>
    public long OpenedOf(long playerId) => _openedByPlayer.GetValueOrDefault(playerId);

    public int WaitingCount => _waiting.Count;

    /// <summary>Taken attack or skill starts the data opened nothing for.</summary>
    public long UnknownStarts { get; private set; }

    /// <summary>Claims dropped with <paramref name="verdict"/>, all players (one per target).</summary>
    public long Dropped(ClaimVerdict verdict) => _drops.GetValueOrDefault(verdict);

    public long DroppedOf(long playerId) => _dropsByPlayer.GetValueOrDefault(playerId);

    /// <summary>Claims whose seen posture differed from the server's at their view tick (online's own count, apart from solo's).</summary>
    public long StateMismatches { get; private set; }

    public long StateMismatchesOf(long playerId) => _mismatchesByPlayer.GetValueOrDefault(playerId);

    /// <summary>
    /// After <see cref="DungeonMotion.Report"/>: a forced state it sent closes the activations it takes back; each taken start is
    /// remembered, and each taken attack or skill start opens its hits' activations. Returns the activations opened.
    /// </summary>
    public IReadOnlyList<OpenedActivation> Reported(long playerId, MotionResult result, long serverTick)
    {
        if (result.Forced is { } forced) Forced(playerId, forced);
        if (result.JudgedSentTick is not { } judged) return [];
        if (!_starts.TryGetValue(playerId, out var starts)) _starts[playerId] = starts = new Starts();
        starts.Judged = Math.Max(judged, starts.Judged ?? long.MinValue);
        if (result.Starts.Count == 0) return [];
        var opened = new List<OpenedActivation>();
        for (var i = 0; i < result.Starts.Count && i < result.SentStarts.Count; i++)
        {
            var sent = result.SentStarts[i].OwnTick;
            starts.Taken.Add((sent, result.Starts[i].OwnTick));
            if (starts.Taken.Count > Starts.Kept) starts.Taken.RemoveAt(0);
            Open(playerId, result.Starts[i], sent, opened);
        }
        return opened;
    }

    /// <summary>
    /// A forced state went to the player (a limit break, or the server moved it): its activations whose start's clamped tick is at or
    /// after <see cref="ForcedStateMessage.CancelFromTick"/> close, and their waiting claims are dropped. Its older activations end at
    /// the cancel tick (the client ends every running action): their claims from then on are dropped as
    /// <see cref="ClaimVerdict.ForcedWindow"/>, even after the acknowledgement.
    /// </summary>
    public void Forced(long playerId, ForcedStateMessage forced)
    {
        var cancel = forced.CancelFromTick;
        foreach (var a in _activations.Values)
        {
            if (a.PlayerId != playerId || a.Phase == Phase.Cancelled) continue;
            if (a.StartAt >= cancel) Cancel(a);
            else a.EndedAt = Math.Min(a.EndedAt ?? long.MaxValue, cancel);
        }
    }

    /// <summary>
    /// An enemy's hit put the player in a reaction, or killed it, from its own tick <paramref name="fromTick"/> (plan M8.6e: claims
    /// accepted from then on are rolled back): its activations whose start's clamped tick is at or after it close and their waiting
    /// claims are dropped; its older ones end there, so their claims from then on are dropped as <see cref="ClaimVerdict.Hitstun"/>.
    /// </summary>
    public void Stunned(long playerId, long fromTick)
    {
        foreach (var a in _activations.Values)
        {
            if (a.PlayerId != playerId || a.Phase == Phase.Cancelled) continue;
            if (a.StartAt >= fromTick) Cancel(a);
            else a.StunnedAt = Math.Min(a.StunnedAt ?? long.MaxValue, fromTick);
        }
    }

    /// <summary>
    /// The player left the run, dropped, or joined again with a fresh client: every activation of it closes, its waiting claims are
    /// dropped, and its starts are forgotten.
    /// </summary>
    public void Left(long playerId)
    {
        foreach (var a in _activations.Values)
            if (a.PlayerId == playerId && a.Phase != Phase.Cancelled) Cancel(a);
        for (var i = 0; i < _waiting.Count; i++)
        {
            var w = _waiting[i];
            if (w.PlayerId != playerId) continue;
            _waiting.RemoveAt(i--);
            Drop(w, ClaimVerdict.Cancelled, null);
        }
        _starts.Remove(playerId);
    }

    /// <summary>The owner closed an activation; false when it names none that is open.</summary>
    public bool Close(long playerId, ActivationClosedMessage closed)
    {
        if (!_activations.TryGetValue((playerId, closed.StartTick, closed.Hit), out var a) || a.Phase != Phase.Open) return false;
        a.Phase = Phase.Closed;
        return true;
    }

    /// <summary>
    /// A claim from the player arrived on <paramref name="serverTick"/>. Each target either waits for the checks at a later
    /// <see cref="Step"/> or is dropped now (returned in that step's drops). Returns how many targets wait.
    /// </summary>
    public int Submit(long playerId, HitClaimMessage claim, long serverTick)
    {
        var verdict = Precheck(playerId, claim, out var activation);
        // Its start may still be on its way: unreliable reports carry starts, and nothing orders them with the claims.
        if (verdict == ClaimVerdict.UnknownActivation && StartMayCome(playerId, claim.StartTick)) verdict = null;
        var queued = 0;
        foreach (var target in claim.Targets)
        {
            var w = new Waiting(playerId, claim, target, serverTick);
            if (verdict is { } v)
            {
                Drop(w, v, serverTick);
                continue;
            }
            if (_waiting.Count(x => x.PlayerId == playerId) >= _tuning.MaxWaitingClaims)
            {
                Drop(w, ClaimVerdict.TooMany, serverTick);
                continue;
            }
            if (activation is not null) Bind(w, activation, serverTick);
            _waiting.Add(w);
            queued++;
        }
        return queued;
    }

    /// <summary>
    /// Server tick <paramref name="serverTick"/>'s work: activations past their cap close; each waiting claim is checked once its start's
    /// activation, its attacker's report and the forced-state gate allow (or dropped once the hold ran out); closed activations with
    /// nothing waiting end. Run it after <c>HeldHits.Step</c> in the same server tick: the held-hit wait reads the hits still held.
    /// </summary>
    public ClaimStep Step(long serverTick)
    {
        foreach (var a in _activations.Values)
            if (a.Phase == Phase.Open && serverTick >= a.CapTick) a.Phase = Phase.Closed;

        var ready = new List<ReadyClaim>();
        var hold = _motion.Tuning.ViewLagCapTicks;
        for (var i = 0; i < _waiting.Count; i++)
        {
            var w = _waiting[i];
            var player = w.PlayerId;
            var expired = serverTick - w.ArrivalTick >= hold;
            ClaimVerdict? verdict = null;
            HistoryEntry? pose = null;
            if (w.Activation is null)
            {
                verdict = Precheck(player, w.Claim, out var found);
                if (verdict == ClaimVerdict.UnknownActivation && StartMayCome(player, w.Claim.StartTick) && !expired) continue;
                if (verdict is null) Bind(w, found!, serverTick);
            }
            if (verdict is null)
            {
                var gate = _motion.ForcedOf(player)?.Judge(w.OwnTick, serverTick) ?? RequestGate.Refuse;
                if (gate == RequestGate.Refuse) verdict = ClaimVerdict.ForcedWindow;
                else if (gate == RequestGate.Hold) verdict = expired ? ClaimVerdict.ForcedWindow : null;
                else if (w.Activation!.EndedAt is { } endedAt && w.OwnTick >= endedAt) verdict = ClaimVerdict.ForcedWindow;
                else if (w.Activation.StunnedAt is { } stunnedAt && w.OwnTick >= stunnedAt) verdict = ClaimVerdict.Hitstun;
                else if (_hitPending?.Invoke(player, w.Claim.OwnTick, w.Claim.ViewTick) == true) continue;
                else if (_motion.HistoryOf(player) is { ForgottenThrough: { } forgotten } && w.OwnTick <= forgotten) verdict = ClaimVerdict.PastHistory;
                else if ((pose = _motion.HistoryOf(player)?.At(w.OwnTick)) is null) verdict = expired ? ClaimVerdict.NoPose : null;
                if (verdict is null && pose is null) continue;
            }

            _waiting.RemoveAt(i--);
            if (w.Activation is { } bound) bound.Waiting--;
            if (verdict is { } v)
            {
                Drop(w, v, serverTick);
                continue;
            }
            var a = w.Activation!;
            if (!a.OutlivesLaterStarts && Superseded(player, a, w))
            {
                Drop(w, ClaimVerdict.Superseded, serverTick);
                continue;
            }
            var enemy = new EnemyRef(w.Target.Room, w.Target.EnemyId);
            if (_targets.Forgot(enemy, w.ViewTick))
            {
                Drop(w, ClaimVerdict.PastHistory, serverTick);
                continue;
            }
            if (_targets.At(enemy, w.ViewTick) is not { } target)
            {
                Drop(w, ClaimVerdict.UnknownTarget, serverTick);
                continue;
            }
            var at = pose!.Value;
            var dx = target.X - at.Pose.X;
            var dy = target.Y - at.Pose.Y;
            var dz = target.Z - at.Pose.Z;
            if (MathF.Sqrt(dx * dx + dy * dy + dz * dz) > a.Reach + _tuning.ReachSlack)
            {
                Drop(w, ClaimVerdict.OutOfReach, serverTick);
                continue;
            }
            if (target.Posture != w.Target.SeenPosture)
            {
                StateMismatches++;
                _mismatchesByPlayer[player] = _mismatchesByPlayer.GetValueOrDefault(player) + 1;
            }
            ready.Add(new ReadyClaim(player, a.Id, a.StartTick, a.Hit, a.AttackId, enemy, w.OwnTick, w.ViewTick, w.Target.SeenPosture, target.Posture, at));
        }
        ready.Sort(static (x, y) =>
        {
            var c = x.ViewTick.CompareTo(y.ViewTick);
            if (c == 0) c = x.PlayerId.CompareTo(y.PlayerId);
            if (c == 0) c = x.Target.Room.CompareTo(y.Target.Room);
            if (c == 0) c = x.Target.EnemyId.CompareTo(y.Target.EnemyId);
            if (c == 0) c = x.StartTick.CompareTo(y.StartTick);
            if (c == 0) c = x.Hit.CompareTo(y.Hit);
            return c;
        });

        var ended = new List<EndedActivation>();
        List<(long, long, int)>? forget = null;
        foreach (var (key, a) in _activations)
        {
            if (a.Phase != Phase.Open && a.Waiting == 0 && !a.EndSent)
            {
                a.EndSent = true;
                ended.Add(new EndedActivation(a.PlayerId, a.Id));
            }
            // Kept past its end through its cap, so a late claim reads Closed rather than unknown.
            if (a.EndSent && serverTick > a.CapTick) (forget ??= []).Add(key);
        }
        if (forget is not null) foreach (var key in forget) _activations.Remove(key);

        var dropped = _dropped.ToList();
        _dropped.Clear();
        return new ClaimStep(ready, dropped, ended);
    }

    private void Open(long playerId, ReportedStart taken, long sentTick, List<OpenedActivation> opened)
    {
        if (taken.Kind == StartKind.Dodge) return;
        if (_actions(playerId, taken.Kind, taken.ActionId) is not { } hits || hits.AttackIds is not { Count: > 0 } ids)
        {
            UnknownStarts++;
            return;
        }
        // Data from outside: a missing or bad length is none, a missing or bad reach the default.
        var length = Math.Max(hits.LengthTicks, 0);
        var reach = hits.Reach is { } r && float.IsFinite(r) && r > 0 ? r : _tuning.DefaultReach;
        var window = length + _tuning.HitStopAllowanceTicks + _tuning.WindowSlackTicks;
        var cap = taken.OwnTick + window + _motion.Tuning.ViewLagCapTicks + _tuning.ResendAllowanceTicks;
        for (var hit = 0; hit < ids.Count && hit < HitWire.MaxHits; hit++)
        {
            if (string.IsNullOrEmpty(ids[hit]) || _activations.ContainsKey((playerId, sentTick, hit))) continue;
            var a = new Activation(playerId, _nextActivationId++, ids[hit], sentTick, hit, taken.OwnTick, window, cap, reach, hits.OutlivesLaterStarts);
            // A start from before a forced state's cancel tick first seen after it (held back until the acknowledgement) ends there too.
            if (_motion.ForcedOf(playerId)?.Latest is { } forced && forced.CancelFromTick > taken.OwnTick) a.EndedAt = forced.CancelFromTick;
            // A start from before a held reaction first seen after it ends at the reaction's tick too.
            if (_motion.ReactionOf(playerId) is { } reaction && reaction.FromTick > taken.OwnTick) a.StunnedAt = reaction.FromTick;
            _activations[(playerId, sentTick, hit)] = a;
            _openedByPlayer[playerId] = _openedByPlayer.GetValueOrDefault(playerId) + 1;
            opened.Add(new OpenedActivation(playerId, a.Id, a.AttackId, sentTick, hit));
        }
    }

    private ClaimVerdict? Precheck(long playerId, HitClaimMessage claim, out Activation? activation)
    {
        if (!_activations.TryGetValue((playerId, claim.StartTick, claim.Hit), out activation)) return ClaimVerdict.UnknownActivation;
        if (!string.Equals(activation.AttackId, claim.AttackId, StringComparison.Ordinal)) return ClaimVerdict.AttackMismatch;
        if (activation.Phase == Phase.Cancelled) return ClaimVerdict.Cancelled;
        if (activation.Phase == Phase.Closed) return ClaimVerdict.Closed;
        if (claim.OwnTick > activation.WindowEnd) return ClaimVerdict.OutsideWindow;
        return null;
    }

    // A start at or after the newest report whose starts were judged may still be on its way: a slewing client's own tick can
    // hold for a tick, so two reports may carry the same tick and only the second the start.
    private bool StartMayCome(long playerId, long startTick) =>
        !_starts.TryGetValue(playerId, out var s) || s.Judged is not { } judged || startTick >= judged;

    // Another taken start after the activation's start and at or before the claim's own tick, as sent or on the server's clock (a start
    // stamped ahead is clamped down, so only the server's clock catches it; starts a stall bunched onto one clamped tick stay apart).
    private bool Superseded(long playerId, Activation a, Waiting w) =>
        _starts.TryGetValue(playerId, out var s) && s.Taken.Exists(t => t.Sent != a.StartTick &&
            (t.Sent > a.StartTick && t.Sent <= w.Claim.OwnTick || t.Clamped > a.StartAt && t.Clamped <= w.OwnTick));

    // The claim's own tick on its activation's timeline (never against its arrival), and its view tick at most the cap before it.
    private void Bind(Waiting w, Activation a, long serverTick)
    {
        w.Activation = a;
        a.Waiting++;
        var latest = Math.Min(a.StartAt + a.WindowTicks, Math.Max(serverTick, a.StartAt));
        w.OwnTick = Math.Clamp(a.StartAt + (w.Claim.OwnTick - a.StartTick), a.StartAt, latest);
        w.ViewTick = Math.Clamp(w.Claim.ViewTick, w.OwnTick - _motion.Tuning.ViewLagCapTicks, w.OwnTick);
    }

    private void Cancel(Activation a)
    {
        a.Phase = Phase.Cancelled;
        for (var i = 0; i < _waiting.Count; i++)
        {
            var w = _waiting[i];
            if (w.Activation != a) continue;
            _waiting.RemoveAt(i--);
            a.Waiting--;
            Drop(w, ClaimVerdict.Cancelled, null);
        }
    }

    private void Drop(Waiting w, ClaimVerdict verdict, long? serverTick)
    {
        var playerId = w.PlayerId;
        var claim = new RefusedClaim(w.Claim.StartTick, w.Claim.Hit, w.Target.Room, w.Target.EnemyId, verdict);
        _dropped.Add(new ClaimDrop(playerId, claim));
        _drops[verdict] = _drops.GetValueOrDefault(verdict) + 1;
        _dropsByPlayer[playerId] = _dropsByPlayer.GetValueOrDefault(playerId) + 1;
        _dropsSinceLine++;
        if (serverTick is not { } now || (_lastDropLine is { } last && now - last < _tuning.LogIntervalTicks)) return;
        _log($"player {playerId} {DropLine}: {verdict} (start {claim.StartTick} hit {claim.Hit}, enemy {claim.Room}/{claim.EnemyId}); "
            + $"{_dropsSinceLine} since the last line");
        _lastDropLine = now;
        _dropsSinceLine = 0;
    }
}
