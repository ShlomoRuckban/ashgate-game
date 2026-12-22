using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>What item stats do to a skill use's snapshot, the caps per source, and the Wrath roll's caps.</summary>
public class ItemEffectTests
{
    private const int Lots = 19;

    /// <summary>30 ticks long, 20 MP, a 1000-tick cooldown, one hit of 13 damage.</summary>
    private static SkillData Strike
    {
        get
        {
            var skill = SkillSamples.Plain("test.strike", 6, 4, 20, 1000, 20, SkillSamples.Hit(6, 9, 13)).Sanitized(out var problems);
            Assert.Empty(problems);
            return skill;
        }
    }

    private static ResolvedSkill Use(ItemStats stats) => Strike.Resolve(1, stats.SkillEffects);

    private static Dictionary<string, ItemStats> Runes(ItemStats strikeRune) => new() { ["test.strike"] = strikeRune };

    [Fact]
    public void The_snapshot_effect_lowers_mp_cost_and_cooldown_by_its_percent_and_raises_damage()
    {
        var plain = Use(ItemStats.None);
        Assert.Equal((20, 1000, 13), (plain.MpCost, plain.CooldownTicks, plain.Hits[0].Hit.Damage));

        var geared = Use(new ItemStats { SkillMpCostCutPercent = 25, SkillCooldownCutPercent = 20, SkillDamagePercent = 20 });
        Assert.Equal((15, 800, 16), (geared.MpCost, geared.CooldownTicks, geared.Hits[0].Hit.Damage));
    }

    [Fact]
    public void Full_cuts_stop_at_the_limits_the_snapshot_keeps()
    {
        var skill = Strike;
        var cut = Use(new ItemStats { SkillMpCostCutPercent = 100, SkillCooldownCutPercent = 100 });
        Assert.Equal(0, cut.MpCost);
        Assert.Equal(skill.TotalTicks, cut.CooldownTicks);
    }

    [Fact]
    public void Max_mp_and_wrath_ends_put_nothing_into_the_snapshot()
    {
        Assert.Empty(new ItemStats { MaxMp = 50, WrathRollMinAdd = 100, WrathRollMaxAdd = 200 }.SkillEffects);
        var effect = Assert.Single(new ItemStats { MaxMp = 50, SkillDamagePercent = 10 }.SkillEffects);
        Assert.Equal(new ItemSkillEffect(10, 0, 0), effect);
    }

    [Fact]
    public void Only_wrath_means_some_wrath_end_and_nothing_else()
    {
        Assert.True(new ItemStats { WrathRollMinAdd = 4 }.IsOnlyWrath);
        Assert.True(new ItemStats { WrathRollMinAdd = 4, WrathRollMaxAdd = 3 }.IsOnlyWrath);
        Assert.False(ItemStats.None.IsOnlyWrath);
        Assert.False(new ItemStats { WrathRollMaxAdd = 3, MaxMp = 1 }.IsOnlyWrath);
        Assert.False(new ItemStats { WrathRollMinAdd = 4, SkillDamagePercent = 1 }.IsOnlyWrath);
        Assert.False(new ItemStats { SkillCooldownCutPercent = 1 }.IsOnlyWrath);
    }

    [Fact]
    public void With_passives_and_a_buff_the_item_damage_percent_rounds_once()
    {
        var might = SkillSamples.Might.Sanitized(out var problems);
        Assert.Empty(problems);
        var data = new SkillTreeData { Entries = [new() { SkillId = "test.strike" }, new() { SkillId = "warrior.might" }] };
        var tree = new SkillTree(data, [Strike, might]);
        Assert.Empty(tree.Problems);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("test.strike", Lots, Lots));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.might", Lots, Lots));
        tree.SetBuffDamagePercent(20);
        tree.SetEffects(new ItemStats { SkillDamagePercent = 10, SkillCooldownCutPercent = 10 }.SkillEffects);

