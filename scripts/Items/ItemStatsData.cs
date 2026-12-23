using Ashgate.Combat.Items;
using Godot;

namespace Ashgate.Items;

/// <summary>One rarity's gear stats inside an <see cref="ItemFile"/>. Mirrors <see cref="ItemStats"/>, which holds the rules.</summary>
public partial class ItemStatsData : Resource
{
    [Export(PropertyHint.Range, "0,10000,1")] public int MaxMp { get; set; }

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int SkillDamagePercent { get; set; }

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int SkillMpCostCutPercent { get; set; }

    [Export(PropertyHint.Range, "0,100,1,suffix:%")] public int SkillCooldownCutPercent { get; set; }

    /// <summary>Added to the perfect-guard Wrath roll's low end, in gauge points.</summary>
    [Export(PropertyHint.Range, "0,10000,1")] public int WrathRollMinAdd { get; set; }

    /// <summary>Added to the perfect-guard Wrath roll's high end, in gauge points.</summary>
    [Export(PropertyHint.Range, "0,10000,1")] public int WrathRollMaxAdd { get; set; }

    public ItemStats ToStats() => new()
    {
        MaxMp = MaxMp,
        SkillDamagePercent = SkillDamagePercent,
        SkillMpCostCutPercent = SkillMpCostCutPercent,
        SkillCooldownCutPercent = SkillCooldownCutPercent,
        WrathRollMinAdd = WrathRollMinAdd,
        WrathRollMaxAdd = WrathRollMaxAdd,
    };
}
