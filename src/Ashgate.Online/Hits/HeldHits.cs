using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Online.Guards;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Hits;

/// <summary>
/// An enemy's hit on a player as the server's simulation found it: the player, the enemy, the attack, the server tick of the impact
/// (the enemy's attack timing, judged at the view tick), the server tick its attack started (its telegraph or swing), and the ground
/// position the guard measures from at the impact (the enemy, or its projectile). <see cref="OutlivesInterrupt"/>: a projectile
/// already flying, which an interrupt of its caster doesn't stop.
/// </summary>
public sealed record EnemyHitOnPlayer(long PlayerId, EnemyRef Attacker, string AttackId, long ImpactTick, long AttackStartTick, Vector2 Source,
    bool OutlivesInterrupt = false);

/// <summary>
/// A held hit ready to resolve: its hit, the player's own tick it is judged at (the impact as the player saw it), and whether it
/// resolves at the player's drop (<see cref="AtDrop"/>) or against the pose a dropped player left (<see cref="AfterDrop"/>).
/// </summary>
public sealed record ReadyHeldHit(long Id, EnemyHitOnPlayer Hit, long OwnTick, bool AtDrop, bool AfterDrop)
{
    /// <summary>The hit's place in the view-tick order with the claims: the impact's server tick.</summary>
    public long ViewTick => Hit.ImpactTick;

    /// <summary>
    /// The resolver's claim: ticked at the player's own tick, on the same clock as its guard's fresh press, with the state it is
    /// resolved with (<see cref="PlayerAtHit.StateFor"/>).
    /// </summary>
    public HitClaim ToHitClaim(ulong attackerId, ulong targetId, long activationId, TargetSnapshot state) =>
        new(attackerId, targetId, Hit.AttackId, activationId, OwnTick, state);
}

/// <summary>
/// The player at a held hit's own tick: its ground pose (facing the camera's forward while guarding), whether it was in a dodge's
/// invulnerable ticks, its raised Guard (Q) with the fresh press it had made by then, and whether a reaction the server holds covers
/// the tick (no dodge or guard counts then; a knockdown floors it).
/// </summary>
public readonly record struct PlayerAtHit(BodyPose Pose, bool Dodging, GuardSnapshot? Guard, bool InReaction, bool Floored)
{
    /// <summary>
    /// The state the hit resolves with: the server's current state of the player (HP, revive invulnerability, super armor and
    /// resistances), invulnerable in a dodge's invulnerable ticks, with this guard, and floored in a knockdown (death is final).
    /// </summary>
    public TargetSnapshot StateFor(TargetSnapshot current) => current with
    {
        Invulnerable = current.Invulnerable || Dodging,
        Guard = Guard,
        Posture = Floored && current.Posture != TargetPosture.Dead ? TargetPosture.Floored : current.Posture,
    };
}

