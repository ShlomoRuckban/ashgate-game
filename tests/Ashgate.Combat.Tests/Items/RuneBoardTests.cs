using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>The rune board: placing and removing, set counts and bonuses, per-skill rune effects under the caps, and the preview (M6 plan, assumptions 12 and 13).</summary>
public class RuneBoardTests
{
    private const int Lots = 100;

    /// <summary>Skills s1 to s9: each 30 ticks long, 20 MP, a 1000-tick cooldown, one hit of 13 damage.</summary>
    private static readonly string[] SkillIds = [.. Enumerable.Range(1, 9).Select(i => $"test.s{i}")];

    private static SkillData Skill(string id)
    {
        var skill = SkillSamples.Plain(id, 6, 4, 20, 1000, 20, SkillSamples.Hit(6, 9, 13)).Sanitized(out var problems);
        Assert.Empty(problems);
        return skill;
    }

    private static ItemData RuneItem(string id, string skillId, string setId, ItemStats? common = null, int level = 1) => new()
    {
        Id = id, Name = id, Kind = ItemKind.Rune, RequiredLevel = level,
        Rune = new RuneData { SkillId = skillId, SetId = setId, Stats = [common ?? new ItemStats { SkillCooldownCutPercent = 5 }] },
    };

    /// <summary>set.one: runes for s1 to s6; set.two: runes for s7 to s9, a second rune for s1, and one for an unknown skill.</summary>
    private static readonly ItemData[] Runes =
    [
        .. Enumerable.Range(1, 6).Select(i => RuneItem($"rune.one_{i}", $"test.s{i}", "set.one")),
        .. Enumerable.Range(7, 3).Select(i => RuneItem($"rune.two_{i}", $"test.s{i}", "set.two")),
        RuneItem("rune.two_s1", "test.s1", "set.two"),
        RuneItem("rune.two_ghost", "test.ghost", "set.two"),
        RuneItem("rune.high", "test.s5", "set.one", level: 15),
        RuneItem("rune.stray", "test.s9", "set.unknown"),
        RuneItem("rune.might", "test.s1", "set.one", new ItemStats { SkillDamagePercent = 10 }),
        RuneItem("rune.big", "test.s1", "set.one", new ItemStats { SkillCooldownCutPercent = 10 }),
    ];

    /// <summary>Bonuses 1, 2, 4 and 8 so a sum names exactly the reached ones.</summary>
    private static readonly RuneSetData[] SetData =
    [
        new() { Id = "set.one", Name = "Set One", Bonuses = [.. new[] { 1, 2, 4, 8 }.Select(v => (ItemStats?)new ItemStats { SkillCooldownCutPercent = v })] },
        new() { Id = "set.two", Name = "Set Two", Bonuses = [.. new[] { 1, 2, 4, 8 }.Select(v => (ItemStats?)new ItemStats { MaxMp = v })] },
    ];

    private sealed record Setup(RuneBoard Board, SkillTree Tree)
    {
        public Inventory Inventory => Board.Inventory;

        public RuneBoardEffects Effects => Board.Effects(Tree.IsLearned);

        /// <summary>Adds a new item of <paramref name="definitionId"/> and returns its inventory slot.</summary>
        public int Give(string definitionId, Rarity rarity = Rarity.Common)
        {
            Assert.True(Inventory.Catalog.TryGet(definitionId, out var definition));
            var item = Inventory.Ids.Issue(definition, rarity);
            Assert.True(Inventory.TryAdd(item).Done);
            return Inventory.Slots.ToList().FindIndex(s => s?.Id == item.Id);
        }

        /// <summary>Gives and places a rune, returning its board slot.</summary>
        public int Place(string definitionId, Rarity rarity = Rarity.Common)
        {
            Assert.Equal(ItemRefusal.None, Board.TryPlace(Give(definitionId, rarity), runActive: false, out var boardSlot));
            return boardSlot;
        }

        public void Learn(params string[] skillIds)
        {
            foreach (var id in skillIds) Assert.Equal(SkillTreeResult.Done, Tree.Unlock(id, Lots, Lots));
        }

        /// <summary>Feeds gear and the board through the caps into the tree, as the player will.</summary>
        public void Apply(ItemStats gear, ItemTuning? tuning = null)
        {
            Tree.SetEffects((tuning ?? new ItemTuning()).Capped(gear, Effects, 100).SkillEffects);
        }

