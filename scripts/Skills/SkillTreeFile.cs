using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Skills;

/// <summary>
/// A class's skill tree as a text resource in <c>config/skills/</c> (the Warrior's is <c>warrior_tree.tres</c>). Mirrors
/// <see cref="SkillTreeData"/>, which holds the rules; <see cref="SkillTreeData.Sanitized"/> fixes bad values.
/// </summary>
public partial class SkillTreeFile : Resource
{
    private static readonly SkillTreeData Defaults = new();

    [Export] public string ClassId { get; set; } = Defaults.ClassId;

    /// <summary>The level the advanced branch opens at.</summary>
    [Export(PropertyHint.Range, "1,20,1")] public int AdvancedLevel { get; set; } = Defaults.AdvancedLevel;

    [Export(PropertyHint.Range, "1,10,1")] public int PointsPerRank { get; set; } = Defaults.PointsPerRank;

    [Export] public SkillTreeEntryData[] Entries { get; set; } = [];

    /// <summary>The advanced branches' names and looks.</summary>
    [Export] public SkillBranchData[] Branches { get; set; } = [];

    /// <summary>The tree as engine-free data, not sanitized yet; a missing entry is dropped with a line in <paramref name="problems"/>.</summary>
    public SkillTreeData ToData(List<string> problems) => new()
    {
        ClassId = ClassId,
        AdvancedLevel = AdvancedLevel,
        PointsPerRank = PointsPerRank,
        Entries = (Entries ?? []).Select((entry, i) =>
        {
            if (entry is not null) return entry.ToEntry();
            problems.Add($"tree {ClassId}: entry {i + 1} is missing; dropped");
            return null;
        }).OfType<SkillTreeEntry>().ToArray(),
        Branches = (Branches ?? []).Select((branch, i) =>
        {
            if (branch is not null) return branch.ToInfo();
            problems.Add($"tree {ClassId}: branch {i + 1} is missing; dropped");
            return null;
        }).OfType<SkillBranchInfo>().ToArray(),
    };
}
