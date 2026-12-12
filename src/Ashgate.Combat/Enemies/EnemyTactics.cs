using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Enemies;

/// <summary>
/// What a brain's tactics see while it chases: its pose, its target, the distance to it, whether it may attack now
/// (holds a slot, or uses none), its sanitized tuning and each attack's cooldown left (by index in <see cref="EnemyBrainTuning.Attacks"/>).
/// </summary>
public readonly record struct TacticsContext(BodyPose Self, BrainPlayer Target, float Distance, bool MayAttack, EnemyBrainTuning Tuning, IReadOnlyList<int> CooldownLeft);

/// <summary>
/// The archetype's choices while chasing, so a ranged enemy or a boss changes them without editing the brain:
/// which attack to start, and where to walk. The brain still owns the phases, interrupts, cooldowns, slots and line of sight.
/// </summary>
public interface IEnemyTactics
{
    /// <summary>
    /// The index of the attack to start now, or -1 to keep chasing. Called only when <see cref="TacticsContext.MayAttack"/>
    /// and the target is in sight; the brain ignores an index out of range or on cooldown.
    /// </summary>
    int ChooseAttack(in TacticsContext context);

    /// <summary>Where to walk this tick (null: stand still).</summary>
    Vector2? MoveTarget(in TacticsContext context);
}

/// <summary>
/// The default: the first attack in data order that is off cooldown with the target in its range; with a slot walk at
/// the target, without one wait <see cref="EnemyBrainTuning.HoldDistance"/> from it on the enemy's side.
/// </summary>
public sealed class MeleeTactics : IEnemyTactics
{
    public static readonly MeleeTactics Instance = new();

    public int ChooseAttack(in TacticsContext context)
    {
        var attacks = context.Tuning.Attacks;
        for (var i = 0; i < attacks.Count; i++)
            if (context.CooldownLeft[i] == 0 && context.Distance <= attacks[i].Range) return i;
        return -1;
    }

    public Vector2? MoveTarget(in TacticsContext context)
    {
        var target = context.Target.Position;
        if (context.MayAttack) return target;
        var fromTarget = context.Self.Position - target;
        var away = fromTarget.LengthSquared() > 1e-8f ? Vector2.Normalize(fromTarget) : -context.Self.Forward;
        return target + away * context.Tuning.HoldDistance;
    }
}
