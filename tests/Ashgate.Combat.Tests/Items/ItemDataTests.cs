using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>Item definitions, their sanitizing and the catalog (design.md, Gear and loot).</summary>
public class ItemDataTests
{
    internal static ItemData Sword => new()
    {
        Id = "gear.test_sword", Name = "Test Sword", Kind = ItemKind.Gear, Slot = "weapon", RequiredLevel = 3,
        Stats =
        [
            new ItemStats { SkillDamagePercent = 2 },
            new ItemStats { SkillDamagePercent = 4, MaxMp = 5 },
            null,
            new ItemStats { SkillDamagePercent = 8, MaxMp = 10, SkillCooldownCutPercent = 3 },
        ],
    };

    internal static ItemData Ore => new() { Id = "material.test_ore", Name = "Test Ore", Kind = ItemKind.Material, Rarity = Rarity.Uncommon };

    internal static ItemData Rune => new()
    {
        Id = "rune.test_rune", Name = "Test Rune", Kind = ItemKind.Rune, RequiredLevel = 5,
        Rune = new RuneData { SkillId = "test.strike", SetId = "set.test", Stats = [new ItemStats { SkillCooldownCutPercent = 5 }] },
    };

    private static ItemData Clean(ItemData raw)
    {
        Assert.True(raw.TrySanitize(null, out var item, out var problems), string.Join("\n", problems));
        Assert.Empty(problems);
        return item;
    }

    [Fact]
    public void Rarities_are_the_five_tiers_lowest_first_and_compare_in_order()
    {
        Assert.Equal([Rarity.Common, Rarity.Uncommon, Rarity.Rare, Rarity.Epic, Rarity.Mythic], Rarities.All);
        Assert.True(Rarity.Common < Rarity.Uncommon && Rarity.Uncommon < Rarity.Rare && Rarity.Rare < Rarity.Epic && Rarity.Epic < Rarity.Mythic);
    }

    [Fact]
    public void Clean_items_of_each_kind_load_without_problems_and_sanitizing_again_finds_nothing()
    {
        var catalog = new ItemCatalog([Sword, Ore, Rune]);
        Assert.Empty(catalog.Problems);
        Assert.Equal(3, catalog.Items.Count);
        Assert.True(catalog.TryGet("gear.test_sword", out var sword));
        Assert.Equal(1, sword.MaxStack);
        Assert.Equal(Rarities.Count, sword.Stats.Count);
        Assert.True(catalog.TryGet("material.test_ore", out var ore));
        Assert.Equal(ItemData.DefaultMaxStack, ore.MaxStack);
        foreach (var item in catalog.Items) Assert.Equal(item.Id, Clean(item).Id);
        Assert.False(catalog.TryGet("gear.missing", out _));
        Assert.False(catalog.TryGet(null, out _));
    }

    [Fact]
    public void A_missing_or_null_rarity_keeps_the_stats_of_the_rarity_below()
    {
        var sword = Clean(Sword);
        Assert.Equal(new ItemStats { SkillDamagePercent = 2 }, sword.StatsAt(Rarity.Common));
        Assert.Equal(new ItemStats { SkillDamagePercent = 4, MaxMp = 5 }, sword.StatsAt(Rarity.Uncommon));
        Assert.Equal(sword.StatsAt(Rarity.Uncommon), sword.StatsAt(Rarity.Rare));
        Assert.Equal(new ItemStats { SkillDamagePercent = 8, MaxMp = 10, SkillCooldownCutPercent = 3 }, sword.StatsAt(Rarity.Epic));
        Assert.Equal(sword.StatsAt(Rarity.Epic), sword.StatsAt(Rarity.Mythic));
        Assert.Equal(ItemStats.None, Clean(Ore).StatsAt(Rarity.Mythic));
        // Unsanitized data reads the same way.
        Assert.Equal(sword.StatsAt(Rarity.Rare), Sword.StatsAt(Rarity.Rare));
        Assert.Equal(sword.StatsAt(Rarity.Mythic), Sword.StatsAt(Rarity.Mythic));
    }

