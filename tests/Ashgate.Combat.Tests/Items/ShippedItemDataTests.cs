using System.Text.RegularExpressions;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// The shipped item data (<c>config/items/</c>, <c>config/item_tuning.tres</c>, <c>config/enhancement.tres</c>) and drop tables
/// (each enemy kind's <c>Drops</c> and <c>config/loot/</c>), read as the game reads them (<see cref="ShippedItems"/>).
/// </summary>
public class ShippedItemDataTests(ITestOutputHelper output)
{
    /// <summary>Most rolls one enemy's table may make per death (estimate).</summary>
    private const int MaxEnemyRolls = 10;

    /// <summary>The least a gear item worn alone at Common +0 changes: a rank-1 skill number, or max MP of the base pool, in percent.</summary>
    private const double MinCommonChangePercent = 3;

    /// <summary>The least going from +0 to the max level moves one number of a gear item worn alone at Mythic, in percent of its +0 value.</summary>
    private const double MinLevelsChangePercent = 3;

    [Fact]
    public void Every_item_file_and_tuning_loads_without_sanitizing_lines()
    {
        var raw = ShippedItems.LoadRaw();
        var catalog = ShippedItems.Catalog(out var problems);
        Assert.Empty(problems);
        // Every file there is an item or a rune set (Mythic variants sit in a folder below).
        Assert.Equal(Directory.GetFiles(ShippedItems.ItemsDir, "*.tres").Length, raw.Count + ShippedItems.LoadSetsRaw().Count);
        Assert.Equal(raw.Count, catalog.Items.Count);
        ShippedItems.Tuning().Sanitized(out var tuningProblems);
        Assert.Empty(tuningProblems);
        ShippedItems.Enhancement().Sanitized(out var enhancementProblems);
        Assert.Empty(enhancementProblems);
        // The files say what the rules' defaults are, so code built without data (tests, the engine-free rules) matches the game.
        Assert.Equal(new ItemTuning().EquipmentSlots, catalog.Tuning.EquipmentSlots);
        Assert.Equal(new EnhancementTuning().MaterialId, catalog.Enhancement.MaterialId);
    }

    /// <summary>
    /// A missing file or an inspector reset falls back to the code defaults, so they must be the shipped values: older defaults
    /// (the first cap estimates) break the gear bounds.
    /// </summary>
    [Fact]
    public void The_code_defaults_are_the_shipped_tunings()
    {
        var tuning = ShippedItems.Tuning().Sanitized(out _);
        var d = new ItemTuning().Sanitized(out _);
        Assert.Equal(d.EquipmentSlots, tuning.EquipmentSlots);
        // Records compare lists by reference, so the list fields are compared above and handed over here.
        Assert.Equal(d with { EquipmentSlots = tuning.EquipmentSlots }, tuning);

        var enhancement = ShippedItems.Enhancement().Sanitized(out _);
        // Sanitizing fills per-level lists to one entry per level, on both sides.
        var e = new EnhancementTuning().Sanitized(out _);
        Assert.Equal(e.ChancePercent, enhancement.ChancePercent);
        Assert.Equal(e.MaterialsPerAttempt, enhancement.MaterialsPerAttempt);
        Assert.Equal(e with { ChancePercent = enhancement.ChancePercent, MaterialsPerAttempt = enhancement.MaterialsPerAttempt }, enhancement);
    }

    /// <summary>The Wrath gauge is locked before level 10, so an item with only Wrath ends would do nothing until then.</summary>
    [Fact]
    public void Every_gear_item_has_a_stat_at_common_plus_0_that_is_not_a_wrath_end()
    {
        foreach (var item in ShippedItems.Catalog().Items.Where(i => i.Kind == ItemKind.Gear))
        {
            var s = item.StatsAt(Rarity.Common);
            Assert.True(s.MaxMp > 0 || s.SkillDamagePercent > 0 || s.SkillMpCostCutPercent > 0 || s.SkillCooldownCutPercent > 0,
                $"{item.Id}: at Common +0 only Wrath ends ({s})");
        }
    }

