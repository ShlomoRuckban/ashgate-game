using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// One hit of a skill as a text resource (a sub-resource of <see cref="SkillFile"/>). Ticks count from the skill's
/// first tick (0). Mirrors <see cref="SkillHit"/>, which holds the rules; sanitizing fixes bad values.
/// </summary>
public partial class SkillHitData : Resource
{
    private static readonly SkillHit Defaults = new();

    /// <summary>First tick the hit is live.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:tick")] public int WindowStart { get; set; } = Defaults.Window.Start;

    /// <summary>Last tick the hit is live (below the start: never).</summary>
    [Export(PropertyHint.Range, "-1,600,1,suffix:tick")] public int WindowEnd { get; set; } = Defaults.Window.End;

    [Export(PropertyHint.Range, "0,100000,1")] public int Damage { get; set; } = Defaults.Damage;

    /// <summary>Hitbox centre in body space: X right, Y up, -Z forward.</summary>
    [Export(PropertyHint.None, "suffix:m")] public Vector3 HitboxOffset { get; set; } = ToGodot(Defaults.HitboxOffset);

    /// <summary>Hitbox size (full extents).</summary>
    [Export(PropertyHint.None, "suffix:m")] public Vector3 HitboxSize { get; set; } = ToGodot(Defaults.HitboxSize);

    [Export] public AttackKind Kind { get; set; } = Defaults.Kind;

    /// <summary>World ticks a landed hit freezes the attacker and the target.</summary>
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int HitStopTicks { get; set; } = Defaults.HitStopTicks;

    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float KnockbackDistance { get; set; } = Defaults.KnockbackDistance;

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int KnockbackTicks { get; set; } = Defaults.KnockbackTicks;

    /// <summary>Away, pull in, or knock aside.</summary>
    [Export] public KnockbackMode Mode { get; set; } = Defaults.Mode;

    /// <summary>A pull-in stops the target this far from the attacker.</summary>
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float PullStopDistance { get; set; } = Defaults.PullStopDistance;

    [Export] public bool GuardBreak { get; set; } = Defaults.GuardBreak;

    /// <summary>Poise a landed hit takes; below 0: the damage.</summary>
    [Export(PropertyHint.Range, "-1,100000,1")] public int PoiseDamage { get; set; } = -1;

    /// <summary>Break gauge a landed hit takes; below 0: the damage.</summary>
    [Export(PropertyHint.Range, "-1,100000,1")] public int BreakDamage { get; set; } = -1;

    /// <summary>A launcher hit launches to the target's launch height times this.</summary>
    [Export(PropertyHint.Range, "0.5,1.8,0.05")] public float LaunchHeightFactor { get; set; } = Defaults.LaunchHeightFactor;

    public SkillHit ToHit() => new()
    {
        Window = new TickWindow(WindowStart, WindowEnd),
        Damage = Damage,
        HitboxOffset = ToNumerics(HitboxOffset),
        HitboxSize = ToNumerics(HitboxSize),
        Kind = Kind,
        HitStopTicks = HitStopTicks,
        KnockbackDistance = KnockbackDistance,
        KnockbackTicks = KnockbackTicks,
        Mode = Mode,
        PullStopDistance = PullStopDistance,
        GuardBreak = GuardBreak,
        PoiseDamage = PoiseDamage >= 0 ? PoiseDamage : null,
        BreakDamage = BreakDamage >= 0 ? BreakDamage : null,
        LaunchHeightFactor = LaunchHeightFactor,
    };

    internal static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);

    internal static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
}
