using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Godot;

namespace Ashgate.Enemies;

/// <summary>
/// One enemy attack as a text sub-resource. Mirrors <see cref="EnemyAttack"/>, which holds the rules;
/// <see cref="EnemyAttack.Sanitized"/> (run by the brain) fixes bad values. Ticks are the enemy's own ticks.
/// </summary>
public partial class EnemyAttackData : Resource
{
    private static readonly EnemyAttack Defaults = new();

    /// <summary>The attack's id in the hit pipeline: one id is one set of attack data.</summary>
    [Export] public string Id { get; set; } = "";

    /// <summary>All of them show and hit together.</summary>
    [Export] public EnemyZoneData[] Zones { get; set; } = [];

    /// <summary>The zones' lead; raised to the colour's minimum (24 red, 36 orange).</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int WindupTicks { get; set; } = Defaults.WindupTicks;

    [Export(PropertyHint.Range, "1,600,1,suffix:ticks")] public int ActiveTicks { get; set; } = Defaults.ActiveTicks;

    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int RecoveryTicks { get; set; } = Defaults.RecoveryTicks;

    /// <summary>Counted from the first active tick.</summary>
    [Export(PropertyHint.Range, "0,3600,1,suffix:ticks")] public int CooldownTicks { get; set; } = Defaults.CooldownTicks;

    [Export(PropertyHint.Range, "0,1000,1")] public int Damage { get; set; } = Defaults.Damage;

    /// <summary>Below 0: the attack's damage.</summary>
    [Export(PropertyHint.Range, "-1,1000,1")] public int PoiseDamage { get; set; } = -1;

    /// <summary>Orange zones, which break guards; otherwise red.</summary>
    [Export] public bool GuardBreak { get; set; }

    /// <summary>It starts only on a target whose centre is this close.</summary>
    [Export(PropertyHint.Range, "0.1,50,0.05,suffix:m")] public float Range { get; set; } = Defaults.Range;

    [ExportGroup("Hit reaction")]
    [Export(PropertyHint.Range, "0,30,1,suffix:ticks")] public int HitStopTicks { get; set; }

    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")] public float KnockbackDistance { get; set; }

    [Export(PropertyHint.Range, "1,60,1,suffix:ticks")] public int KnockbackTicks { get; set; } = HitReaction.DefaultKnockbackTicks;

    /// <summary>A landed hit floors the player instead of flinching them.</summary>
    [Export] public bool KnocksDown { get; set; }

    /// <summary>Set: the attack fires this shot on its first active tick, and its zone is the shot's line (the zones above are ignored).</summary>
    [ExportGroup("")]
    [Export] public EnemyProjectileData? Projectile { get; set; }

    public EnemyAttack ToAttack() => new()
    {
        Id = Id ?? "",
        Zones = (Zones ?? []).Where(z => z is not null).Select(z => z.ToZone()).ToList(),
        WindupTicks = WindupTicks,
        ActiveTicks = ActiveTicks,
        RecoveryTicks = RecoveryTicks,
        CooldownTicks = CooldownTicks,
        Damage = Damage,
        PoiseDamage = PoiseDamage < 0 ? null : PoiseDamage,
        GuardBreak = GuardBreak,
        Range = Range,
        Reaction = new HitReaction(HitStopTicks, KnockbackDistance, KnockbackTicks, KnocksDown),
        Projectile = Projectile?.ToSpec(),
    };
}