    public static TheoryData<string, ItemData, string> BadValues => new()
    {
        { "empty name", Sword with { Name = " " }, "Name is empty; using 'gear.test_sword'" },
        { "level 0", Sword with { RequiredLevel = 0 }, "RequiredLevel 0 must be 1 to 20; using 1" },
        { "level above the cap", Sword with { RequiredLevel = 21 }, "RequiredLevel 21 must be 1 to 20; using 1" },
        { "material stack 0", Ore with { MaxStack = 0 }, "MaxStack 0 must be 1 to 9999; using 99" },
        { "material stack too big", Ore with { MaxStack = 10_000 }, "MaxStack 10000 must be 1 to 9999; using 99" },
        { "gear stack", Sword with { MaxStack = 5 }, "MaxStack 5 must be 1 for Gear; using 1" },
        { "rune stack", Rune with { MaxStack = 2 }, "MaxStack 2 must be 1 for Rune; using 1" },
        { "unknown rarity", Ore with { Rarity = (Rarity)7 }, "Rarity 7 is unknown; using Common" },
        { "material slot", Ore with { Slot = "head" }, "Slot 'head' is only for gear; dropped" },
        { "gear rarity", Sword with { Rarity = Rarity.Epic }, "Rarity Epic is only for materials (Gear gets its rarity per item); using Common" },
        { "rune rarity", Rune with { Rarity = Rarity.Rare }, "Rarity Rare is only for materials (Rune gets its rarity per item); using Common" },
        { "material level", Ore with { RequiredLevel = 3 }, "RequiredLevel 3 means nothing for a material; using 1" },
        { "rune slot", Rune with { Slot = "head" }, "Slot 'head' is only for gear; dropped" },
        { "negative stat", Sword with { Stats = [new ItemStats { MaxMp = -1, SkillDamagePercent = 1 }] }, "Common stats MaxMp -1 must be 0 to 10000; using 0" },
        { "percent above 100", Sword with { Stats = [new ItemStats { SkillCooldownCutPercent = 101 }] }, "Common stats SkillCooldownCutPercent 101 must be 0 to 100; using 100" },
        { "too many rarities", Sword with { Stats = [.. Sword.Stats, null, new ItemStats { MaxMp = 99 }] }, "Stats has 6 entries, one per rarity at most (5); the rest are dropped" },
        { "negative amount per level", Sword with { StatsPerLevel = new ItemStats { MaxMp = 1, WrathRollMinAdd = -3 } }, "StatsPerLevel WrathRollMinAdd -3 must be 0 to 10000; using 0" },
    };

    [Theory]
    [MemberData(nameof(BadValues))]
    public void Each_bad_value_is_fixed_with_one_line(string what, ItemData raw, string line)
    {
        Assert.True(raw.TrySanitize(null, out var item, out var problems), what);
        var problem = Assert.Single(problems);
        Assert.EndsWith(line, problem);
        Assert.StartsWith(raw.Id, problem);
        Assert.True(item.TrySanitize(null, out _, out var again));
        Assert.Empty(again);
    }

    public static TheoryData<string, ItemData, string> RefusedShapes => new()
    {
        { "bad id", Sword with { Id = "Gear.Sword" }, "item id 'Gear.Sword' must be" },
        { "empty id segment", Sword with { Id = "gear..sword" }, "item id 'gear..sword' must be" },
        { "unknown kind", Sword with { Kind = (ItemKind)9 }, "Kind 9 is unknown" },
        { "gear without a slot", Sword with { Slot = "" }, "gear Slot '' must be one of weapon, off_hand, head, body, hands, feet" },
        { "gear in an unknown slot", Sword with { Slot = "ring" }, "gear Slot 'ring' must be one of" },
        { "material with stats", Ore with { Stats = [new ItemStats { MaxMp = 1 }] }, "a Material has no Stats (only gear does)" },
        { "rune with stats", Rune with { Stats = [null, new ItemStats { SkillDamagePercent = 1 }] }, "a Rune has no Stats (only gear does)" },
        { "material with an amount per level", Ore with { StatsPerLevel = new ItemStats { MaxMp = 1 } }, "a Material has no StatsPerLevel (only gear does)" },
        { "rune with an amount per level", Rune with { StatsPerLevel = new ItemStats { SkillDamagePercent = 1 } }, "a Rune has no StatsPerLevel (only gear does)" },
        {
            "stats falling with rarity",
            Sword with { Stats = [new ItemStats { MaxMp = 10, SkillDamagePercent = 1 }, new ItemStats { MaxMp = 20 }] },
            "Uncommon stats are lower than Common's"
        },
    };

    [Theory]
    [MemberData(nameof(RefusedShapes))]
    public void Refused_shapes_are_refused_with_one_line(string what, ItemData raw, string start)
    {
        Assert.False(raw.TrySanitize(null, out var item, out var problems), what);
        Assert.Null(item);
        var problem = Assert.Single(problems);
        Assert.Contains(start, problem);
        Assert.EndsWith("; refused", problem);

        var catalog = new ItemCatalog([raw, Ore]);
        Assert.Equal(problem, Assert.Single(catalog.Problems));
        Assert.Equal(["material.test_ore"], catalog.Items.Select(i => i.Id));
    }

    [Fact]
    public void Empty_stats_on_a_material_or_rune_are_not_stats()
    {
        Assert.True((Ore with { Stats = [null, ItemStats.None] }).TrySanitize(null, out var ore, out var problems));
        Assert.Empty(problems);
        Assert.Empty(ore.Stats);
    }

