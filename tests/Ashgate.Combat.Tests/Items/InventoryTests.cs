using Ashgate.Combat.Items;

namespace Ashgate.Combat.Tests.Items;

/// <summary>The inventory: adding, stacking, taking, moving, splitting and the instance id rules (M6 plan, assumptions 3 and 10).</summary>
public class InventoryTests
{
    internal static ItemData Ore => ItemDataTests.Ore with { MaxStack = 20 };

    internal static ItemData Helm => new()
    {
        Id = "gear.test_helm", Name = "Test Helm", Kind = ItemKind.Gear, Slot = "head",
        Stats = [new ItemStats { MaxMp = 10 }],
    };

    internal static ItemCatalog Catalog(int slots = 4) =>
        new([ItemDataTests.Sword, Ore, ItemDataTests.Rune, Helm], new ItemTuning { InventorySlots = slots });

    private static ItemData Def(Inventory inventory, string id) => inventory.Catalog.TryGet(id, out var d) ? d : throw new KeyNotFoundException(id);

    private static ItemInstance NewOre(Inventory inventory, int count) => inventory.Ids.Issue(Def(inventory, Ore.Id), Rarity.Common, count);

    private static ItemInstance NewSword(Inventory inventory, Rarity rarity = Rarity.Rare) => inventory.Ids.Issue(Def(inventory, ItemDataTests.Sword.Id), rarity);

    private static Inventory New(int slots = 4) => new(Catalog(slots), new ItemIdAuthority());

    private static void Fill(Inventory inventory, int free = 0)
    {
        while (inventory.FreeSlots > free) Assert.True(inventory.TryAdd(NewSword(inventory)).Done);
    }

    private static int[] Counts(Inventory inventory) => [.. inventory.Slots.Select(s => s?.Count ?? 0)];

