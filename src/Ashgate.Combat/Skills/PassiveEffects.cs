using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Skills;

/// <summary>
/// What a passive skill does at one rank (design.md, Skill tree: passive skills), or the sum of every learned passive's.
/// A closed set: stat bonuses (<see cref="MaxHp"/>, <see cref="MaxMp"/>, <see cref="DamagePercent"/>,
/// <see cref="DamageResistancePercent"/>) and rule effects (<see cref="WrathRollMinAdd"/> and <see cref="WrathRollMaxAdd"/>
/// widen the perfect-guard Wrath roll range; <see cref="PerfectGuardTicks"/> lengthens a skill guard's perfect-guard window).
/// One passive may carry both kinds. A rank's values are absolute, not changes on the rank below.
/// </summary>
public sealed record PassiveEffects
{
    public const int MaxStat = 10_000;

    public const int MaxPercent = 100;

    /// <summary>Largest change to either end of the Wrath roll range, in gauge points.</summary>
    public const int MaxWrathRollAdd = 10_000;

    public static readonly PassiveEffects None = new();

    /// <summary>Added to the player's max HP; current HP rises with it.</summary>
    public int MaxHp { get; init; }

    /// <summary>Added to the player's max MP; current MP rises with it.</summary>
    public int MaxMp { get; init; }

    /// <summary>Percent added to the damage of every skill use (in its use snapshot) and every basic attack (when it opens).</summary>
    public int DamagePercent { get; init; }

    /// <summary>Percent taken off every landed hit's damage on the player, applied by the resolver from its own record.</summary>
    public int DamageResistancePercent { get; init; }

    /// <summary>Added to the low end of the perfect-guard Wrath roll range, in gauge points (negative widens it downward).</summary>
    public int WrathRollMinAdd { get; init; }

    /// <summary>Added to the high end of the perfect-guard Wrath roll range, in gauge points.</summary>
    public int WrathRollMaxAdd { get; init; }

    /// <summary>
    /// Ticks added to the perfect-guard window of a skill that has one; still kept inside that skill's guard window and
    /// shorter than the Guard (Q)'s (<see cref="SkillData.PerfectGuardTicksWith"/>).
    /// </summary>
    public int PerfectGuardTicks { get; init; }

    public bool IsNone => this == None;

    /// <summary>Both sets added together (the totals of several learned passives); the Wrath roll's low end never passes its high end.</summary>
    public PassiveEffects Plus(PassiveEffects other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var wrathMax = WrathRollMaxAdd + other.WrathRollMaxAdd;
        return new PassiveEffects
        {
            MaxHp = MaxHp + other.MaxHp,
            MaxMp = MaxMp + other.MaxMp,
            DamagePercent = Math.Min(SkillData.MaxDamagePercent, DamagePercent + other.DamagePercent),
            DamageResistancePercent = Math.Min(MaxPercent, DamageResistancePercent + other.DamageResistancePercent),
            WrathRollMinAdd = Math.Min(WrathRollMinAdd + other.WrathRollMinAdd, wrathMax),
            WrathRollMaxAdd = wrathMax,
            PerfectGuardTicks = PerfectGuardTicks + other.PerfectGuardTicks,
        };
    }

    /// <summary>
    /// The skill effects these passives put into every use snapshot (damage and the perfect-guard window); empty when they
    /// change neither.
    /// </summary>
    public IReadOnlyList<SkillEffect> SkillEffects =>
        DamagePercent == 0 && PerfectGuardTicks == 0 ? [] : [new PassiveSkillEffect(DamagePercent, PerfectGuardTicks)];

    /// <summary>The sum of every passive in <paramref name="skills"/> at its max rank (the data checks count passives that way).</summary>
    public static PassiveEffects AtMaxRank(IEnumerable<SkillData> skills) =>
        (skills ?? []).Where(s => s is { Role: SkillRole.Passive }).Aggregate(None, (sum, s) => sum.Plus(s.PassiveAt(s.MaxRank)));

    /// <summary>
    /// A copy with every value inside its range and <see cref="WrathRollMinAdd"/> at most <see cref="WrathRollMaxAdd"/>, with
    /// one line per fix in <paramref name="add"/> (prefixed by <paramref name="name"/>).
    /// </summary>
    public PassiveEffects Sanitized(string name, Action<string> add)
    {
        int Range(int value, int min, int max, string field)
        {
            var clamped = Math.Clamp(value, min, max);
            if (clamped != value) add($"{name} {field} {value} must be {min} to {max}; using {clamped}");
            return clamped;
        }

        var wrathMax = Range(WrathRollMaxAdd, -MaxWrathRollAdd, MaxWrathRollAdd, nameof(WrathRollMaxAdd));
        return new PassiveEffects
        {
            MaxHp = Range(MaxHp, 0, MaxStat, nameof(MaxHp)),
            MaxMp = Range(MaxMp, 0, MaxStat, nameof(MaxMp)),
            DamagePercent = Range(DamagePercent, 0, SkillData.MaxDamagePercent, nameof(DamagePercent)),
            DamageResistancePercent = Range(DamageResistancePercent, 0, MaxPercent, nameof(DamageResistancePercent)),
            WrathRollMinAdd = Range(WrathRollMinAdd, -MaxWrathRollAdd, wrathMax, nameof(WrathRollMinAdd)),
            WrathRollMaxAdd = wrathMax,
            PerfectGuardTicks = Range(PerfectGuardTicks, 0, SkillData.MaxPerfectGuardTicks, nameof(PerfectGuardTicks)),
        };
    }
}

/// <summary>
/// The passives' part of a use snapshot: <see cref="DamagePercent"/> on every hit's damage, poise and break damage (as a
/// basic attack gets it when it opens, <see cref="DamageBonus"/>), and <see cref="PerfectGuardTicks"/> on the perfect-guard window.
/// </summary>
public sealed record PassiveSkillEffect(int DamagePercent, int PerfectGuardTicks) : SkillEffect
{
    public override SkillHit Hit(SkillData skill, SkillHit hit) => DamagePercent == 0 ? hit : hit with
    {
        Damage = DamageBonus.Apply(hit.Damage, DamagePercent),
        PoiseDamage = hit.PoiseDamage is { } poise ? DamageBonus.Apply(poise, DamagePercent) : null,
        BreakDamage = hit.BreakDamage is { } breakDamage ? DamageBonus.Apply(breakDamage, DamagePercent) : null,
    };

    public override int PerfectGuardWindow(SkillData skill, int ticks) => ticks + PerfectGuardTicks;
}
