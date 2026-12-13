using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Skills;

/// <summary>
/// One hit of a skill: its own live ticks, hitbox, damage and reaction. Each hit opens its own
/// activation, so a later hit of the same skill can hit a target the earlier one already hit.
/// Ticks count from the skill's first tick, like <see cref="AttackData"/>'s windows.
/// </summary>
public sealed record SkillHit
{
    /// <summary>Ticks the hitbox is live, inside the skill's active ticks (sanitizing clips it there).</summary>
    public TickWindow Window { get; init; } = new(6, 8);

    public int Damage { get; init; } = 10;

    /// <summary>Hitbox centre in body space: X right, Y up, -Z forward (the facing).</summary>
    public Vector3 HitboxOffset { get; init; } = new(0f, 1f, -1.1f);

    /// <summary>Hitbox box size in body space (full extents).</summary>
    public Vector3 HitboxSize { get; init; } = new(1.6f, 1.2f, 1.4f);

    /// <summary><see cref="AttackKind.Basic"/>, <see cref="AttackKind.Launcher"/> or <see cref="AttackKind.Slam"/>; the down attack isn't a skill hit.</summary>
    public AttackKind Kind { get; init; } = AttackKind.Basic;

    /// <summary>World ticks a landed hit freezes the attacker and the target (0 = none).</summary>
    public int HitStopTicks { get; init; }

    /// <summary>How far a landed hit moves the target, in metres (0 = none); a pull-in moves at most this far.</summary>
    public float KnockbackDistance { get; init; }

    /// <summary>Ticks of the target's clock the knockback takes, after the hit-stop.</summary>
    public int KnockbackTicks { get; init; } = HitReaction.DefaultKnockbackTicks;

    /// <summary>Which way the knockback moves the target (M5.1c): away, pulled in, or knocked aside.</summary>
    public KnockbackMode Mode { get; init; } = KnockbackMode.Away;

    /// <summary>For a pull-in, how far in front of the attacker the target stops, metres.</summary>
    public float PullStopDistance { get; init; }

    /// <summary>Goes through a raised guard (an orange attack).</summary>
    public bool GuardBreak { get; init; }

    /// <summary>Poise a landed hit takes; null = the damage.</summary>
    public int? PoiseDamage { get; init; }

    /// <summary>Break gauge a landed hit takes off a boss; null = the damage.</summary>
    public int? BreakDamage { get; init; }

    /// <summary>A launcher hit launches the target to its launch height times this (M5.1c).</summary>
    public float LaunchHeightFactor { get; init; } = 1f;

    /// <summary>The hit-stop and knockback this hit's landed hits cause.</summary>
    public HitReaction Reaction => new(HitStopTicks, KnockbackDistance, KnockbackTicks, false, Mode, PullStopDistance);

    /// <summary>The spec the resolver registers for this hit under <paramref name="attackId"/>.</summary>
    public AttackSpec ToSpec(string attackId) =>
        new(attackId, Damage, GuardBreak, Reaction, Kind, GuardSource.Caster, PoiseDamage, true, BreakDamage, LaunchHeightFactor);