    private static void AssertIdsUnique(params IEnumerable<ItemInstance?>[] places)
    {
        var ids = places.SelectMany(p => p).OfType<ItemInstance>().Select(i => i.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void The_inventory_has_the_tuning_slot_count_forty_by_default()
    {
        Assert.Equal(40, new Inventory(new ItemCatalog([]), new ItemIdAuthority()).Slots.Count);
        Assert.Equal(4, New().Slots.Count);
        Assert.Equal(4, New().FreeSlots);
    }

    [Fact]
    public void A_material_fills_existing_partial_stacks_first_then_a_new_slot()
    {
        var inventory = New();
        Assert.True(inventory.TryAdd(NewOre(inventory, 15)).Done);
        Assert.True(inventory.TryAdd(NewSword(inventory)).Done);
        var result = inventory.TryAdd(NewOre(inventory, 12));
        Assert.Equal(new AddResult(ItemRefusal.None, 12, null), result);
        Assert.Equal([20, 1, 7, 0], Counts(inventory));
    }

    [Fact]
    public void A_stack_marked_no_merge_is_passed_over_by_every_add_and_room_check()
    {
        var inventory = New(slots: 3);
        var kept = NewOre(inventory, 5);
        Assert.True(inventory.TryAdd(kept).Done);
        Assert.True(inventory.TryAdd(NewSword(inventory)).Done);
        Assert.True(inventory.HasRoomFor([(Ore.Id, kept.Rarity, 20), (Ore.Id, kept.Rarity, 1)]));
        inventory.NoMergeInto = id => id == kept.Id;

        Assert.Equal(20, inventory.RoomFor(NewOre(inventory, 20)));
        Assert.False(inventory.HasRoomFor([(Ore.Id, kept.Rarity, 20), (Ore.Id, kept.Rarity, 1)]));
        Assert.True(inventory.TryAdd(NewOre(inventory, 2)).Done);
        Assert.Equal([5, 1, 2], Counts(inventory));
        Assert.Equal(kept, inventory.Slots[0]);
        Assert.Equal(18, inventory.RoomFor(NewOre(inventory, 20)));

        inventory.NoMergeInto = null;
        Assert.True(inventory.HasRoomFor([(Ore.Id, kept.Rarity, 20), (Ore.Id, kept.Rarity, 13)]));
        Assert.False(inventory.HasRoomFor([(Ore.Id, kept.Rarity, 20), (Ore.Id, kept.Rarity, 14)]));
    }

    [Fact]
    public void A_full_stack_takes_nothing_more_and_gear_and_runes_never_stack()
    {
        var inventory = New();
        inventory.TryAdd(NewOre(inventory, 20));
        inventory.TryAdd(NewOre(inventory, 5));
        Assert.Equal([20, 5, 0, 0], Counts(inventory));
        inventory.TryAdd(NewSword(inventory));
        inventory.TryAdd(NewSword(inventory));
        Assert.Equal([20, 5, 1, 1], Counts(inventory));
        Assert.Equal(0, inventory.FreeSlots);
    }

    [Fact]
    public void A_full_inventory_refuses_and_changes_nothing()
    {
        var inventory = New();
        Fill(inventory);
        var revision = inventory.Revision;
        var sword = NewSword(inventory);
        Assert.Equal(new AddResult(ItemRefusal.InventoryFull, 0, sword), inventory.TryAdd(sword));
        Assert.Equal(new AddResult(ItemRefusal.InventoryFull, 0, sword), inventory.TryAddPart(sword));
        Assert.Equal(revision, inventory.Revision);
        Assert.False(inventory.Holds(sword.Id));
    }

    [Fact]
    public void A_stack_that_fits_only_in_part_is_refused_whole_but_taken_in_part_by_a_partial_add()
    {
        var inventory = New();
        inventory.TryAdd(NewOre(inventory, 15));
        Fill(inventory);
        var ore = NewOre(inventory, 12);
        Assert.Equal(ItemRefusal.InventoryFull, inventory.TryAdd(ore).Refusal);
        Assert.Equal(15, inventory.Slots[0]!.Count);
        var result = inventory.TryAddPart(ore);
        Assert.Equal(5, result.Taken);
        Assert.Equal(ore with { Count = 7 }, result.Left);
        Assert.Equal(20, inventory.Slots[0]!.Count);
    }

    [Fact]
    public void Has_room_for_agrees_with_what_an_add_would_do()
    {
        // Room: one partial ore stack with 5 free and one free slot.
        var inventory = New();
        inventory.TryAdd(NewOre(inventory, 15));
        Fill(inventory, free: 1);
        (string, Rarity, int) OreRow(int n) => (InventoryTests.Ore.Id, Rarity.Uncommon, n);
        (string, Rarity, int) SwordRow() => (ItemDataTests.Sword.Id, Rarity.Epic, 1);
        var cases = new (string Name, (string, Rarity, int)[] Items)[]
        {
            ("5 ore top up the stack", [OreRow(5)]),
            ("25 ore: 5 top up, 20 fill the free slot", [OreRow(5), OreRow(20)]),
            ("26 ore don't fit", [OreRow(5), OreRow(20), OreRow(1)]),
            ("a sword takes the free slot", [SwordRow()]),
            ("5 ore and a sword", [OreRow(5), SwordRow()]),
            ("6 ore and a sword don't fit", [OreRow(6), SwordRow()]),
            ("two swords don't fit", [SwordRow(), SwordRow()]),
            ("nothing fits", []),
        };
        foreach (var (name, items) in cases)
        {
            var copy = New();
            copy.TryAdd(NewOre(copy, 15));
            Fill(copy, free: 1);
            var instances = items.Select(i => copy.Ids.Issue(Def(copy, i.Item1), i.Item2, i.Item3)).ToList();
            var expected = copy.HasRoomFor(items);
            Assert.Equal(expected, inventory.HasRoomFor(instances));
            var before = Counts(copy);
            var added = copy.TryAddAll(instances);
            Assert.True(expected == (added == ItemRefusal.None), $"{name}: has room {expected}, add gave {added}");
            if (!expected) Assert.Equal(before, Counts(copy));
            var oneByOne = New();
            oneByOne.TryAdd(NewOre(oneByOne, 15));
            Fill(oneByOne, free: 1);
            var all = instances.All(i => oneByOne.TryAdd(i with { Id = oneByOne.Ids.Issue() }).Done);
            Assert.True(expected == all, $"{name}: has room {expected}, adding one by one gave {all}");
        }
        Assert.Equal(new[] { true, true, false, true, true, false, false, true }, cases.Select(c => inventory.HasRoomFor(c.Items)));
    }

    [Fact]
    public void Room_for_counts_what_fits_now()
    {
        var inventory = New();
        inventory.TryAdd(NewOre(inventory, 15));
        Fill(inventory);
        Assert.Equal(5, inventory.RoomFor(NewOre(inventory, 12)));
        Assert.Equal(0, inventory.RoomFor(NewSword(inventory)));
        Assert.True(inventory.TryTake(1, out _) == ItemRefusal.None);
        Assert.Equal(12, inventory.RoomFor(NewOre(inventory, 12)));
        Assert.Equal(1, inventory.RoomFor(NewSword(inventory)));
    }

    [Fact]
    public void Unknown_invalid_and_already_held_items_are_refused_with_their_reason()
    {
        var inventory = New();
        var sword = NewSword(inventory);
        Assert.Equal(ItemRefusal.UnknownItem, inventory.TryAdd(new ItemInstance(99, "gear.missing", Rarity.Common)).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(sword with { Count = 2 }).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(new ItemInstance(98, Ore.Id, Rarity.Common) { Count = 3 }).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(new ItemInstance(97, Ore.Id, Rarity.Uncommon) { Count = 21 }).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(new ItemInstance(0, ItemDataTests.Rune.Id, Rarity.Rare)).Refusal);
        Assert.True(inventory.TryAdd(sword).Done);
        Assert.Equal(ItemRefusal.AlreadyHeld, inventory.TryAdd(sword).Refusal);
        Assert.Equal(ItemRefusal.BadCount, inventory.TryAddPart(NewOre(inventory, 5), 0).Refusal);
        Assert.Equal(ItemRefusal.BadCount, inventory.TryAddPart(NewOre(inventory, 5), 6).Refusal);
        Assert.Equal(ItemRefusal.AlreadyHeld, inventory.TryAddAll([NewSword(inventory), sword]));
        var twice = NewSword(inventory);
        Assert.Equal(ItemRefusal.AlreadyHeld, inventory.TryAddAll([twice, twice]));
        Assert.Equal([1, 0, 0, 0], Counts(inventory));
    }

    [Fact]
    public void Placing_whole_puts_each_item_in_its_own_free_slot_with_its_id_and_never_merges()
    {
        var inventory = New();
        Assert.True(inventory.TryAdd(NewOre(inventory, 5)).Done);
        var ore = NewOre(inventory, 7);
        var sword = NewSword(inventory);

        Assert.Equal(ItemRefusal.None, inventory.TryPlaceWhole([ore, sword]));

        Assert.Equal([5, 7, 1, 0], Counts(inventory));
        Assert.Equal(ore, inventory.Slots[1]);
        Assert.Equal(sword, inventory.Slots[2]);
    }

    [Fact]
    public void Placing_whole_is_all_or_nothing()
    {
        var inventory = New();
        Fill(inventory, free: 1);
        var before = inventory.Slots.ToList();
        var revision = inventory.Revision;

        Assert.Equal(ItemRefusal.InventoryFull, inventory.TryPlaceWhole([NewSword(inventory), NewSword(inventory)]));
        var held = before[0]!;
        Assert.Equal(ItemRefusal.AlreadyHeld, inventory.TryPlaceWhole([NewSword(inventory), held]));
        var twice = NewSword(inventory);
        Assert.Equal(ItemRefusal.AlreadyHeld, inventory.TryPlaceWhole([twice, twice]));
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryPlaceWhole([new ItemInstance(inventory.Ids.Next, ItemDataTests.Sword.Id, Rarity.Rare)]));

        Assert.Equal(before, inventory.Slots);
        Assert.Equal(revision, inventory.Revision);
    }

    [Fact]
    public void Forged_id_above_counter_is_refused()
    {
        var inventory = New();
        var forged = new ItemInstance(3, Ore.Id, Rarity.Uncommon) { Count = 10 };
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(forged).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAddPart(forged).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAddAll([forged]));
        Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(forged with { Id = inventory.Ids.Next }).Refusal);
        Assert.Equal(0, inventory.Slots.Count(s => s is not null));

