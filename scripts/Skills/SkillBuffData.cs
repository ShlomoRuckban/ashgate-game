using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>An ultimate's timed buff as a text resource (a sub-resource of <see cref="SkillFile"/>). Mirrors <see cref="UltimateBuff"/>.</summary>
public partial class SkillBuffData : Resource
{
    private static readonly UltimateBuff Defaults = new();

    /// <summary>Percent added to the damage of every skill started and basic attack opened while it runs.</summary>
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int DamagePercent { get; set; } = Defaults.DamagePercent;

    /// <summary>Percent taken off every landed hit on the user while it runs.</summary>
    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int DamageResistancePercent { get; set; } = Defaults.DamageResistancePercent;

    [Export(PropertyHint.Range, "1,36000,1,suffix:ticks")] public int DurationTicks { get; set; } = Defaults.DurationTicks;

    public UltimateBuff ToBuff() => new()
    {
        DamagePercent = DamagePercent,
        DamageResistancePercent = DamageResistancePercent,
        DurationTicks = DurationTicks,
    };
}
