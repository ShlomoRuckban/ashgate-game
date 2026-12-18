namespace Ashgate.Combat.Damage;

/// <summary>
/// Decides hit claims (ADR 0004). Claims are collected with <see cref="Submit"/>
/// and decided together by <see cref="Resolve"/>, ordered by world tick, then
/// attacker id, then target id, so the result doesn't depend on which hitbox
/// happened to report first. The target's state comes from the resolver's own
/// view (<c>targetState</c>), never from the claim. Activations are opened
/// by the authority's own simulation (<see cref="BeginActivation"/>), never by
/// a claim, so a claim can't invent a swing. A target on the activation's
/// team is never hit (<see cref="ClaimProblemKind.SameTeam"/>), and a target
/// that is down, getting up, spawning or dead is passed over (<see cref="ClaimProblemKind.PassedOver"/>);
/// the down attack is the other way round: it passes over every target that isn't downed.
/// A target with <see cref="TargetSnapshot.HpLeft"/> takes at most that much damage in one
/// <see cref="Resolve"/>, and once a claim kills it, later claims in the batch pass over it.
/// Guards (M3.5b) are decided from the target's guard state and the positions and facing
/// (<c>poseOf</c>) of the target and the attack's guard source (the attacker, or its projectile),
/// all from the resolver's own view. A skill's guard window (<see cref="GuardSnapshot.HoldsGuardBreak"/>) also blocks
/// guard-breaking attacks. A landed hit on a target in super armor (<see cref="TargetSnapshot.SuperArmor"/>) deals damage reduced
/// by its resistance and has no effect on the target (<see cref="HitEvent.SuperArmored"/>). A target's lasting damage resistance
/// (<see cref="TargetSnapshot.DamageResistance"/>) and a running buff's (<see cref="TargetSnapshot.BuffResistance"/>) are taken off every
/// landed hit. Any of them, or several multiplied, make one share
/// that carries its leftover fraction from hit to hit (<see cref="HitEvent.DamageCarry"/>), so a target with any must keep it.
/// In solo this runs on the client; in M8 the dungeon server runs the same code.
/// </summary>
public sealed class HitResolver
{
    private readonly Func<ulong, TargetSnapshot?> _targetState;
    private readonly Func<ulong, BodyPose?>? _poseOf;
    private readonly Func<ulong, int>? _damagePercentOf;
    private readonly Dictionary<string, AttackSpec> _attacks = new(StringComparer.Ordinal);
    private readonly Dictionary<(ulong Attacker, long Activation), (AttackSpec Attack, Team Team, HitActivation Hits, ulong? SourceId, BodyPose? FixedSource)> _activations = [];
    private readonly List<HitClaim> _pending = [];
    private readonly List<HitEvent> _events = [];
    private readonly List<ClaimProblem> _problems = [];
    private readonly Dictionary<ulong, int> _dealtThisBatch = [];
    private readonly Dictionary<ulong, int> _carryThisBatch = [];

    /// <param name="targetState">The target's current state by id, or null when it no longer exists.</param>
    /// <param name="poseOf">
    /// Where a body (attacker or target) stands and faces, by id, or null when unknown.
    /// A guard measures from the attack's <see cref="GuardSource"/>: without the source's pose the hit counts as
    /// from the front (blocked), and <see cref="HitEvent.Away"/> is zero; without the target's pose the hit lands.
    /// </param>
    /// <param name="damagePercentOf">
    /// The attacker's running damage effects in percent, by id, from the authority's own record (a player's learned passives);
    /// 0 when it has none. <see cref="BeginActivation"/> applies them to an attack opened without a use snapshot (a basic
    /// attack); a skill's snapshot already has them.
    /// </param>
    public HitResolver(Func<ulong, TargetSnapshot?> targetState, Func<ulong, BodyPose?>? poseOf = null, Func<ulong, int>? damagePercentOf = null)
    {
        _targetState = targetState;
        _poseOf = poseOf;
        _damagePercentOf = damagePercentOf;
    }

    /// <summary>Claims waiting for the next <see cref="Resolve"/>.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>Activations still tracked (each one remembers which targets it touched).</summary>
    public int OpenActivations => _activations.Count;

    /// <summary>Problems found by the latest <see cref="Resolve"/>.</summary>
    public IReadOnlyList<ClaimProblem> Problems => _problems;