        public ResolvedSkill Use(string skillId)
        {
            Assert.True(Tree.TryResolve(skillId, out var use));
            return use;
        }
    }

    private static Setup New(int inventorySlots = 20, int boardSlots = 9, int level = 10, params SkillData[] extraSkills)
    {
        var gear = new ItemData { Id = "gear.helm", Name = "Helm", Kind = ItemKind.Gear, Slot = "head", Stats = [new ItemStats { MaxMp = 5 }] };
        var catalog = new ItemCatalog([.. Runes, gear, InventoryTests.Ore], new ItemTuning { InventorySlots = inventorySlots, RuneBoardSlots = boardSlots });
        Assert.Empty(catalog.Problems);
        var sets = new RuneSetCatalog(SetData);
        Assert.Empty(sets.Problems);
        SkillData[] skills = [.. SkillIds.Select(Skill), .. extraSkills];
        var tree = new SkillTree(new SkillTreeData { Entries = [.. skills.Select(s => new SkillTreeEntry { SkillId = s.Id })] }, skills);
        Assert.Empty(tree.Problems);
        return new Setup(new RuneBoard(new Inventory(catalog, new ItemIdAuthority()), sets, level), tree);
    }

    [Fact]
    public void Place_and_remove_move_the_rune_between_the_inventory_and_the_board()
    {
        var s = New();
        var slot = s.Give("rune.one_1");
        var rune = s.Inventory.Slots[slot]!;
        var revision = s.Board.Revision;

        Assert.Equal(ItemRefusal.None, s.Board.TryPlace(slot, runActive: false, out var boardSlot));
        Assert.Equal(0, boardSlot);
        Assert.Null(s.Inventory.Slots[slot]);
        Assert.Equal(rune, s.Board.Slots[0]);
        Assert.True(s.Inventory.Holds(rune.Id));
        Assert.Equal(revision + 1, s.Board.Revision);
        // The board counts as held: the same item can't come into the inventory again.
        Assert.Equal(ItemRefusal.AlreadyHeld, s.Inventory.TryAdd(rune).Refusal);
        Assert.Equal(ItemRefusal.AlreadyHeld, s.Inventory.TryAddAll([rune]));

        s.Give("rune.one_2");
        Assert.Equal(ItemRefusal.None, s.Board.TryRemove(0, runActive: false));
        Assert.Null(s.Board.Slots[0]);
        Assert.Equal(rune, s.Inventory.Slots[1]);
        Assert.Equal(revision + 2, s.Board.Revision);
        Assert.True(s.Inventory.Holds(rune.Id));
    }

