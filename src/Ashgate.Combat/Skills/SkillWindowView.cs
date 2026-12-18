using System.Globalization;

namespace Ashgate.Combat.Skills;

/// <summary>
/// One skill's line in the skill window. The numbers are the learned rank's use snapshot (rank 1's for a skill not
/// learned yet); <see cref="Unlock"/> and <see cref="RankUp"/> are what the tree would answer now, so a button is
/// enabled exactly when its result is <see cref="SkillTreeResult.Done"/>.
/// </summary>
/// <param name="Rank">0 while not learned.</param>
/// <param name="PointCost">Skill points the next unlock or rank-up costs.</param>
/// <param name="Damage">The snapshot's damage over all its hits.</param>
/// <param name="PickNeeded">The milestone the skill's rank has reached without a pick; it can't rank up until one is picked.</param>
/// <param name="Slot">The skillbar slot holding it, or 0.</param>
/// <param name="Passive">A passive skill's effects at its rank (rank 1's while not learned); null for a skill that starts.</param>
/// <param name="NextPassive">A passive's effects at the next rank, or null (at max rank, not learned, or not a passive).</param>
public sealed record SkillWindowRow(
    string SkillId,
    SkillSection Section,
    SkillRole Role,
    int RequiredLevel,
    SkillPrerequisite? Prerequisite,
    int Rank,
    int MaxRank,
    int PointCost,
    int MpCost,
    int CooldownTicks,
    int Damage,
    SkillTreeResult Unlock,
    SkillTreeResult RankUp,
    SkillMilestone? PickNeeded,
    IReadOnlyList<string> Picks,
    bool Slottable,
    int Slot,
    PassiveEffects? Passive = null,
    PassiveEffects? NextPassive = null)
{
    public bool Learned => Rank > 0;
}

/// <summary>
/// A section of the window: base, branch A or branch B, with its skills in tree order. A closed section is locked.
/// <paramref name="Info"/> is a branch's name and look (null for the base section); <paramref name="Choose"/> is what choosing
/// it would answer now (<see cref="SkillTreeResult.NotABranch"/> for the base section), so its button is enabled exactly on
/// <see cref="SkillTreeResult.Done"/>; <paramref name="Chosen"/> is true for the chosen branch.
/// </summary>
public sealed record SkillWindowSection(SkillSection Section, bool Open, IReadOnlyList<SkillWindowRow> Rows,
    SkillBranchInfo? Info = null, SkillTreeResult Choose = SkillTreeResult.NotABranch, bool Chosen = false);

/// <summary>What the skill window shows for one player's tree and skillbar at a level and a number of points earned.</summary>
public static class SkillWindowView
{
    public static readonly IReadOnlyList<SkillSection> Sections = [SkillSection.Base, SkillSection.BranchA, SkillSection.BranchB];

    public static IReadOnlyList<SkillWindowSection> Build(Skillbar bar, int level, int pointsEarned)
    {
        ArgumentNullException.ThrowIfNull(bar);
        var tree = bar.Tree;
        var rows = new List<SkillWindowRow>();
        foreach (var entry in tree.Data.Entries)
            if (tree.SkillOf(entry.SkillId) is { } skill)
                rows.Add(Row(tree, bar, skill, entry, level, pointsEarned));
        return Sections.Select(s => new SkillWindowSection(s, tree.IsSectionOpen(s), rows.Where(r => r.Section == s).ToArray(),
            s == SkillSection.Base ? null : tree.Data.BranchInfo(s),
            s == SkillSection.Base ? SkillTreeResult.NotABranch : tree.CanChooseBranch(s, level),
            s != SkillSection.Base && tree.Branch == s)).ToArray();
    }

    /// <summary>Reset is offered only outside a dungeon run (assumption 11); the tree refuses it during one too.</summary>
    public static bool CanReset(bool runActive) => !runActive;

