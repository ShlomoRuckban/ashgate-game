using Ashgate.Combat.Damage;

namespace Ashgate.Hits;

/// <summary>A physics body that hitboxes can hit. The outcome comes from <see cref="HitRules"/>.</summary>
public interface IHittable
{
    /// <summary>In a dodge's invulnerable window right now.</summary>
    bool IsInvulnerable { get; }

    /// <summary>The dev console's god mode.</summary>
    bool GodMode { get; }

    /// <summary>Applies an outcome a hitbox resolved on physics tick <paramref name="tick"/>.</summary>
    void ApplyHit(HitOutcome outcome, int damage, long tick);
}