    /// <summary>
    /// Every item's last enhancement level still counts in a full set: with every other slot at its strongest (Mythic, max level),
    /// raising the item from max - 1 to max changes at least one capped total or Wrath roll end (passives at max rank).
    /// </summary>
    [Fact]
    public void In_a_full_mythic_max_set_every_item_s_last_level_changes_a_capped_total()
    {
        var catalog = ShippedItems.Catalog();
        var max = catalog.Enhancement.MaxLevel;
        var wrath = ShippedSkills.Wrath();
        var passives = PassiveEffects.AtMaxRank(ShippedSkills.Load(out _));
        var gear = catalog.Items.Where(i => i.Kind == ItemKind.Gear).ToList();
        foreach (var item in gear)
        {
            var others = ItemStats.None;
            foreach (var slot in catalog.Tuning.EquipmentSlots.Where(s => s != item.Slot))
            {
                var stats = gear.Where(i => i.Slot == slot).Select(i => catalog.Enhancement.Scaled(i, Rarity.Mythic, max)).ToList();
                if (stats.Count == 0) continue;
                others = others.Plus(new ItemStats
                {
                    MaxMp = stats.Max(s => s.MaxMp),
                    SkillDamagePercent = stats.Max(s => s.SkillDamagePercent),
                    SkillMpCostCutPercent = stats.Max(s => s.SkillMpCostCutPercent),
                    SkillCooldownCutPercent = stats.Max(s => s.SkillCooldownCutPercent),
                    WrathRollMinAdd = stats.Max(s => s.WrathRollMinAdd),
                    WrathRollMaxAdd = stats.Max(s => s.WrathRollMaxAdd),
                });
            }
            int[] Totals(int level)
            {
                var sum = others.Plus(catalog.Enhancement.Scaled(item, Rarity.Mythic, level));
                var totals = catalog.Tuning.Capped(sum, RuneBoardEffects.None, ShippedSkills.Mp().MaxMp).Stats;
                var (low, high) = catalog.Tuning.PerfectGuardRoll(wrath, passives, totals);
                return [totals.MaxMp, totals.SkillDamagePercent, totals.SkillMpCostCutPercent, totals.SkillCooldownCutPercent, low, high];
            }
            var (below, top) = (Totals(max - 1), Totals(max));
            output.WriteLine($"{item.Id}: +{max - 1} [{string.Join(", ", below)}], +{max} [{string.Join(", ", top)}]");
            Assert.True(top.Zip(below).Any(p => p.First != p.Second), $"{item.Id}: +{max} changes no capped total over +{max - 1} [{string.Join(", ", top)}]");
        }
    }

    [Fact]
    public void Every_drop_table_names_only_known_items_and_loads_without_sanitizing_lines()
    {
        var catalog = ShippedItems.Catalog();
        var tables = ShippedItems.EnemyTables().Where(t => t.Value is not null).Select(t => ($"{t.Key} drops", t.Value!))
            .Concat(ShippedItems.ChestTables().Select(t => ($"loot/{t.Key}", t.Value)))
            .ToList();
        Assert.True(tables.Count >= 6, $"expected the five enemy kinds' tables and a chest table, found {tables.Count}");
        foreach (var (name, table) in tables)
        {
            Assert.All(table.Entries, e => Assert.True(e is not null && catalog.TryGet(e.ItemId, out _), $"{name}: entry '{e?.ItemId}' names no item"));
            table.Sanitized(catalog, name, out var lines);
            Assert.True(lines.Count == 0, string.Join("; ", lines));
            if (name.StartsWith("loot/", StringComparison.Ordinal))
            {
                Assert.True(RunChests.TrySanitizeTable(table, catalog, name, out _, out var chestLines), string.Join("; ", chestLines));
                Assert.True(chestLines.Count == 0, string.Join("; ", chestLines));
            }
            Assert.False(table.DropsNothing, $"{name} drops nothing");
        }
    }