    [Fact]
    public void Each_refused_request_gives_its_reason_and_changes_nothing()
    {
        var s = New(inventorySlots: 6, boardSlots: 2, level: 10);
        var gear = s.Give("gear.helm");
        var ore = s.Give(InventoryTests.Ore.Id);
        var high = s.Give("rune.high");
        var first = s.Give("rune.one_1");
        var sameSkill = s.Give("rune.two_s1");
        var free = s.Inventory.Slots.ToList().IndexOf(null);

        void Refused(ItemRefusal expected, Func<ItemRefusal> request)
        {
            var revision = (s.Board.Revision, s.Inventory.Revision);
            var slots = (s.Board.Slots.ToArray(), s.Inventory.Slots.ToArray());
            Assert.Equal(expected, request());
            Assert.Equal(revision, (s.Board.Revision, s.Inventory.Revision));
            Assert.Equal(slots.Item1, s.Board.Slots);
            Assert.Equal(slots.Item2, s.Inventory.Slots);
        }

        Refused(ItemRefusal.RunActive, () => s.Board.TryPlace(first, runActive: true, out _));
        Refused(ItemRefusal.NoSuchSlot, () => s.Board.TryPlace(99, false, out _));
        Refused(ItemRefusal.EmptySlot, () => s.Board.TryPlace(free, false, out _));
        Refused(ItemRefusal.NotRune, () => s.Board.TryPlace(gear, false, out _));
        Refused(ItemRefusal.NotRune, () => s.Board.TryPlace(ore, false, out _));
        Refused(ItemRefusal.LevelTooLow, () => s.Board.TryPlace(high, false, out _));
        Assert.Equal(ItemRefusal.LevelTooLow, s.Board.CanPlace(high, false));

        Assert.Equal(ItemRefusal.None, s.Board.TryPlace(first, false, out _));
        Refused(ItemRefusal.SkillOnBoard, () => s.Board.TryPlace(sameSkill, false, out _));
        s.Place("rune.one_2");
        var third = s.Give("rune.one_3");
        Refused(ItemRefusal.BoardFull, () => s.Board.TryPlace(third, false, out _));

        // CanRemove gives the same answer TryRemove would, and changes nothing either.
        void RemoveRefused(ItemRefusal expected, int slot, bool runActive)
        {
            Refused(expected, () => s.Board.CanRemove(slot, runActive));
            Refused(expected, () => s.Board.TryRemove(slot, runActive));
        }

        RemoveRefused(ItemRefusal.RunActive, 0, runActive: true);
        RemoveRefused(ItemRefusal.NoSuchSlot, 2, false);
        RemoveRefused(ItemRefusal.NoSuchSlot, -1, false);
        while (s.Inventory.FreeSlots > 0) s.Give(InventoryTests.Ore.Id);
        RemoveRefused(ItemRefusal.InventoryFull, 0, false);

        Assert.Equal(ItemRefusal.None, s.Inventory.TryTake(ore, out _));
        Assert.Equal(ItemRefusal.None, s.Board.CanRemove(0, false));
        Assert.Equal(ItemRefusal.None, s.Board.TryRemove(0, false));
        RemoveRefused(ItemRefusal.EmptySlot, 0, false);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    [InlineData(4, 1 + 2)]
    [InlineData(5, 1 + 2 + 4)]
    [InlineData(6, 1 + 2 + 4 + 8)]
    public void A_set_reaches_each_bonus_at_its_piece_count_and_the_reached_bonuses_add_up(int runes, int cooldownCut)
    {
        var s = New();
        s.Learn(SkillIds);
        for (var i = 1; i <= runes; i++) s.Place($"rune.one_{i}");
        var effects = s.Effects;
        Assert.Equal(runes, effects.SetCounts["set.one"]);
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = cooldownCut }, effects.Sets);
        Assert.Equal(runes, effects.Runes.Count);
    }

    [Fact]
    public void Two_sets_mixed_each_count_their_own_runes_and_both_bonuses_add_up()
    {
        var s = New();
        s.Learn(SkillIds);
        foreach (var id in new[] { "rune.one_1", "rune.one_2", "rune.one_3", "rune.one_4", "rune.two_7", "rune.two_8", "rune.two_9" }) s.Place(id);
        var effects = s.Effects;
        Assert.Equal((4, 3), (effects.SetCounts["set.one"], effects.SetCounts["set.two"]));
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 1 + 2, MaxMp = 1 }, effects.Sets);
    }

    [Fact]
    public void With_gear_at_its_cap_a_common_cooldown_rune_still_lowers_its_skills_cooldown()
    {
        var s = New();
        s.Learn(SkillIds);
        var gear = new ItemStats { SkillCooldownCutPercent = 50 };
        s.Apply(gear);
        Assert.Equal(800, s.Use("test.s1").CooldownTicks);

        s.Place("rune.one_1");
        s.Apply(gear);
        // Gear's 20% plus the rune's 5%, applied once.
        Assert.Equal(750, s.Use("test.s1").CooldownTicks);
        Assert.Equal(800, s.Use("test.s2").CooldownTicks);
    }

    [Fact]
    public void Runes_and_set_bonuses_together_stop_at_their_own_cap_per_skill()
    {
        var s = New();
        s.Learn(SkillIds);
        s.Place("rune.big");
        for (var i = 2; i <= 6; i++) s.Place($"rune.one_{i}");
        var gear = new ItemStats { SkillCooldownCutPercent = 50 };
        s.Apply(gear);
        // s1: sets 15 + its rune 10 = 25, cut to 15, plus gear's 20: 35% off 1000.
        Assert.Equal(650, s.Use("test.s1").CooldownTicks);
        // s2: sets 15 + its rune 5 = 20, cut to 15: also 35%.
        Assert.Equal(650, s.Use("test.s2").CooldownTicks);
        // s7 has no rune: sets 15 plus gear 20.
        Assert.Equal(650, s.Use("test.s7").CooldownTicks);

        // Below the cap the rune adds on top of the sets for its skill only: 3 pieces give 1%.
        var three = New();
        three.Learn(SkillIds);
        three.Place("rune.big");
        three.Place("rune.one_2");
        three.Place("rune.one_3");
        three.Apply(gear);
        Assert.Equal(1000 - 200 - 10 - 100, three.Use("test.s1").CooldownTicks);
        Assert.Equal(1000 - 200 - 10 - 50, three.Use("test.s2").CooldownTicks);
        Assert.Equal(1000 - 200 - 10, three.Use("test.s7").CooldownTicks);
    }

    [Fact]
    public void A_runes_effect_changes_only_its_own_skills_snapshot()
    {
        var s = New();
        s.Learn(SkillIds);
        s.Apply(ItemStats.None);
        var before = SkillIds.ToDictionary(id => id, id => s.Use(id));

        s.Place("rune.might");
        s.Apply(ItemStats.None);
        Assert.Equal(DamageBonus.Apply(13, 10), s.Use("test.s1").Hits[0].Hit.Damage);
        foreach (var id in SkillIds.Skip(1))
        {
            var use = s.Use(id);
            Assert.Equal((before[id].MpCost, before[id].CooldownTicks, before[id].Hits[0].Hit.Damage), (use.MpCost, use.CooldownTicks, use.Hits[0].Hit.Damage));
        }
    }

    [Fact]
    public void A_rune_for_an_unlearned_skill_changes_nothing_and_counts_only_once_the_skill_is_learned()
    {
        var s = New();
        s.Learn("test.s1", "test.s2");
        foreach (var id in new[] { "rune.one_1", "rune.one_2", "rune.one_3" }) s.Place(id);
        var effects = s.Effects;
        Assert.Equal(2, effects.SetCounts["set.one"]);
        Assert.Equal(ItemStats.None, effects.Sets);
        Assert.False(effects.Runes.ContainsKey("test.s3"));
        Assert.Equal(0, s.Board.Preview(s.Tree.IsLearned).Single().Bonuses.Count(b => b.Reached));

        s.Learn("test.s3");
        effects = s.Effects;
        Assert.Equal(3, effects.SetCounts["set.one"]);
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 1 }, effects.Sets);
        Assert.True(effects.Runes.ContainsKey("test.s3"));
    }

    [Fact]
    public void A_rune_for_a_skill_the_class_has_no_skill_for_never_counts()
    {
        var s = New();
        s.Learn(SkillIds);
        s.Place("rune.two_ghost");
        s.Place("rune.two_7");
        s.Place("rune.two_8");
        Assert.Equal(2, s.Effects.SetCounts["set.two"]);
        Assert.Equal(ItemStats.None, s.Effects.Sets);
    }

    [Fact]
    public void A_level_drop_below_a_placed_runes_requirement_keeps_it_placed_but_it_stops_counting()
    {
        var s = New(level: 15);
        s.Learn(SkillIds);
        s.Place("rune.high");
        Assert.True(s.Effects.Runes.ContainsKey("test.s5"));
        var revision = s.Board.Revision;

        s.Board.SetLevel(14);
        Assert.Equal(revision + 1, s.Board.Revision);
        Assert.NotNull(s.Board.Slots[0]);
        Assert.Empty(s.Effects.Runes);
        s.Board.SetLevel(15);
        Assert.True(s.Effects.Runes.ContainsKey("test.s5"));
    }

    [Fact]
    public void The_preview_lists_exactly_the_sets_on_the_board_with_the_reached_bonuses_marked()
    {
        var s = New();
        Assert.Empty(s.Board.Preview(s.Tree.IsLearned));
        s.Learn("test.s1", "test.s2", "test.s3", "test.s4");
        // set.two's rune goes on first, so the board's order isn't the id order.
        foreach (var id in new[] { "rune.two_7", "rune.one_1", "rune.one_2", "rune.one_3", "rune.one_4", "rune.stray" }) s.Place(id);

        var preview = s.Board.Preview(s.Tree.IsLearned);
        // In set id order; set.unknown has no data, so it isn't listed; set.two is, with its one rune not counted (s7 not learned).
        Assert.Equal(["set.one", "set.two"], preview.Select(p => p.SetId));
        var one = preview[0];
        Assert.Equal(("Set One", 4), (one.Name, one.Count));
        Assert.Equal([3, 4, 5, 6], one.Bonuses.Select(b => b.Pieces));
        Assert.Equal([true, true, false, false], one.Bonuses.Select(b => b.Reached));
        Assert.Equal([1, 2, 4, 8], one.Bonuses.Select(b => b.Bonus.SkillCooldownCutPercent));
        var two = preview[1];
        Assert.Equal(0, two.Count);
        Assert.All(two.Bonuses, b => Assert.False(b.Reached));
        Assert.Equal([1, 2, 4, 8], two.Bonuses.Select(b => b.Bonus.MaxMp));

        Assert.Equal(ItemRefusal.None, s.Board.TryRemove(0, false));
        Assert.Equal(["set.one"], s.Board.Preview(s.Tree.IsLearned).Select(p => p.SetId));
    }

    [Fact]
    public void Each_slot_says_whether_its_rune_counts_or_why_not_as_the_effects_do()
    {
        var s = New(level: 15);
        s.Learn("test.s1", "test.s5");
        var counts = s.Place("rune.one_1");
        var unlearned = s.Place("rune.one_2");
        var high = s.Place("rune.high");
        s.Place("rune.two_ghost");

        RuneSlotStatus[] Statuses() => [.. Enumerable.Range(0, s.Board.Slots.Count).Select(i => s.Board.SlotStatus(i, s.Tree.IsLearned))];
        Assert.Equal(
            [RuneSlotStatus.Counts, RuneSlotStatus.SkillNotLearned, RuneSlotStatus.Counts, RuneSlotStatus.SkillNotLearned, .. Enumerable.Repeat(RuneSlotStatus.Empty, 5)],
            Statuses());
        Assert.Equal(RuneSlotStatus.Empty, s.Board.SlotStatus(-1, s.Tree.IsLearned));
        Assert.Equal(RuneSlotStatus.Empty, s.Board.SlotStatus(9, s.Tree.IsLearned));

        s.Board.SetLevel(14);
        Assert.Equal(RuneSlotStatus.LevelTooLow, s.Board.SlotStatus(high, s.Tree.IsLearned));
        Assert.Equal(RuneSlotStatus.Counts, s.Board.SlotStatus(counts, s.Tree.IsLearned));
        s.Learn("test.s2");
        Assert.Equal(RuneSlotStatus.Counts, s.Board.SlotStatus(unlearned, s.Tree.IsLearned));

        // A slot counts exactly when its rune is in the effects.
        var effects = s.Effects;
        for (var i = 0; i < s.Board.Slots.Count; i++)
            if (s.Board.Slots[i] is { } item)
                Assert.Equal(s.Board.SlotStatus(i, s.Tree.IsLearned) == RuneSlotStatus.Counts, effects.Runes.Values.Any(r => r.Item == item));
    }

    [Fact]
    public void The_effects_carry_each_counted_rune_with_its_item_and_rarity()
    {
        var s = New();
        s.Learn("test.s1", "test.s2");
        var slot = s.Place("rune.might", Rarity.Epic);
        s.Place("rune.one_3");
        var counted = Assert.Single(s.Effects.Runes);
        Assert.Equal("test.s1", counted.Key);
        Assert.Same(s.Board.Slots[slot], counted.Value.Item);
        Assert.Equal(Rarity.Epic, counted.Value.Item.Rarity);
        Assert.Equal("rune.might", counted.Value.Item.DefinitionId);
        Assert.Equal(new ItemStats { SkillDamagePercent = 10 }, counted.Value.Stats);
        Assert.Equal(counted.Value.Stats, s.Effects.RuneStats["test.s1"]);
    }

    [Fact]
    public void Setting_the_same_effects_again_changes_nothing_so_a_revision_watcher_settles()
    {
        var s = New();
        s.Learn(SkillIds);
        s.Place("rune.one_1");
        s.Apply(new ItemStats { SkillCooldownCutPercent = 10 });
        var revision = s.Tree.Revision;
        var use = s.Use("test.s1");

        s.Apply(new ItemStats { SkillCooldownCutPercent = 10 });
        Assert.Equal(revision, s.Tree.Revision);
        Assert.Same(use, s.Use("test.s1"));

        // A watcher that recomputes on every new tree revision stops after one round.
        var rounds = 0;
        for (var seen = -1; seen != s.Tree.Revision && rounds < 10; rounds++)
        {
            seen = s.Tree.Revision;
            s.Apply(new ItemStats { SkillCooldownCutPercent = 15 });
        }
        Assert.Equal(2, rounds);
        Assert.Equal(1000 - 150 - 50, s.Use("test.s1").CooldownTicks);
    }

    [Fact]
    public void A_runes_damage_rounds_once_with_the_passives_and_the_buff()
    {
        var might = SkillSamples.Might.Sanitized(out var problems);
        Assert.Empty(problems);
        var s = New(extraSkills: might);
        s.Learn("test.s1", "test.s2", "warrior.might");
        s.Tree.SetBuffDamagePercent(20);
        s.Place("rune.might");
        s.Apply(ItemStats.None);

        // 13 with 10% (passive) + 20% (buff) + 10% (rune): 18.2 rounds to 18 once; rounding the rune's part apart gives 19.
        Assert.Equal(19, DamageBonus.Apply(DamageBonus.Apply(13, 30), 10));
        Assert.Equal(18, s.Use("test.s1").Hits[0].Hit.Damage);
        Assert.Equal(DamageBonus.Apply(13, 30), s.Use("test.s2").Hits[0].Hit.Damage);
        Assert.Single(s.Tree.UseEffectsFor("test.s1").OfType<ItemSkillEffect>());
    }

    [Fact]
    public void Item_and_rune_cuts_for_one_skill_apply_once_not_one_after_the_other()
    {
        var s = New();
        s.Learn(SkillIds);
        s.Place("rune.big");
        s.Apply(new ItemStats { SkillCooldownCutPercent = 10, SkillMpCostCutPercent = 10 });
        // 10% gear and 10% rune: one 20% cut gives 800; one after the other would give 810.
        Assert.Equal(800, s.Use("test.s1").CooldownTicks);
        Assert.Equal(18, s.Use("test.s1").MpCost);
    }

    [Fact]
    public void Item_effect_parts_below_zero_count_as_zero_in_the_merge()
    {
        var s = New();
        s.Learn("test.s1");
        s.Tree.SetEffects([new ItemSkillEffect(-50, -50, -50), new ItemSkillEffect(10, 20, 10)]);
        var use = s.Use("test.s1");
        Assert.Equal((DamageBonus.Apply(13, 10), 16, 900), (use.Hits[0].Hit.Damage, use.MpCost, use.CooldownTicks));
    }

    [Fact]
    public void Capped_totals_give_each_runed_skill_its_own_percents_and_the_rest_the_shared_ones()
    {
        var tuning = new ItemTuning();
        var runes = new Dictionary<string, ItemStats> { ["test.s1"] = new() { SkillDamagePercent = 10, SkillCooldownCutPercent = 12 } };
        var totals = tuning.Capped(new ItemStats { SkillDamagePercent = 30, MaxMp = 10 }, new ItemStats { SkillCooldownCutPercent = 5, MaxMp = 3 }, runes, 100);
        Assert.Equal(new ItemStats { SkillDamagePercent = 20, SkillCooldownCutPercent = 5, MaxMp = 13 }, totals.Stats);
        Assert.Equal(new ItemStats { SkillDamagePercent = 30, SkillCooldownCutPercent = 15, MaxMp = 13 }, totals.For("test.s1"));
        Assert.Equal(totals.Stats, totals.For("test.s2"));
        // One effect for every skill and one with s1's extra on top.
        var effects = totals.SkillEffects.Cast<ItemSkillEffect>().ToArray();
        Assert.Equal(2, effects.Length);
        Assert.Equal(new ItemSkillEffect(20, 0, 5), effects[0]);
        Assert.Equal(new ItemSkillEffect(10, 0, 10) { SkillId = "test.s1" }, effects[1]);
    }

    [Fact]
    public void The_board_view_shows_each_slot_as_its_status_says_and_each_inventory_rune_with_the_boards_own_refusal()
    {
        var s = New(inventorySlots: 8, boardSlots: 4, level: 15);
        s.Learn("test.s1", "test.s5");
        s.Place("rune.one_1");
        s.Place("rune.one_2");
        s.Place("rune.high");
        s.Board.SetLevel(14);
        var gear = s.Give("gear.helm");
        var sameSkill = s.Give("rune.two_s1");
        var fits = s.Give("rune.one_3");

        var view = RuneBoardView.Build(s.Board, s.Tree.IsLearned, runActive: false);
        Assert.Equal([RuneSlotShown.Counts, RuneSlotShown.SkillNotLearned, RuneSlotShown.LevelTooLow, RuneSlotShown.Empty], view.Slots.Select(r => r.Shown));
        Assert.Equal([0, 1, 2, 3], view.Slots.Select(r => r.Slot));
        for (var i = 0; i < view.Slots.Count; i++)
        {
            Assert.Same(s.Board.Slots[i], view.Slots[i].Item);
            Assert.Equal(s.Board.CanRemove(i, false), view.Slots[i].Remove);
        }
        Assert.Equal("test.s1", view.Slots[0].Rune!.SkillId);
        Assert.Null(view.Slots[3].Rune);
        Assert.Equal(ItemRefusal.EmptySlot, view.Slots[3].Remove);

        // Only runes are listed, in inventory slot order, each with what CanPlace says now.
        Assert.Equal([sameSkill, fits], view.InventoryRunes.Select(r => r.InventorySlot));
        Assert.DoesNotContain(view.InventoryRunes, r => r.InventorySlot == gear);
        Assert.Equal([ItemRefusal.SkillOnBoard, ItemRefusal.None], view.InventoryRunes.Select(r => r.Place));
        Assert.Equal(view.InventoryRunes.Select(r => s.Board.CanPlace(r.InventorySlot, false)), view.InventoryRunes.Select(r => r.Place));
        Assert.Equal(
            s.Board.Preview(s.Tree.IsLearned).Select(p => (p.SetId, p.Name, p.Count, string.Join(",", p.Bonuses))),
            view.Sets.Select(p => (p.SetId, p.Name, p.Count, string.Join(",", p.Bonuses))));

        // A full board refuses every place; a run refuses every place and every remove.
        s.Place("rune.one_4");
        var full = RuneBoardView.Build(s.Board, s.Tree.IsLearned, runActive: false);
        Assert.Equal([ItemRefusal.SkillOnBoard, ItemRefusal.BoardFull], full.InventoryRunes.Select(r => r.Place));
        var during = RuneBoardView.Build(s.Board, s.Tree.IsLearned, runActive: true);
        Assert.All(during.InventoryRunes, r => Assert.Equal(ItemRefusal.RunActive, r.Place));
        Assert.All(during.Slots, r => Assert.Equal(ItemRefusal.RunActive, r.Remove));

        // A full inventory refuses taking a placed rune off.
        while (s.Inventory.FreeSlots > 0) s.Give(InventoryTests.Ore.Id);
        Assert.Equal(ItemRefusal.InventoryFull, RuneBoardView.Build(s.Board, s.Tree.IsLearned, runActive: false).Slots[0].Remove);
    }

    [Fact]
    public void The_board_view_shows_a_filled_slot_whose_item_has_no_rune_data_as_an_unknown_rune_not_as_empty()
    {
        var s = New();
        s.Learn("test.s1");
        s.Place("rune.one_1");
        // No request can put an item the catalog doesn't know on the board (a later loader might), so the slot is set directly.
        var stranger = s.Inventory.Ids.Issue(new ItemData { Id = "rune.not_in_catalog", Name = "?", Kind = ItemKind.Rune }, Rarity.Common);
        var slots = (ItemInstance?[])typeof(RuneBoard).GetField("_slots", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(s.Board)!;
        slots[1] = stranger;

        Assert.Equal(RuneSlotStatus.Empty, s.Board.SlotStatus(1, s.Tree.IsLearned));
        var view = RuneBoardView.Build(s.Board, s.Tree.IsLearned, runActive: false);
        Assert.Equal([RuneSlotShown.Counts, RuneSlotShown.UnknownRune, RuneSlotShown.Empty], view.Slots.Take(3).Select(r => r.Shown));
        Assert.Same(stranger, view.Slots[1].Item);
        Assert.Null(view.Slots[1].Rune);
        // It can still be taken off, like any placed item.
        Assert.Equal(ItemRefusal.None, view.Slots[1].Remove);
    }

    [Fact]
    public void Skill_totals_list_each_counted_rune_in_slot_order_with_its_capped_percents_and_mark_only_rune_and_set_cap_cuts()
    {
        var s = New();
        s.Learn("test.s1", "test.s2", "test.s3");
        s.Place("rune.one_2");
        s.Place("rune.one_4"); // s4 isn't learned: no line.
        s.Place("rune.big");
        s.Place("rune.one_3");

        IReadOnlyList<RuneSkillTotal> Totals(ItemStats gear, ItemTuning tuning) =>
            RuneBoardView.SkillTotals(RuneBoardView.Build(s.Board, s.Tree.IsLearned, false), s.Effects, tuning, tuning.Capped(gear, s.Effects, 100));

        // Gear 5% under its cap; s1 (rune 10% + set 1%) stays under the rune cap: nothing is cut.
        var plain = new ItemTuning();
        var low = Totals(new ItemStats { SkillCooldownCutPercent = 5 }, plain);
        Assert.Equal(["test.s2", "test.s1", "test.s3"], low.Select(t => t.SkillId));
        Assert.Equal([5 + 1 + 5, 5 + 1 + 10, 5 + 1 + 5], low.Select(t => t.Capped.SkillCooldownCutPercent));
        Assert.All(low, t => Assert.False(t.AnyCapped));

        // Gear above its own cap cuts every total, but that cut isn't the board's: no mark. Each total is what its uses take.
        var gear = new ItemStats { SkillCooldownCutPercent = plain.GearPercentCap + 5, MaxMp = 5 };
        var high = Totals(gear, plain);
        var totals = plain.Capped(gear, s.Effects, 100);
        Assert.All(high, t => Assert.False(t.AnyCapped));
        Assert.All(high, t => Assert.Equal(totals.For(t.SkillId).SkillCooldownCutPercent, t.Capped.SkillCooldownCutPercent));
        Assert.All(high, t => Assert.Equal(0, t.Capped.MaxMp));

        // A rune and set cap of 10%: only s1's cooldown (10% + 1%) is cut, and only that kind is marked.
        var tight = Totals(ItemStats.None, new ItemTuning { RunePercentCap = 10 });
        Assert.Equal([false, true, false], tight.Select(t => t.CooldownCapped));
        Assert.All(tight, t => Assert.False(t.DamageCapped || t.MpCostCapped));
        Assert.Equal(10, tight[1].Capped.SkillCooldownCutPercent);
    }

    [Fact]
    public void A_kind_the_rune_and_set_cap_cuts_to_zero_still_shows_as_a_capped_part()
    {
        var s = New();
        s.Learn("test.s1");
        s.Place("rune.might"); // s1: damage 10%, nothing else; one rune of set.one reaches no bonus.
        var tuning = new ItemTuning { RunePercentCap = 0 };
        var totals = RuneBoardView.SkillTotals(RuneBoardView.Build(s.Board, s.Tree.IsLearned, false), s.Effects, tuning, tuning.Capped(ItemStats.None, s.Effects, 100));

        var line = Assert.Single(totals);
        Assert.True(line.DamageCapped);
        Assert.Equal(0, line.Capped.SkillDamagePercent);
        Assert.Equal([new RuneTotalPart(SkillPercentKind.Damage, 0, true)], line.Parts);
    }

    [Fact]
    public void The_board_views_set_preview_marks_the_three_piece_bonus_once_the_third_rune_of_the_set_counts()
    {
        var s = New();
        s.Learn(SkillIds);
        s.Place("rune.one_1");
        s.Place("rune.one_2");
        var before = Assert.Single(RuneBoardView.Build(s.Board, s.Tree.IsLearned, false).Sets);
        Assert.Equal(("set.one", 2), (before.SetId, before.Count));
        Assert.DoesNotContain(before.Bonuses, b => b.Reached);

        s.Place("rune.one_3");
        var after = Assert.Single(RuneBoardView.Build(s.Board, s.Tree.IsLearned, false).Sets);
        Assert.Equal(3, after.Count);
        Assert.Equal([true, false, false, false], after.Bonuses.Select(b => b.Reached));
        Assert.Equal(new ItemStats { SkillCooldownCutPercent = 1 }, after.Bonuses[0].Bonus);
    }
}