/// <summary>
/// The dungeon server's enemy hits on players, held for each player's view lag before they resolve (plan M8.6e, question 1), and
/// their order with the players' claims (with <see cref="HitOrder"/>), engine-free.
/// <para>
/// <b>The hold.</b> A hit found at impact tick S (<see cref="Hold"/>) is judged at the player's own tick T when it saw the impact:
/// S plus its lag (own tick minus view tick) on the first report whose view tick reached S, at most the view-lag cap. It resolves
/// once the player's reports reached own tick T (its frames up to T are in) and every other connected player that is up and has
/// reported since its join has a view at or past S (so a claim seen before the impact, an interrupt, is in first), or at the latest on server tick S plus the cap plus the
/// player's round trip (by then such a report would have arrived), then judged at S plus its last measured lag. At a drop the
/// player's held hits resolve at once (<see cref="Dropped"/>), judged with what its reports showed; a hit on a dropped player resolves
/// against the pose it left, with no dodge or guard (no input). A player past <see cref="PlayerHitTuning.MaxHeldHits"/> has the hit
/// resolve at once.
/// </para>
/// <para>
/// <b>The judge</b> (<see cref="At"/>, called right before resolving, after the hits before it applied): the player's accepted report
/// at T (<see cref="ReportHistory.At"/>: a lost one reads the next). Invulnerable when a taken dodge started at or before T has T in
/// its invulnerable ticks, by the phase counted from T (not from the report's own tick). Guarding when that report has the guard
/// raised in a walk state no faster than the guard's move speed (a guard is slow ground movement: sprinting, dodging or attacking
/// never guards), facing the camera yaw of
/// its input frame at or before T, with the latest fresh Q press at or before T from the player's <see cref="FreshPressBudget"/>. A
/// reaction the server holds over T voids both, and a knockdown floors the player.
/// </para>
/// <para>
/// <b>Voids.</b> An enemy interrupted by a resolved hit at view tick V (<see cref="Interrupted"/>) loses its held hits of an attack
/// started at or before V with the impact after V (a projectile already flying keeps its hit). A player put in a reaction or killed
/// from own tick T (<see cref="Landed"/>) loses its claims from T on: ready ones say so (<see cref="Voids"/>), and
/// <see cref="DungeonClaims.Stunned"/> drops the waiting ones.
/// </para>
/// Cost per step: one pass over the held hits with a scan of their player's lag samples (estimate, unmeasured; at most
/// <see cref="PlayerHitTuning.MaxHeldHits"/> per player).
/// </summary>
public sealed class HeldHits
{
    private sealed class Held(long id, EnemyHitOnPlayer hit, long heldTick, bool afterDrop)
    {
        public long Id { get; } = id;
        public EnemyHitOnPlayer Hit { get; } = hit;
        public long HeldTick { get; } = heldTick;
        public bool AfterDrop { get; } = afterDrop;
        public long? OwnTick { get; set; }

        /// <summary>Resolves at the next step (its player had too many held).</summary>
        public bool Now { get; set; }
    }

    private sealed class PlayerState
    {
        public List<(long Own, long View)> Lags { get; } = [];
        public List<(long Tick, float Yaw)> Frames { get; } = [];
        public long NewestOwn { get; set; } = long.MinValue;
        public long NewestView { get; set; } = long.MinValue;
        public bool Dropped { get; set; }

        /// <summary>Own tick spans in which an enemy's hit held the player in a reaction or dead: its claims in them are void.</summary>
        public List<(long From, long Until)> Stuns { get; } = [];
    }

    private readonly PlayerHitTuning _tuning;
    private readonly DungeonMotion _motion;
    private readonly GuardTuning _guard;
    private readonly DodgeTuning _dodge;
    private readonly Func<long, FreshPressBudget?> _presses;
    private readonly List<Held> _held = [];
    private readonly Dictionary<long, PlayerState> _players = [];
    private readonly Dictionary<EnemyRef, List<long>> _interrupts = [];
    private long _nextId = 1;

    /// <param name="presses">The player's fresh-press budget (<c>ServerSkills.FreshPress</c>), fed with its input frames; null for none.</param>
    public HeldHits(PlayerHitTuning tuning, DungeonMotion motion, GuardTuning guard, DodgeTuning dodge, Func<long, FreshPressBudget?> presses)
    {
        _tuning = tuning.Sanitized(out _);
        _motion = motion;
        _guard = guard.Sanitized(out _);
        _dodge = dodge.Sanitized(out _);
        _presses = presses;
    }

    public PlayerHitTuning Tuning => _tuning;

    public int HeldCount => _held.Count;

    public int HeldOf(long playerId) => _held.Count(h => h.Hit.PlayerId == playerId);

    /// <summary>Held hits an interrupt of their enemy voided.</summary>
    public long VoidedHits { get; private set; }

    /// <summary>Held hits that resolved at the hold's end without the reports they waited for (their own tick, every connected player's view).</summary>
    public long ExpiredHits { get; private set; }

    /// <summary>Hits that resolved at once because their player had <see cref="PlayerHitTuning.MaxHeldHits"/> held.</summary>
    public long OverflowHits { get; private set; }

    /// <summary>A player is in the dungeon with a fresh client (a join or a reconnect): its lag and frames start again.</summary>
    public void Joined(long playerId)
    {
        var s = State(playerId);
        s.Lags.Clear();
        s.Frames.Clear();
        s.NewestOwn = long.MinValue;
        s.NewestView = long.MinValue;
        s.Dropped = false;
    }

