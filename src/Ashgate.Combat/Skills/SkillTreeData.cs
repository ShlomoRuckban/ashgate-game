using Ashgate.Combat.Progress;

namespace Ashgate.Combat.Skills;

/// <summary>A skill that must be learned at <see cref="Rank"/> or higher before another skill can be unlocked.</summary>
public sealed record SkillPrerequisite(string SkillId, int Rank = 1);

/// <summary>
/// One entry of a class's skill tree: a skill, the level it needs and an optional prerequisite. The section
/// (base, branch A, branch B) comes from the skill's own <see cref="SkillData.Section"/>.
/// </summary>
public sealed record SkillTreeEntry
{
    public string SkillId { get; init; } = "";

    public int RequiredLevel { get; init; } = 1;

    public SkillPrerequisite? Prerequisite { get; init; }
}

/// <summary>
/// An advanced branch's placeholder name, its one-line description and its look (design.md, Classes), as data, so another
/// identity is a data change. The branch's skills are the skills whose <see cref="SkillData.Section"/> is <see cref="Section"/>.
/// </summary>
public sealed record SkillBranchInfo
{
    public const int MaxNameLength = 40;

    public SkillSection Section { get; init; } = SkillSection.BranchA;

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>Once this branch is chosen the character carries the shield on its back (greybox; real models wait).</summary>
    public bool ShieldOnBack { get; init; }

    /// <summary>The name a branch shows when the data gives none: "Branch A" or "Branch B".</summary>
    public static string DefaultName(SkillSection section) => section == SkillSection.BranchB ? "Branch B" : "Branch A";
}

/// <summary>
/// A class's skill tree (design.md, Skill tree): skills only. Stat bonuses are passive skills (<see cref="SkillRole.Passive"/>),
/// learned and ranked like any skill, never bare stat nodes. <see cref="Sanitized"/> checks the entries against the class's skill data.
/// </summary>
public sealed record SkillTreeData
{
    public const int MaxPointsPerRank = 10;

    public string ClassId { get; init; } = "warrior";

    /// <summary>The only level the data may give <see cref="AdvancedLevel"/>: the backend stores a branch only from level 10.</summary>
    public const int StoredAdvancedLevel = 10;

    /// <summary>The level the advanced branch can be chosen from (design.md, Leveling: level 10); must be <see cref="StoredAdvancedLevel"/>.</summary>
    public int AdvancedLevel { get; init; } = StoredAdvancedLevel;

    /// <summary>Skill points an unlock or a rank-up costs.</summary>
    public int PointsPerRank { get; init; } = 1;

    public IReadOnlyList<SkillTreeEntry> Entries { get; init; } = [];

    /// <summary>The two advanced branches' names and looks; a branch missing here gets <see cref="SkillBranchInfo.DefaultName"/>.</summary>
    public IReadOnlyList<SkillBranchInfo> Branches { get; init; } = [];

    /// <summary>The info of <paramref name="branch"/>: its entry in <see cref="Branches"/>, else a default one with the default name.</summary>
    public SkillBranchInfo BranchInfo(SkillSection branch) =>
        Branches.FirstOrDefault(b => b?.Section == branch) ?? new SkillBranchInfo { Section = branch, Name = SkillBranchInfo.DefaultName(branch) };

    /// <summary>
    /// A copy that fits <paramref name="skills"/> (already sanitized), with one line per fix. Dropped: an entry that
    /// names no skill (the tree holds skills only; stat bonuses are passive skills), a skill of another class, a repeated skill, and a
    /// basic-set skill outside the base section (the basic set starts learned). A basic-set entry needs level 1 and
    /// no prerequisite. A prerequisite is dropped when it names itself, no entry of the tree, a branch skill for a
    /// base skill, the other branch, or closes a loop; its rank is kept within 1 to that skill's max rank. Also
    /// dropped: an ultimate in the base section. A branch skill needs at least <see cref="AdvancedLevel"/>. A base
    /// basic-set skill of the class missing from the entries is added at level 1.
    /// </summary>
    public SkillTreeData Sanitized(IReadOnlyList<SkillData> skills, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(skills);
        var d = new SkillTreeData();
        var found = new List<string>();

        var classId = string.IsNullOrWhiteSpace(ClassId) ? d.ClassId : ClassId;
        if (classId != ClassId) found.Add($"{nameof(ClassId)} is empty; using '{classId}'");

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var advancedLevel = AdvancedLevel;
        if (advancedLevel != StoredAdvancedLevel)
        {
            found.Add($"{nameof(AdvancedLevel)} {advancedLevel} must be {StoredAdvancedLevel} (the backend stores a branch only from there); using {StoredAdvancedLevel}");
            advancedLevel = StoredAdvancedLevel;
        }
        var pointsPerRank = Range(PointsPerRank, 1, MaxPointsPerRank, d.PointsPerRank, nameof(PointsPerRank));

        var byId = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        foreach (var skill in skills)
            if (skill is not null) byId.TryAdd(skill.Id, skill);

        var kept = new List<SkillTreeEntry>();
        var keptIds = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        var entries = Entries ?? [];
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry is null)
            {
                found.Add($"entry {i + 1} is empty; dropped");
                continue;
            }
            if (entry.SkillId is null || !byId.TryGetValue(entry.SkillId, out var skill))
            {
                found.Add($"entry {i + 1} '{entry.SkillId}' is not a skill; dropped (the tree holds skills only: stat bonuses are passive skills)");
                continue;
            }
            if (skill.ClassId != classId)
            {
                found.Add($"{skill.Id} belongs to class '{skill.ClassId}', not '{classId}'; dropped");
                continue;
            }
            if (keptIds.ContainsKey(skill.Id))
            {
                found.Add($"{skill.Id} is in the tree twice; the second entry is dropped");
                continue;
            }
            if (skill.Role == SkillRole.BasicSet && skill.Section != SkillSection.Base)
            {
                found.Add($"{skill.Id} is a basic-set skill in {skill.Section}; dropped (the basic set sits in {SkillSection.Base} and starts learned)");
                continue;
            }
            if (skill.Role == SkillRole.Ultimate && skill.Section == SkillSection.Base)
            {
                found.Add($"{skill.Id} is an ultimate in {SkillSection.Base}; dropped (Wrath and the ultimates come with the advanced branch)");
                continue;
            }

