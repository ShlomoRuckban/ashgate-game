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
        var total = tuning.Capped(a.Plus(b), ItemStats.None);
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 20, SkillMpCostCutPercent = 20, SkillDamagePercent = 20 }, total);
        Assert.Equal(800, Use(total).CooldownTicks);
    }

    [Fact]
    public void A_rune_source_adds_on_top_of_capped_gear_and_stops_at_its_own_cap()
    {
        var tuning = new ItemTuning();
        var gear = new ItemStats { SkillCooldownCutPercent = 50, SkillMpCostCutPercent = 50, SkillDamagePercent = 50 };

        var withRune = tuning.Capped(gear, new ItemStats { SkillCooldownCutPercent = 10, SkillMpCostCutPercent = 10, SkillDamagePercent = 10 });
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 30, SkillMpCostCutPercent = 30, SkillDamagePercent = 30 }, withRune);
        Assert.Equal(700, Use(withRune).CooldownTicks);
        Assert.True(Use(withRune).CooldownTicks < Use(tuning.Capped(gear, ItemStats.None)).CooldownTicks);

        var withRunes = tuning.Capped(gear, new ItemStats { SkillCooldownCutPercent = 40, SkillMpCostCutPercent = 40, SkillDamagePercent = 40 });
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 35, SkillMpCostCutPercent = 35, SkillDamagePercent = 35 }, withRunes);
        Assert.Equal(650, Use(withRunes).CooldownTicks);
    }

    [Fact]
    public void The_caps_leave_max_mp_and_wrath_ends_alone()
    {
        var gear = new ItemStats { MaxMp = 40, WrathRollMinAdd = 300, WrathRollMaxAdd = 400 };
        var runes = new ItemStats { MaxMp = 10, WrathRollMinAdd = 100 };
        Assert.Equal(new ItemStats { MaxMp = 50, WrathRollMinAdd = 400, WrathRollMaxAdd = 400 }, new ItemTuning().Capped(gear, runes));
    }

    [Fact]
    public void Two_ten_percent_cuts_apply_as_one_twenty_percent_cut()
    {
        var item = new ItemStats { SkillCooldownCutPercent = 10 };
        var total = new ItemTuning().Capped(item.Plus(item), ItemStats.None);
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
        Assert.Equal((1100, 1850), tuning.PerfectGuardRoll(wrath, passives, new ItemStats { WrathRollMinAdd = 300, WrathRollMaxAdd = 300 }));
        Assert.Equal((2000, 2500), tuning.PerfectGuardRoll(wrath, passives, new ItemStats { WrathRollMinAdd = 5000, WrathRollMaxAdd = 5000 }));
        Assert.Equal(wrath.PerfectGuardRoll(passives), tuning.PerfectGuardRoll(wrath, passives, ItemStats.None));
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
        { new ItemTuning { WrathRollLowCapPercent = 101 }, "WrathRollLowCapPercent 101 must be 0 to 100; using 20" },
        { new ItemTuning { WrathRollLowCapPercent = 30 }, "WrathRollHighCapPercent 25 must be 30 to 100; using 30" },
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
