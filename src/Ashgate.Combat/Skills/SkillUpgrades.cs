namespace Ashgate.Combat.Skills;

/// <summary>
/// What reaching one rank changes (design.md, Skill tree: damage, cooldown, extra hit). Ranks add up:
/// rank 3 applies the changes of rank 2 and rank 3.
/// </summary>
public sealed record SkillRankChange
{
    /// <summary>Percent added to every hit's damage (10 = +10 %).</summary>
    public int DamagePercent { get; init; }

    /// <summary>Ticks added to the cooldown (negative lowers it).</summary>
    public int CooldownTicks { get; init; }

    /// <summary>Hits added after the skill's own hits.</summary>
    public IReadOnlyList<SkillHit> ExtraHits { get; init; } = [];
}

/// <summary>A pull-in a modifier gives every hit: the hits pull the target in up to <see cref="Distance"/> metres and stop it <see cref="StopDistance"/> in front.</summary>
public sealed record PullInChange(float StopDistance, float Distance);

/// <summary>
/// One modifier offered at a milestone rank (design.md: "launches higher", "pulls enemies in"). It changes
/// the skill in a closed set of ways only. Its <see cref="Id"/> is part of the hits' attack ids.
/// </summary>
public sealed record SkillModifier
{
    /// <summary>Lower case letters, digits and underscores; unique within the skill.</summary>
    public string Id { get; init; } = "modifier";

    /// <summary>Percent added to every hit's damage, on top of the ranks'.</summary>
    public int DamagePercent { get; init; }

    /// <summary>Hits added after the skill's and the ranks' hits.</summary>
    public IReadOnlyList<SkillHit> ExtraHits { get; init; } = [];

    /// <summary>Added to every launcher hit's launch height factor.</summary>
    public float LaunchHeightFactorAdd { get; init; }

    /// <summary>When set, every hit pulls the target in.</summary>
    public PullInChange? PullIn { get; init; }

    /// <summary>Ticks added to the cooldown (negative lowers it).</summary>
    public int CooldownTicks { get; init; }

    /// <summary>MP added to the cost (negative lowers it).</summary>
    public int MpCost { get; init; }

    /// <summary>Every hitbox's size is multiplied by this.</summary>
    public float HitboxScale { get; init; } = 1f;

    /// <summary>Metres added to the lunge.</summary>
    public float LungeDistance { get; init; }
}

/// <summary>A milestone rank: on reaching <see cref="Rank"/> the player picks one of its two <see cref="Options"/>.</summary>
public sealed record SkillMilestone
{
    public int Rank { get; init; } = 3;

    public IReadOnlyList<SkillModifier> Options { get; init; } = [];
}
