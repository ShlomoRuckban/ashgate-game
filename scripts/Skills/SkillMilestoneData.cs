using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>A milestone rank and its two modifiers, as a text resource. Mirrors <see cref="SkillMilestone"/>.</summary>
public partial class SkillMilestoneData : Resource
{
    [Export(PropertyHint.Range, "2,10,1")] public int Rank { get; set; } = new SkillMilestone().Rank;

    [Export] public SkillModifierData[] Options { get; set; } = [];

    public SkillMilestone ToMilestone(List<string> problems, string name) => new()
    {
        Rank = Rank,
        Options = (Options ?? []).Select((option, i) =>
        {
            if (option is not null) return option.ToModifier(problems, $"{name} option {i + 1}");
            problems.Add($"{name} option {i + 1} is missing; using a default modifier");
            return new SkillModifier();
        }).ToArray(),
    };
}
