using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Tests.Items;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>Drop tables: sanitizing against the item list and rolling with the loot generator (design.md, Gear and loot).</summary>
public class DropTableTests
{
    private static ItemData Dust => new() { Id = "material.test_dust", Name = "Test Dust", Kind = ItemKind.Material, MaxStack = 5 };

    private static readonly ItemCatalog Catalog = new([ItemDataTests.Sword, ItemDataTests.Ore, ItemDataTests.Rune, Dust]);

    private static DropTable Table => new()
    {
        Rolls = 1,
        NothingWeight = 20,
        Entries =
        [
            new DropEntry { ItemId = "gear.test_sword", Weight = 30 },
            new DropEntry { ItemId = "material.test_ore", Weight = 40, MinCount = 1, MaxCount = 3 },
            new DropEntry { ItemId = "rune.test_rune", Weight = 10 },
            new DropEntry { ItemId = "material.test_dust", Weight = 0 },
        ],
        RarityWeights = [50, 25, 15, 7, 3],
    };

    /// <summary>The test table with <paramref name="entry"/> in place of its entry for the same item.</summary>
    private static DropTable Replacing(DropEntry entry) => Table with { Entries = [.. Table.Entries.Where(e => e!.ItemId != entry.ItemId), entry] };

    private static DropTable Clean(DropTable raw)
    {
        var table = raw.Sanitized(Catalog, "test", out var problems);
        Assert.Empty(problems);
        return table;
    }

    private static string Sanitize(DropTable raw, out DropTable table)
    {
        table = raw.Sanitized(Catalog, "test", out var problems);
        return Assert.Single(problems);
    }

    [Fact]
    public void A_clean_table_sanitizes_without_problems_and_again_finds_nothing()
    {
        var table = Clean(Table);
        Assert.Equal(Rarities.Count, table.RarityWeights.Count);
        Clean(table);
        Assert.Empty(Catalog.Problems);
    }

    [Fact]
    public void Each_entry_and_rarity_drops_within_one_point_of_its_weight_share_over_100000_rolls()
    {
        var table = Clean(Table);
        var rng = new LootRng(1);
        const int rolls = 100_000;
        var byItem = new Dictionary<string, int>();
        var byRarity = new int[Rarities.Count];
        var rarityDrops = 0;
        var nothing = 0;
        var oreCounts = new HashSet<int>();
        for (var i = 0; i < rolls; i++)
        {
            var drops = table.Roll(rng, Catalog);
            if (drops.Count == 0)
            {
                nothing++;
                continue;
            }
            var drop = Assert.Single(drops);
            byItem[drop.DefinitionId] = byItem.GetValueOrDefault(drop.DefinitionId) + 1;
            if (drop.DefinitionId == "material.test_ore")
            {
                Assert.Equal(Rarity.Uncommon, drop.Rarity);
                oreCounts.Add(drop.Count);
                continue;
            }
            Assert.Equal(1, drop.Count);
            byRarity[(int)drop.Rarity]++;
            rarityDrops++;
        }

        static void Near(double expected, int count, int total) => Assert.InRange(count / (double)total, expected - 0.01, expected + 0.01);
        Near(0.20, nothing, rolls);
        Near(0.30, byItem.GetValueOrDefault("gear.test_sword"), rolls);
        Near(0.40, byItem.GetValueOrDefault("material.test_ore"), rolls);
        Near(0.10, byItem.GetValueOrDefault("rune.test_rune"), rolls);
        Assert.False(byItem.ContainsKey("material.test_dust"));
        double[] rarityShares = [0.50, 0.25, 0.15, 0.07, 0.03];
        for (var r = 0; r < Rarities.Count; r++) Near(rarityShares[r], byRarity[r], rarityDrops);
        Assert.Equal([1, 2, 3], oreCounts.Order());
    }

