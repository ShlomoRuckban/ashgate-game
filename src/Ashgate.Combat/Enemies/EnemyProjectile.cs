using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Enemies;

/// <summary>
/// A shot an enemy attack fires on its first active tick, as data: its speed, how far it flies from the caster, its
/// radius, how high above the caster's floor a target's feet may be and still be hit (as for a zone, so a jump doesn't
/// escape it) and the height it is drawn and blocked by walls at. Its telegraph is a warning-only red rectangle along
/// the line of fire, as long as its range and as wide as its hit width (<see cref="LineZone"/>). Sanitize with <see cref="Sanitized"/>.
/// </summary>
public sealed record ProjectileSpec
{
    /// <summary>One world tick, in seconds: a projectile moves on the world tick, so hit-stop never holds it.</summary>
    public const float TickSeconds = TargetStateMachine.DefaultTickSeconds;

    public const float MaxSpeed = 100f;

    public const float MaxRadius = 2f;

    public const float MaxMuzzleHeight = 5f;

    /// <summary>Metres per second.</summary>
    public float Speed { get; init; } = 16f;

    /// <summary>How far it flies from the caster, in metres; the line zone is this long.</summary>
    public float Range { get; init; } = 16f;

    /// <summary>A target whose body comes this close to its line of flight is touched; the line zone is twice this wide.</summary>
    public float Radius { get; init; } = 0.3f;

    /// <summary>A target whose feet are more than this far above the caster's floor is out of reach (at least <see cref="ZoneShape.MinHeight"/>).</summary>
    public float Height { get; init; } = ZoneShape.DefaultHeight;

    /// <summary>Where it flies above the caster's floor: what it is drawn at and what walls block it at.</summary>
    public float MuzzleHeight { get; init; } = 1.2f;

    /// <summary>Metres it moves per world tick.</summary>
    public float StepDistance => Speed * TickSeconds;

    /// <summary>World ticks from its first active tick to reaching its range.</summary>
    public int FlightTicks => (int)MathF.Ceiling(Range / StepDistance - 1e-3f);

    /// <summary>Its telegraph's footprint: a rectangle from the caster along the line of fire, 2 x <see cref="Radius"/> wide and <see cref="Range"/> long.</summary>
    public ZoneShape LineZone => ZoneShape.Rectangle(2f * Radius, Range) with { Height = Height };

    /// <summary>
    /// A copy with bad values fixed, one problem line each: speed above 0 and at most <see cref="MaxSpeed"/>, range
    /// above 0 and at most <see cref="EnemyAttack.MaxRange"/>, radius above 0 and at most <see cref="MaxRadius"/>,
    /// height at least <see cref="ZoneShape.MinHeight"/> (non-finite: the default) and muzzle height 0 to
    /// <see cref="MaxMuzzleHeight"/>; anything else falls back to the default.
    /// </summary>
    public ProjectileSpec Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var defaults = new ProjectileSpec();
        float Positive(float value, float max, float fallback, string name)
        {
            if (value > 0f && value <= max) return value;
            found.Add($"projectile {name} {value} must be above 0 and at most {max}; using {fallback}");
            return fallback;
        }
        var speed = Positive(Speed, MaxSpeed, defaults.Speed, nameof(Speed));
        var range = Positive(Range, EnemyAttack.MaxRange, defaults.Range, nameof(Range));
        var radius = Positive(Radius, MaxRadius, defaults.Radius, nameof(Radius));
        var height = Height;
        if (!float.IsFinite(height))
        {
            found.Add($"projectile {nameof(Height)} {height} must be finite; using {defaults.Height}");
            height = defaults.Height;
        }
        else if (height < ZoneShape.MinHeight)
        {
            found.Add($"projectile {nameof(Height)} {height} is below the minimum {ZoneShape.MinHeight} m (a jump would escape it); using {ZoneShape.MinHeight}");
            height = ZoneShape.MinHeight;
        }
        var muzzle = MuzzleHeight;
        if (!(muzzle >= 0f && muzzle <= MaxMuzzleHeight))
        {
            found.Add($"projectile {nameof(MuzzleHeight)} {muzzle} must be 0 to {MaxMuzzleHeight}; using {defaults.MuzzleHeight}");
            muzzle = defaults.MuzzleHeight;
        }
        problems = found;
        return this with { Speed = speed, Range = range, Radius = radius, Height = height, MuzzleHeight = muzzle };
    }
}

/// <summary>Why a projectile ended.</summary>
public enum ProjectileEnd
{
    /// <summary>Still flying.</summary>
    None,

