using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Items;

/// <summary>
/// What gear changes (design.md, Gear and loot: "raise max MP and change skill numbers when a skill is used"), or the sum
/// of several items'. A closed set: <see cref="MaxMp"/>, three skill numbers that reach a use only through
/// <see cref="SkillEffects"/>, and the perfect-guard Wrath roll's two ends. No max HP, damage resistance or basic-attack
/// damage. Every value is at least 0; a cut lowers its number.
/// </summary>
public sealed record ItemStats
{
    public const int MaxPercent = 100;

    public static readonly ItemStats None = new();

    /// <summary>Added to the player's max MP.</summary>
    public int MaxMp { get; init; }

    /// <summary>Percent added to every hit's damage (and poise and break damage) of a skill use.</summary>
    public int SkillDamagePercent { get; init; }

    /// <summary>Percent taken off a skill use's MP cost.</summary>
    public int SkillMpCostCutPercent { get; init; }

    /// <summary>Percent taken off the cooldown a skill use starts.</summary>
    public int SkillCooldownCutPercent { get; init; }

    /// <summary>Added to the low end of the perfect-guard Wrath roll range, in gauge points.</summary>
    public int WrathRollMinAdd { get; init; }

    /// <summary>Added to the high end of the perfect-guard Wrath roll range, in gauge points.</summary>
    public int WrathRollMaxAdd { get; init; }

    public bool IsNone => this == None;

    /// <summary>True when it adds something and all of it is the Wrath roll's ends (which do nothing while the gauge is locked).</summary>
    public bool IsOnlyWrath => !IsNone && this with { WrathRollMinAdd = 0, WrathRollMaxAdd = 0 } == None;

    /// <summary>Both added together, each value kept inside the ranges <see cref="Sanitized"/> keeps.</summary>
    public ItemStats Plus(ItemStats other)
    {
        ArgumentNullException.ThrowIfNull(other);
        static int Sum(int a, int b, int max) => (int)Math.Clamp((long)a + b, 0, max);
        return new ItemStats
        {
            MaxMp = Sum(MaxMp, other.MaxMp, PassiveEffects.MaxStat),
            SkillDamagePercent = Sum(SkillDamagePercent, other.SkillDamagePercent, MaxPercent),
            SkillMpCostCutPercent = Sum(SkillMpCostCutPercent, other.SkillMpCostCutPercent, MaxPercent),
            SkillCooldownCutPercent = Sum(SkillCooldownCutPercent, other.SkillCooldownCutPercent, MaxPercent),
            WrathRollMinAdd = Sum(WrathRollMinAdd, other.WrathRollMinAdd, PassiveEffects.MaxWrathRollAdd),
            WrathRollMaxAdd = Sum(WrathRollMaxAdd, other.WrathRollMaxAdd, PassiveEffects.MaxWrathRollAdd),
        };
    }

    /// <summary>Every value times <paramref name="factor"/> (0 or more), kept inside the ranges <see cref="Plus"/> keeps.</summary>
    public ItemStats Times(int factor)
    {
        factor = Math.Max(0, factor);
        int Scale(int value) => (int)Math.Clamp((long)value * factor, int.MinValue, int.MaxValue);
        return None.Plus(new ItemStats
        {
            MaxMp = Scale(MaxMp),
            SkillDamagePercent = Scale(SkillDamagePercent),
            SkillMpCostCutPercent = Scale(SkillMpCostCutPercent),
            SkillCooldownCutPercent = Scale(SkillCooldownCutPercent),
            WrathRollMinAdd = Scale(WrathRollMinAdd),
            WrathRollMaxAdd = Scale(WrathRollMaxAdd),
        });
    }

    /// <summary>True when no value is below <paramref name="other"/>'s.</summary>
    public bool IsAtLeast(ItemStats other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return MaxMp >= other.MaxMp && SkillDamagePercent >= other.SkillDamagePercent
            && SkillMpCostCutPercent >= other.SkillMpCostCutPercent && SkillCooldownCutPercent >= other.SkillCooldownCutPercent
            && WrathRollMinAdd >= other.WrathRollMinAdd && WrathRollMaxAdd >= other.WrathRollMaxAdd;
    }