    [Fact]
    public void Gear_with_no_stats_at_any_rarity_is_kept_with_one_line()
    {
        Assert.True((Sword with { Stats = [] }).TrySanitize(null, out var item, out var problems));
        Assert.Equal("gear.test_sword gear has no Stats at any rarity, so it changes nothing", Assert.Single(problems));
        Assert.Equal(ItemStats.None, item.StatsAt(Rarity.Mythic));
    }

    [Fact]
    public void An_unknown_rarity_reads_as_common()
    {
        var sword = Clean(Sword);
        foreach (var unknown in new[] { (Rarity)99, (Rarity)(-1), (Rarity)5 })
        {
            Assert.Equal(sword.StatsAt(Rarity.Common), sword.StatsAt(unknown));
            Assert.Equal(sword.StatsAt(Rarity.Common), new ItemInstance(1, sword.Id, unknown).Stats(sword, new EnhancementTuning()));
        }
    }

    [Fact]
    public void A_duplicate_id_is_refused_and_the_first_item_kept()
    {
        var catalog = new ItemCatalog([Sword, Sword with { Name = "Other Sword", Slot = "head" }, Ore]);
        Assert.Equal("gear.test_sword is listed twice; the second one is refused", Assert.Single(catalog.Problems));
        Assert.True(catalog.TryGet("gear.test_sword", out var kept));
        Assert.Equal(("Test Sword", "weapon"), (kept.Name, kept.Slot));
        Assert.Equal(2, catalog.Items.Count);
    }

    [Fact]
    public void Gear_must_use_a_slot_of_the_tuning_list()
    {
        var tuning = new ItemTuning { EquipmentSlots = ["weapon", "ring"] };
        Assert.True((Sword with { Slot = "ring" }).TrySanitize(tuning, out _, out var problems));
        Assert.Empty(problems);
        Assert.False((Sword with { Slot = "head" }).TrySanitize(tuning, out _, out _));
    }

    [Fact]
    public void An_instance_has_its_definitions_stats_at_its_rarity()
    {
        var sword = Clean(Sword);
        foreach (var rarity in Rarities.All)
            Assert.Equal(sword.StatsAt(rarity), new ItemInstance(1, sword.Id, rarity).Stats(sword, new EnhancementTuning()));
        Assert.Equal(new ItemStats { SkillDamagePercent = 8, MaxMp = 10, SkillCooldownCutPercent = 3 }, new ItemInstance(7, sword.Id, Rarity.Mythic).Stats(sword, new EnhancementTuning()));
        Assert.Throws<ArgumentException>(() => new ItemInstance(1, "gear.other", Rarity.Common).Stats(sword, new EnhancementTuning()));
    }

    [Fact]
    public void Two_items_stats_add_and_the_sum_stays_inside_the_limits()
    {
        var a = new ItemStats { MaxMp = 10, SkillDamagePercent = 4, SkillMpCostCutPercent = 3, SkillCooldownCutPercent = 2, WrathRollMinAdd = 100, WrathRollMaxAdd = 200 };
        var b = new ItemStats { MaxMp = 5, SkillDamagePercent = 6, SkillMpCostCutPercent = 1, SkillCooldownCutPercent = 8, WrathRollMinAdd = 50, WrathRollMaxAdd = 25 };
        Assert.Equal(
            new ItemStats { MaxMp = 15, SkillDamagePercent = 10, SkillMpCostCutPercent = 4, SkillCooldownCutPercent = 10, WrathRollMinAdd = 150, WrathRollMaxAdd = 225 },
            a.Plus(b));

        var top = new ItemStats
        {
            MaxMp = PassiveEffects.MaxStat, SkillDamagePercent = 90, SkillMpCostCutPercent = 90, SkillCooldownCutPercent = 90,
            WrathRollMinAdd = PassiveEffects.MaxWrathRollAdd, WrathRollMaxAdd = PassiveEffects.MaxWrathRollAdd,
        };
        var sum = top.Plus(top);
        Assert.Equal(top with { SkillDamagePercent = 100, SkillMpCostCutPercent = 100, SkillCooldownCutPercent = 100 }, sum);
        Assert.Same(sum, sum.Sanitized("sum", line => Assert.Fail(line)));
    }

    [Fact]
    public void Item_stats_are_a_closed_set_with_no_hp_resistance_or_basic_attack_damage()
    {
        var properties = typeof(ItemStats).GetProperties().Where(p => p.PropertyType == typeof(int)).Select(p => p.Name).Order();
        Assert.Equal(
            ["MaxMp", "SkillCooldownCutPercent", "SkillDamagePercent", "SkillMpCostCutPercent", "WrathRollMaxAdd", "WrathRollMinAdd"],
            properties);
    }
}
