namespace Ashgate.Combat.Skills;

/// <summary>
/// One rank's base data (design.md, Skill tree): absolute numbers, not changes. Rank 1 is the skill's own
/// <see cref="SkillData.MpCost"/>, <see cref="SkillData.CooldownTicks"/> and hit damage; entry i of
/// <see cref="SkillData.Ranks"/> is rank i + 2. A value left null keeps the rank below's.
/// </summary>
public sealed record SkillRank
{
    public int? MpCost { get; init; }

    public int? CooldownTicks { get; init; }

    /// <summary>
    /// Damage of each hit at this rank, in the rank's hit order: the skill's hits, then the extra hits of rank 2 up to
    /// this rank. A missing or null entry keeps that hit's damage at the rank below (a new extra hit: its own damage).
    /// </summary>
    public IReadOnlyList<int?> HitDamage { get; init; } = [];

    /// <summary>Hits this rank adds after the skill's and the lower ranks' hits.</summary>
    public IReadOnlyList<SkillHit> ExtraHits { get; init; } = [];
}

/// <summary>A pull-in a modifier gives every hit: the hits pull the target in up to <see cref="Distance"/> metres and stop it <see cref="StopDistance"/> in front.</summary>
public sealed record PullInChange(float StopDistance, float Distance);

/// <summary>
/// One modifier offered at a milestone rank (design.md: "launches higher", "pulls enemies in"). It changes
/// the skill in a closed set of ways only, on top of the rank's base data.
/// </summary>
public sealed record SkillModifier
{
    /// <summary>Lower case letters, digits and underscores; unique within the skill.</summary>
    public string Id { get; init; } = "modifier";

    /// <summary>Percent added to every hit's damage at the rank (10 = +10 %).</summary>
    public int DamagePercent { get; init; }

    /// <summary>Hits added after the skill's and the ranks' hits.</summary>
    public IReadOnlyList<SkillHit> ExtraHits { get; init; } = [];

    /// <summary>Added to every launcher hit's launch height factor.</summary>
    public float LaunchHeightFactorAdd { get; init; }

    /// <summary>When set, every hit pulls the target in.</summary>
    public PullInChange? PullIn { get; init; }

    /// <summary>Ticks added to the rank's cooldown (negative lowers it).</summary>
    public int CooldownTicks { get; init; }

    /// <summary>MP added to the rank's cost (negative lowers it).</summary>
    public int MpCost { get; init; }

    /// <summary>Every hitbox's size is multiplied by this.</summary>
    public float HitboxScale { get; init; } = 1f;

    /// <summary>Metres added to the lunge.</summary>
    public float LungeDistance { get; init; }
}

/// <summary>
/// A rune's change to one skill (design.md, Runes), carried by the skill's data (<see cref="SkillData.Rune"/>). With a
/// <see cref="Change"/> (a Rare or Epic rune) the data is the skill's own and the change applies after the picks; without
/// one the data is a Mythic rune's variant of the skill. <see cref="Tag"/> names the rune and its rarity
/// (<c>rune.whirl_edge.rare</c>) in the attack ids of the hits the rune brings: <c>{skill}+{tag}.h{n}</c>.
/// </summary>
public sealed record SkillRune(string Tag, SkillModifier? Change = null)
{
    /// <summary>Joins a skill id and a rune tag in an attack id; skill and item ids never hold it, so rune ids can't match a skill's own.</summary>
    public const char Separator = '+';
}

/// <summary>A milestone rank: on reaching <see cref="Rank"/> the player picks one of its two <see cref="Options"/>.</summary>
public sealed record SkillMilestone
{
    public int Rank { get; init; } = 3;

    public IReadOnlyList<SkillModifier> Options { get; init; } = [];
}

/// <summary>
/// Something that changes a skill's numbers for one use (design.md, Skill tree: equipped items, passive skills and
/// running buffs). The use snapshot applies every effect after the rank's base data and the modifier picks, then keeps
/// the result inside the skill's limits. An effect changes numbers only: the hit list, the hits' live ticks, kinds,
/// guard breaking and knockback mode, and so the attack ids, stay what the data and the picks made them. Passive skills
/// provide them now (<see cref="PassiveSkillEffect"/>); equipped items (M6) and running buffs join later.
/// </summary>
public abstract record SkillEffect
{
    /// <summary>A hit of <paramref name="skill"/> for this use.</summary>
    public virtual SkillHit Hit(SkillData skill, SkillHit hit) => hit;

    /// <summary>The MP this use of <paramref name="skill"/> costs.</summary>
    public virtual int MpCost(SkillData skill, int mpCost) => mpCost;

    /// <summary>The cooldown this use of <paramref name="skill"/> starts.</summary>
    public virtual int CooldownTicks(SkillData skill, int cooldownTicks) => cooldownTicks;

    /// <summary>
    /// This use's perfect-guard window of <paramref name="skill"/>, in ticks from its start; only for a skill whose data has
    /// one, and kept inside the data's limits afterwards (<see cref="SkillData.PerfectGuardTicksWith"/>).
    /// </summary>
    public virtual int PerfectGuardWindow(SkillData skill, int ticks) => ticks;
}