    [Fact]
    public void The_same_seed_and_table_give_the_same_drops_twice()
    {
        var table = Clean(Table with { Rolls = 6 });
        LootRng a = new(77), b = new(77);
        var first = Enumerable.Range(0, 50).SelectMany(_ => table.Roll(a, Catalog)).ToArray();
        var second = Enumerable.Range(0, 50).SelectMany(_ => table.Roll(b, Catalog)).ToArray();
        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public void One_seed_gives_pinned_drops()
    {
        var table = Clean(Table with { Rolls = 6 });
        // Six rolls: ore, nothing, ore, ore, sword, nothing (checked against a separate reference implementation).
        LootDrop[] pinned =
        [
            new("material.test_ore", Rarity.Uncommon, 2),
            new("material.test_ore", Rarity.Uncommon, 3),
            new("material.test_ore", Rarity.Uncommon, 3),
            new("gear.test_sword", Rarity.Common, 1),
        ];
        Assert.Equal(pinned, table.Roll(new LootRng(1), Catalog));

        // A material whose count range is one value still takes its count draw, so the rolls after it don't shift.
        var fixedCount = Clean(new DropTable
        {
            Rolls = 6,
            Entries = [new DropEntry { ItemId = "material.test_dust", MinCount = 2, MaxCount = 2 }, new DropEntry { ItemId = "gear.test_sword" }],
            RarityWeights = [1, 1, 1, 1, 1],
        });
        LootDrop dust = new("material.test_dust", Rarity.Common, 2);
        Assert.Equal([dust, new("gear.test_sword", Rarity.Rare, 1), dust, dust, new("gear.test_sword", Rarity.Uncommon, 1), dust], fixedCount.Roll(new LootRng(3), Catalog));
    }

    [Fact]
    public void A_material_keeps_its_own_rarity_whatever_the_rarity_weights()
    {
        var table = Clean(new DropTable
        {
            Entries = [new DropEntry { ItemId = "material.test_ore", Weight = 1 }],
            RarityWeights = [0, 0, 0, 0, 1],
        });
        var rng = new LootRng(5);
        for (var i = 0; i < 100; i++) Assert.Equal(new LootDrop("material.test_ore", Rarity.Uncommon, 1), Assert.Single(table.Roll(rng, Catalog)));
    }

    [Fact]
    public void Nothing_works_and_each_roll_gives_at_most_one_drop()
    {
        var onlyNothing = new DropTable { Rolls = 5, NothingWeight = 1, Entries = [new DropEntry { ItemId = "gear.test_sword", Weight = 0 }] }
            .Sanitized(Catalog, "test", out _);
        var rng = new LootRng(2);
        for (var i = 0; i < 1000; i++) Assert.Empty(onlyNothing.Roll(rng, Catalog));

        var always = Clean(new DropTable { Rolls = 5, Entries = [new DropEntry { ItemId = "rune.test_rune", Weight = 1 }] });
        Assert.Equal(5, always.Roll(rng, Catalog).Count);
        Assert.Empty((always with { Rolls = 0 }).Roll(rng, Catalog));
    }

    public static TheoryData<string, DropTable, string> BadValues => new()
    {
        { "rolls below 0", Table with { Rolls = -1 }, "Rolls -1 must be 0 to 100; using 0" },
        { "rolls above the max", Table with { Rolls = 101 }, "Rolls 101 must be 0 to 100; using 100" },
        { "nothing weight below 0", Table with { NothingWeight = -3 }, "NothingWeight -3 must be at least 0; using 0" },
        { "entry weight below 0", Replacing(new DropEntry { ItemId = "material.test_dust", Weight = -2 }), "entry material.test_dust Weight -2 must be at least 0; using 0" },
        { "unknown item", Replacing(new DropEntry { ItemId = "gear.missing" }), "entry 'gear.missing' names no known item; dropped" },
        { "empty entry", Table with { Entries = [.. Table.Entries, null] }, "has an empty entry; dropped" },
        { "reversed count range", Replacing(new DropEntry { ItemId = "material.test_ore", MinCount = 4, MaxCount = 2 }), "entry material.test_ore count range 4 to 2 is reversed; using 2 to 4" },
        { "count below 1", Replacing(new DropEntry { ItemId = "material.test_ore", MinCount = 0, MaxCount = 2 }), "entry material.test_ore count range 0 to 2 must be 1 to its stack of 99; using 1 to 2" },
        { "count above the stack", Replacing(new DropEntry { ItemId = "material.test_dust", MinCount = 2, MaxCount = 9 }), "entry material.test_dust count range 2 to 9 must be 1 to its stack of 5; using 2 to 5" },
        { "count on gear", Replacing(new DropEntry { ItemId = "gear.test_sword", MaxCount = 2 }), "entry gear.test_sword count range 1 to 2 must be 1 for Gear; using 1" },
        { "too many rarity weights", Table with { RarityWeights = [1, 1, 1, 1, 1, 1] }, "RarityWeights has 6 entries, one per rarity at most (5); the rest are dropped" },
        { "rarity weight below 0", Table with { RarityWeights = [1, -1, 0, 0, 0] }, "RarityWeights Uncommon -1 must be at least 0; using 0" },
        { "fewer rarity weights than rarities", Table with { RarityWeights = [5, 3, 1] }, "RarityWeights has 3 entries, one per rarity (5); the missing ones are 0" },
        { "no rolls", Table with { Rolls = 0 }, "Rolls 0: it never rolls, so it drops nothing" },
        { "no rarity weight with gear", Table with { RarityWeights = [] }, "RarityWeights has no weight but gear or runes can drop; using Common only" },
        { "item listed twice", Table with { Entries = [.. Table.Entries, new DropEntry { ItemId = "gear.test_sword", Weight = 5 }] }, "lists gear.test_sword twice; the second entry is dropped" },
        { "weightless entry before a weighted one", Table with { Entries = [.. Table.Entries, new DropEntry { ItemId = "material.test_dust", Weight = 3 }] }, "lists material.test_dust twice; the earlier entry has no weight and is dropped" },
        { "no weighted entry", new DropTable { NothingWeight = 1, Entries = [new DropEntry { ItemId = "gear.test_sword", Weight = 0 }] }, "has no entry with a weight, so it drops nothing" },
        { "rune rarity weight below 0", Table with { RuneRarityWeights = [1, -1, 0, 0, 0] }, "RuneRarityWeights Uncommon -1 must be at least 0; using 0" },
        { "fewer rune rarity weights than rarities", Table with { RuneRarityWeights = [5, 3, 1] }, "RuneRarityWeights has 3 entries, one per rarity (5); the missing ones are 0" },
        { "too many rune rarity weights", Table with { RuneRarityWeights = [1, 1, 1, 1, 1, 1] }, "RuneRarityWeights has 6 entries, one per rarity at most (5); the rest are dropped" },
        { "no rune rarity weight with runes", Table with { RuneRarityWeights = [0, 0, 0, 0, 0] }, "RuneRarityWeights has no weight but runes can drop; runes use RarityWeights" },
    };

    [Fact]
    public void Rune_drops_follow_the_rune_weights_while_gear_in_the_same_table_follows_the_gear_weights_over_100000_rolls()
    {
        var table = Clean(Table with { RuneRarityWeights = [5, 10, 20, 25, 40] });
        var rng = new LootRng(3);
        var gear = new int[Rarities.Count];
        var runes = new int[Rarities.Count];
        for (var i = 0; i < 100_000; i++)
            foreach (var drop in table.Roll(rng, Catalog))
                if (drop.DefinitionId == "gear.test_sword") gear[(int)drop.Rarity]++;
                else if (drop.DefinitionId == "rune.test_rune") runes[(int)drop.Rarity]++;
        double[] gearShares = [0.50, 0.25, 0.15, 0.07, 0.03], runeShares = [0.05, 0.10, 0.20, 0.25, 0.40];
        for (var r = 0; r < Rarities.Count; r++)
        {
            Assert.InRange(gear[r] / (double)gear.Sum(), gearShares[r] - 0.01, gearShares[r] + 0.01);
            Assert.InRange(runes[r] / (double)runes.Sum(), runeShares[r] - 0.015, runeShares[r] + 0.015);
        }
    }

    [Fact]
    public void Without_rune_weights_runes_roll_with_the_gear_weights()
    {
        var table = Clean(Table with { RarityWeights = [0, 0, 0, 0, 1], RuneRarityWeights = [] });
        Assert.Empty(table.RuneRarityWeights);
        var rng = new LootRng(5);
        var runes = 0;
        for (var i = 0; i < 2000; i++)
            foreach (var drop in table.Roll(rng, Catalog).Where(d => d.DefinitionId == "rune.test_rune"))
            {
                Assert.Equal(Rarity.Mythic, drop.Rarity);
                runes++;
            }
        Assert.True(runes > 100, $"only {runes} rune drops");
    }

    [Fact]
    public void All_zero_rune_weights_are_emptied_with_a_line_only_when_a_rune_can_drop()
    {
        Sanitize(Table with { RuneRarityWeights = [0, 0, 0, 0, 0] }, out var withRune);
        Assert.Empty(withRune.RuneRarityWeights);
        var noRune = Clean(Table with { Entries = [.. Table.Entries.Where(e => e!.ItemId != "rune.test_rune")], RuneRarityWeights = [0, 0, 0, 0, 0] });
        Assert.Empty(noRune.RuneRarityWeights);
        var weightless = Clean(Replacing(new DropEntry { ItemId = "rune.test_rune", Weight = 0 }) with { RuneRarityWeights = [0, 0, 0, 0, 0] });
        Assert.Empty(weightless.RuneRarityWeights);
    }

    [Theory]
    [MemberData(nameof(BadValues))]
    public void Each_bad_value_is_fixed_with_one_line(string what, DropTable raw, string line)
    {
        Assert.Equal($"test {line}", Sanitize(raw, out var table));
        Assert.NotEmpty(what);
        table.Sanitized(Catalog, "test", out var again);
        // Only a warning that the table drops nothing comes back; every fixed value stays fixed.
        Assert.All(again, a => Assert.EndsWith("so it drops nothing", a));
    }

    [Fact]
    public void Rolling_a_table_that_was_not_sanitized_throws()
    {
        var rng = new LootRng(1);
        DropTable[] unsanitized =
        [
            Table with { RarityWeights = [1] },                       // rarity weights are not one per tier yet
            Table with { Entries = null! },
            Table with { RarityWeights = null! },
            Table with { RarityWeights = [1, 1, 1, 1, 1, 1] },
            Clean(Table) with { Rolls = DropTable.MaxRolls + 1 },
            Clean(Table) with { NothingWeight = -1 },
            Clean(Table) with { RarityWeights = [1, -1, 0, 0, 0] },
            Clean(Table) with { Entries = [new DropEntry { ItemId = "material.test_ore", MinCount = 3, MaxCount = 1 }] },
            Clean(Table) with { Entries = [new DropEntry { ItemId = "material.test_ore", MinCount = 0 }] },
            Clean(Table) with { Entries = [new DropEntry { ItemId = "material.test_ore", Weight = -1 }] },
            Clean(Table) with { Entries = [null] },
            Table with { RuneRarityWeights = [1] },
            Table with { RuneRarityWeights = null! },
            Clean(Table) with { RuneRarityWeights = [1, 1, 1, 1, 1, 1] },
            Clean(Table) with { RuneRarityWeights = [1, -1, 0, 0, 0] },
            Clean(Table) with { RuneRarityWeights = [0, 0, 0, 0, 0] },
        ];
        foreach (var table in unsanitized) Assert.Throws<InvalidOperationException>(() => table.Roll(rng, Catalog));
        Assert.NotNull(Clean(Table).Roll(rng, Catalog));
    }

    [Fact]
    public void Of_two_entries_for_one_item_the_first_with_a_weight_is_kept()
    {
        var table = (Table with { Entries = [.. Table.Entries, new DropEntry { ItemId = "gear.test_sword", Weight = 5 }] }).Sanitized(Catalog, "test", out _);
        Assert.Equal(30, Assert.Single(table.Entries, e => e!.ItemId == "gear.test_sword")!.Weight);
        var dust = (Table with { Entries = [.. Table.Entries, new DropEntry { ItemId = "material.test_dust", Weight = 3 }] }).Sanitized(Catalog, "test", out _);
        Assert.Equal(3, Assert.Single(dust.Entries, e => e!.ItemId == "material.test_dust")!.Weight);
    }

    [Fact]
    public void A_new_empty_table_rolls_to_nothing_with_or_without_sanitizing()
    {
        var rng = new LootRng(1);
        Assert.Empty(new DropTable().Roll(rng, Catalog));
        Assert.Empty(new DropTable().Sanitized(Catalog, "test", out _).Roll(rng, Catalog));
    }

    [Fact]
    public void Fixed_values_are_the_ones_the_lines_name()
    {
        var table = Table with { Entries = [new DropEntry { ItemId = "material.test_dust", MinCount = 2, MaxCount = 9 }], NothingWeight = 0 };
        var clean = table.Sanitized(Catalog, "test", out _);
        var entry = Assert.Single(clean.Entries)!;
        Assert.Equal((2, 5), (entry.MinCount, entry.MaxCount));
        var rng = new LootRng(4);
        for (var i = 0; i < 500; i++) Assert.InRange(Assert.Single(clean.Roll(rng, Catalog)).Count, 2, 5);

        var noRarity = (Table with { RarityWeights = [] }).Sanitized(Catalog, "test", out _);
        Assert.Equal([1, 0, 0, 0, 0], noRarity.RarityWeights);
        var weightless = (Table with { Entries = [new DropEntry { ItemId = "material.test_dust", Weight = -2 }] }).Sanitized(Catalog, "test", out _);
        Assert.Equal(0, Assert.Single(weightless.Entries)!.Weight);
        Assert.True(weightless.DropsNothing);
        Assert.Empty(weightless.Roll(rng, Catalog));
        Assert.Empty((Table with { Entries = [new DropEntry { ItemId = "gear.missing", Weight = 5 }] }).Sanitized(Catalog, "test", out _).Entries);
    }
}