    /// <summary>
    /// Adds an attack. Registering the same spec again is fine; returns false
    /// (and keeps the existing spec) when the id already has a different one.
    /// The spec's <see cref="AttackSpec.Reaction"/> is kept inside <see cref="HitReaction"/>'s limits,
    /// whatever the client sent (<see cref="HitReaction.Clamped"/>), and so is its launch height factor
    /// (<see cref="AttackSpec.ClampLaunchHeightFactor"/>). A spec with an undefined
    /// <see cref="AttackSpec.Source"/> is refused (returns false), so no guard check guesses its source.
    /// </summary>
    public bool RegisterAttack(AttackSpec spec)
    {
        if (!Enum.IsDefined(spec.Source)) return false;
        spec = Limited(spec);
        if (_attacks.TryGetValue(spec.Id, out var existing)) return existing == spec;
        _attacks[spec.Id] = spec;
        return true;
    }

    /// <summary>The fixed limits every attack's numbers are kept inside, whatever the client sent.</summary>
    private static AttackSpec Limited(AttackSpec spec) =>
        spec with { Reaction = spec.Reaction.Clamped(), LaunchHeightFactor = AttackSpec.ClampLaunchHeightFactor(spec.LaunchHeightFactor) };

    public AttackSpec? Attack(string id) => _attacks.GetValueOrDefault(id);

    /// <summary>
    /// Opens an activation (one swing) of <paramref name="attackId"/> by
    /// <paramref name="attackerId"/>, fighting for <paramref name="team"/>. Only
    /// the authority's own simulation calls this. Returns false (and opens
    /// nothing) for an unknown attack or an activation that is already open.
    /// A <see cref="GuardSource.Projectile"/> attack needs <paramref name="sourceId"/>, the projectile whose
    /// pose its guard checks measure from; without it nothing opens.
    /// <paramref name="fixedSource"/> pins a <see cref="GuardSource.Caster"/> attack's source to a pose (a zone's
    /// caster where it stood when the lead started), whatever the caster does later; a projectile attack refuses it.
    /// <paramref name="use"/> is one use's numbers for the attack (a skill's use snapshot, which the authority built from
    /// its own skill data and its own record of the attacker's ranks, picks and items): the activation's hits deal its
    /// damage and reactions instead of the registered spec's, kept inside the same fixed limits as any attack. It must
    /// name <paramref name="attackId"/> and keep the registered kind, guard source, guard breaking, knockdown,
    /// attacker freeze and knockback mode (or turn it into a pull-in), or nothing opens. Its numbers are only clamped, never checked: build it from the authority's
    /// own data, never from a client's message. Without <paramref name="use"/>, the attacker's damage effects (the
    /// constructor's damage percent) raise the registered damage, and the poise and break damage it sets, for this activation.
    /// </summary>
    public bool BeginActivation(ulong attackerId, string attackId, long activationId, Team team, ulong? sourceId = null, BodyPose? fixedSource = null,
        AttackSpec? use = null)
    {
        if (!_attacks.TryGetValue(attackId, out var spec)) return false;
        if (use is null)
        {
            spec = DamageBonus.Apply(spec, Math.Max(0, _damagePercentOf?.Invoke(attackerId) ?? 0));
        }
        else
        {
            // The knockback mode may only become a pull: a pull-in pick turns a hit's push into a pull.
            if (!string.Equals(use.Id, attackId, StringComparison.Ordinal) || use.Kind != spec.Kind || use.Source != spec.Source
                || use.GuardBreak != spec.GuardBreak || use.FreezesAttacker != spec.FreezesAttacker
                || use.Reaction.KnocksDown != spec.Reaction.KnocksDown
                || (use.Reaction.Mode != spec.Reaction.Mode && use.Reaction.Mode != KnockbackMode.PullIn)) return false;
            spec = Limited(use);
        }
        if (spec.Source == GuardSource.Projectile && (sourceId is null || fixedSource is not null)) return false;
        return _activations.TryAdd((attackerId, activationId), (spec, team, new HitActivation(), sourceId, fixedSource));
    }

    public void Submit(in HitClaim claim) => _pending.Add(claim);

