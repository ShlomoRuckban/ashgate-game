using System.Numerics;

namespace Ashgate.Combat.Damage;

/// <summary>Which way a landed hit's knockback moves the target.</summary>
public enum KnockbackMode
{
    /// <summary>Away from the attack's source.</summary>
    Away,

    /// <summary>
    /// Toward the attacker, stopping <see cref="HitReaction.PullStopDistance"/> (at least <see cref="HitReaction.MinPullStopDistance"/>)
    /// from it; never past it, never away from it.
    /// </summary>
    PullIn,

    /// <summary>Sideways off the source's line of travel (its facing), to the side the target is on; right when exactly on the line.</summary>
    Aside,
}

/// <summary>Works out a landed hit's knockback from the source's pose and the target's position (the resolver's own view).</summary>
public static class KnockbackRules
{
    /// <summary>A pull shorter than this, in metres, is no pull: the target stays put (and a pull-launch launches at once).</summary>
    public const float MinPullTravel = 0.02f;

    // Closer than this to the source (pull) or its line (aside) counts as on it.
    private const float OnSpot = 1e-4f;

    /// <summary>
    /// The ground direction (unit length, or zero), distance and ticks with which a hit with <paramref name="reaction"/> moves a target at
    /// <paramref name="target"/>, struck from <paramref name="source"/>. Away pushes the full knockback distance away from the source
    /// (along its facing when on its spot). A pull-in moves toward the source by the gap beyond the stop distance, at most the knockback
    /// distance, at the reaction's speed (its ticks shrink with the distance, at least 1); 0 when that gap is below <see cref="MinPullTravel"/>.
    /// Aside pushes the full knockback distance perpendicular to the source's facing.
    /// </summary>
    public static (Vector2 Direction, float Distance, int Ticks) Resolve(HitReaction reaction, BodyPose source, Vector2 target)
    {
        var distance = reaction.HasKnockback ? reaction.KnockbackDistance : 0f;
        var offset = target - source.Position;
        switch (reaction.Mode)
        {
            case KnockbackMode.PullIn:
            {
                var gap = offset.Length();
                if (!(gap > OnSpot)) return (Vector2.Zero, 0f, 0);
                var stop = float.IsFinite(reaction.PullStopDistance) ? MathF.Max(HitReaction.MinPullStopDistance, reaction.PullStopDistance) : HitReaction.MinPullStopDistance;
                var travel = MathF.Min(gap - stop, distance);
                if (!(travel >= MinPullTravel)) return (-offset / gap, 0f, 0);
                var ticks = Math.Max(1, (int)MathF.Ceiling(reaction.KnockbackTicks * travel / distance - 1e-4f));
                return (-offset / gap, travel, ticks);
            }
            case KnockbackMode.Aside:
            {
                var forward = source.Forward;
                // Right of the facing on the ground plane (X right, Z back): forward (0, -1) gives (1, 0).
                var right = new Vector2(-forward.Y, forward.X);
                return (Vector2.Dot(offset, right) < -OnSpot ? -right : right, distance, reaction.KnockbackTicks);
            }
            default:
                return (GuardRules.Away(source, target), distance, reaction.KnockbackTicks);
        }
    }
}
