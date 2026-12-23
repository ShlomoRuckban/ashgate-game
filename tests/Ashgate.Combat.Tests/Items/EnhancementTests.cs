using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Tests.Items;

/// <summary>Enhancement: attempts, their costs and odds, level loss, stat scaling and the caps (M6 plan, assumption 11).</summary>
public class EnhancementTests
{
    private static ItemData Ore => InventoryTests.Ore;

    private static ItemData Helm => new()
    {
        Id = "gear.enh_helm", Name = "Enh Helm", Kind = ItemKind.Gear, Slot = "head",
        Stats = [new ItemStats { MaxMp = 15, SkillDamagePercent = 4, SkillCooldownCutPercent = 3 }],
        StatsPerLevel = new ItemStats { MaxMp = 2, SkillDamagePercent = 1 },
    };

    private static ItemData Strong(string id, string slot) => new()
    {
        Id = id, Name = id, Kind = ItemKind.Gear, Slot = slot,
        Stats =
        [
            new ItemStats { MaxMp = 5, SkillDamagePercent = 2 },
            null, null, null,
            new ItemStats { MaxMp = 20, SkillDamagePercent = 8, SkillMpCostCutPercent = 8, SkillCooldownCutPercent = 8, WrathRollMinAdd = 300, WrathRollMaxAdd = 400 },
        ],
        StatsPerLevel = new ItemStats { MaxMp = 2, SkillDamagePercent = 1, SkillMpCostCutPercent = 1, SkillCooldownCutPercent = 1, WrathRollMinAdd = 30, WrathRollMaxAdd = 40 },
    };

    /// <summary>The default rules paid in test ore; with a chance, that chance at every level.</summary>
    private static EnhancementTuning Tuning(int? chance = null) => new()
    {
        MaterialId = Ore.Id,
        ChancePercent = chance is { } c ? Enumerable.Repeat(c, 10).ToList() : EnhancementTuning.DefaultChancePercent,
    };

    private static Equipment New(EnhancementTuning? tuning = null, int slots = 6)
    {
        var catalog = new ItemCatalog(
            [Helm, Ore, ItemDataTests.Rune, Strong("gear.strong_helm", "head"), Strong("gear.strong_body", "body"), Strong("gear.strong_feet", "feet")],
            new ItemTuning { InventorySlots = slots },
            tuning ?? Tuning());
        Assert.Empty(catalog.Problems);
        return new Equipment(new Inventory(catalog, new ItemIdAuthority()), 10);
    }