        // With it refused, the split below can't hand out the forged id a second time.
        var helm = inventory.Ids.Issue(Def(inventory, Helm.Id), Rarity.Common);
        inventory.TryAdd(helm);
        inventory.TryAdd(inventory.Ids.Issue(Def(inventory, Helm.Id), Rarity.Common));
        Assert.True(inventory.TryAdd(NewOre(inventory, 10)).Done);
        Assert.Equal(ItemRefusal.None, inventory.TrySplit(2, 4, out _));
        AssertIdsUnique(inventory.Slots);
    }

    [Fact]
    public void Slots_cannot_be_written_through_the_list_it_hands_out()
    {
        var inventory = New();
        Assert.False(inventory.Slots is ItemInstance?[]);
        Assert.Throws<NotSupportedException>(() => ((IList<ItemInstance?>)inventory.Slots)[0] = NewSword(inventory));
        Assert.Same(inventory.Slots, inventory.Slots);
    }

    [Fact]
    public void Take_removes_a_whole_item_with_its_id_or_part_of_a_stack_with_a_new_id()
    {
        var inventory = New();
        var sword = NewSword(inventory);
        var ore = NewOre(inventory, 12);
        inventory.TryAdd(sword);
        inventory.TryAdd(ore);
        Assert.Equal(ItemRefusal.None, inventory.TryTake(0, out var taken));
        Assert.Equal(sword, taken);
        Assert.Null(inventory.Slots[0]);

        Assert.Equal(ItemRefusal.None, inventory.TryTake(1, 5, out var part));
        Assert.Equal(5, part!.Count);
        Assert.NotEqual(ore.Id, part.Id);
        Assert.Equal(ore with { Count = 7 }, inventory.Slots[1]);
        Assert.Equal(ItemRefusal.None, inventory.TryTake(1, 7, out var rest));
        Assert.Equal(ore with { Count = 7 }, rest);
        Assert.Null(inventory.Slots[1]);
    }

    [Fact]
    public void Take_refuses_a_missing_slot_an_empty_slot_and_a_bad_count()
    {
        var inventory = New();
        inventory.TryAdd(NewOre(inventory, 12));
        Assert.Equal(ItemRefusal.NoSuchSlot, inventory.TryTake(-1, out _));
        Assert.Equal(ItemRefusal.NoSuchSlot, inventory.TryTake(4, out _));
        Assert.Equal(ItemRefusal.EmptySlot, inventory.TryTake(1, out _));
        Assert.Equal(ItemRefusal.BadCount, inventory.TryTake(0, 0, out _));
        Assert.Equal(ItemRefusal.BadCount, inventory.TryTake(0, 13, out _));
        Assert.Equal(12, inventory.Slots[0]!.Count);
    }

    [Fact]
    public void Move_goes_to_an_empty_slot_or_swaps_with_the_item_there()
    {
        var inventory = New();
        var sword = NewSword(inventory);
        var ore = NewOre(inventory, 3);
        inventory.TryAdd(sword);
        inventory.TryAdd(ore);
        Assert.Equal(ItemRefusal.None, inventory.TryMove(0, 3));
        Assert.Equal([null, ore, null, sword], inventory.Slots);
        Assert.Equal(ItemRefusal.None, inventory.TryMove(1, 3));
        Assert.Equal([null, sword, null, ore], inventory.Slots);
        Assert.Equal(ItemRefusal.EmptySlot, inventory.TryMove(0, 1));
        Assert.Equal(ItemRefusal.NoSuchSlot, inventory.TryMove(1, 4));
        Assert.Equal(ItemRefusal.NoSuchSlot, inventory.TryMove(-1, 1));
        Assert.Equal([null, sword, null, ore], inventory.Slots);
    }

    [Fact]
    public void Split_moves_part_of_a_stack_to_a_free_slot_with_a_new_id()
    {
        var inventory = New();
        var ore = NewOre(inventory, 12);
        inventory.TryAdd(NewSword(inventory));
        inventory.TryAdd(ore);
        Assert.Equal(ItemRefusal.None, inventory.TrySplit(1, 5, out var newSlot));
        Assert.Equal(2, newSlot);
        Assert.Equal(ore with { Count = 7 }, inventory.Slots[1]);
        Assert.Equal(5, inventory.Slots[2]!.Count);
        Assert.Equal(ore.DefinitionId, inventory.Slots[2]!.DefinitionId);
        Assert.NotEqual(ore.Id, inventory.Slots[2]!.Id);
        AssertIdsUnique(inventory.Slots);
    }

    [Fact]
    public void Split_refuses_with_no_free_slot_a_split_of_zero_or_the_whole_stack_and_gear()
    {
        var inventory = New();
        inventory.TryAdd(NewOre(inventory, 12));
        inventory.TryAdd(NewSword(inventory));
        Assert.Equal(ItemRefusal.BadCount, inventory.TrySplit(0, 0, out _));
        Assert.Equal(ItemRefusal.BadCount, inventory.TrySplit(0, 12, out _));
        Assert.Equal(ItemRefusal.BadCount, inventory.TrySplit(0, -3, out _));
        Assert.Equal(ItemRefusal.BadCount, inventory.TrySplit(1, 1, out _));
        Assert.Equal(ItemRefusal.EmptySlot, inventory.TrySplit(2, 1, out _));
        Fill(inventory);
        var revision = inventory.Revision;
        Assert.Equal(ItemRefusal.InventoryFull, inventory.TrySplit(0, 5, out var newSlot));
        Assert.Equal(-1, newSlot);
        Assert.Equal(12, inventory.Slots[0]!.Count);
        Assert.Equal(revision, inventory.Revision);
    }

    [Fact]
    public void Two_inventories_from_one_authority_never_issue_the_same_id()
    {
        var ids = new ItemIdAuthority();
        var catalog = Catalog(8);
        var a = new Inventory(catalog, ids);
        var b = new Inventory(catalog, ids);
        for (var i = 0; i < 3; i++)
        {
            a.TryAdd(NewOre(a, 12));
            b.TryAdd(NewOre(b, 12));
            a.TryAdd(NewSword(a));
            b.TryAdd(NewSword(b));
        }
        a.TrySplit(0, 4, out _);
        b.TrySplit(0, 4, out _);
        b.TryTake(2, 3, out var floor);
        AssertIdsUnique(a.Slots, b.Slots, [floor]);
    }

    [Fact]
    public void An_item_moved_from_one_player_to_another_keeps_its_id_and_stays_distinct()
    {
        var ids = new ItemIdAuthority();
        var catalog = Catalog();
        var a = new Inventory(catalog, ids);
        var b = new Inventory(catalog, ids);
        var given = NewSword(a);
        var own = NewSword(b);
        a.TryAdd(given);
        b.TryAdd(own);
        Assert.Equal(ItemRefusal.None, a.TryTake(0, out var moving));
        Assert.True(b.TryAdd(moving!).Done);
        Assert.False(a.Holds(given.Id));
        Assert.True(b.Holds(given.Id));
        Assert.True(b.Holds(own.Id));
        Assert.Equal(2, b.Slots.OfType<ItemInstance>().Select(i => i.Id).Distinct().Count());
        Assert.Contains(given, b.Slots);
    }

    [Fact]
    public void A_stack_merged_into_another_keeps_the_target_id_and_retires_the_incoming_one()
    {
        var inventory = New();
        var target = NewOre(inventory, 8);
        var incoming = NewOre(inventory, 4);
        inventory.TryAdd(target);
        Assert.True(inventory.TryAdd(incoming).Done);
        Assert.Equal(target with { Count = 12 }, inventory.Slots[0]);
        Assert.False(inventory.Holds(incoming.Id));
        Assert.Equal(1, inventory.Slots.Count(s => s is not null));
    }

    [Fact]
    public void Picking_up_5_of_a_12_stack_into_a_new_slot_gives_the_5_a_new_id_and_the_7_on_the_floor_keeps_the_original()
    {
        var inventory = New();
        var ground = NewOre(inventory, 12);
        var result = inventory.TryAddPart(ground, 5);
        Assert.Equal(5, result.Taken);
        Assert.Equal(ground with { Count = 7 }, result.Left);
        var picked = Assert.Single(inventory.Slots.OfType<ItemInstance>());
        Assert.Equal(5, picked.Count);
        Assert.NotEqual(ground.Id, picked.Id);
        AssertIdsUnique(inventory.Slots, [result.Left]);
    }

    [Fact]
    public void Topping_up_a_stack_from_part_of_a_ground_stack_leaves_the_rest_with_its_id()
    {
        var inventory = New();
        var held = NewOre(inventory, 15);
        inventory.TryAdd(held);
        Fill(inventory);
        var ground = NewOre(inventory, 12);
        var result = inventory.TryAddPart(ground);
        Assert.Equal(held with { Count = 20 }, inventory.Slots[0]);
        Assert.Equal(ground with { Count = 7 }, result.Left);
        AssertIdsUnique(inventory.Slots, [result.Left]);
    }

    [Fact]
    public void A_whole_ground_stack_that_tops_up_a_stack_and_fills_a_new_slot_keeps_its_id_on_the_new_slot()
    {
        var inventory = New();
        var held = NewOre(inventory, 15);
        inventory.TryAdd(held);
        var ground = NewOre(inventory, 12);
        var result = inventory.TryAdd(ground);
        Assert.Equal(new AddResult(ItemRefusal.None, 12, null), result);
        Assert.Equal(held with { Count = 20 }, inventory.Slots[0]);
        Assert.Equal(ground with { Count = 7 }, inventory.Slots[1]);
    }

    [Fact]
    public void After_splits_takes_and_partial_pickups_every_id_across_the_holders_and_the_floor_is_unique()
    {
        var ids = new ItemIdAuthority();
        var catalog = Catalog(6);
        var a = new Inventory(catalog, ids);
        var b = new Inventory(catalog, ids);
        var floor = new List<ItemInstance?>();
        a.TryAdd(NewOre(a, 18));
        a.TrySplit(0, 6, out _);
        a.TrySplit(0, 6, out _);
        a.TryTake(1, 2, out var dropped);
        var part = b.TryAddPart(dropped!, 1);
        floor.Add(part.Left);
        b.TryAdd(NewOre(b, 19));
        var ground = NewOre(a, 12);
        var top = b.TryAddPart(ground, 9);
        floor.Add(top.Left);
        AssertIdsUnique(a.Slots, b.Slots, floor);
        Assert.Equal(18 + 19 + 12, new[] { a.Slots, b.Slots, floor }.SelectMany(p => p).Sum(i => i?.Count ?? 0));
    }

    [Fact]
    public void Every_change_raises_the_revision_by_one_and_a_refusal_leaves_it()
    {
        var inventory = New();
        var r = inventory.Revision;
        inventory.TryAdd(NewOre(inventory, 12));
        Assert.Equal(++r, inventory.Revision);
        inventory.TrySplit(0, 2, out _);
        Assert.Equal(++r, inventory.Revision);
        inventory.TryMove(0, 3);
        Assert.Equal(++r, inventory.Revision);
        inventory.TryTake(3, 1, out _);
        Assert.Equal(++r, inventory.Revision);
        inventory.TryAddAll([NewSword(inventory), NewOre(inventory, 1)]);
        Assert.Equal(++r, inventory.Revision);
        inventory.TryMove(2, 2);
        inventory.TrySplit(0, 0, out _);
        inventory.TryTake(-1, out _);
        Assert.Equal(r, inventory.Revision);
    }

    [Fact]
    public void Item_instances_are_checked_against_their_definition()
    {
        var sword = ItemDataTests.Sword;
        var ore = Ore;
        var rune = ItemDataTests.Rune;
        Assert.Null(new ItemInstance(1, sword.Id, Rarity.Mythic) { Level = 7 }.Problem(sword));
        Assert.Null(new ItemInstance(1, ore.Id, Rarity.Uncommon) { Count = 20 }.Problem(ore));
        Assert.Null(new ItemInstance(1, rune.Id, Rarity.Epic).Problem(rune));
        Assert.NotNull(new ItemInstance(0, sword.Id, Rarity.Common).Problem(sword));
        Assert.NotNull(new ItemInstance(1, ore.Id, Rarity.Uncommon).Problem(sword));
        Assert.NotNull(new ItemInstance(1, sword.Id, (Rarity)9).Problem(sword));
        Assert.NotNull(new ItemInstance(1, ore.Id, Rarity.Rare).Problem(ore));
        Assert.NotNull(new ItemInstance(1, ore.Id, Rarity.Uncommon) { Count = 0 }.Problem(ore));
        Assert.NotNull(new ItemInstance(1, ore.Id, Rarity.Uncommon) { Count = 21 }.Problem(ore));
        Assert.NotNull(new ItemInstance(1, sword.Id, Rarity.Common) { Count = 2 }.Problem(sword));
        Assert.NotNull(new ItemInstance(1, rune.Id, Rarity.Common) { Count = 2 }.Problem(rune));
        Assert.NotNull(new ItemInstance(1, sword.Id, Rarity.Common) { Level = -1 }.Problem(sword));
        Assert.NotNull(new ItemInstance(1, ore.Id, Rarity.Uncommon) { Level = 1 }.Problem(ore));
        Assert.NotNull(new ItemInstance(1, rune.Id, Rarity.Common) { Level = 1 }.Problem(rune));
    }

    [Fact]
    public void The_authority_issues_rising_ids_from_its_start_and_refuses_items_that_cannot_exist()
    {
        var ids = new ItemIdAuthority(41);
        Assert.Equal(41, ids.Issue());
        var ore = ids.Issue(Ore, Rarity.Mythic, 3);
        Assert.Equal(new ItemInstance(42, Ore.Id, Rarity.Uncommon) { Count = 3 }, ore);
        Assert.Throws<ArgumentException>(() => ids.Issue(Ore, Rarity.Common, 21));
        Assert.Throws<ArgumentException>(() => ids.Issue(ItemDataTests.Sword, Rarity.Common, 2));
        Assert.Equal(43, ids.Next);
        Assert.Equal(1, new ItemIdAuthority(-5).Issue());
    }

    [Fact]
    public void The_inventory_size_is_sanitized_with_one_line()
    {
        foreach (var bad in new[] { 0, -1, ItemTuning.MaxInventorySlots + 1 })
        {
            var clean = new ItemTuning { InventorySlots = bad }.Sanitized(out var problems);
            Assert.Equal(40, clean.InventorySlots);
            Assert.Contains("InventorySlots", Assert.Single(problems));
        }
        new ItemTuning { InventorySlots = ItemTuning.MaxInventorySlots }.Sanitized(out var none);
        Assert.Empty(none);
    }
}