    /// <summary>It passed the end of its range.</summary>
    Range,

    /// <summary>A wall stopped it.</summary>
    Wall,

    /// <summary>It reached a target: a hit, a block, a perfect guard or a guard break (anything but a dodge's invulnerability).</summary>
    Target,

    /// <summary>Its node left the game.</summary>
    Removed,
}

/// <summary>
/// One projectile's flight, engine-free: it starts on the caster's locked pose (its aim locked when the line zone
/// appeared), moves <see cref="ProjectileSpec.StepDistance"/> along that facing every world tick, and ends at its
/// range, on a wall, or on the first target it reaches with any outcome but a dodge's invulnerability (<see cref="EndsOn"/>).
/// A target is touched when its body comes within the radius of the stretch flown on that tick, inside the line zone.
/// </summary>
public sealed class ProjectileFlight
{
    // Float tolerance so a body exactly touching the edge counts, as for zones.
    private const float Epsilon = 1e-4f;

    /// <param name="spec">Sanitized here (<see cref="Problems"/>).</param>
    /// <param name="caster">The caster's locked pose: the start and the direction of flight.</param>
    /// <param name="floorY">The caster's floor height; target heights count from it.</param>
    public ProjectileFlight(ProjectileSpec spec, BodyPose caster, float floorY = 0f)
    {
        Spec = spec.Sanitized(out var problems);
        Problems = problems;
        Origin = caster.Position;
        Yaw = caster.Yaw;
        Forward = caster.Forward;
        FloorY = floorY;
    }

    public ProjectileSpec Spec { get; }

    public IReadOnlyList<string> Problems { get; }

    public Vector2 Origin { get; }

    public float Yaw { get; }

    /// <summary>The direction of flight, unit length.</summary>
    public Vector2 Forward { get; }

    public float FloorY { get; }

    /// <summary>Metres flown from <see cref="Origin"/>.</summary>
    public float Travelled { get; private set; }

    /// <summary>Metres flown when the latest step began.</summary>
    public float StepStart { get; private set; }

    public Vector2 Position => Origin + Forward * Travelled;

    public ProjectileEnd Ended { get; private set; }

    public bool Done => Ended != ProjectileEnd.None;

    /// <summary>The latest step reached the end of the range: after its touches are claimed, end it with <see cref="ProjectileEnd.Range"/>.</summary>
    public bool AtRange => Travelled >= Spec.Range - Epsilon;

    /// <summary>One world tick of flight: moves one step, up to the range. Does nothing once it ended.</summary>
    public void Step()
    {
        if (Done) return;
        StepStart = Travelled;
        Travelled = MathF.Min(Travelled + Spec.StepDistance, Spec.Range);
    }

    /// <summary>A wall <paramref name="distance"/> metres from <see cref="Origin"/> stops this step there (only if it is closer than where the step got to).</summary>
    public void StopAt(float distance)
    {
        if (Done || !float.IsFinite(distance)) return;
        Travelled = Math.Clamp(distance, StepStart, Travelled);
    }

    /// <summary>
    /// Whether a round body (<paramref name="feet"/> on the ground, <paramref name="bodyRadius"/>) is touched by the
    /// stretch flown on the latest step: its feet are no lower than the zone tolerance below the floor and no higher
    /// than <see cref="ProjectileSpec.Height"/> above it, it is within the radius of the line of flight, and
    /// along the line it overlaps that stretch.
    /// </summary>
    public bool Touches(Vector2 feet, float feetY, float bodyRadius)
    {
        if (Done) return false;
        var above = feetY - FloorY;
        if (!(above >= -PlacedZone.BelowFloorTolerance && above <= Spec.Height)) return false;
        var r = float.IsFinite(bodyRadius) ? MathF.Max(bodyRadius, 0f) : 0f;
        var local = feet - Origin;
        var along = Vector2.Dot(local, Forward);
        var across = MathF.Abs(local.X * Forward.Y - local.Y * Forward.X);
        return across <= Spec.Radius + r + Epsilon && along >= StepStart - r - Epsilon && along <= Travelled + r + Epsilon;
    }

    /// <summary>Ends the flight (the first reason sticks).</summary>
    public void End(ProjectileEnd reason)
    {
        if (Done || reason == ProjectileEnd.None) return;
        Ended = reason;
    }

    /// <summary>A resolved hit ends the projectile unless the target was in a dodge's invulnerable window, which it passes through.</summary>
    public static bool EndsOn(HitOutcome outcome) => outcome != HitOutcome.Invulnerable;
}
