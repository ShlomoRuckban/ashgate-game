using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// MP sustain's one-sided bound over every item mix one player can wear: drain goes with MP cost over cooldown, so a cooldown
/// cut shortens how long a pool lasts and the strongest gear is not the worst case. Per slot nothing or each gear item at Mythic
/// and the max enhancement level; with runes, every subset of the runes for skills the branch can learn (so every set piece
/// count it can reach) and, per placed rune, each rarity no other rarity beats on both MP cut and cooldown cut. Everything goes
/// through the item caps. The pool always takes the max MP caps (gear's, and the sets' with runes), the most items may add.
/// </summary>
internal static class MpSustainSearch
{
    public sealed record Worst(string Mix, SkillFeel.RotationDrain Drain, int Pool, int Mixes);

    /// <summary>What sets the pool in a failure line: with no item cutting MP more than cooldowns, only the max MP caps move the worst case.</summary>
    public static string PoolCause(ItemTuning tuning, bool withRunes) =>
        $"the pool takes the max MP caps (gear {tuning.GearMaxMpCapPercent}%{(withRunes ? $" + sets {tuning.SetMaxMpCapPercent}%" : "")} of the base pool), "
        + "the binding cause while no item cuts MP costs more than cooldowns";

    /// <param name="branch">The skills one player can learn (base and one branch).</param>
    /// <param name="withRunes">Whether runes and sets take part; without, only gear (and the gear max MP cap).</param>
    /// <param name="catalog">The item data (default the shipped catalog).</param>
    /// <param name="sets">The rune sets (default the shipped ones).</param>
    public static Worst Search(IReadOnlyList<SkillData> branch, bool withRunes, ItemCatalog? catalog = null, RuneSetCatalog? sets = null)
    {
        catalog ??= ShippedItems.Catalog();
        sets ??= ShippedItems.Sets();
        var tuning = catalog.Tuning.Sanitized(out _);
        var mp = ShippedSkills.Mp();
        var feel = ShippedSkills.Feel();
        var level = catalog.Enhancement.MaxLevel;

        // Mythic at the max level alone is enough: the MP cut <= cooldown cut rule holds for every item at every rarity and level
        // (GearDataCheckTests checks each), so no weaker item can outlast the gear-free mix the search also tries.
        var gearMixes = new List<(string Name, ItemStats Stats)> { ("", ItemStats.None) };
        foreach (var slot in tuning.EquipmentSlots)
        {
            var choices = catalog.Items.Where(i => i.Kind == ItemKind.Gear && i.Slot == slot)
                .Select(i => (i.Id, Stats: catalog.Enhancement.Scaled(i, Rarity.Mythic, level))).ToList();
            gearMixes = gearMixes.SelectMany(m => choices.Select(c => (Name: m.Name + " " + c.Id, Stats: m.Stats.Plus(c.Stats))).Prepend(m)).ToList();
        }

        var learnable = branch.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var runes = withRunes
            ? catalog.Items.Where(i => i.Rune is not null && learnable.Contains(i.Rune.SkillId)).OrderBy(i => i.Id, StringComparer.Ordinal).ToList()
            : [];
        // Per rune, the rarities whose stats no other rarity beats on both cuts (drain falls with the MP cut, rises with the cooldown cut).
        // Damage doesn't move the drain, so one rarity stands for each pair of cuts.
        var candidates = runes.Select(r =>
        {
            var cuts = Rarities.All.Select(r.Rune!.StatsAt).DistinctBy(s => (s.SkillMpCostCutPercent, s.SkillCooldownCutPercent)).ToList();
            return cuts.Where(s => !cuts.Any(o => o != s && o.SkillMpCostCutPercent >= s.SkillMpCostCutPercent
                && o.SkillCooldownCutPercent <= s.SkillCooldownCutPercent)).ToList();
        }).ToList();

        var pool = mp.MaxMp + ShippedSkills.Levels().MaxMpBonusAt(LevelTuning.LevelCap) + PassiveEffects.AtMaxRank(branch).MaxMp
            + mp.MaxMp * tuning.GearMaxMpCapPercent / 100 + (withRunes ? mp.MaxMp * tuning.SetMaxMpCapPercent / 100 : 0);
        var seen = new Dictionary<string, List<SkillFeel.RotationDrain>>(StringComparer.Ordinal);
        Worst? worst = null;
        var mixes = 0;
        for (var mask = 0; mask < 1 << runes.Count; mask++)
        {
            var placed = Enumerable.Range(0, runes.Count).Where(i => (mask & (1 << i)) != 0).ToList();
            var setStats = placed.GroupBy(i => runes[i].Rune!.SetId)
                .Aggregate(ItemStats.None, (sum, g) => sets.TryGet(g.Key, out var set) ? sum.Plus(set.BonusFor(g.Count())) : sum);
            var picks = placed.Aggregate(new List<List<(int Rune, ItemStats Stats)>> { new() },
                (acc, i) => acc.SelectMany(p => candidates[i].Select(s => new List<(int, ItemStats)>(p) { (i, s) })).ToList());
            foreach (var pick in picks)
            {
                var runeStats = pick.ToDictionary(p => runes[p.Rune].Rune!.SkillId, p => p.Stats, StringComparer.Ordinal);
                foreach (var (gearName, gear) in gearMixes)
                {
                    mixes++;
                    var totals = tuning.Capped(gear, setStats, runeStats, mp.MaxMp);
                    var effects = totals.SkillEffects;
                    var key = string.Join(";", branch.Select(s => totals.For(s.Id) is var t ? $"{t.SkillMpCostCutPercent}/{t.SkillCooldownCutPercent}" : ""));
                    if (!seen.TryGetValue(key, out var drains))
                        seen[key] = drains = SkillFeel.RotationDrains(branch, pool, mp.RegenPerSecond, feel, effects);
                    foreach (var drain in drains)
                        if (worst is null || drain.FullPoolSeconds > worst.Drain.FullPoolSeconds)
                        {
                            var runeName = string.Join(" ", pick.Select(p => $"{runes[p.Rune].Id}({p.Stats.SkillMpCostCutPercent}/{p.Stats.SkillCooldownCutPercent})"));
                            worst = new Worst($"gear [{gearName.Trim()}], runes [{runeName}], sets {setStats.SkillMpCostCutPercent}/{setStats.SkillCooldownCutPercent}", drain, pool, 0);
                        }
                }
            }
        }
        return worst! with { Mixes = mixes };
    }
}
