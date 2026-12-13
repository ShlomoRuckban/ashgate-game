using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>One skill's place in a class's tree, as a text resource (a sub-resource of <see cref="SkillTreeFile"/>). Mirrors <see cref="SkillTreeEntry"/>.</summary>
public partial class SkillTreeEntryData : Resource
{
    [Export] public string SkillId { get; set; } = "";

    [Export(PropertyHint.Range, "1,20,1")] public int RequiredLevel { get; set; } = new SkillTreeEntry().RequiredLevel;

    /// <summary>Another skill that must be learned first; empty for none.</summary>
    [Export] public string PrerequisiteSkillId { get; set; } = "";

    /// <summary>The rank the prerequisite needs.</summary>
    [Export(PropertyHint.Range, "1,10,1")] public int PrerequisiteRank { get; set; } = 1;

    public SkillTreeEntry ToEntry() => new()
    {
        SkillId = SkillId,
        RequiredLevel = RequiredLevel,
        Prerequisite = string.IsNullOrEmpty(PrerequisiteSkillId) ? null : new SkillPrerequisite(PrerequisiteSkillId, PrerequisiteRank),
    };
}