    /// <summary>
    /// Decides every pending claim and returns the hit events, in claim order.
    /// The list is reused: it is valid until the next call.
    /// </summary>
    public IReadOnlyList<HitEvent> Resolve()
    {
        _events.Clear();
        _problems.Clear();
        _dealtThisBatch.Clear();
        _carryThisBatch.Clear();
        _pending.Sort(static (a, b) =>
        {
            var c = a.Tick.CompareTo(b.Tick);
            if (c == 0) c = a.AttackerId.CompareTo(b.AttackerId);
            if (c == 0) c = a.TargetId.CompareTo(b.TargetId);
            if (c == 0) c = a.ActivationId.CompareTo(b.ActivationId);
            return c;
        });

        foreach (var claim in _pending)
        {
            if (claim.AttackerId == claim.TargetId)
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.SelfHit, null));
                continue;
            }
            if (!_activations.TryGetValue((claim.AttackerId, claim.ActivationId), out var activation))
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.UnknownActivation, null));
                continue;
            }
            if (!string.Equals(activation.Attack.Id, claim.AttackId, StringComparison.Ordinal))
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.AttackMismatch, null));
                continue;
            }
            // The numbers come from the activation the authority opened, never from the claim.
            var attack = activation.Attack;
            if (_targetState(claim.TargetId) is not { } state)
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.UnknownTarget, null));
                continue;
            }
            if (state.Team == activation.Team)
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.SameTeam, state));
                continue;
            }
            // The carry is the authority's own bookkeeping, never something a client has to have seen.
            if (state with { DamageCarry = 0 } != claim.SeenState with { DamageCarry = 0 }) _problems.Add(new ClaimProblem(claim, ClaimProblemKind.StateMismatch, state));
            // A passed-over target isn't used up, so the same swing can still hit it once its posture allows.
            if (!CanHit(attack.Kind, state.Posture))
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.PassedOver, state));
                continue;
            }
            // Events are applied after the batch, so the snapshot's HP doesn't yet count earlier claims in it.
            var hpLeft = state.HpLeft is { } hp ? hp - _dealtThisBatch.GetValueOrDefault(claim.TargetId) : (int?)null;
            if (hpLeft <= 0)
            {
                _problems.Add(new ClaimProblem(claim, ClaimProblemKind.PassedOver, state));
                continue;
            }

            var firstTouch = activation.Hits.FirstTouch(claim.TargetId, claim.Tick);
            var targetPose = _poseOf?.Invoke(claim.TargetId);
            var (from, away, sourcePose) = Source(attack, activation.SourceId, activation.FixedSource, claim.AttackerId, targetPose);
            var guard = state.Guard;
            // A missing source position counts as from the front.
            var facesAttacker = guard is { } g && targetPose is { } tp
                && (from is not { } f || GuardRules.InFront(tp, f, g.ArcDegrees));
            var perfect = guard is { } pg && GuardRules.IsPerfect(pg, firstTouch);
            var resolved = HitRules.Resolve(state.Invulnerable, state.GodMode, guard is not null, facesAttacker, perfect, attack.GuardBreak,
                guard?.HoldsGuardBreak ?? false);
            // One swing freezes its attacker once: only its first landed hit stops the attacker.
            var firstLanded = !activation.Hits.AnyLanded;
            if (activation.Hits.Touch(claim.TargetId, resolved) is not { } outcome) continue;

            var landed = outcome.Lands();
            var armored = landed && state.SuperArmor is not null;
            var damage = landed ? attack.Damage : 0;
            int? carryAfter = null;
            // Every resistance goes through the carried share, super armor alone too: switching rounding when a small passive
            // joins it could deal more than without the passive.
            if (damage > 0 && (state.DamageResistance > 0 || state.BuffResistance > 0 || armored))
            {
                // Events are applied after the batch, so an earlier claim's carry on this target comes from here.
                var carry = _carryThisBatch.TryGetValue(claim.TargetId, out var c) ? c : state.DamageCarry;
                damage = DamageBonus.Resisted(damage, state.DamageResistance, armored ? state.SuperArmor!.Value : 0, carry, out var after, state.BuffResistance);
                _carryThisBatch[claim.TargetId] = after;
                carryAfter = after;
            }
            if (hpLeft is { } left)
            {
                damage = Math.Clamp(damage, 0, left);
                _dealtThisBatch[claim.TargetId] = _dealtThisBatch.GetValueOrDefault(claim.TargetId) + damage;
            }
            // Super armor takes every effect on the target; the hit-stop stays only for the attacker's own freeze.
            var reaction = armored ? new HitReaction(attack.Reaction.HitStopTicks, 0f, 0) : landed ? attack.Reaction : default;
            System.Numerics.Vector2? push = null;
            if (landed && reaction.Mode != KnockbackMode.Away)
            {
                // A projectile's pull reels the target in to whoever shot it, not to the shot itself.
                var origin = reaction.Mode == KnockbackMode.PullIn && attack.Source == GuardSource.Projectile ? _poseOf?.Invoke(claim.AttackerId) : sourcePose;
                // Without both poses a pull or knock-aside can't be worked out, so the target isn't moved at all.
                var (direction, distance, ticks) = origin is { } sourceAt && targetPose is { } targetAt
                    ? KnockbackRules.Resolve(reaction, sourceAt, targetAt.Position)
                    : (System.Numerics.Vector2.Zero, 0f, 0);
                push = direction;
                reaction = reaction with { KnockbackDistance = distance, KnockbackTicks = ticks };
            }
            _events.Add(new HitEvent(claim.AttackerId, claim.TargetId, claim.AttackId, damage, outcome, claim.Tick,
                reaction, landed && firstLanded && attack.FreezesAttacker, attack.Kind, away, landed ? attack.PoiseDamageDealt : 0,
                landed && attack.BreakDamage is not null ? attack.BreakDamageDealt : null, push, landed && !armored ? attack.LaunchHeightFactor : 1f,
                armored) { DamageCarry = carryAfter });
        }
        _pending.Clear();
        return _events;
    }

    /// <summary>
    /// <paramref name="damage"/> reduced by a super armor's <paramref name="resistancePercent"/> (kept to 0 to 100), rounded to the
    /// nearest point: at least 1 when the hit had damage and the resistance is under 100, and 0 at 100. The resolver itself
    /// carries the fraction from hit to hit instead (<see cref="DamageBonus.Resisted(int, int, int, int, out int, int)"/>).
    /// </summary>
    public static int SuperArmorDamage(int damage, int resistancePercent) => DamageBonus.Resisted(damage, resistancePercent);

    /// <summary>
    /// Where the guard arc measures from (null when the source's pose is unknown) and the push direction.
    /// A caster source is the fixed pose the activation was opened with, else the attacker's current pose.
    /// A projectile counts as coming from straight back along its travel, so a grazing or fast shot is
    /// guarded by facing where it came from, and it pushes along its travel.
    /// Also returns the source's pose, which pull-in and knock-aside hits measure from (null when unknown).
    /// </summary>
    private (System.Numerics.Vector2? From, System.Numerics.Vector2 Away, BodyPose? Pose) Source(
        AttackSpec attack, ulong? sourceId, BodyPose? fixedSource, ulong attackerId, BodyPose? targetPose)
    {
        if (attack.Source == GuardSource.Projectile)
        {
            if (sourceId is not { } id || _poseOf?.Invoke(id) is not { } projectile) return (null, default, null);
            var travel = projectile.Forward;
            return (targetPose is { } t ? t.Position - travel : null, travel, projectile);
        }
        if ((fixedSource ?? _poseOf?.Invoke(attackerId)) is not { } caster) return (null, default, null);
        return (caster.Position, targetPose is { } to ? GuardRules.Away(caster, to.Position) : default, caster);
    }

    /// <summary>Only the down attack hits a downed target, and it hits nothing else; nothing hits a target floored, getting up, spawning or dead.</summary>
    public static bool CanHit(AttackKind kind, TargetPosture posture) =>
        kind == AttackKind.DownAttack ? posture == TargetPosture.Downed : posture == TargetPosture.Upright;

    /// <summary>
    /// Closes an activation once its hitbox is off, so the tracking doesn't
    /// grow over a long session. Call it after the activation's last claims
    /// were resolved; later claims for it are dropped (<see cref="ClaimProblemKind.UnknownActivation"/>).
    /// </summary>
    public void EndActivation(ulong attackerId, long activationId) => _activations.Remove((attackerId, activationId));
}