    /// <summary>
    /// The one effect these stats put into a skill use's snapshot (damage, MP cost and cooldown); empty when they change none
    /// of the three. Their only way to change damage, so basic attacks never get it.
    /// </summary>
    public IReadOnlyList<SkillEffect> SkillEffects =>
        SkillDamagePercent == 0 && SkillMpCostCutPercent == 0 && SkillCooldownCutPercent == 0
            ? []
            : [new ItemSkillEffect(SkillDamagePercent, SkillMpCostCutPercent, SkillCooldownCutPercent)];

    /// <summary>A copy with every value inside its range, with one line per fix in <paramref name="add"/> (prefixed by <paramref name="name"/>).</summary>
    public ItemStats Sanitized(string name, Action<string> add)
    {
        ArgumentNullException.ThrowIfNull(add);
        int Range(int value, int max, string field)
        {
            var clamped = Math.Clamp(value, 0, max);
            if (clamped != value) add($"{name} {field} {value} must be 0 to {max}; using {clamped}");
            return clamped;
        }

        var clean = new ItemStats
        {
            MaxMp = Range(MaxMp, PassiveEffects.MaxStat, nameof(MaxMp)),
            SkillDamagePercent = Range(SkillDamagePercent, MaxPercent, nameof(SkillDamagePercent)),
            SkillMpCostCutPercent = Range(SkillMpCostCutPercent, MaxPercent, nameof(SkillMpCostCutPercent)),
            SkillCooldownCutPercent = Range(SkillCooldownCutPercent, MaxPercent, nameof(SkillCooldownCutPercent)),
            WrathRollMinAdd = Range(WrathRollMinAdd, PassiveEffects.MaxWrathRollAdd, nameof(WrathRollMinAdd)),
            WrathRollMaxAdd = Range(WrathRollMaxAdd, PassiveEffects.MaxWrathRollAdd, nameof(WrathRollMaxAdd)),
        };
        return clean == this ? this : clean;
    }
}

/// <summary>
/// The items' part of a use snapshot: <see cref="DamagePercent"/> on every hit's damage, poise and break damage, and the
/// MP cost and cooldown cut by their percents (<see cref="Cut"/>), for every skill or only for <see cref="SkillId"/>'s
/// (a rune's). The skill's limits apply afterwards (MP at least 0, the cooldown at least the skill's length).
/// <see cref="SkillTree.UseEffectsFor"/> merges every item effect for a skill into one and moves its damage percent into the
/// passives' effect, so passives, a running buff and items round once.
/// </summary>
public sealed record ItemSkillEffect(int DamagePercent, int MpCostCutPercent, int CooldownCutPercent) : SkillEffect
{
    /// <summary>The one skill this effect changes; null for every skill.</summary>
    public string? SkillId { get; init; }

    public bool AppliesTo(string? skillId) => SkillId is null || SkillId == skillId;

    public override SkillHit Hit(SkillData skill, SkillHit hit) => DamagePercent <= 0 || !AppliesTo(skill?.Id) ? hit : hit with
    {
        Damage = DamageBonus.Apply(hit.Damage, DamagePercent),
        PoiseDamage = hit.PoiseDamage is { } poise ? DamageBonus.Apply(poise, DamagePercent) : null,
        BreakDamage = hit.BreakDamage is { } breakDamage ? DamageBonus.Apply(breakDamage, DamagePercent) : null,
    };

    public override int MpCost(SkillData skill, int mpCost) => AppliesTo(skill?.Id) ? Cut(mpCost, MpCostCutPercent) : mpCost;

    public override int CooldownTicks(SkillData skill, int cooldownTicks) => AppliesTo(skill?.Id) ? Cut(cooldownTicks, CooldownCutPercent) : cooldownTicks;

    /// <summary>
    /// <paramref name="value"/> lowered by <paramref name="percent"/> (0 to 100), the result rounded to the nearest whole number
    /// (halves up, so a cut never takes off more than half a point over its percent): 20% off 4 is 3, 10% off 5 stays 5.
    /// A value of 0 or less is returned as it is.
    /// </summary>
    public static int Cut(int value, int percent)
    {
        if (value <= 0) return value;
        var kept = 100 - Math.Clamp(percent, 0, ItemStats.MaxPercent);
        return (int)(((long)value * kept + 50) / 100);
    }
}
