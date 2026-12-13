using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Targets;

/// <summary>
/// An enemy's health and target state together, so a resolved hit is applied in one
/// place and in one order: the damage first; a hit that kills reacts as the killing
/// blow (<see cref="TargetStateMachine.TakeKillingHit"/>, scaled by
/// <see cref="EnemyTuning.DeathKnockbackMultiplier"/>) and leaves the target
/// <see cref="TargetState.Dead"/>; any other hit reacts as usual. The death is reported
/// once, by the <see cref="ApplyHit"/> call whose hit killed it.
/// </summary>
public sealed class EnemyLife
{
    /// <param name="tuning">Sanitized here; <see cref="Problems"/> lists what was replaced.</param>
    public EnemyLife(EnemyTuning tuning)
    {
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
        Health = new TargetHealth(Tuning.Health);
        State = new TargetStateMachine(Tuning.Target, Tuning.SpawnInTicks);
    }

    public EnemyTuning Tuning { get; }

    /// <summary>What sanitizing the tuning replaced, for the caller to log.</summary>
    public IReadOnlyList<string> Problems { get; }

    public TargetHealth Health { get; }

    public TargetStateMachine State { get; }

    public bool IsDead => Health.IsDead;

    /// <summary>
    /// Its current HP, which the resolver caps a hit's damage at (<see cref="TargetSnapshot.HpLeft"/>). A floor
    /// (<see cref="TargetHealth.MinHp"/>, a boss's phase threshold) can stop the HP higher, so a hit's event may then show
    /// more damage than the HP it took; <see cref="EnemyHitResult.HpRemoved"/> has what it took.
    /// </summary>
    public int HpLeft => Health.Hp;

    /// <summary>The enemy's state for the resolver.</summary>
    public TargetSnapshot HitState(Team team, bool godMode = false) =>
        new(State.IsInvulnerable, godMode, team, State.Posture, null, HpLeft);

    /// <summary>
    /// Applies a resolved hit on this enemy. <paramref name="away"/> is the knockback direction
    /// (the event's <see cref="HitEvent.Push"/> in X and Z, unless the caller works it out).
    /// Returns whether this hit killed it (true only once), what the hit did to its body and the HP it removed.
    /// </summary>
    public EnemyHitResult ApplyHit(in HitEvent hit, Vector3 away, float tickSeconds = TargetStateMachine.DefaultTickSeconds)
    {
        if (IsDead) return new EnemyHitResult(false, TargetReaction.Ignored);
        var removed = hit.Outcome.Lands() ? Health.TakeDamage(hit.Damage, hit.Tick) : 0;
        if (!IsDead) return new EnemyHitResult(false, State.TakeHit(hit.Outcome, away, hit.Reaction, tickSeconds, hit.Kind, hit.PoiseDamage, hit.LaunchHeightFactor), removed);
        return new EnemyHitResult(true, State.TakeKillingHit(hit.Outcome, away, hit.Reaction, Tuning.DeathKnockbackMultiplier, tickSeconds, hit.Kind, hit.LaunchHeightFactor), removed);
    }

    /// <summary>Applies a resolved hit, knocking back along the event's own <see cref="HitEvent.Push"/>.</summary>
    public EnemyHitResult ApplyHit(in HitEvent hit, float tickSeconds = TargetStateMachine.DefaultTickSeconds) =>
        ApplyHit(hit, new Vector3(hit.Push.X, 0f, hit.Push.Y), tickSeconds);
}

/// <summary>
/// What <see cref="EnemyLife.ApplyHit(in HitEvent, Vector3, float)"/> did: whether the hit killed the enemy, how its body
/// reacted, and the HP it actually removed (no overkill past 0, nothing below a boss's phase floor).
/// </summary>
public readonly record struct EnemyHitResult(bool Killed, TargetReaction Reaction, int HpRemoved = 0);