    /// <summary>
    /// The player dropped (its connection ended): its held hits resolve at the next <see cref="Step"/>, and later hits on it
    /// resolve against the pose it left until it joins again.
    /// </summary>
    public void Dropped(long playerId) => State(playerId).Dropped = true;

    /// <summary>The player left the run for good: its held hits are forgotten, unresolved.</summary>
    public void Left(long playerId)
    {
        _held.RemoveAll(h => h.Hit.PlayerId == playerId);
        _players.Remove(playerId);
    }

    /// <summary>After <see cref="DungeonMotion.Report"/>: the report's own and view ticks place held hits on the player's timeline, and its frames give the guard's facing.</summary>
    public void Reported(long playerId, MotionResult result)
    {
        if (result.Outcome is not (MotionOutcome.Taken or MotionOutcome.Hitstun)) return;
        var s = State(playerId);
        s.Lags.Add((result.OwnTick.Tick, result.ViewTick.Tick));
        if (s.Lags.Count > _tuning.LagSamples) s.Lags.RemoveAt(0);
        s.NewestOwn = Math.Max(s.NewestOwn, result.OwnTick.Tick);
        s.NewestView = Math.Max(s.NewestView, result.ViewTick.Tick);
        foreach (var f in result.Frames)
        {
            if (s.Frames.Count > 0 && f.Tick <= s.Frames[^1].Tick) continue;
            s.Frames.Add((f.Tick, f.CameraYaw));
        }
        if (s.Frames.Count > _tuning.FramesKept) s.Frames.RemoveRange(0, s.Frames.Count - _tuning.FramesKept);
    }

    /// <summary>An enemy's hit on a player, found on <paramref name="serverTick"/>: held until its player saw it. Returns its id.</summary>
    public long Hold(EnemyHitOnPlayer hit, long serverTick)
    {
        var s = State(hit.PlayerId);
        var held = new Held(_nextId++, hit, serverTick, s.Dropped);
        if (!s.Dropped && HeldOf(hit.PlayerId) >= _tuning.MaxHeldHits)
        {
            OverflowHits++;
            held.Now = true;
        }
        _held.Add(held);
        return held.Id;
    }

    /// <summary>
    /// Server tick <paramref name="serverTick"/>'s work: the held hits whose player saw them and every connected player's view reached
    /// their impact, so a claim seen before the impact (an interrupt) is in first (or whose hold ran out, or whose player dropped), in
    /// view-tick order; held hits an interrupt voided are forgotten. Pass them with the step's ready claims to
    /// <see cref="HitOrder.Of"/>.
    /// </summary>
    public IReadOnlyList<ReadyHeldHit> Step(long serverTick)
    {
        var cap = _motion.Tuning.ViewLagCapTicks;
        var ready = new List<ReadyHeldHit>();
        // A dropped or down player, or one with no report since its join, sends no claims to wait for.
        var everyoneSaw = long.MaxValue;
        foreach (var (id, p) in _players)
            if (!p.Dropped && p.NewestView != long.MinValue && !_motion.IsDown(id)) everyoneSaw = Math.Min(everyoneSaw, p.NewestView);
        for (var i = 0; i < _held.Count; i++)
        {
            var h = _held[i];
            if (VoidedBy(h.Hit))
            {
                VoidedHits++;
                _held.RemoveAt(i--);
                continue;
            }
            var s = State(h.Hit.PlayerId);
            var dropped = s.Dropped || h.AfterDrop;
            var placed = h.OwnTick ??= Placed(s, h.Hit.ImpactTick);
            var covered = placed is { } own && s.NewestOwn >= own && everyoneSaw >= h.Hit.ImpactTick;
            var expired = serverTick >= h.Hit.ImpactTick + cap + RoundTrip(h.Hit.PlayerId);
            if (!dropped && !h.Now && !covered && !expired) continue;
            if (!dropped && !h.Now && !covered) ExpiredHits++;
            var tick = placed ?? OwnTickOf(s, h.Hit.ImpactTick);
            _held.RemoveAt(i--);
            ready.Add(new ReadyHeldHit(h.Id, h.Hit, tick, dropped && !h.AfterDrop, h.AfterDrop));
        }
        PruneInterrupts(serverTick - 4 * cap);
        ready.Sort(static (x, y) =>
        {
            var c = x.ViewTick.CompareTo(y.ViewTick);
            if (c == 0) c = x.Hit.PlayerId.CompareTo(y.Hit.PlayerId);
            if (c == 0) c = x.Id.CompareTo(y.Id);
            return c;
        });
        return ready;
    }

