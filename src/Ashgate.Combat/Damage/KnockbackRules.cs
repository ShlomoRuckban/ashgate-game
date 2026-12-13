using System.Numerics;

namespace Ashgate.Combat.Damage;

/// <summary>Which way a landed hit's knockback moves the target.</summary>
public enum KnockbackMode
{
    /// <summary>Away from the attack's source.</summary>
    Away,

    /// <summary>Toward the source, stopping <see cref="HitReaction.PullStopDistance"/> from it; never past it, never away from it.</summary>
    PullIn,

    /// <summary>Sideways off the source's line of travel (its facing), to the side the target is on; right when exactly on the line.</summary>
    Aside,
}

/// <summary>Works out a landed hit's knockback from the source's pose and the target's position (the resolver's own view).</summary>
public static class KnockbackRules
{
    // Closer than this to the source (pull) or its line (aside) counts as on it.
    private const float OnSpot = 1e-4f;

    /// <summary>
    /// The ground direction (unit length, or zero) and distance a hit with <paramref name="reaction"/> moves a target at
    /// <paramref name="target"/>, struck from <paramref name="source"/>. Away pushes the full knockback distance away from the source
    /// (along its facing when on its spot). A pull-in moves toward the source by the gap beyond the stop distance, at most the knockback
    /// distance: 0 when the target is already that close. Aside pushes the full knockback distance perpendicular to the source's facing.
    /// </summary>
    public static (Vector2 Direction, float Distance) Resolve(HitReaction reaction, BodyPose source, Vector2 target)
    {
        var distance = reaction.HasKnockback ? reaction.KnockbackDistance : 0f;
        var offset = target - source.Position;
        switch (reaction.Mode)
        {
            case KnockbackMode.PullIn:
            {
                var gap = offset.Length();
                if (!(gap > OnSpot)) return (Vector2.Zero, 0f);
                var travel = MathF.Min(gap - MathF.Max(0f, reaction.PullStopDistance), distance);
                return (-offset / gap, MathF.Max(0f, travel));
            }
            case KnockbackMode.Aside:
            {
                var forward = source.Forward;
                // Right of the facing on the ground plane (X right, Z back): forward (0, -1) gives (1, 0).
                var right = new Vector2(-forward.Y, forward.X);
                return (Vector2.Dot(offset, right) < -OnSpot ? -right : right, distance);
            }
            default:
                return (GuardRules.Away(source, target), distance);
        }
    }
}