    /// <summary>
    /// A copy where every invalid value is back at its default, with one line per fix, each starting
    /// with <paramref name="name"/>. The window is clipped to <paramref name="activeTicks"/> (the skill's
    /// active ticks); a window outside them becomes the whole of them.
    /// </summary>
    public SkillHit Sanitized(string name, TickWindow activeTicks, out List<string> problems)
    {
        var d = new SkillHit();
        var found = new List<string>();

        int AtLeast(int value, int min, int fallback, string field)
        {
            if (value >= min) return value;
            found.Add($"{name} {field} {value} must be {min} or more; using {fallback}");
            return fallback;
        }

        float Capped(float value, float max, float fallback, string field)
        {
            if (!float.IsFinite(value) || value < 0)
            {
                found.Add($"{name} {field} {value} must be 0 or more; using {fallback}");
                return fallback;
            }
            if (value <= max) return value;
            found.Add($"{name} {field} {value} must be at most {max}; using {max}");
            return max;
        }

        var window = new TickWindow(Math.Max(Window.Start, activeTicks.Start), Math.Min(Window.End, activeTicks.End));
        if (window != Window)
        {
            if (window.IsEmpty) window = activeTicks;
            found.Add($"{name} {nameof(Window)} {Window.Start}-{Window.End} must lie within the active ticks {activeTicks.Start}-{activeTicks.End}; using {window.Start}-{window.End}");
        }

        var size = HitboxSize;
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || !float.IsFinite(size.Z) || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
        {
            found.Add($"{name} {nameof(HitboxSize)} {size} must be above 0 on every axis; using {d.HitboxSize}");
            size = d.HitboxSize;
        }

        var offset = HitboxOffset;
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z))
        {
            found.Add($"{name} {nameof(HitboxOffset)} {offset} must be finite; using {d.HitboxOffset}");
            offset = d.HitboxOffset;
        }
        else
        {
            var reach = new Vector3(AttackData.MaxHitboxReach);
            var capped = Vector3.Clamp(offset, -reach, reach);
            if (capped != offset) found.Add($"{name} {nameof(HitboxOffset)} {offset} must be within {AttackData.MaxHitboxReach} on every axis; using {capped}");
            offset = capped;
        }

        var kind = Kind;
        if (kind is not (AttackKind.Basic or AttackKind.Launcher or AttackKind.Slam))
        {
            found.Add($"{name} {nameof(Kind)} {kind} must be Basic, Launcher or Slam; using {AttackKind.Basic}");
            kind = AttackKind.Basic;
        }

        var hitStop = AtLeast(HitStopTicks, 0, d.HitStopTicks, nameof(HitStopTicks));
        if (hitStop > HitReaction.MaxHitStopTicks)
        {
            found.Add($"{name} {nameof(HitStopTicks)} {hitStop} must be at most {HitReaction.MaxHitStopTicks}; using {HitReaction.MaxHitStopTicks}");
            hitStop = HitReaction.MaxHitStopTicks;
        }

        var knockbackTicks = AtLeast(KnockbackTicks, 1, d.KnockbackTicks, nameof(KnockbackTicks));
        if (knockbackTicks > HitReaction.MaxKnockbackTicks)
        {
            found.Add($"{name} {nameof(KnockbackTicks)} {knockbackTicks} must be at most {HitReaction.MaxKnockbackTicks}; using {HitReaction.MaxKnockbackTicks}");
            knockbackTicks = HitReaction.MaxKnockbackTicks;
        }

        var mode = Mode;
        if (!Enum.IsDefined(mode))
        {
            found.Add($"{name} {nameof(Mode)} {(int)mode} is unknown; using {KnockbackMode.Away}");
            mode = KnockbackMode.Away;
        }

        // Only a pull-in reads the stop; the resolver's limits apply to it.
        var stop = PullStopDistance;
        if (mode == KnockbackMode.PullIn)
        {
            if (!float.IsFinite(stop) || stop < HitReaction.MinPullStopDistance || stop > HitReaction.MaxPullStopDistance)
            {
                var fixedStop = float.IsFinite(stop) ? Math.Clamp(stop, HitReaction.MinPullStopDistance, HitReaction.MaxPullStopDistance) : HitReaction.MinPullStopDistance;
                found.Add($"{name} {nameof(PullStopDistance)} {stop} must be {HitReaction.MinPullStopDistance} to {HitReaction.MaxPullStopDistance} for a pull-in; using {fixedStop}");
                stop = fixedStop;
            }
        }
        else if (stop != 0f)
        {
            found.Add($"{name} {nameof(PullStopDistance)} {stop} is only for a pull-in; using 0");
            stop = 0f;
        }

        var factor = LaunchHeightFactor;
        var clampedFactor = AttackSpec.ClampLaunchHeightFactor(factor);
        if (clampedFactor != factor)
        {
            found.Add($"{name} {nameof(LaunchHeightFactor)} {factor} must be {AttackSpec.MinLaunchHeightFactor} to {AttackSpec.MaxLaunchHeightFactor}; using {clampedFactor}");
            factor = clampedFactor;
        }

        int? Optional(int? value, string field)
        {
            if (value is not { } v || v >= 0) return value;
            found.Add($"{name} {field} {v} must be 0 or more; using the damage");
            return null;
        }

        var result = new SkillHit
        {
            Window = window,
            Damage = AtLeast(Damage, 0, d.Damage, nameof(Damage)),
            HitboxOffset = offset,
            HitboxSize = size,
            Kind = kind,
            HitStopTicks = hitStop,
            KnockbackDistance = Capped(KnockbackDistance, HitReaction.MaxKnockbackDistance, d.KnockbackDistance, nameof(KnockbackDistance)),
            KnockbackTicks = knockbackTicks,
            Mode = mode,
            PullStopDistance = stop,
            GuardBreak = GuardBreak,
            PoiseDamage = Optional(PoiseDamage, nameof(PoiseDamage)),
            BreakDamage = Optional(BreakDamage, nameof(BreakDamage)),
            LaunchHeightFactor = factor,
        };
        problems = found;
        return result;
    }
}