    private static SkillWindowRow Row(SkillTree tree, Skillbar bar, SkillData skill, SkillTreeEntry entry, int level, int pointsEarned)
    {
        var learned = tree.Find(skill.Id);
        ResolvedSkill? use = null;
        if (learned is not null) tree.TryResolve(skill.Id, out use);
        else if (skill.TryResolve(1, [], tree.UseEffectsFor(skill.Id), out var first, out _)) use = first;
        var pick = learned is null ? null : skill.Milestones.FirstOrDefault(m => m.Rank == learned.Rank && tree.NeedsPick(skill.Id));
        return new SkillWindowRow(
            skill.Id, skill.Section, skill.Role, entry.RequiredLevel, entry.Prerequisite,
            learned?.Rank ?? 0, skill.MaxRank, tree.Data.PointsPerRank,
            use?.MpCost ?? skill.MpCost, use?.CooldownTicks ?? skill.CooldownTicks, use?.TotalDamage ?? 0,
            tree.CanUnlock(skill.Id, level, pointsEarned), tree.CanRankUp(skill.Id, level, pointsEarned),
            pick, learned?.Modifiers ?? [], skill.Slottable, bar.SlotOf(skill.Id),
            skill.IsPassive ? skill.PassiveAt(Math.Max(1, learned?.Rank ?? 1)) : null,
            skill.IsPassive && learned is not null && learned.Rank < skill.MaxRank ? skill.PassiveAt(learned.Rank + 1) : null);
    }

    /// <summary>
    /// A short placeholder line for what a passive does, for example <c>max HP +20, damage taken -4%</c> (PROVENANCE.md). A Wrath
    /// roll change shows as a share of a full gauge of <paramref name="wrathMax"/> points (<c>Wrath roll max +2.5%</c>).
    /// "no effect" when it does nothing.
    /// </summary>
    public static string Describe(PassiveEffects effects, int wrathMax)
    {
        ArgumentNullException.ThrowIfNull(effects);
        var c = CultureInfo.InvariantCulture;
        var parts = new List<string>();
        if (effects.MaxHp != 0) parts.Add(string.Create(c, $"max HP {Signed(effects.MaxHp)}"));
        if (effects.MaxMp != 0) parts.Add(string.Create(c, $"max MP {Signed(effects.MaxMp)}"));
        if (effects.DamagePercent != 0) parts.Add(string.Create(c, $"damage {Signed(effects.DamagePercent)}%"));
        if (effects.DamageResistancePercent != 0) parts.Add(string.Create(c, $"damage taken {Signed(-effects.DamageResistancePercent)}%"));
        float Share(int points) => wrathMax > 0 ? points * 100f / wrathMax : 0f;
        if (effects.WrathRollMinAdd != 0) parts.Add(string.Create(c, $"Wrath roll min {Signed(Share(effects.WrathRollMinAdd))}%"));
        if (effects.WrathRollMaxAdd != 0) parts.Add(string.Create(c, $"Wrath roll max {Signed(Share(effects.WrathRollMaxAdd))}%"));
        if (effects.PerfectGuardTicks != 0) parts.Add(string.Create(c, $"skill perfect guard {Signed(effects.PerfectGuardTicks)} ticks"));
        return parts.Count == 0 ? "no effect" : string.Join(", ", parts);
    }

    /// <summary>
    /// A short placeholder line for what <paramref name="modifier"/> changes, for example <c>damage +20%, cooldown -60 ticks</c>
    /// (PROVENANCE.md). "no change" when it changes nothing.
    /// </summary>
    public static string Describe(SkillModifier modifier)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        var c = CultureInfo.InvariantCulture;
        var parts = new List<string>();
        if (modifier.DamagePercent != 0) parts.Add(string.Create(c, $"damage {Signed(modifier.DamagePercent)}%"));
        if (modifier.ExtraHits.Count > 0) parts.Add(modifier.ExtraHits.Count == 1 ? "1 extra hit" : $"{modifier.ExtraHits.Count} extra hits");
        if (modifier.LaunchHeightFactorAdd != 0f) parts.Add(string.Create(c, $"launch height {Signed(modifier.LaunchHeightFactorAdd * 100f)}%"));
        if (modifier.PullIn is { } pull) parts.Add(string.Create(c, $"pulls in from {pull.Distance:0.#} m"));
        if (modifier.CooldownTicks != 0) parts.Add(string.Create(c, $"cooldown {Signed(modifier.CooldownTicks)} ticks"));
        if (modifier.MpCost != 0) parts.Add(string.Create(c, $"MP {Signed(modifier.MpCost)}"));
        if (modifier.HitboxScale != 1f) parts.Add(string.Create(c, $"hitbox x{modifier.HitboxScale:0.##}"));
        if (modifier.LungeDistance != 0f) parts.Add(string.Create(c, $"lunge {Signed(modifier.LungeDistance)} m"));
        return parts.Count == 0 ? "no change" : string.Join(", ", parts);
    }

    private static string Signed(float value) => value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
}
