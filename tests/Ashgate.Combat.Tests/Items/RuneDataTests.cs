using Ashgate.Combat.Items;

namespace Ashgate.Combat.Tests.Items;

/// <summary>Sanitizing rune fields on an item definition and rune set data (M6 plan, assumptions 12 and 13).</summary>
public class RuneDataTests
{
    private static ItemData Rune => ItemDataTests.Rune;

    private static RuneData RuneFields => Rune.Rune!;

    private static ItemData Sanitized(ItemData raw, out List<string> problems)
    {
        Assert.True(raw.TrySanitize(null, out var item, out problems), string.Join("\n", problems));
        return item;
    }

    [Fact]
    public void A_clean_rune_keeps_its_fields_and_fills_every_rarity_from_the_one_below()
    {
        var rune = Sanitized(Rune with { Rune = RuneFields with { Stats = [new ItemStats { SkillCooldownCutPercent = 5 }, null, new ItemStats { SkillCooldownCutPercent = 8, SkillDamagePercent = 3 }] } }, out var problems);
        Assert.Empty(problems);
        Assert.Equal(("test.strike", "set.test"), (rune.Rune!.SkillId, rune.Rune.SetId));
        Assert.Equal(Rarities.Count, rune.Rune.Stats.Count);
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 5 }, rune.Rune.StatsAt(Rarity.Uncommon));
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 8, SkillDamagePercent = 3 }, rune.Rune.StatsAt(Rarity.Mythic));
        // A rune puts nothing into the gear stats.
        Assert.Equal(ItemStats.None, rune.StatsAt(Rarity.Mythic));
        Sanitized(rune, out var again);
        Assert.Empty(again);
    }

    public static TheoryData<string, ItemData, string> Refused => new()
    {
        { "no rune data", Rune with { Rune = null }, "rune.test_rune a rune needs its Rune data (skill, set and stats); refused" },
        { "bad skill id", Rune with { Rune = RuneFields with { SkillId = "Test.Strike" } }, "rune.test_rune rune SkillId 'Test.Strike' must be dot-separated lower case segments (letters, digits, _); refused" },
        { "no skill id", Rune with { Rune = RuneFields with { SkillId = "" } }, "rune.test_rune rune SkillId '' must be dot-separated lower case segments (letters, digits, _); refused" },
        { "bad set id", Rune with { Rune = RuneFields with { SetId = "set test" } }, "rune.test_rune rune SetId 'set test' must be dot-separated lower case segments (letters, digits, _); refused" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Each_rune_shape_that_cant_be_fixed_is_refused_with_one_line(string why, ItemData raw, string line)
    {
        Assert.False(raw.TrySanitize(null, out var item, out var problems), why);
        Assert.Null(item);
        Assert.Equal(line, Assert.Single(problems));
    }

    public static TheoryData<string, ItemData, string> Fixed => new()
    {
        {
            "a lower tier above a higher one",
            Rune with { Rune = RuneFields with { Stats = [new ItemStats { SkillCooldownCutPercent = 5, SkillDamagePercent = 2 }, new ItemStats { SkillCooldownCutPercent = 3, SkillMpCostCutPercent = 4 }] } },
            "rune.test_rune rune Uncommon stats are lower than Common's (a higher rarity keeps the lower one's); raised to them"
        },
        {
            "max mp and wrath on a rune",
            Rune with { Rune = RuneFields with { Stats = [new ItemStats { SkillCooldownCutPercent = 5, MaxMp = 10, WrathRollMaxAdd = 100 }] } },
            "rune.test_rune rune Common stats: a rune changes only its skill's damage, MP cost and cooldown; max MP and the Wrath ends dropped"
        },
        {
            "a value out of range",
            Rune with { Rune = RuneFields with { Stats = [new ItemStats { SkillCooldownCutPercent = 101 }] } },
            "rune.test_rune rune Common stats SkillCooldownCutPercent 101 must be 0 to 100; using 100"
        },
        {
            "too many rows",
            Rune with { Rune = RuneFields with { Stats = [.. Enumerable.Repeat<ItemStats?>(new ItemStats { SkillCooldownCutPercent = 5 }, 6)] } },
            "rune.test_rune rune Stats has 6 entries, one per rarity at most (5); the rest are dropped"
        },
        {
            "rune data on gear",
            ItemDataTests.Sword with { Rune = RuneFields },
            "gear.test_sword Rune data is only for runes; dropped"
        },
    };

    [Theory]
    [MemberData(nameof(Fixed))]
    public void Each_bad_rune_value_is_fixed_with_one_line(string why, ItemData raw, string line)
    {
        var item = Sanitized(raw, out var problems);
        Assert.True(line == Assert.Single(problems), why);
        Sanitized(item, out var again);
        Assert.Empty(again);
    }

    [Fact]
    public void A_rune_with_no_stats_at_any_rarity_is_kept_with_one_line()
    {
        var item = Sanitized(Rune with { Rune = RuneFields with { Stats = [] } }, out var problems);
        Assert.Equal("rune.test_rune rune has no Stats at any rarity, so it changes nothing", Assert.Single(problems));
        Assert.All(Rarities.All, r => Assert.Equal(ItemStats.None, item.Rune!.StatsAt(r)));
    }

    [Fact]
    public void A_higher_tier_keeps_every_stat_change_of_the_lower_tiers()
    {
        var raw = Rune with { Rune = RuneFields with { Stats = [new ItemStats { SkillCooldownCutPercent = 5, SkillDamagePercent = 2 }, new ItemStats { SkillCooldownCutPercent = 3, SkillMpCostCutPercent = 4 }] } };
        var rune = Sanitized(raw, out _).Rune!;
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 5, SkillDamagePercent = 2, SkillMpCostCutPercent = 4 }, rune.StatsAt(Rarity.Uncommon));
        Assert.Equal(rune.StatsAt(Rarity.Uncommon), rune.StatsAt(Rarity.Mythic));
        var max = Sanitized(Rune with { Rune = RuneFields with { Stats = [new ItemStats { SkillCooldownCutPercent = 5, MaxMp = 10 }] } }, out _).Rune!;
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 5 }, max.StatsAt(Rarity.Common));
    }

    private static RuneSetData Set => new()
    {
        Id = "set.test", Name = "Test Set",
        Bonuses = [new ItemStats { MaxMp = 5 }, new ItemStats { SkillDamagePercent = 2 }, null, new ItemStats { SkillCooldownCutPercent = 3 }],
    };

    [Fact]
    public void A_clean_set_loads_without_problems_and_its_reached_bonuses_add_up()
    {
        Assert.True(Set.TrySanitize(out var set, out var problems));
        Assert.Empty(problems);
        Assert.Equal(ItemStats.None, set.BonusFor(2));
        Assert.Equal(new ItemStats { MaxMp = 5 }, set.BonusFor(3));
        Assert.Equal(new ItemStats { MaxMp = 5, SkillDamagePercent = 2 }, set.BonusFor(5));
        Assert.Equal(new ItemStats { MaxMp = 5, SkillDamagePercent = 2, SkillCooldownCutPercent = 3 }, set.BonusFor(9));
        Assert.True(set.TrySanitize(out _, out var again));
        Assert.Empty(again);
    }

    public static TheoryData<RuneSetData, string> BadSets => new()
    {
        { Set with { Name = " " }, "set.test Name is empty; using 'set.test'" },
        { Set with { Bonuses = [new ItemStats { MaxMp = 5 }] }, "set.test has 1 Bonuses, one per piece count (3, 4, 5, 6); the missing ones give nothing" },
        { Set with { Bonuses = [null, null, null, null, new ItemStats { MaxMp = 5 }] }, "set.test has 5 Bonuses, one per piece count (3, 4, 5, 6); the rest are dropped" },
        { Set with { Bonuses = [new ItemStats { SkillDamagePercent = -1 }, null, null, null] }, "set.test 3-piece bonus SkillDamagePercent -1 must be 0 to 100; using 0" },
    };

    [Theory]
    [MemberData(nameof(BadSets))]
    public void Each_bad_set_value_is_fixed_with_one_line(RuneSetData raw, string line)
    {
        Assert.True(raw.TrySanitize(out var set, out var problems));
        Assert.Equal(line, Assert.Single(problems));
        Assert.Equal(RuneSetData.Pieces.Count, set.Bonuses.Count);
        Assert.True(set.TrySanitize(out _, out var again));
        Assert.Empty(again);
    }

    [Fact]
    public void A_set_with_a_bad_id_or_a_second_set_with_one_id_is_refused()
    {
        var catalog = new RuneSetCatalog([Set, Set with { Name = "Again" }, Set with { Id = "Set.Bad" }, null!]);
        Assert.Equal(
            ["rune set set.test is listed twice; the second one is refused",
             "rune set id 'Set.Bad' must be dot-separated lower case segments (letters, digits, _); refused",
             "a rune set is missing; skipped"],
            catalog.Problems);
        Assert.True(catalog.TryGet("set.test", out var kept));
        Assert.Equal("Test Set", kept.Name);
        Assert.Single(catalog.Sets);
    }
}
