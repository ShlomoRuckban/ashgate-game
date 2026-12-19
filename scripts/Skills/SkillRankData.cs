using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// One rank's base data, as a text resource (a sub-resource of <see cref="SkillFile"/>). Mirrors <see cref="SkillRank"/>:
/// absolute values, where below 0 (the default) keeps the rank below's.
/// </summary>
public partial class SkillRankData : Resource
{
    /// <summary>MP cost at this rank; below 0: the rank below's.</summary>
    [Export(PropertyHint.Range, "-1,10000,1")] public int MpCost { get; set; } = -1;

    /// <summary>Cooldown at this rank; below 0: the rank below's.</summary>
    [Export(PropertyHint.Range, "-1,36000,1,suffix:ticks")] public int CooldownTicks { get; set; } = -1;

    /// <summary>
    /// Damage of each hit at this rank (the skill's hits, then the ranks' extra hits up to this one); an entry below 0, or
    /// a missing one, keeps the rank below's.
    /// </summary>
    [Export] public int[] HitDamage { get; set; } = [];

    [Export] public SkillHitData[] ExtraHits { get; set; } = [];

    public SkillRank ToRank(List<string> problems, string name) => new()
    {
        MpCost = MpCost >= 0 ? MpCost : null,
        CooldownTicks = CooldownTicks >= 0 ? CooldownTicks : null,
        HitDamage = (HitDamage ?? []).Select(d => d >= 0 ? d : (int?)null).ToArray(),
        ExtraHits = SkillFile.ReadHits(ExtraHits, problems, $"{name} extra hit"),
    };
}
