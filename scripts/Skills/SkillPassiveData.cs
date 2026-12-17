using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// One rank of a passive skill's effects, as a text resource (a sub-resource of <see cref="SkillFile"/>). Mirrors
/// <see cref="PassiveEffects"/>: absolute values for that rank, not changes on the rank below.
/// </summary>
public partial class SkillPassiveData : Resource
{
    [Export(PropertyHint.Range, "0,10000,1")] public int MaxHp { get; set; }

    [Export(PropertyHint.Range, "0,10000,1")] public int MaxMp { get; set; }

    /// <summary>Percent added to the damage of every skill use and basic attack.</summary>
    [Export(PropertyHint.Range, "0,1000,1,suffix:%")] public int DamagePercent { get; set; }

    /// <summary>Percent taken off every landed hit on the player.</summary>
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int DamageResistancePercent { get; set; }

    /// <summary>Added to the low end of the perfect-guard Wrath roll range, in gauge points.</summary>
    [Export(PropertyHint.Range, "-10000,10000,1")] public int WrathRollMinAdd { get; set; }

    /// <summary>Added to the high end of the perfect-guard Wrath roll range, in gauge points.</summary>
    [Export(PropertyHint.Range, "-10000,10000,1")] public int WrathRollMaxAdd { get; set; }

    /// <summary>Ticks added to a skill guard's perfect-guard window (only a skill that has one).</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:ticks")] public int PerfectGuardTicks { get; set; }

    public PassiveEffects ToEffects() => new()
    {
        MaxHp = MaxHp,
        MaxMp = MaxMp,
        DamagePercent = DamagePercent,
        DamageResistancePercent = DamageResistancePercent,
        WrathRollMinAdd = WrathRollMinAdd,
        WrathRollMaxAdd = WrathRollMaxAdd,
        PerfectGuardTicks = PerfectGuardTicks,
    };
}
