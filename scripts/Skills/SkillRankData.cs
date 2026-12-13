using System.Collections.Generic;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>What reaching one rank changes, as a text resource (a sub-resource of <see cref="SkillFile"/>). Mirrors <see cref="SkillRankChange"/>.</summary>
public partial class SkillRankData : Resource
{
    [Export(PropertyHint.Range, "-100,1000,1,suffix:%")] public int DamagePercent { get; set; }

    [Export(PropertyHint.Range, "-36000,36000,1,suffix:ticks")] public int CooldownTicks { get; set; }

    [Export] public SkillHitData[] ExtraHits { get; set; } = [];

    public SkillRankChange ToChange(List<string> problems, string name) => new()
    {
        DamagePercent = DamagePercent,
        CooldownTicks = CooldownTicks,
        ExtraHits = SkillFile.ReadHits(ExtraHits, problems, $"{name} extra hit"),
    };
}