    /// <summary>
    /// The player at <paramref name="ready"/>'s own tick, from its accepted reports (the next one after a lost report, else the newest
    /// at a drop or the hold's end). Call it right before resolving the hit, after the hits before it applied (a reaction they started
    /// voids this one's guard and dodge).
    /// </summary>
    public PlayerAtHit At(ReadyHeldHit ready)
    {
        var player = ready.Hit.PlayerId;
        var t = ready.OwnTick;
        var history = _motion.HistoryOf(player);
        var entry = ready.AfterDrop ? history?.Newest : history?.At(t) ?? history?.Newest;
        var pose = entry?.Pose ?? _motion.PoseOf(player) ?? default;
        var reaction = _motion.ReactionOf(player) is { } r && t >= r.FromTick && t < r.EndTick ? r : (ReactionState?)null;
        var floored = reaction is { Kind: ReactionKind.Knockdown };
        if (ready.AfterDrop || entry is not { } e || reaction is not null)
            return new PlayerAtHit(Body(pose, pose.Yaw), false, null, reaction is not null, floored);

        var before = history!.Before(t);
        var dodging = DodgingAt(e, t) || before is { } b && DodgingAt(b, t);
        GuardSnapshot? guard = null;
        var yaw = e.Pose.Yaw;
        if (e.Guarding && e.Motor == MotorKind.Walk && AtGuardSpeed(history, e))
        {
            yaw = FrameYaw(State(player), t) ?? yaw;
            var fresh = _presses(player)?.FreshPressAtOrBefore(t) ?? -1;
            guard = new GuardSnapshot(fresh, _guard.PerfectGuardTicks, _guard.ArcDegrees);
        }
        return new PlayerAtHit(Body(e.Pose, yaw), dodging, guard, false, false);
    }

    /// <summary>
    /// A resolved hit interrupted (or killed) <paramref name="enemy"/> at view tick <paramref name="viewTick"/>: its held hits of an
    /// attack started at or before it, with the impact after it, are void (a projectile already flying keeps its hit).
    /// </summary>
    public void Interrupted(EnemyRef enemy, long viewTick)
    {
        if (!_interrupts.TryGetValue(enemy, out var ticks)) _interrupts[enemy] = ticks = [];
        ticks.Add(viewTick);
    }

    /// <summary>Whether an interrupt voided a ready hit (call before resolving each one: an earlier claim in the order may have interrupted its enemy).</summary>
    public bool Voided(ReadyHeldHit ready)
    {
        if (!VoidedBy(ready.Hit)) return false;
        VoidedHits++;
        return true;
    }

    /// <summary>
    /// An enemy's hit put the player in a reaction, or killed it, from own tick <paramref name="fromTick"/> until
    /// <paramref name="untilTick"/> (the reaction's end; <see cref="long.MaxValue"/> for a death until <see cref="Revived"/>): its claims
    /// in that span are void. Also call <see cref="DungeonClaims.Stunned"/> for the waiting ones.
    /// </summary>
    public void Landed(long playerId, long fromTick, long untilTick)
    {
        var s = State(playerId);
        s.Stuns.Add((fromTick, Math.Max(untilTick, fromTick)));
        if (s.Stuns.Count > _tuning.MaxHeldHits) s.Stuns.RemoveAt(0);
    }

    /// <summary>The player revived on own tick <paramref name="ownTick"/>: its death's span ends there.</summary>
    public void Revived(long playerId, long ownTick)
    {
        var s = State(playerId);
        for (var i = 0; i < s.Stuns.Count; i++)
            if (s.Stuns[i].Until == long.MaxValue) s.Stuns[i] = (s.Stuns[i].From, Math.Max(ownTick, s.Stuns[i].From));
    }