    private static int Give(Inventory inventory, string id, int count = 1, Rarity rarity = Rarity.Common, int level = 0)
    {
        Assert.True(inventory.Catalog.TryGet(id, out var definition));
        var item = inventory.Ids.Issue(definition, rarity, count) with { Level = level };
        Assert.True(inventory.TryAdd(item).Done);
        return inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id);
    }

    private static LootRng Rng() => Enhancement.NewGenerator(42, 1);

    /// <summary>A chance every attempt here fails: <see cref="Rng"/>'s first draws are 58 and 20 (0% is refused before paying).</summary>
    private const int Fails = 1;

    [Fact]
    public void One_seed_gives_pinned_results_through_the_inventory()
    {
        // Worked out by a separate Python implementation of the generator and the roll, not copied from this code's output.
        (bool, int)[] pinned =
        [
            (true, 1), (true, 2), (false, 2), (false, 2), (true, 3), (true, 4), (false, 4), (false, 4), (true, 5), (false, 4),
            (false, 4), (true, 5), (false, 4), (false, 4), (true, 5), (false, 4), (false, 4), (true, 5), (true, 6), (false, 5),
        ];
        Assert.Equal(0xD3A4F2717EA2EC94UL, LootRng.Derive(42, 1, LootStream.Enhancement));
        var inventory = New().Inventory;
        var slot = Give(inventory, Helm.Id);
        var id = inventory.Slots[slot]!.Id;
        Give(inventory, Ore.Id, 20);
        var rng = Rng();

        var results = new List<(bool, int)>();
        for (var i = 0; i < pinned.Length; i++)
        {
            var result = Enhancement.TryEnhance(inventory, slot, rng, runActive: false);
            Assert.True(result.Attempted);
            Assert.Equal(1, result.MaterialsUsed);
            results.Add((result.Succeeded, result.LevelAfter));
            Assert.Equal(result.LevelAfter, inventory.Slots[slot]!.Level);
            Assert.Equal(id, inventory.Slots[slot]!.Id);
        }
        Assert.Equal(pinned, results);
        Assert.Equal(0, inventory.CountOf(Ore.Id));
    }

    [Fact]
    public void Each_level_succeeds_within_one_point_of_its_chance_over_100000_attempts()
    {
        var tuning = new EnhancementTuning().Sanitized(out _);
        var rng = Rng();
        for (var level = 0; level < tuning.MaxLevel; level++)
        {
            var successes = 0;
            for (var i = 0; i < 100_000; i++)
                if (Enhancement.Roll(tuning, level, rng).Succeeded) successes++;
            var percent = successes / 1000.0;
            Assert.InRange(percent, tuning.ChanceFrom(level) - 1.0, tuning.ChanceFrom(level) + 1.0);
        }
    }

    [Fact]
    public void A_roll_draws_exactly_one_value_even_at_a_sure_chance()
    {
        var tuning = new EnhancementTuning().Sanitized(out _);
        var rng = Rng();
        var copy = rng.Copy();
        Assert.True(Enhancement.Roll(tuning, 0, rng).Succeeded);
        copy.NextUInt64();
        Assert.Equal(copy.State, rng.State);
    }

    [Fact]
    public void Each_refusal_has_its_reason_and_changes_nothing()
    {
        var equipment = New();
        var inventory = equipment.Inventory;
        var helm = Give(inventory, Helm.Id);
        var rune = Give(inventory, ItemDataTests.Rune.Id);
        var ore = Give(inventory, Ore.Id, 3);
        var maxed = Give(inventory, Helm.Id, level: 10);
        var rng = Rng();

        void Refused(EnhanceRefusal reason, Func<EnhanceResult> attempt)
        {
            var revision = inventory.Revision;
            var worn = equipment.Revision;
            var state = rng.State;
            var slots = inventory.Slots.ToList();
            var result = attempt();
            Assert.Equal(reason, result.Refusal);
            Assert.False(result.Attempted);
            Assert.Equal(0, result.MaterialsUsed);
            Assert.Equal(revision, inventory.Revision);
            Assert.Equal(worn, equipment.Revision);
            Assert.Equal(state, rng.State);
            Assert.Equal(slots, inventory.Slots.ToList());
        }

        Refused(EnhanceRefusal.DuringRun, () => Enhancement.TryEnhance(inventory, helm, rng, runActive: true));
        Refused(EnhanceRefusal.NoSuchSlot, () => Enhancement.TryEnhance(inventory, -1, rng, false));
        Refused(EnhanceRefusal.NoSuchSlot, () => Enhancement.TryEnhance(inventory, inventory.Slots.Count, rng, false));
        Refused(EnhanceRefusal.EmptySlot, () => Enhancement.TryEnhance(inventory, inventory.Slots.ToList().IndexOf(null), rng, false));
        Refused(EnhanceRefusal.NotGear, () => Enhancement.TryEnhance(inventory, rune, rng, false));
        Refused(EnhanceRefusal.NotGear, () => Enhancement.TryEnhance(inventory, ore, rng, false));
        Refused(EnhanceRefusal.MaxLevel, () => Enhancement.TryEnhance(inventory, maxed, rng, false));
        Refused(EnhanceRefusal.UnknownEquipmentSlot, () => Enhancement.TryEnhanceWorn(equipment, "tail", rng, false));
        Refused(EnhanceRefusal.EmptySlot, () => Enhancement.TryEnhanceWorn(equipment, "head", rng, false));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(helm));
        Refused(EnhanceRefusal.DuringRun, () => Enhancement.TryEnhanceWorn(equipment, "head", rng, true));

        // 3 ore on hand; an attempt that costs 4 takes none of them.
        var costly = New(Tuning() with { MaterialsPerAttempt = [4] });
        inventory = costly.Inventory;
        equipment = costly;
        helm = Give(inventory, Helm.Id);
        Give(inventory, Ore.Id, 3);
        Refused(EnhanceRefusal.NotEnoughMaterials, () => Enhancement.TryEnhance(inventory, helm, rng, false));

        // The tuning names a material the catalog doesn't have.
        var catalog = new ItemCatalog([Helm, Ore], new ItemTuning(), new EnhancementTuning { MaterialId = "material.missing" });
        equipment = new Equipment(new Inventory(catalog, new ItemIdAuthority()));
        inventory = equipment.Inventory;
        helm = Give(inventory, Helm.Id);
        Give(inventory, Ore.Id, 5);
        Refused(EnhanceRefusal.UnknownMaterial, () => Enhancement.TryEnhance(inventory, helm, rng, false));

        // The tuning names an item that isn't a material: spare helms can't pay for an attempt.
        catalog = new ItemCatalog([Helm, Ore], new ItemTuning(), new EnhancementTuning { MaterialId = Helm.Id });
        equipment = new Equipment(new Inventory(catalog, new ItemIdAuthority()));
        inventory = equipment.Inventory;
        helm = Give(inventory, Helm.Id);
        Give(inventory, Helm.Id);
        Refused(EnhanceRefusal.UnknownMaterial, () => Enhancement.TryEnhance(inventory, helm, rng, false));
    }

    [Fact]
    public void The_offer_gives_the_chance_the_cost_and_what_a_failure_leaves_and_refuses_what_the_attempt_refuses()
    {
        var equipment = New(Tuning() with { MaterialsPerAttempt = [1, 1, 1, 1, 1, 2] });
        var inventory = equipment.Inventory;
        var fresh = Give(inventory, Helm.Id);
        var four = Give(inventory, Helm.Id, level: 4);
        var five = Give(inventory, Helm.Id, level: 5);
        var maxed = Give(inventory, Helm.Id, level: 10);
        var rune = Give(inventory, ItemDataTests.Rune.Id);
        Give(inventory, Ore.Id, 1);
        EnhanceOffer Offer(int slot, bool run = false) => Enhancement.Offer(inventory, inventory.Slots[slot], run);

        Assert.Equal(new EnhanceOffer(EnhanceRefusal.None, 0, 100, 1, 1, Ore.Id, 0), Offer(fresh));
        Assert.Equal(new EnhanceOffer(EnhanceRefusal.None, 4, 67, 1, 1, Ore.Id, 4), Offer(four));
        // From +5 the target is +6: a failure drops a level, and this tuning asks 2 ore there.
        Assert.Equal(new EnhanceOffer(EnhanceRefusal.NotEnoughMaterials, 5, 58, 2, 1, Ore.Id, 4), Offer(five));
        Assert.True(Offer(five).FailureLosesLevel);
        Assert.Equal(new EnhanceOffer(EnhanceRefusal.MaxLevel, 10, 0, 0, 1, Ore.Id, 10), Offer(maxed));
        Assert.Equal(EnhanceRefusal.NotGear, Offer(rune).Refusal);
        Assert.Equal(EnhanceRefusal.DuringRun, Offer(fresh, run: true).Refusal);
        Assert.Equal(EnhanceRefusal.EmptySlot, Enhancement.Offer(inventory, null, false).Refusal);

        var rng = Rng();
        foreach (var slot in new[] { five, maxed, rune })
            Assert.Equal(Offer(slot).Refusal, Enhancement.TryEnhance(inventory, slot, rng, false).Refusal);
        Assert.Equal(EnhanceRefusal.DuringRun, Enhancement.TryEnhance(inventory, fresh, rng, true).Refusal);
        Assert.True(Enhancement.TryEnhance(inventory, fresh, rng, false).Succeeded);

        var noChance = new Inventory(new ItemCatalog([Helm, Ore], new ItemTuning(), Tuning() with { ChancePercent = [100, 0] }), new ItemIdAuthority());
        var one = Give(noChance, Helm.Id, level: 1);
        Give(noChance, Ore.Id, 5);
        Assert.Equal(new EnhanceOffer(EnhanceRefusal.NoChance, 1, 0, 1, 5, Ore.Id, 1), Enhancement.Offer(noChance, noChance.Slots[one], false));
    }

    [Fact]
    public void Setting_a_worn_level_clamps_it_to_0_to_the_max_and_is_one_change_that_works_with_a_full_inventory()
    {
        var equipment = New(slots: 1);
        var inventory = equipment.Inventory;
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(inventory, Helm.Id)));
        Give(inventory, Ore.Id, 3);
        Assert.Equal(0, inventory.FreeSlots);
        var id = equipment.In("head")!.Id;
        var revision = equipment.Revision;

        Assert.Equal(ItemRefusal.None, equipment.TrySetWornLevel("head", 14, out var item));
        Assert.Equal((id, 10), (item!.Id, item.Level));
        Assert.Equal(item, equipment.In("head"));
        Assert.Equal(revision + 1, equipment.Revision);
        Assert.Equal(15 + 2 * 10, equipment.Effects.MaxMp);
        Assert.Equal(ItemRefusal.None, equipment.TrySetWornLevel("head", -3, out item));
        Assert.Equal(0, item!.Level);
        Assert.Equal(15, equipment.Effects.MaxMp);
        // The same level again is no change.
        revision = equipment.Revision;
        Assert.Equal(ItemRefusal.None, equipment.TrySetWornLevel("head", 0, out _));
        Assert.Equal(revision, equipment.Revision);
        Assert.Equal(3, inventory.CountOf(Ore.Id));

        Assert.Equal(ItemRefusal.EmptySlot, equipment.TrySetWornLevel("body", 3, out item));
        Assert.Null(item);
        Assert.Equal(ItemRefusal.UnknownEquipmentSlot, equipment.TrySetWornLevel("tail", 3, out _));
    }

    [Fact]
    public void A_zero_chance_is_refused_before_anything_is_paid()
    {
        var catalog = new ItemCatalog([Helm, Ore], new ItemTuning(), Tuning() with { ChancePercent = [100, 0] });
        Assert.Equal(0, catalog.Enhancement.ChanceFrom(1));
        var inventory = new Inventory(catalog, new ItemIdAuthority());
        var fresh = Give(inventory, Helm.Id);
        var one = Give(inventory, Helm.Id, level: 1);
        Give(inventory, Ore.Id, 5);
        var rng = Rng();
        var state = rng.State;
        var revision = inventory.Revision;

        var refused = Enhancement.TryEnhance(inventory, one, rng, false);
        Assert.Equal(EnhanceRefusal.NoChance, refused.Refusal);
        Assert.Equal((0, 5, 1), (refused.MaterialsUsed, inventory.CountOf(Ore.Id), inventory.Slots[one]!.Level));
        Assert.Equal(state, rng.State);
        Assert.Equal(revision, inventory.Revision);

        Assert.True(Enhancement.TryEnhance(inventory, fresh, rng, false).Succeeded);
    }

    [Fact]
    public void Each_attempt_raises_the_inventory_revision_once()
    {
        var equipment = New(Tuning(100));
        var inventory = equipment.Inventory;
        var loose = Give(inventory, Helm.Id);
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(inventory, Helm.Id)));
        Give(inventory, Ore.Id, 5);

        var revision = inventory.Revision;
        Assert.True(Enhancement.TryEnhance(inventory, loose, Rng(), false).Succeeded);
        Assert.Equal(revision + 1, inventory.Revision);

        var worn = equipment.Revision;
        Assert.True(Enhancement.TryEnhanceWorn(equipment, "head", Rng(), false).Succeeded);
        Assert.Equal(revision + 2, inventory.Revision);
        Assert.Equal(worn + 1, equipment.Revision);
    }

    [Fact]
    public void The_inventory_refuses_a_level_above_the_max()
    {
        var inventory = New().Inventory;
        Assert.True(inventory.Catalog.TryGet(Helm.Id, out var helm));
        var tooHigh = inventory.Ids.Issue(helm, Rarity.Common) with { Level = 11 };
        Assert.Equal(0, inventory.RoomFor(tooHigh));
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(tooHigh).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAddAll([tooHigh]));
        Assert.False(inventory.HasRoomFor([tooHigh]));
        Assert.True(inventory.HasRoomFor([tooHigh with { Level = 10 }]));
        Assert.True(inventory.TryAdd(tooHigh with { Level = 10 }).Done);
    }

    [Fact]
    public void Materials_are_used_up_on_success_and_on_failure()
    {
        foreach (var chance in new[] { 100, Fails })
        {
            var inventory = New(Tuning(chance) with { MaterialsPerAttempt = [3] }).Inventory;
            var helm = Give(inventory, Helm.Id);
            Give(inventory, Ore.Id, 10);
            var result = Enhancement.TryEnhance(inventory, helm, Rng(), false);
            Assert.True(result.Attempted);
            Assert.Equal(chance == 100, result.Succeeded);
            Assert.Equal(3, result.MaterialsUsed);
            Assert.Equal(7, inventory.CountOf(Ore.Id));
        }
    }

    [Fact]
    public void The_cost_is_the_target_levels_and_comes_from_several_stacks()
    {
        var inventory = New(Tuning(100) with { MaterialsPerAttempt = [1, 2, 5] }).Inventory;
        var helm = Give(inventory, Helm.Id, level: 2);
        var big = Give(inventory, Ore.Id, 20);
        Give(inventory, Ore.Id, 20);
        var bigId = inventory.Slots[big]!.Id;
        Assert.Equal(ItemRefusal.None, inventory.TryTake(big, 17, out _));
        // Stacks of 3 and 20: the attempt for +3 costs 5, the 3-stack goes first, then 2 from the full one.
        var result = Enhancement.TryEnhance(inventory, helm, Rng(), false);
        Assert.Equal(5, result.MaterialsUsed);
        Assert.Null(inventory.Slots[big]);
        Assert.Equal(18, inventory.CountOf(Ore.Id));
        Assert.DoesNotContain(inventory.Slots, s => s?.Id == bigId);
        // The cost of the last level repeats for levels past the list.
        Assert.Equal(5, inventory.Catalog.Enhancement.MaterialsFrom(8));
    }

    [Fact]
    public void A_failure_below_the_loss_level_keeps_the_level_and_from_it_drops_one()
    {
        var inventory = New(Tuning(Fails)).Inventory;
        var fromFour = Give(inventory, Helm.Id, level: 4);
        var fromFive = Give(inventory, Helm.Id, level: 5);
        Give(inventory, Ore.Id, 20);
        var rng = Rng();

        var keep = Enhancement.TryEnhance(inventory, fromFour, rng, false);
        Assert.Equal((false, 4, 4), (keep.Succeeded, keep.LevelBefore, keep.LevelAfter));
        Assert.Equal(4, inventory.Slots[fromFour]!.Level);

        var drop = Enhancement.TryEnhance(inventory, fromFive, rng, false);
        Assert.Equal((false, 5, 4), (drop.Succeeded, drop.LevelBefore, drop.LevelAfter));
        Assert.Equal(4, inventory.Slots[fromFive]!.Level);
    }

    [Fact]
    public void A_loss_level_above_the_max_never_costs_a_level()
    {
        var inventory = New(Tuning(Fails) with { LevelLossFromTarget = 11 }).Inventory;
        var helm = Give(inventory, Helm.Id, level: 9);
        Give(inventory, Ore.Id, 5);
        for (var i = 0; i < 5; i++) Assert.Equal((true, 9), (Enhancement.TryEnhance(inventory, helm, Rng(), false) is var r ? (r.Attempted, r.LevelAfter) : default));
    }

    [Fact]
    public void Nothing_ever_destroys_or_removes_the_item_or_takes_it_below_zero()
    {
        var always = New(Tuning(Fails) with { LevelLossFromTarget = 1 }).Inventory;
        var helm = Give(always, Helm.Id, level: 2);
        var id = always.Slots[helm]!.Id;
        Give(always, Ore.Id, 20);
        for (var i = 0; i < 20; i++) Enhancement.TryEnhance(always, helm, Rng(), false);
        Assert.Equal(new ItemInstance(id, Helm.Id, Rarity.Common), always.Slots[helm]);

        var equipment = New(slots: 40);
        var inventory = equipment.Inventory;
        var worn = Give(inventory, Helm.Id);
        var loose = Give(inventory, "gear.strong_body", rarity: Rarity.Epic);
        var wornId = inventory.Slots[worn]!.Id;
        var looseId = inventory.Slots[loose]!.Id;
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(worn));
        var rng = Rng();
        var attempts = 0;
        while (attempts < 3000)
        {
            if (inventory.CountOf(Ore.Id) < 2) Give(inventory, Ore.Id, 20);
            foreach (var result in new[] { Enhancement.TryEnhanceWorn(equipment, "head", rng, false), Enhancement.TryEnhance(inventory, loose, rng, false) })
            {
                Assert.True(result.Attempted || result.Refusal == EnhanceRefusal.MaxLevel, result.Refusal.ToString());
                attempts++;
            }
            Assert.Equal(wornId, equipment.In("head")!.Id);
            Assert.Equal(looseId, inventory.Slots[loose]!.Id);
            Assert.Equal(Rarity.Epic, inventory.Slots[loose]!.Rarity);
            Assert.InRange(equipment.In("head")!.Level, 0, 10);
            Assert.InRange(inventory.Slots[loose]!.Level, 0, 10);
        }
    }

    [Theory]
    [InlineData(0, 15, 4, 3)]
    [InlineData(1, 17, 5, 3)]
    [InlineData(5, 25, 9, 3)]
    [InlineData(10, 35, 14, 3)] // the cooldown cut has no amount per level, so it stays
    [InlineData(14, 35, 14, 3)] // past the max level counts as the max
    [InlineData(-2, 15, 4, 3)]
    public void Each_level_adds_the_item_s_flat_amount_per_level(int level, int maxMp, int damage, int cooldown)
    {
        var tuning = new EnhancementTuning().Sanitized(out _);
        var stats = new ItemInstance(1, Helm.Id, Rarity.Common) { Level = level }.Stats(Helm, tuning);
        Assert.Equal(new ItemStats { MaxMp = maxMp, SkillDamagePercent = damage, SkillCooldownCutPercent = cooldown }, stats);
        var flat = Helm with { StatsPerLevel = ItemStats.None };
        Assert.Equal(Helm.StatsAt(Rarity.Common), new ItemInstance(1, Helm.Id, Rarity.Common) { Level = level }.Stats(flat, tuning));
    }

    [Fact]
    public void The_amount_per_level_is_the_same_at_every_rarity()
    {
        var tuning = new EnhancementTuning().Sanitized(out _);
        foreach (var rarity in Rarities.All)
            Assert.Equal(Strong("gear.s", "head").StatsAt(rarity).Plus(new ItemStats { MaxMp = 6, SkillDamagePercent = 3, SkillMpCostCutPercent = 3,
                SkillCooldownCutPercent = 3, WrathRollMinAdd = 90, WrathRollMaxAdd = 120 }), tuning.Scaled(Strong("gear.s", "head"), rarity, 3));
    }

    [Fact]
    public void Scaling_never_pushes_a_stat_past_its_range()
    {
        var tuning = new EnhancementTuning { MaxLevel = 50 }.Sanitized(out _);
        var item = new ItemData
        {
            Id = "gear.big", Kind = ItemKind.Gear, Slot = "head",
            Stats = [new ItemStats { SkillDamagePercent = 90, MaxMp = 9_000, WrathRollMaxAdd = 9_000 }],
            StatsPerLevel = new ItemStats { SkillDamagePercent = 100, MaxMp = int.MaxValue, WrathRollMaxAdd = int.MaxValue },
        };
        var scaled = tuning.Scaled(item, Rarity.Common, 50);
        Assert.Equal(ItemStats.None.Plus(new ItemStats { SkillDamagePercent = 100, MaxMp = int.MaxValue, WrathRollMaxAdd = int.MaxValue }), scaled);
    }

    [Fact]
    public void The_materials_of_a_tuning_not_sanitized_with_a_max_level_below_one_are_the_first_entry()
    {
        Assert.Equal(3, new EnhancementTuning { MaxLevel = 0, MaterialsPerAttempt = [3, 5] }.MaterialsFrom(4));
        Assert.Equal(3, new EnhancementTuning { MaxLevel = -5, MaterialsPerAttempt = [3, 5] }.MaterialsFrom(0));
    }

    [Fact]
    public void Enhancing_a_worn_item_is_one_equipment_change_and_works_with_a_full_inventory()
    {
        var equipment = New(Tuning(100), slots: 2);
        var inventory = equipment.Inventory;
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(inventory, Helm.Id)));
        Give(inventory, Ore.Id, 20);
        Give(inventory, ItemDataTests.Rune.Id);
        Assert.Equal(0, inventory.FreeSlots);
        var before = equipment.Effects;
        var revision = equipment.Revision;
        var id = equipment.In("head")!.Id;

        var result = Enhancement.TryEnhanceWorn(equipment, "head", Rng(), false);
        Assert.True(result.Succeeded);
        Assert.Equal(revision + 1, equipment.Revision);
        Assert.Equal(id, equipment.In("head")!.Id);
        Assert.Equal(1, equipment.In("head")!.Level);
        Assert.Equal(before with { MaxMp = 17, SkillDamagePercent = 5 }, equipment.Effects);
        Assert.Equal(19, inventory.CountOf(Ore.Id));
        Assert.Equal(0, inventory.FreeSlots);
    }

    [Fact]
    public void A_failed_attempt_that_keeps_the_level_is_no_equipment_change()
    {
        var equipment = New(Tuning(Fails));
        Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(equipment.Inventory, Helm.Id, level: 3)));
        Give(equipment.Inventory, Ore.Id, 5);
        var revision = equipment.Revision;
        var effects = equipment.Effects;
        var result = Enhancement.TryEnhanceWorn(equipment, "head", Rng(), false);
        Assert.Equal((true, false, 3), (result.Attempted, result.Succeeded, result.LevelAfter));
        Assert.Equal(revision, equipment.Revision);
        Assert.Same(effects, equipment.Effects);
    }

    [Fact]
    public void An_equipped_items_enhancement_changes_the_effect_sum_still_inside_the_caps()
    {
        var equipment = New(Tuning(100));
        var inventory = equipment.Inventory;
        foreach (var id in new[] { "gear.strong_helm", "gear.strong_body", "gear.strong_feet" })
            Assert.Equal(ItemRefusal.None, equipment.TryEquip(Give(inventory, id, rarity: Rarity.Mythic, level: 9)));
        Give(inventory, Ore.Id, 20);
        var itemTuning = inventory.Catalog.Tuning;
        var capsBefore = itemTuning.Capped(equipment.Effects, RuneBoardEffects.None, 100).Stats;

        var result = Enhancement.TryEnhanceWorn(equipment, "head", Rng(), false);
        Assert.Equal(10, result.LevelAfter);
        // +10 adds ten times the amount per level to the Mythic row: 18% each percent, 40 MP, 600 to 800 Wrath on the helm; +9: 17% and 38.
        Assert.Equal(new ItemStats
        {
            MaxMp = 40 + 38 + 38, SkillDamagePercent = 18 + 17 + 17, SkillMpCostCutPercent = 52, SkillCooldownCutPercent = 52,
            WrathRollMinAdd = 600 + 570 + 570, WrathRollMaxAdd = 800 + 760 + 760,
        }, equipment.Effects);

        var capped = itemTuning.Capped(equipment.Effects, RuneBoardEffects.None, 100).Stats;
        // Capped leaves the Wrath ends to the roll, which caps them below; everything it caps stays where it was at +9.
        Assert.Equal(capsBefore with { WrathRollMinAdd = capped.WrathRollMinAdd, WrathRollMaxAdd = capped.WrathRollMaxAdd }, capped);
        Assert.Equal(itemTuning.GearPercentCap, capped.SkillDamagePercent);
        Assert.Equal(itemTuning.GearPercentCap, capped.SkillMpCostCutPercent);
        Assert.Equal(itemTuning.GearPercentCap, capped.SkillCooldownCutPercent);
        Assert.Equal(100 * itemTuning.GearMaxMpCapPercent / 100, capped.MaxMp);
        var roll = itemTuning.PerfectGuardRoll(new Ashgate.Combat.Players.WrathTuning(), new Ashgate.Combat.Skills.PassiveEffects(), equipment.Effects);
        var gauge = new Ashgate.Combat.Players.WrathTuning().Max;
        Assert.True(roll.Min <= gauge * itemTuning.WrathRollLowCapPercent / 100);
        Assert.True(roll.Max <= gauge * itemTuning.WrathRollHighCapPercent / 100);
    }

    [Fact]
    public void The_generator_is_the_players_tagged_enhancement_stream()
    {
        Assert.Equal(new LootRng(LootRng.Derive(7, 2, LootStream.Enhancement)).NextUInt64(), Enhancement.NewGenerator(7, 2).NextUInt64());
        Assert.NotEqual(Enhancement.NewGenerator(7, 1).NextUInt64(), Enhancement.NewGenerator(7, 2).NextUInt64());
        Assert.Throws<ArgumentOutOfRangeException>(() => Enhancement.NewGenerator(7, LootRng.SharedPlayerId));
    }

    [Fact]
    public void Remove_by_kind_takes_the_smallest_stacks_first_all_or_nothing()
    {
        var inventory = New(slots: 6).Inventory;
        var a = Give(inventory, Ore.Id, 20);
        var b = Give(inventory, Ore.Id, 20);
        Give(inventory, Helm.Id);
        Assert.Equal(ItemRefusal.None, inventory.TryTake(b, 16, out _));
        var aId = inventory.Slots[a]!.Id;
        var revision = inventory.Revision;

        Assert.Equal(ItemRefusal.NotEnough, inventory.TryRemove(Ore.Id, 25));
        Assert.Equal(ItemRefusal.BadCount, inventory.TryRemove(Ore.Id, 0));
        Assert.Equal(ItemRefusal.UnknownItem, inventory.TryRemove("material.none", 1));
        Assert.Equal(ItemRefusal.NotMaterial, inventory.TryRemove(Helm.Id, 1));
        Assert.Equal(revision, inventory.Revision);
        Assert.Equal(24, inventory.CountOf(Ore.Id));

        Assert.Equal(ItemRefusal.None, inventory.TryRemove(Ore.Id, 6));
        Assert.Equal(revision + 1, inventory.Revision);
        Assert.Null(inventory.Slots[b]);
        Assert.Equal(new ItemInstance(aId, Ore.Id, Ore.Rarity) { Count = 18 }, inventory.Slots[a]);
    }

    [Fact]
    public void A_clean_tuning_sanitizes_with_no_lines_and_keeps_its_values()
    {
        var clean = new EnhancementTuning().Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.Equal(EnhancementTuning.DefaultChancePercent, clean.ChancePercent);
        Assert.Equal(Enumerable.Repeat(1, 10), clean.MaterialsPerAttempt);
        Assert.Equal((10, 6), (clean.MaxLevel, clean.LevelLossFromTarget));
        clean.Sanitized(out problems);
        Assert.Empty(problems);
        Assert.Empty(new ItemCatalog([], enhancement: new EnhancementTuning { MaxLevel = 3, ChancePercent = [100, 80, 60], LevelLossFromTarget = 4 }).Problems);
    }

    public static TheoryData<string, EnhancementTuning, Func<EnhancementTuning, bool>> BadTunings() => new()
    {
        { "max level 0", new EnhancementTuning { MaxLevel = 0 }, t => t.MaxLevel == 10 },
        { "max level too high", new EnhancementTuning { MaxLevel = 51 }, t => t.MaxLevel == 10 },
        { "bad material id", new EnhancementTuning { MaterialId = "Bad Id" }, t => t.MaterialId == "material.enhancement_stone" },
        { "chance above 100", new EnhancementTuning { ChancePercent = [120, 90, 80, 70, 60, 50, 40, 30, 20, 10] }, t => t.ChancePercent[0] == 100 },
        { "chance below 0", new EnhancementTuning { ChancePercent = [100, 90, 80, 70, 60, 50, 40, 30, 20, -5] }, t => t.ChancePercent[9] == 0 },
        { "rising chance", new EnhancementTuning { ChancePercent = [100, 90, 95, 70, 60, 50, 40, 30, 20, 10] }, t => t.ChancePercent[2] == 90 },
        { "too few chances", new EnhancementTuning { ChancePercent = [100, 50] }, t => t.ChancePercent.Count == 10 && t.ChancePercent[9] == 50 },
        { "too many chances", new EnhancementTuning { MaxLevel = 3 }, t => t.ChancePercent.SequenceEqual([100, 92, 83]) },
        { "no chances", new EnhancementTuning { ChancePercent = [] }, t => t.ChancePercent.SequenceEqual(EnhancementTuning.DefaultChancePercent) },
        { "materials 0", new EnhancementTuning { MaterialsPerAttempt = [1, 0] }, t => t.MaterialsPerAttempt[1] == 1 },
        { "too many materials", new EnhancementTuning { MaterialsPerAttempt = Enumerable.Repeat(2, 11).ToList() }, t => t.MaterialsPerAttempt.Count == 10 },
        { "no materials", new EnhancementTuning { MaterialsPerAttempt = [] }, t => t.MaterialsPerAttempt.All(m => m == 1) },
        { "loss level 0", new EnhancementTuning { LevelLossFromTarget = 0 }, t => t.LevelLossFromTarget == 6 },
    };

    [Theory]
    [MemberData(nameof(BadTunings))]
    public void Each_bad_value_is_fixed_with_one_line_and_stays_fixed(string name, EnhancementTuning raw, Func<EnhancementTuning, bool> isFixed)
    {
        var clean = raw.Sanitized(out var problems);
        Assert.True(problems.Count == 1, $"{name}: {string.Join(" | ", problems)}");
        Assert.True(isFixed(clean), name);
        clean.Sanitized(out var again);
        Assert.Empty(again);
        var catalogProblems = new ItemCatalog([], enhancement: raw).Problems;
        Assert.Single(catalogProblems);
        Assert.StartsWith("enhancement: ", catalogProblems[0]);
    }
}
