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
/// the client named, the attack, the target, its own and view ticks after the clamp, the posture the client saw and the server's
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
/// its cap: its start's clamped tick plus its data's length, the owner's hit-stop allowance and the hold, in server ticks. A forced
/// state closes every activation whose start's clamped tick is at or after its cancel tick (the client takes those starts back), and
/// drops their waiting claims; a leave or a fresh join closes all of the player's. A closed activation ends (for the resolver) once
/// no claim accepted before the close is still waiting.
/// </para>
/// <para>
/// <b>Claims.</b> A claim names an open activation and its attack, and its own tick as sent lies within the activation's window (its
/// start's tick as sent plus the length, the hit-stop allowance and <see cref="HitTuning.WindowSlackTicks"/>). Its own and view ticks
/// are clamped to the view-lag cap on arrival. It then waits, at most the hold (<see cref="MotionTuning.ViewLagCapTicks"/> server
/// ticks from its arrival), for the forced-state gate to let it through (<see cref="ForcedStates.Judge"/>) and for the attacker's
/// accepted report at or after its own tick (<see cref="ReportHistory.At"/>: a lost report reads the nearest later one, never an
/// older pose). Its target must have existed at its view tick (<see cref="TargetHistory"/>) and stood within the action's reach of
/// the attacker's pose. A claim whose seen posture differs from the server's at its view tick counts as a state mismatch and is
/// resolved with the server's. Every drop is counted by verdict; a drop other than <see cref="ClaimVerdict.Cancelled"/> is also
/// logged, one line per <see cref="HitTuning.LogIntervalTicks"/> with a count of the rest.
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

    private sealed class Activation(long playerId, long id, string attackId, long startTick, int hit, long startAt, long windowEnd, long capTick, float reach)
    {
        public long PlayerId { get; } = playerId;
        public long Id { get; } = id;
        public string AttackId { get; } = attackId;
        public long StartTick { get; } = startTick;
        public int Hit { get; } = hit;

        /// <summary>The start's clamped tick, which a forced state's cancel tick is compared with.</summary>
        public long StartAt { get; } = startAt;

        /// <summary>The last own tick (as sent) a claim may carry.</summary>
        public long WindowEnd { get; } = windowEnd;

        /// <summary>The server tick it closes on unless its owner closed it first; once ended, it is forgotten after this tick.</summary>
        public long CapTick { get; } = capTick;
        public float Reach { get; } = reach;
        public Phase Phase { get; set; }
        public int Waiting { get; set; }
        public bool EndSent { get; set; }
    }

    private sealed record Waiting(Activation Activation, ClaimTarget Target, long OwnTick, long ViewTick, long ArrivalTick);

    private readonly HitTuning _tuning;
    private readonly DungeonMotion _motion;
    private readonly TargetHistory _targets;
    private readonly Func<long, StartKind, string, ActionHits?> _actions;
    private readonly Action<string> _log;
    private readonly Dictionary<(long Player, long StartTick, int Hit), Activation> _activations = [];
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
    public DungeonClaims(HitTuning tuning, DungeonMotion motion, TargetHistory targets, Func<long, StartKind, string, ActionHits?> actions, Action<string> log)
    {
        _tuning = tuning.Sanitized(out _);
        _motion = motion;
        _targets = targets;
        _actions = actions;
        _log = log;
    }

    public const string DropLine = "dropped a claim";

    public HitTuning Tuning => _tuning;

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
    /// After <see cref="DungeonMotion.Report"/>: a forced state it sent closes the activations it takes back; each taken attack or
    /// skill start opens its hits' activations. Returns the activations opened.
    /// </summary>
    public IReadOnlyList<OpenedActivation> Reported(long playerId, MotionResult result, long serverTick)
    {
        if (result.Forced is { } forced) Forced(playerId, forced);
        if (result.Starts.Count == 0) return [];
        var opened = new List<OpenedActivation>();
        for (var i = 0; i < result.Starts.Count && i < result.SentStarts.Count; i++)
            Open(playerId, result.Starts[i], result.SentStarts[i].OwnTick, serverTick, opened);
        return opened;
    }

    /// <summary>
    /// A forced state went to the player (a limit break, or the server moved it): its activations whose start's clamped tick is at or
    /// after <see cref="ForcedStateMessage.CancelFromTick"/> close, and their waiting claims are dropped.
    /// </summary>
    public void Forced(long playerId, ForcedStateMessage forced)
    {
        foreach (var a in _activations.Values)
            if (a.PlayerId == playerId && a.StartAt >= forced.CancelFromTick && a.Phase != Phase.Cancelled) Cancel(a);
    }

    /// <summary>The player left the run, dropped, or joined again with a fresh client: every activation of it closes, its waiting claims are dropped.</summary>
    public void Left(long playerId)
    {
        foreach (var a in _activations.Values)
            if (a.PlayerId == playerId && a.Phase != Phase.Cancelled) Cancel(a);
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
        var own = TickClamp.Clamp(claim.OwnTick, serverTick, _motion.Tuning.ViewLagCapTicks).Tick;
        var view = TickClamp.Clamp(claim.ViewTick, serverTick, _motion.Tuning.ViewLagCapTicks).Tick;
        var queued = 0;
        foreach (var target in claim.Targets)
        {
            if (verdict is { } v)
            {
                Drop(playerId, claim.StartTick, claim.Hit, target, v, serverTick);
                continue;
            }
            if (_waiting.Count(w => w.Activation.PlayerId == playerId) >= _tuning.MaxWaitingClaims)
            {
                Drop(playerId, claim.StartTick, claim.Hit, target, ClaimVerdict.TooMany, serverTick);
                continue;
            }
            _waiting.Add(new Waiting(activation!, target, own, view, serverTick));
            activation!.Waiting++;
            queued++;
        }
        return queued;
    }

    /// <summary>
    /// Server tick <paramref name="serverTick"/>'s work: activations past their cap close; each waiting claim is checked once its
    /// attacker's report and the forced-state gate allow (or dropped once the hold ran out); closed activations with nothing waiting end.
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
            var a = w.Activation;
            var player = a.PlayerId;
            var expired = serverTick - w.ArrivalTick >= hold;
            ClaimVerdict? verdict = null;
            var gate = _motion.ForcedOf(player)?.Judge(w.OwnTick, serverTick) ?? RequestGate.Refuse;
            HistoryEntry? pose = null;
            if (gate == RequestGate.Refuse) verdict = ClaimVerdict.ForcedWindow;
            else if (gate == RequestGate.Hold) verdict = expired ? ClaimVerdict.ForcedWindow : null;
            else if ((pose = _motion.HistoryOf(player)?.At(w.OwnTick)) is null) verdict = expired ? ClaimVerdict.NoPose : null;
            if (verdict is null && pose is null) continue;

            _waiting.RemoveAt(i--);
            a.Waiting--;
            if (verdict is { } v)
            {
                Drop(player, a.StartTick, a.Hit, w.Target, v, serverTick);
                continue;
            }
            var enemy = new EnemyRef(w.Target.Room, w.Target.EnemyId);
            if (_targets.At(enemy, w.ViewTick) is not { } target)
            {
                Drop(player, a.StartTick, a.Hit, w.Target, ClaimVerdict.UnknownTarget, serverTick);
                continue;
            }
            var at = pose!.Value;
            var dx = target.X - at.Pose.X;
            var dy = target.Y - at.Pose.Y;
            var dz = target.Z - at.Pose.Z;
            if (MathF.Sqrt(dx * dx + dy * dy + dz * dz) > a.Reach + _tuning.ReachSlack)
            {
                Drop(player, a.StartTick, a.Hit, w.Target, ClaimVerdict.OutOfReach, serverTick);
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

    private void Open(long playerId, ReportedStart taken, long sentTick, long serverTick, List<OpenedActivation> opened)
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
        var window = length + _tuning.HitStopAllowanceTicks;
        var cap = taken.OwnTick + window + _motion.Tuning.ViewLagCapTicks;
        for (var hit = 0; hit < ids.Count && hit < HitWire.MaxHits; hit++)
        {
            if (string.IsNullOrEmpty(ids[hit]) || _activations.ContainsKey((playerId, sentTick, hit))) continue;
            var a = new Activation(playerId, _nextActivationId++, ids[hit], sentTick, hit, taken.OwnTick, sentTick + window + _tuning.WindowSlackTicks, cap, reach);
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

    private void Cancel(Activation a)
    {
        a.Phase = Phase.Cancelled;
        for (var i = 0; i < _waiting.Count; i++)
        {
            var w = _waiting[i];
            if (w.Activation != a) continue;
            _waiting.RemoveAt(i--);
            a.Waiting--;
            Drop(a.PlayerId, a.StartTick, a.Hit, w.Target, ClaimVerdict.Cancelled, null);
        }
    }

    private void Drop(long playerId, long startTick, int hit, ClaimTarget target, ClaimVerdict verdict, long? serverTick)
    {
        _dropped.Add(new ClaimDrop(playerId, new RefusedClaim(startTick, hit, target.Room, target.EnemyId, verdict)));
        _drops[verdict] = _drops.GetValueOrDefault(verdict) + 1;
        _dropsByPlayer[playerId] = _dropsByPlayer.GetValueOrDefault(playerId) + 1;
        _dropsSinceLine++;
        if (serverTick is not { } now || (_lastDropLine is { } last && now - last < _tuning.LogIntervalTicks)) return;
        _log($"player {playerId} {DropLine}: {verdict} (start {startTick} hit {hit}, enemy {target.Room}/{target.EnemyId}); "
            + $"{_dropsSinceLine} since the last line");
        _lastDropLine = now;
        _dropsSinceLine = 0;
    }
}