        // 13 damage with 10% (passive) + 20% (buff) + 10% (item): 18.2 rounds to 18 once; rounding the item's part apart
        // gives 19, and losing it gives 17.
        Assert.Equal((19, 17), (DamageBonus.Apply(DamageBonus.Apply(13, 30), 10), DamageBonus.Apply(13, 30)));
        Assert.True(tree.TryResolve("test.strike", out var use));
        Assert.Equal(18, use.Hits[0].Hit.Damage);
        // The cooldown cut still applies.
        Assert.Equal(900, use.CooldownTicks);
    }

    [Fact]
    public void Each_kind_of_gear_percent_is_cut_to_the_gear_cap()
    {
        var tuning = new ItemTuning();
        var a = new ItemStats { SkillCooldownCutPercent = 25, SkillMpCostCutPercent = 30, SkillDamagePercent = 20 };
        var b = new ItemStats { SkillCooldownCutPercent = 25, SkillMpCostCutPercent = 20, SkillDamagePercent = 30 };
        var total = tuning.Capped(a.Plus(b), ItemStats.None, null, 100).Stats;
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 20, SkillMpCostCutPercent = 20, SkillDamagePercent = 20 }, total);
        Assert.Equal(800, Use(total).CooldownTicks);
    }

    [Fact]
    public void A_rune_source_adds_on_top_of_capped_gear_and_stops_at_its_own_cap()
    {
        var tuning = new ItemTuning();
        var gear = new ItemStats { SkillCooldownCutPercent = 50, SkillMpCostCutPercent = 50, SkillDamagePercent = 50 };

        var ten = new ItemStats { SkillCooldownCutPercent = 10, SkillMpCostCutPercent = 10, SkillDamagePercent = 10 };
        var forty = new ItemStats { SkillCooldownCutPercent = 40, SkillMpCostCutPercent = 40, SkillDamagePercent = 40 };

        // As a set bonus (every skill) and as the skill's own rune.
        foreach (var withRune in new[] { tuning.Capped(gear, ten, null, 100).For(Strike.Id), tuning.Capped(gear, ItemStats.None, Runes(ten), 100).For(Strike.Id) })
        {
            Assert.Equal(new ItemStats { SkillCooldownCutPercent = 30, SkillMpCostCutPercent = 30, SkillDamagePercent = 30 }, withRune);
            Assert.Equal(700, Use(withRune).CooldownTicks);
            Assert.True(Use(withRune).CooldownTicks < Use(tuning.Capped(gear, ItemStats.None, null, 100).Stats).CooldownTicks);
        }

        foreach (var withRunes in new[] { tuning.Capped(gear, forty, null, 100).For(Strike.Id), tuning.Capped(gear, ten, Runes(ten with { SkillCooldownCutPercent = 30 }), 100).For(Strike.Id) })
        {
            Assert.Equal(35, withRunes.SkillCooldownCutPercent);
            Assert.Equal(650, Use(withRunes).CooldownTicks);
        }
    }

    [Fact]
    public void The_caps_leave_wrath_ends_alone_and_max_mp_under_its_cap()
    {
        var gear = new ItemStats { MaxMp = 40, WrathRollMinAdd = 300, WrathRollMaxAdd = 400 };
        var runes = new ItemStats { MaxMp = 5, WrathRollMinAdd = 100 };
        Assert.Equal(new ItemStats { MaxMp = 45, WrathRollMinAdd = 400, WrathRollMaxAdd = 400 }, new ItemTuning().Capped(gear, runes, null, 100).Stats);
    }

    [Fact]
    public void Gear_and_set_max_mp_are_each_capped_at_their_share_of_the_base_pool()
    {
        var tuning = new ItemTuning();
        Assert.Equal((40, 5), (tuning.GearMaxMpCapPercent, tuning.SetMaxMpCapPercent));
        var gear = new ItemStats { MaxMp = 80 };
        Assert.Equal(40, tuning.Capped(gear, ItemStats.None, null, 100).Stats.MaxMp);
        Assert.Equal(80, tuning.Capped(gear, ItemStats.None, null, 200).Stats.MaxMp);
        Assert.Equal(44, tuning.Capped(gear, new ItemStats { MaxMp = 4 }, null, 100).Stats.MaxMp);
        Assert.Equal(0, tuning.Capped(gear, ItemStats.None, null, -5).Stats.MaxMp);
        // The sets' own cap: 40 from sets is cut to 5, on top of gear's capped 40.
        Assert.Equal(45, tuning.Capped(gear, new ItemStats { MaxMp = 40 }, null, 100).Stats.MaxMp);
        Assert.Equal(5, tuning.Capped(ItemStats.None, new ItemStats { MaxMp = 40 }, null, 100).Stats.MaxMp);
        Assert.Equal(10, tuning.Capped(ItemStats.None, new ItemStats { MaxMp = 40 }, null, 200).Stats.MaxMp);
    }

    [Theory]
    [InlineData(4, 20, 3)] // 3.2
    [InlineData(5, 35, 3)] // 3.25
    [InlineData(30, 25, 23)] // 22.5: halves up
    [InlineData(5, 10, 5)] // 4.5: halves up
    [InlineData(20, 25, 15)]
    [InlineData(1000, 20, 800)]
    [InlineData(1, 99, 0)]
    [InlineData(7, 100, 0)]
    [InlineData(0, 50, 0)]
    public void A_cut_rounds_to_the_nearest_whole_number(int value, int percent, int expected)
    {
        Assert.Equal(expected, ItemSkillEffect.Cut(value, percent));
    }

    [Fact]
    public void Every_cut_is_within_half_a_point_of_its_percent_with_halves_rounded_up()
    {
        for (var value = 1; value <= 300; value++)
            for (var percent = 0; percent <= 100; percent++)
            {
                var cut = ItemSkillEffect.Cut(value, percent);
                var exact = value * (100L - percent);
                Assert.True(cut * 100L > exact - 50 && cut * 100L <= exact + 50, $"{percent}% off {value} gave {cut}");
            }
    }

    [Fact]
    public void A_cut_on_a_small_cost_rounds_to_the_nearest_whole_number()
    {
        var cheap = SkillSamples.Plain("test.cheap", 6, 4, 20, 100, 4, SkillSamples.Hit(6, 9, 5)).Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.Equal(3, cheap.Resolve(1, new ItemStats { SkillMpCostCutPercent = 20 }.SkillEffects).MpCost);
        Assert.Equal(4, cheap.Resolve(1, new ItemStats { SkillMpCostCutPercent = 10 }.SkillEffects).MpCost);
        var five = cheap with { MpCost = 5 };
        Assert.Equal(3, five.Resolve(1, new ItemStats { SkillMpCostCutPercent = 35 }.SkillEffects).MpCost);
    }

    [Fact]
    public void Two_item_effects_in_the_tree_merge_into_one_and_apply_once()
    {
        var might = SkillSamples.Might.Sanitized(out var problems);
        Assert.Empty(problems);
        var data = new SkillTreeData { Entries = [new() { SkillId = "test.strike" }, new() { SkillId = "warrior.might" }] };
        var tree = new SkillTree(data, [Strike, might]);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("test.strike", Lots, Lots));
        var item = new ItemStats { SkillCooldownCutPercent = 10, SkillMpCostCutPercent = 10, SkillDamagePercent = 5 };
        tree.SetEffects([.. item.SkillEffects, .. item.SkillEffects]);

        Assert.True(tree.TryResolve("test.strike", out var use));
        // Merged into one 20% cut: 800 and 16; one after the other would give 1000 * 0.9 * 0.9 = 810.
        Assert.Equal(800, use.CooldownTicks);
        Assert.Equal(16, use.MpCost);
        Assert.Equal(DamageBonus.Apply(13, 10), use.Hits[0].Hit.Damage);
        Assert.Single(tree.UseEffectsFor("test.strike").OfType<ItemSkillEffect>());
    }

    [Fact]
    public void Two_ten_percent_cuts_apply_as_one_twenty_percent_cut()
    {
        var item = new ItemStats { SkillCooldownCutPercent = 10 };
        var total = new ItemTuning().Capped(item.Plus(item), ItemStats.None, null, 100).Stats;
        Assert.Equal(20, total.SkillCooldownCutPercent);
        // One after the other would give 1000 * 0.9 * 0.9 = 810.
        Assert.Equal(800, Use(total).CooldownTicks);
    }

    public static TheoryData<PassiveEffects, ItemStats> WrathCases => new()
    {
        { PassiveEffects.None, ItemStats.None },
        { new PassiveEffects { WrathRollMaxAdd = 150 }, new ItemStats { WrathRollMinAdd = 300, WrathRollMaxAdd = 300 } },
        { new PassiveEffects { WrathRollMinAdd = 2000 }, new ItemStats { WrathRollMinAdd = 5000 } },
        { new PassiveEffects { WrathRollMinAdd = -800, WrathRollMaxAdd = 50 }, new ItemStats { WrathRollMaxAdd = 10_000 } },
        { new PassiveEffects { WrathRollMaxAdd = 300 }, new ItemStats { WrathRollMinAdd = 10_000, WrathRollMaxAdd = 10_000 } },
    };

    [Theory]
    [MemberData(nameof(WrathCases))]
    public void Wrath_ends_from_items_and_passives_keep_low_at_most_high_and_each_end_under_its_cap(PassiveEffects passives, ItemStats items)
    {
        var wrath = new WrathTuning();
        var tuning = new ItemTuning();
        var (low, high) = tuning.PerfectGuardRoll(wrath, passives, items);
        Assert.InRange(low, 0, high);
        Assert.True(low <= wrath.Max * tuning.WrathRollLowCapPercent / 100, $"low {low}");
        Assert.True(high <= wrath.Max * tuning.WrathRollHighCapPercent / 100, $"high {high}");
    }

    [Fact]
    public void Wrath_ends_add_up_below_the_caps_and_stop_at_them()
    {
        var wrath = new WrathTuning();
        var tuning = new ItemTuning();
        var passives = new PassiveEffects { WrathRollMaxAdd = 150 };
        Assert.Equal((900, 1650), tuning.PerfectGuardRoll(wrath, passives, new ItemStats { WrathRollMinAdd = 100, WrathRollMaxAdd = 100 }));
        Assert.Equal((1000, 1800), tuning.PerfectGuardRoll(wrath, passives, new ItemStats { WrathRollMinAdd = 5000, WrathRollMaxAdd = 5000 }));
        Assert.Equal(wrath.PerfectGuardRoll(passives), tuning.PerfectGuardRoll(wrath, passives, ItemStats.None));
    }

    [Fact]
    public void The_roll_says_which_end_its_cap_cut_and_an_end_exactly_at_its_cap_is_not_cut()
    {
        var wrath = new WrathTuning();
        var tuning = new ItemTuning();
        var passives = new PassiveEffects { WrathRollMaxAdd = 150 };
        Assert.Equal((false, false), tuning.PerfectGuardRollCapped(wrath, passives, new ItemStats { WrathRollMinAdd = 100, WrathRollMaxAdd = 100 }));
        // Exactly at the caps: 800 + 200 = 1000 and 1400 + 150 + 250 = 1800.
        Assert.Equal((false, false), tuning.PerfectGuardRollCapped(wrath, passives, new ItemStats { WrathRollMinAdd = 200, WrathRollMaxAdd = 250 }));
        Assert.Equal((true, false), tuning.PerfectGuardRollCapped(wrath, passives, new ItemStats { WrathRollMinAdd = 201, WrathRollMaxAdd = 250 }));
        Assert.Equal((false, true), tuning.PerfectGuardRollCapped(wrath, passives, new ItemStats { WrathRollMinAdd = 200, WrathRollMaxAdd = 251 }));
        // The high end lifted to a capped low end is not cut by its own cap.
        var tight = new ItemTuning { WrathRollLowCapPercent = 20, WrathRollHighCapPercent = 25 };
        Assert.Equal((true, false), tight.PerfectGuardRollCapped(wrath, passives, new ItemStats { WrathRollMinAdd = 1500 }));
    }

    [Fact]
    public void The_low_end_is_capped_before_the_high_end_is_kept_above_it()
    {
        var wrath = new WrathTuning();
        var passives = new PassiveEffects { WrathRollMaxAdd = 250 };
        // Caps of 20% and 25%: low 800 + 1500 = 2300, capped to 2000; high 1400 + 250 = 1650, lifted only to the capped low end.
        var tuning = new ItemTuning { WrathRollLowCapPercent = 20, WrathRollHighCapPercent = 25 };
        Assert.Equal((2000, 2000), tuning.PerfectGuardRoll(wrath, passives, new ItemStats { WrathRollMinAdd = 1500 }));
    }

    [Fact]
    public void An_unsanitized_tuning_with_the_low_cap_above_the_high_cap_never_passes_the_high_cap()
    {
        var wrath = new WrathTuning();
        var tuning = new ItemTuning { WrathRollLowCapPercent = 30, WrathRollHighCapPercent = 20 };
        var (low, high) = tuning.PerfectGuardRoll(wrath, PassiveEffects.None, new ItemStats { WrathRollMinAdd = 5000, WrathRollMaxAdd = 5000 });
        Assert.Equal((2000, 2000), (low, high));
    }

    [Fact]
    public void Default_tuning_is_clean()
    {
        var tuning = new ItemTuning();
        Assert.Same(tuning, tuning.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    public static TheoryData<ItemTuning, string> BadTuning => new()
    {
        { new ItemTuning { GearPercentCap = -1 }, "GearPercentCap -1 must be 0 to 100; using 20" },
        { new ItemTuning { RunePercentCap = 101 }, "RunePercentCap 101 must be 0 to 100; using 15" },
        { new ItemTuning { GearMaxMpCapPercent = -1 }, "GearMaxMpCapPercent -1 must be 0 to 1000; using 40" },
        { new ItemTuning { SetMaxMpCapPercent = 1001 }, "SetMaxMpCapPercent 1001 must be 0 to 1000; using 5" },
        { new ItemTuning { RuneBoardSlots = 0 }, "RuneBoardSlots 0 must be 1 to 100; using 9" },
        { new ItemTuning { WrathRollLowCapPercent = 101 }, "WrathRollLowCapPercent 101 must be 0 to 100; using 10" },
        { new ItemTuning { WrathRollLowCapPercent = 30 }, "WrathRollHighCapPercent 18 must be 30 to 100; using 30" },
        { new ItemTuning { EquipmentSlots = ["weapon", "Head"] }, "EquipmentSlots 'Head' must be lower case letters, digits and _; dropped" },
        { new ItemTuning { EquipmentSlots = ["weapon", "weapon"] }, "EquipmentSlots lists 'weapon' twice; dropped" },
        { new ItemTuning { EquipmentSlots = [] }, "EquipmentSlots has no valid slot; using the defaults" },
    };

    [Theory]
    [MemberData(nameof(BadTuning))]
    public void Each_bad_tuning_value_is_fixed_with_one_line(ItemTuning raw, string line)
    {
        var clean = raw.Sanitized(out var problems);
        Assert.Equal(line, Assert.Single(problems));
        clean.Sanitized(out var again);
        Assert.Empty(again);
    }
}
