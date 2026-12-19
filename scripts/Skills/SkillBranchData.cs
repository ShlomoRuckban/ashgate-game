using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>An advanced branch's placeholder name and look, as a text resource (a sub-resource of <see cref="SkillTreeFile"/>). Mirrors <see cref="SkillBranchInfo"/>.</summary>
public partial class SkillBranchData : Resource
{
    [Export] public SkillSection Section { get; set; } = SkillSection.BranchA;

    [Export] public string Name { get; set; } = "";

    [Export(PropertyHint.MultilineText)] public string Description { get; set; } = "";

    /// <summary>Once chosen, the character carries the shield on its back.</summary>
    [Export] public bool ShieldOnBack { get; set; }

    public SkillBranchInfo ToInfo() => new() { Section = Section, Name = Name, Description = Description, ShieldOnBack = ShieldOnBack };
}