    /// <summary>
    /// Whether a held hit on the player may still come before its claim stamped own tick <paramref name="ownTick"/> and view tick
    /// <paramref name="viewTick"/>: one placed at or before the own tick, or not placed yet with its impact at or before the view tick.
    /// <see cref="DungeonClaims"/> holds the claim meanwhile (a hit's reaction or death voids the claims after it).
    /// </summary>
    public bool HitPendingBefore(long playerId, long ownTick, long viewTick)
    {
        if (!_players.TryGetValue(playerId, out var s)) return false;
        foreach (var h in _held)
        {
            if (h.Hit.PlayerId != playerId || VoidedBy(h.Hit)) continue;
            if ((h.OwnTick ?? Placed(s, h.Hit.ImpactTick)) is { } own ? own <= ownTick : h.Hit.ImpactTick <= viewTick) return true;
        }
        return false;
    }

    /// <summary>Whether a ready claim's player was in a reaction or dead at its own tick (an enemy's hit landed on it before, in the order).</summary>
    public bool Voids(ReadyClaim claim) =>
        _players.TryGetValue(claim.PlayerId, out var s) && s.Stuns.Exists(x => claim.OwnTick >= x.From && claim.OwnTick < x.Until);

    private PlayerState State(long playerId)
    {
        if (!_players.TryGetValue(playerId, out var s)) _players[playerId] = s = new PlayerState();
        return s;
    }

    private int RoundTrip(long playerId) => Math.Clamp(_motion.RoundTripOf(playerId), 0, _motion.Tuning.ViewLagCapTicks);

    // The own tick the player saw the impact on: its lag on the first report whose view reached it, or null while none has.
    private long? Placed(PlayerState s, long impact)
    {
        foreach (var (own, view) in s.Lags)
            if (view >= impact) return impact + Math.Clamp(own - view, 0, _motion.Tuning.ViewLagCapTicks);
        return null;
    }

    // At the hold's end or a drop: the impact plus the last measured lag (none measured: the impact itself).
    private long OwnTickOf(PlayerState s, long impact) =>
        impact + (s.Lags.Count > 0 ? Math.Clamp(s.Lags[^1].Own - s.Lags[^1].View, 0, _motion.Tuning.ViewLagCapTicks) : 0);

    private bool VoidedBy(EnemyHitOnPlayer hit) =>
        !hit.OutlivesInterrupt && _interrupts.TryGetValue(hit.Attacker, out var ticks)
        && ticks.Exists(v => v >= hit.AttackStartTick && v < hit.ImpactTick);

    private void PruneInterrupts(long oldest)
    {
        List<EnemyRef>? empty = null;
        foreach (var (enemy, ticks) in _interrupts)
        {
            ticks.RemoveAll(v => v < oldest);
            if (ticks.Count == 0) (empty ??= []).Add(enemy);
        }
        if (empty is not null) foreach (var e in empty) _interrupts.Remove(e);
    }

    // Moving no faster than the guard allows since the entry before it (with the usual slack); the first entry passes.
    private bool AtGuardSpeed(ReportHistory history, HistoryEntry e)
    {
        if (history.Before(e.OwnTick - 1) is not { } before) return true;
        var ticks = Math.Max(e.OwnTick - before.OwnTick, 1);
        var dx = e.Pose.X - before.Pose.X;
        var dz = e.Pose.Z - before.Pose.Z;
        var t = _motion.Tuning;
        var allowed = t.WalkSpeedCap * _guard.MoveSpeedFactor * t.SpeedSlack * ticks / MotionRules.TicksPerSecond + t.SlackDistance;
        return dx * dx + dz * dz <= allowed * allowed;
    }

    // A taken dodge started at or before the tick, with the tick in its invulnerable ticks (phase from the queried tick).
    private bool DodgingAt(HistoryEntry e, long tick)
    {
        if (e.Motor != MotorKind.Dodge || e.DodgeStartTick is not { } start || start > tick) return false;
        var phase = tick - start;
        return phase <= int.MaxValue && _dodge.IsInvulnerableAt((int)phase);
    }

    private static float? FrameYaw(PlayerState s, long tick)
    {
        for (var i = s.Frames.Count - 1; i >= 0; i--)
            if (s.Frames[i].Tick <= tick) return s.Frames[i].Yaw;
        return null;
    }

    private static BodyPose Body(PresencePose pose, float yaw) => new(new Vector2(pose.X, pose.Z), yaw);
}