    [Fact]
    public void Every_enemy_kind_has_a_table_of_at_most_ten_rolls_and_the_bosses_give_more()
    {
        var catalog = ShippedItems.Catalog();
        var tables = ShippedItems.EnemyTables();
        Assert.Equal(["boss", "grunt", "heavy", "midboss", "ranged"], tables.Keys);
        var expected = new Dictionary<string, double>();
        foreach (var (kind, raw) in tables)
        {
            var table = Assert.IsType<DropTable>(raw).Sanitized(catalog, kind, out _);
            Assert.InRange(table.Rolls, 1, MaxEnemyRolls);
            var weights = table.Entries.Sum(e => e!.Weight);
            expected[kind] = table.Rolls * (double)weights / (weights + table.NothingWeight);
            output.WriteLine($"{kind}: {table.Rolls} rolls, {expected[kind]:F2} drops per death on average");
        }
        var normal = tables.Keys.Where(k => !IsBoss(k)).Max(k => expected[k]);
        foreach (var boss in tables.Keys.Where(IsBoss))
            Assert.True(expected[boss] > normal, $"{boss} gives {expected[boss]:F2} drops per death, no more than a normal enemy's {normal:F2}");
        Assert.Equal(2, tables.Keys.Count(IsBoss));
    }

    /// <summary>The game checks chest tables as chest tables only in <c>config/loot/</c>, so a scene's chest table must be one of those files.</summary>
    [Fact]
    public void Every_chest_table_a_scene_sets_is_a_file_in_config_loot()
    {
        var root = Path.GetDirectoryName(ShippedSkills.ConfigDir)!;
        var found = 0;
        foreach (var path in Directory.GetFiles(Path.Combine(root, "scenes"), "*.tscn", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(path);
            foreach (Match use in Regex.Matches(text, @"^ChestTable = (.+)$", RegexOptions.Multiline))
            {
                found++;
                var value = use.Groups[1].Value.Trim();
                var id = Regex.Match(value, "^ExtResource\\(\"([^\"]+)\"\\)$");
                Assert.True(id.Success, $"{path}: ChestTable = {value} is not a file");
                var ext = Regex.Match(text, $"^\\[ext_resource [^\\]]*path=\"([^\"]+)\"[^\\]]*id=\"{Regex.Escape(id.Groups[1].Value)}\"\\]", RegexOptions.Multiline);
                Assert.True(ext.Success, $"{path}: no ext_resource {id.Groups[1].Value}");
                Assert.StartsWith("res://config/loot/", ext.Groups[1].Value);
            }
        }
        Assert.True(found >= 1, "expected the dungeon scene's chest table");
    }

    [Fact]
    public void Every_equipment_slot_has_at_least_one_gear_item()
    {
        var catalog = ShippedItems.Catalog();
        foreach (var slot in catalog.Tuning.EquipmentSlots)
            Assert.Contains(catalog.Items, i => i.Kind == ItemKind.Gear && i.Slot == slot);
    }

    [Fact]
    public void The_enhancement_material_named_in_the_tuning_is_a_material_in_the_item_data()
    {
        var catalog = ShippedItems.Catalog();
        Assert.True(catalog.TryGet(catalog.Enhancement.MaterialId, out var material), $"no item '{catalog.Enhancement.MaterialId}'");
        Assert.Equal(ItemKind.Material, material.Kind);
    }

    /// <summary>No enhancement level is wasted: each one adds the item's flat amount per level, so it raises a stat at every rarity.</summary>
    [Fact]
    public void Every_level_from_plus_1_to_the_max_raises_a_stat_of_every_gear_item_at_every_rarity()
    {
        var catalog = ShippedItems.Catalog();
        var max = catalog.Enhancement.MaxLevel;
        foreach (var item in catalog.Items.Where(i => i.Kind == ItemKind.Gear))
            foreach (var rarity in Rarities.All)
                for (var level = 1; level <= max; level++)
                {
                    var (lower, higher) = (Values(catalog.Enhancement.Scaled(item, rarity, level - 1)), Values(catalog.Enhancement.Scaled(item, rarity, level)));
                    Assert.True(higher.Zip(lower).All(p => p.First >= p.Second) && higher.Zip(lower).Any(p => p.First > p.Second),
                        $"{item.Id} {rarity}: +{level} [{string.Join(", ", higher)}] doesn't raise a stat over +{level - 1} [{string.Join(", ", lower)}]");
                }
    }

    /// <summary>
    /// A first item is felt: worn alone at Common +0 (after the gear caps), each one changes some rank-1 skill's damage, MP cost
    /// or cooldown by at least <see cref="MinCommonChangePercent"/>, or adds at least that share of the base MP pool.
    /// </summary>
    [Fact]
    public void Every_gear_item_worn_alone_at_common_plus_0_changes_a_rank_1_skill_number_or_max_mp_by_at_least_3_percent()
    {
        var catalog = ShippedItems.Catalog();
        var baseMp = ShippedSkills.Mp().MaxMp;
        var skills = ShippedSkills.Load(out _).Where(s => !s.IsPassive).ToList();
        foreach (var item in catalog.Items.Where(i => i.Kind == ItemKind.Gear))
        {
            var totals = catalog.Tuning.Capped(catalog.Enhancement.Scaled(item, Rarity.Common, 0), RuneBoardEffects.None, baseMp).Stats;
            var (best, bestPercent) = ("max MP", 100.0 * totals.MaxMp / baseMp);
            foreach (var skill in skills)
            {
                var (plain, worn) = (skill.Resolve(1), skill.Resolve(1, totals.SkillEffects));
                foreach (var (name, before, after) in new[]
                {
                    ("damage", plain.TotalDamage, worn.TotalDamage), ("MP cost", plain.MpCost, worn.MpCost), ("cooldown", plain.CooldownTicks, worn.CooldownTicks),
                })
                {
                    var percent = before > 0 ? 100.0 * Math.Abs(after - before) / before : 0;
                    if (percent > bestPercent) (best, bestPercent) = ($"{skill.Id} {name} {before} -> {after}", percent);
                }
            }
            output.WriteLine($"{item.Id} at Common +0: largest change {bestPercent:F2}% ({best})");
            Assert.True(bestPercent >= MinCommonChangePercent, $"{item.Id} at Common +0 changes nothing by {MinCommonChangePercent}%: at most {bestPercent:F2}% ({best})");
        }
    }

    /// <summary>
    /// Enhancing is felt on each item by itself: worn alone at Mythic (after the gear caps), going from +0 to the max level moves
    /// some rank-1 skill's damage, MP cost or cooldown, the MP pool or a Wrath roll end by at least <see cref="MinLevelsChangePercent"/>
    /// of its value at +0. The Wrath items (shield, gloves) pass on the roll's low end, which has the smaller base; on the average roll
    /// the gloves move about 2.7% and the shield about 3.1%, since the shared Wrath cap budget leaves no split that clears 3% of it for both.
    /// </summary>
    [Fact]
    public void Every_gear_item_worn_alone_at_mythic_moves_a_number_by_at_least_3_percent_from_plus_0_to_the_max()
    {
        var catalog = ShippedItems.Catalog();
        var max = catalog.Enhancement.MaxLevel;
        var baseMp = ShippedSkills.Mp().MaxMp;
        var wrath = ShippedSkills.Wrath();
        var skills = ShippedSkills.Load(out _).Where(s => !s.IsPassive).ToList();
        List<(string Name, int Value)> Numbers(ItemData item, int level)
        {
            var totals = catalog.Tuning.Capped(catalog.Enhancement.Scaled(item, Rarity.Mythic, level), RuneBoardEffects.None, baseMp).Stats;
            var (low, high) = catalog.Tuning.PerfectGuardRoll(wrath, new PassiveEffects(), totals);
            var numbers = new List<(string, int)> { ("MP pool", baseMp + totals.MaxMp), ("Wrath roll low end", low), ("Wrath roll high end", high) };
            foreach (var skill in skills)
            {
                var resolved = skill.Resolve(1, totals.SkillEffects);
                numbers.AddRange([($"{skill.Id} damage", resolved.TotalDamage), ($"{skill.Id} MP cost", resolved.MpCost), ($"{skill.Id} cooldown", resolved.CooldownTicks)]);
            }
            return numbers;
        }

        foreach (var item in catalog.Items.Where(i => i.Kind == ItemKind.Gear))
        {
            var (best, bestPercent) = ("nothing", 0.0);
            foreach (var ((name, before), (_, after)) in Numbers(item, 0).Zip(Numbers(item, max)))
            {
                var percent = before > 0 ? 100.0 * Math.Abs(after - before) / before : 0;
                if (percent > bestPercent) (best, bestPercent) = ($"{name} {before} -> {after}", percent);
            }
            output.WriteLine($"{item.Id} at Mythic +0 to +{max}: largest change {bestPercent:F2}% ({best})");
            Assert.True(bestPercent >= MinLevelsChangePercent, $"{item.Id} at Mythic +0 to +{max} moves nothing by {MinLevelsChangePercent}%: at most {bestPercent:F2}% ({best})");
        }
    }

    /// <summary>
    /// No worn item is wasted at the top: with every slot at Mythic and the max level, Steady Resolve at rank 5 and the Ember Vow
    /// 3-piece (whose Wrath ends push the roll toward its caps), taking off any one item changes every capped total it adds to
    /// (max MP, each skill percent, each Wrath roll end after its cap), for every mix of one item per slot.
    /// </summary>
    [Fact]
    public void At_mythic_max_taking_off_any_worn_item_changes_each_capped_total_it_carries()
    {
        var catalog = ShippedItems.Catalog();
        var max = catalog.Enhancement.MaxLevel;
        var resolve = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.steady_resolve");
        Assert.Equal(5, resolve.MaxRank);
        var passives = resolve.PassiveAt(5);
        Assert.True(ShippedItems.Sets().TryGet("set.ember_vow", out var vow));
        var sets = vow.BonusFor(3);
        Assert.True(sets.WrathRollMinAdd > 0 && sets.WrathRollMaxAdd > 0, $"Ember Vow 3-piece {sets}");
        var wrath = ShippedSkills.Wrath();
        var baseMp = ShippedSkills.Mp().MaxMp;
        int[] Totals(IEnumerable<ItemStats> gear)
        {
            var totals = catalog.Tuning.Capped(gear.Aggregate(ItemStats.None, (sum, s) => sum.Plus(s)), sets, null, baseMp).Stats;
            var (low, high) = catalog.Tuning.PerfectGuardRoll(wrath, passives, totals);
            return [totals.MaxMp, totals.SkillDamagePercent, totals.SkillMpCostCutPercent, totals.SkillCooldownCutPercent, low, high];
        }

        var mixes = new List<List<ItemData>> { new() };
        foreach (var slot in catalog.Tuning.EquipmentSlots)
        {
            var choices = catalog.Items.Where(i => i.Kind == ItemKind.Gear && i.Slot == slot).ToList();
            if (choices.Count > 0) mixes = mixes.SelectMany(m => choices.Select(c => new List<ItemData>(m) { c })).ToList();
        }
        foreach (var mix in mixes)
        {
            var worn = mix.Select(i => catalog.Enhancement.Scaled(i, Rarity.Mythic, max)).ToList();
            var all = Totals(worn);
            output.WriteLine($"[{string.Join(" ", mix.Select(i => i.Id))}] at Mythic +{max}: [{string.Join(", ", all)}]");
            for (var i = 0; i < mix.Count; i++)
            {
                var without = Totals(worn.Where((_, j) => j != i));
                var carried = Values(worn[i]);
                for (var k = 0; k < carried.Length; k++)
                    if (carried[k] > 0)
                        Assert.True(without[k] < all[k], $"{mix[i].Id} at Mythic +{max}: taking it off leaves {TotalNames[k]} at {all[k]} "
                            + $"(with [{string.Join(", ", all)}], without [{string.Join(", ", without)}])");
            }
        }
    }

    private static readonly string[] TotalNames = ["max MP", "skill damage", "MP cost cut", "cooldown cut", "Wrath roll low end", "Wrath roll high end"];

    /// <summary>A rarer copy of an item is never just the same item: each step up raises at least one stat and lowers none.</summary>
    [Fact]
    public void Every_step_up_in_rarity_raises_a_stat_of_every_gear_item()
    {
        var catalog = ShippedItems.Catalog();
        foreach (var item in catalog.Items.Where(i => i.Kind == ItemKind.Gear))
            for (var r = Rarity.Common; r < Rarity.Mythic; r++)
            {
                var (lower, higher) = (Values(item.StatsAt(r)), Values(item.StatsAt(r + 1)));
                Assert.True(higher.Zip(lower).All(p => p.First >= p.Second) && higher.Zip(lower).Any(p => p.First > p.Second),
                    $"{item.Id}: {r + 1} [{string.Join(", ", higher)}] doesn't raise a stat over {r} [{string.Join(", ", lower)}]");
            }
    }

    /// <summary>Shipped gear reaches the caps only near the top level, so enhancement still matters on a full Mythic set.</summary>
    [Fact]
    public void A_full_mythic_set_at_plus_0_stays_below_every_cap()
    {
        var catalog = ShippedItems.Catalog();
        var tuning = catalog.Tuning;
        var gear = ShippedItems.StrongestGearSum(catalog, Rarity.Mythic, level: 0);
        var baseMp = ShippedSkills.Mp().MaxMp;
        output.WriteLine($"Mythic +0 set: {gear}");
        Assert.True(gear.SkillDamagePercent < tuning.GearPercentCap, $"skill damage {gear.SkillDamagePercent}% reaches the cap {tuning.GearPercentCap}%");
        Assert.True(gear.SkillMpCostCutPercent < tuning.GearPercentCap, $"MP cost cut {gear.SkillMpCostCutPercent}% reaches the cap {tuning.GearPercentCap}%");
        Assert.True(gear.SkillCooldownCutPercent < tuning.GearPercentCap, $"cooldown cut {gear.SkillCooldownCutPercent}% reaches the cap {tuning.GearPercentCap}%");
        var mpCap = baseMp * tuning.GearMaxMpCapPercent / 100;
        Assert.True(gear.MaxMp < mpCap, $"max MP +{gear.MaxMp} reaches the cap +{mpCap}");

        // The Wrath roll's caps are on the summed ends (base, passives at max rank, gear).
        var wrath = ShippedSkills.Wrath();
        var passives = PassiveEffects.AtMaxRank(ShippedSkills.Load(out _));
        var low = wrath.PerfectGuardRollMin + passives.WrathRollMinAdd + gear.WrathRollMinAdd;
        var high = wrath.PerfectGuardRollMax + passives.WrathRollMaxAdd + gear.WrathRollMaxAdd;
        var (lowCap, highCap) = (wrath.Max * tuning.WrathRollLowCapPercent / 100, wrath.Max * tuning.WrathRollHighCapPercent / 100);
        Assert.True(low < lowCap, $"Wrath roll low end {low} reaches the cap {lowCap}");
        Assert.True(high < highCap, $"Wrath roll high end {high} reaches the cap {highCap}");
    }

    /// <summary>The last enhancement level still raises at least one capped value, so no step of enhancement is wasted on a full Mythic set.</summary>
    [Fact]
    public void The_last_enhancement_level_still_raises_a_capped_value_on_a_full_mythic_set()
    {
        var catalog = ShippedItems.Catalog();
        var max = catalog.Enhancement.MaxLevel;
        var wrath = ShippedSkills.Wrath();
        var passives = PassiveEffects.AtMaxRank(ShippedSkills.Load(out _));
        int[] Capped(int level)
        {
            var totals = catalog.Tuning.Capped(ShippedItems.StrongestGearSum(catalog, Rarity.Mythic, level), RuneBoardEffects.None, ShippedSkills.Mp().MaxMp).Stats;
            var (low, high) = catalog.Tuning.PerfectGuardRoll(wrath, passives, totals);
            return [totals.MaxMp, totals.SkillDamagePercent, totals.SkillMpCostCutPercent, totals.SkillCooldownCutPercent, low, high];
        }
        var top = Capped(max);
        var below = Capped(max - 1);
        output.WriteLine($"capped at +{max - 1}: [{string.Join(", ", below)}]; at +{max}: [{string.Join(", ", top)}]");
        Assert.Contains(top.Zip(below), p => p.First > p.Second);
        Assert.All(top.Zip(below), p => Assert.True(p.First >= p.Second));
    }

    private static int[] Values(ItemStats s) =>
        [s.MaxMp, s.SkillDamagePercent, s.SkillMpCostCutPercent, s.SkillCooldownCutPercent, s.WrathRollMinAdd, s.WrathRollMaxAdd];

    private static bool IsBoss(string kind) =>
        File.ReadAllText(Path.Combine(ShippedItems.EnemiesDir, kind + ".tres")).Contains("BossKindData.cs", StringComparison.Ordinal);
}