            var level = entry.RequiredLevel;
            if (level < 1 || level > LevelTuning.LevelCap)
            {
                var clamped = Math.Clamp(level, 1, LevelTuning.LevelCap);
                found.Add($"{skill.Id} {nameof(SkillTreeEntry.RequiredLevel)} {level} must be 1 to {LevelTuning.LevelCap}; using {clamped}");
                level = clamped;
            }
            if (skill.Role == SkillRole.BasicSet && level != 1)
            {
                found.Add($"{skill.Id} is a basic-set skill, learned from level 1; {nameof(SkillTreeEntry.RequiredLevel)} {level} becomes 1");
                level = 1;
            }
            if (skill.Section != SkillSection.Base && level < advancedLevel)
            {
                found.Add($"{skill.Id} is a {skill.Section} skill; {nameof(SkillTreeEntry.RequiredLevel)} {level} is below the advanced level, using {advancedLevel}");
                level = advancedLevel;
            }
            kept.Add(entry with { SkillId = skill.Id, RequiredLevel = level });
            keptIds.Add(skill.Id, skill);
        }

        foreach (var skill in skills)
        {
            if (skill is null || !ReferenceEquals(byId[skill.Id], skill) || keptIds.ContainsKey(skill.Id)) continue;
            if (skill.Role != SkillRole.BasicSet || skill.Section != SkillSection.Base || skill.ClassId != classId) continue;
            found.Add($"{skill.Id} is a basic-set skill missing from the tree; added at level 1 (the basic set starts learned)");
            kept.Add(new SkillTreeEntry { SkillId = skill.Id });
            keptIds.Add(skill.Id, skill);
        }

        var prerequisites = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < kept.Count; i++)
        {
            var entry = kept[i];
            if (entry.Prerequisite is not { } pre) continue;
            var skill = keptIds[entry.SkillId];
            var drop = PrerequisiteProblem(skill, pre, keptIds, prerequisites);
            if (drop is not null)
            {
                found.Add($"{skill.Id} prerequisite '{pre.SkillId}' {drop}; dropped");
                kept[i] = entry with { Prerequisite = null };
                continue;
            }
            var maxRank = keptIds[pre.SkillId].MaxRank;
            if (pre.Rank < 1 || pre.Rank > maxRank)
            {
                var rank = Math.Clamp(pre.Rank, 1, maxRank);
                found.Add($"{skill.Id} prerequisite '{pre.SkillId}' rank {pre.Rank} must be 1 to {maxRank}; using {rank}");
                kept[i] = entry with { Prerequisite = pre with { Rank = rank } };
            }
            prerequisites[skill.Id] = pre.SkillId;
        }

        var branches = SanitizedBranches(found);
        problems = found;
        return this with
        {
            ClassId = classId, AdvancedLevel = advancedLevel, PointsPerRank = pointsPerRank, Entries = kept.ToArray(), Branches = branches,
        };
    }

    /// <summary>
    /// The branch infos with an empty entry, a base-section entry and a second entry for the same branch dropped, and an empty
    /// or too long name replaced; one line each.
    /// </summary>
    private SkillBranchInfo[] SanitizedBranches(List<string> found)
    {
        var kept = new List<SkillBranchInfo>();
        var list = Branches ?? [];
        for (var i = 0; i < list.Count; i++)
        {
            var info = list[i];
            if (info is null)
            {
                found.Add($"branch {i + 1} is empty; dropped");
                continue;
            }
            if (info.Section is not (SkillSection.BranchA or SkillSection.BranchB))
            {
                found.Add($"branch {i + 1} names section {info.Section}, not an advanced branch; dropped");
                continue;
            }
            if (kept.Any(k => k.Section == info.Section))
            {
                found.Add($"{info.Section} is described twice; the second entry is dropped");
                continue;
            }
            var name = info.Name?.Trim() ?? "";
            if (name.Length == 0 || name.Length > SkillBranchInfo.MaxNameLength)
            {
                var fallback = SkillBranchInfo.DefaultName(info.Section);
                found.Add($"{info.Section} name '{info.Name}' must be 1 to {SkillBranchInfo.MaxNameLength} characters; using '{fallback}'");
                name = fallback;
            }
            kept.Add(info with { Name = name, Description = info.Description ?? "" });
        }
        return kept.ToArray();
    }

    private static string? PrerequisiteProblem(
        SkillData skill, SkillPrerequisite pre, Dictionary<string, SkillData> entries, Dictionary<string, string> prerequisites)
    {
        if (skill.Role == SkillRole.BasicSet) return "is set on a basic-set skill, which starts learned";
        if (pre.SkillId == skill.Id) return "is the skill itself";
        if (pre.SkillId is null || !entries.TryGetValue(pre.SkillId, out var required)) return "is not in the tree";
        if (required.Section != SkillSection.Base && required.Section != skill.Section)
            return $"sits in {required.Section}, which a {skill.Section} skill can't rely on";
        for (var at = pre.SkillId; at is not null; at = prerequisites.GetValueOrDefault(at))
            if (at == skill.Id) return "closes a loop of prerequisites";
        return null;
    }
}
