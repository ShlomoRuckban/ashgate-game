using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Items;

/// <summary>
/// The capped item stats (<see cref="ItemTuning.Capped(ItemStats, ItemStats, IReadOnlyDictionary{string, ItemStats}?, int)"/>):
/// <see cref="Stats"/> for the player (max MP, the Wrath ends) and every skill without a counted rune, and
/// <see cref="SkillStats"/> for each skill with one (its skill percents with its rune counted under the shared rune and set cap).
/// </summary>
public sealed record ItemTotals(ItemStats Stats, IReadOnlyDictionary<string, ItemStats> SkillStats)
{
    public static readonly ItemTotals None = new(ItemStats.None, new Dictionary<string, ItemStats>());

    /// <summary>The item stats a use of <paramref name="skillId"/> takes.</summary>
    public ItemStats For(string? skillId) => skillId is not null && SkillStats.TryGetValue(skillId, out var stats) ? stats : Stats;

    /// <summary>
    /// The effects for <see cref="SkillTree.SetEffects"/>: one for every skill (<see cref="Stats"/>' percents) and, for each
    /// skill with a rune, one for that skill only with what its rune adds on top, so the two sum to <see cref="For"/>.
    /// </summary>
    public IReadOnlyList<SkillEffect> SkillEffects
    {
        get
        {
            var effects = new List<SkillEffect>(Stats.SkillEffects);
            foreach (var (skillId, stats) in SkillStats.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var extra = new ItemSkillEffect(
                    stats.SkillDamagePercent - Stats.SkillDamagePercent,
                    stats.SkillMpCostCutPercent - Stats.SkillMpCostCutPercent,
                    stats.SkillCooldownCutPercent - Stats.SkillCooldownCutPercent) { SkillId = skillId };
                if (extra.DamagePercent != 0 || extra.MpCostCutPercent != 0 || extra.CooldownCutPercent != 0) effects.Add(extra);
            }
            return effects;
        }
    }
}
