using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// Loading and saving a player's stored items (M8 plan, M8.2b): the load rule (unusable items stay as stored, keep their
/// slots and are saved back), duplicate ids re-issued on load and on arrival, the id start value, and the generator.
/// </summary>
public class ItemLoadTests
{
    private const long Start = 100;

    private static ItemData Sword => ItemDataTests.Sword;

    private static ItemData Ore => ItemDataTests.Ore;

    private static ItemData Rune => ItemDataTests.Rune;

    private static ItemData SecondRune => ItemDataTests.Rune with { Id = "rune.test_rune_two" };

    private static readonly LootRngState Generator = new(0x8000_0000_0000_0001, 2, 3, ulong.MaxValue);

    private static ItemCatalog NewCatalog(int inventorySlots = 40, int runeSlots = 9) =>
        new([Sword, Ore, Rune, SecondRune], new ItemTuning { InventorySlots = inventorySlots, RuneBoardSlots = runeSlots });

    private static ItemSession NewSession(ItemCatalog? catalog = null, long start = Start)
    {
        ulong next = 7000;
        var session = new ItemSession(catalog ?? NewCatalog(), () => ++next);
        session.StartIds(start);
        return session;
    }

    private static ItemInstance Item(long id, string definition, Rarity rarity = Rarity.Common, int level = 0, int count = 1) =>
        new(id, definition, rarity) { Level = level, Count = count };

    private static StoredItems Stored(
        IReadOnlyList<StoredSlot>? inventory = null, IReadOnlyList<StoredWorn>? equipment = null, IReadOnlyList<StoredSlot>? board = null,
        IReadOnlyList<RewardChest>? chests = null, LootRngState? generator = null) =>
        new(inventory ?? [], equipment ?? [], board ?? [], chests ?? [], generator ?? Generator);

    private static PlayerItems Load(ItemSession session, long player, StoredItems stored, List<string>? log = null)
    {
        Assert.True(session.TryLoad(player, stored, (log ?? []).Add, out var items, out var problem), problem);
        return items;
    }

    private static void SameItems(StoredItems expected, StoredItems actual)
    {
        Assert.Equal(expected.Inventory.OrderBy(s => s.Slot), actual.Inventory.OrderBy(s => s.Slot));
        Assert.Equal(expected.Equipment.OrderBy(s => s.Slot, StringComparer.Ordinal), actual.Equipment.OrderBy(s => s.Slot, StringComparer.Ordinal));
        Assert.Equal(expected.RuneBoard.OrderBy(s => s.Slot), actual.RuneBoard.OrderBy(s => s.Slot));
        Assert.Equal(expected.PendingChests.Count, actual.PendingChests.Count);
        for (var i = 0; i < expected.PendingChests.Count; i++) Assert.Equal(expected.PendingChests[i].Contents, actual.PendingChests[i].Contents);
        Assert.Equal(expected.Enhancement, actual.Enhancement);
    }

    [Fact]
    public void A_full_stored_state_loads_in_place_and_saves_back_unchanged()
    {
        var session = NewSession();
        var stored = Stored(
            inventory: [new(0, Item(10, Ore.Id, Rarity.Uncommon, count: 42)), new(3, Item(11, Sword.Id, Rarity.Epic, level: 7)), new(39, Item(12, Rune.Id, Rarity.Rare))],
            equipment: [new("weapon", Item(20, Sword.Id, Rarity.Mythic, level: 10))],
            board: [new(2, Item(30, Rune.Id, Rarity.Mythic))],
            chests: [new([new(Ore.Id, Rarity.Uncommon, 3), new(Sword.Id, Rarity.Rare, 1)]), new([new(Rune.Id, Rarity.Epic, 1)])]);
        var log = new List<string>();
        var items = Load(session, 1, stored, log);

        Assert.Empty(log);
        Assert.Equal(42, items.Inventory.Slots[0]!.Count);
        Assert.Null(items.Inventory.Slots[1]);
        Assert.Equal(11, items.Inventory.Slots[3]!.Id);
        Assert.Equal(20, items.Equipment.In("weapon")!.Id);
        Assert.Equal(30, items.RuneBoard.Slots[2]!.Id);
        Assert.Equal(2, items.PendingChests.Chests.Count);
        Assert.Equal(Generator, session.EnhancementOf(1).State);
        Assert.All(Enumerable.Range(0, 40), slot => Assert.False(items.Inventory.IsUnusable(slot)));
        SameItems(stored, session.Save(1));
    }

    public static TheoryData<string, ItemInstance> UnusableInBag => new()
    {
        { "unknown definition", Item(10, "gear.gone") },
        { "gear count above 1", Item(10, Sword.Id, count: 2) },
        { "rune count above 1", Item(10, Rune.Id, count: 3) },
        { "material in another rarity", Item(10, Ore.Id, Rarity.Common, count: 5) },
        { "stack above its size", Item(10, Ore.Id, Rarity.Uncommon, count: ItemData.DefaultMaxStack + 1) },
        { "material with a level", Item(10, Ore.Id, Rarity.Uncommon, level: 1, count: 5) },
        { "gear above the max level", Item(10, Sword.Id, level: 11) },
    };

    [Theory]
    [MemberData(nameof(UnusableInBag))]
    public void An_unusable_bag_item_keeps_its_slot_is_logged_once_and_is_saved_back_unchanged(string because, ItemInstance item)
    {
        var session = NewSession(NewCatalog(inventorySlots: 3));
        var log = new List<string>();
        var stored = Stored(inventory: [new(1, item)]);
        var items = Load(session, 1, stored, log);
        var bag = items.Inventory;

        Assert.True(bag.IsUnusable(1), because);
        Assert.Same(item, bag.Slots[1]);
        Assert.Single(log);
        Assert.Contains("inventory slot 1 is unusable", log[0]);
        Assert.True(bag.Holds(item.Id));
        Assert.True(bag.IsUnusableItem(item.Id));

        Assert.Equal(ItemRefusal.Unusable, bag.TryTake(1, out _));
        Assert.Equal(ItemRefusal.Unusable, bag.TryTake(1, 1, out _));
        Assert.Equal(ItemRefusal.Unusable, bag.TrySplit(1, 1, out _));
        Assert.Equal(ItemRefusal.Unusable, bag.TryMove(1, 0));
        Assert.Equal(ItemRefusal.Unusable, items.Equipment.CanEquip(1));
        Assert.Equal(ItemRefusal.Unusable, items.RuneBoard.CanPlace(1, runActive: false));
        Assert.Equal(EnhanceRefusal.Unusable, Enhancement.TryEnhance(bag, 1, new LootRng(1), runActive: false).Refusal);
        Assert.Equal(0, bag.CountOf(item.DefinitionId));

        // Nothing is placed or merged there: new ores fill the other two slots, then the bag is full.
        Assert.True(bag.TryAdd(session.Ids.Issue(Ore, Rarity.Uncommon, ItemData.DefaultMaxStack)).Done);
        Assert.True(bag.TryAdd(session.Ids.Issue(Ore, Rarity.Uncommon, 1)).Done);
        Assert.Equal(ItemRefusal.InventoryFull, bag.TryAdd(session.Ids.Issue(Sword, Rarity.Common)).Refusal);
        Assert.Equal(ItemRefusal.Unusable, bag.TryMove(0, 1));
        Assert.Same(item, bag.Slots[1]);

        var saved = session.Save(1);
        Assert.Contains(new StoredSlot(1, item), saved.Inventory);
        Assert.Single(log);
    }

    [Fact]
    public void Unusable_worn_items_add_nothing_and_stay_worn_as_stored()
    {
        var session = NewSession();
        var log = new List<string>();
        var stored = Stored(
            inventory: [new(0, Item(13, Sword.Id))],
            equipment: [new("weapon", Item(10, Sword.Id, Rarity.Mythic, level: 11)), new("head", Item(11, Sword.Id)), new("body", Item(12, "gear.gone"))]);
        var items = Load(session, 1, stored, log);
        var worn = items.Equipment;
        worn.SetLevel(20);

        Assert.Equal(3, log.Count);
        Assert.Contains(log, l => l.Contains("equipment slot 'head'") && l.Contains("it is worn in 'weapon'"));
        Assert.All(new[] { "weapon", "head", "body" }, slot => Assert.True(worn.IsUnusable(slot)));
        Assert.Equal(ItemStats.None, worn.Effects);
        Assert.Equal(ItemRefusal.Unusable, worn.CanUnequip("weapon"));
        Assert.Equal(ItemRefusal.Unusable, worn.TryUnequip("body"));
        Assert.Equal(ItemRefusal.Unusable, worn.TryEquip(0));
        Assert.Equal(ItemRefusal.Unusable, worn.TrySetWornLevel("weapon", 3, out _));
        Assert.Equal(EnhanceRefusal.Unusable, Enhancement.TryEnhanceWorn(worn, "weapon", new LootRng(1), runActive: false).Refusal);
        Assert.False(InventoryView.Build(worn, 100).Worn.Single(r => r.Slot == "weapon").Counts);
        SameItems(stored, session.Save(1));
    }

    [Fact]
    public void Unusable_runes_never_count_and_stay_placed_as_stored()
    {
        var session = NewSession();
        var log = new List<string>();
        var stored = Stored(board: [new(0, Item(10, Rune.Id)), new(1, Item(11, SecondRune.Id)), new(2, Item(12, Ore.Id, Rarity.Uncommon)), new(3, Item(13, "rune.gone"))]);
        var items = Load(session, 1, stored, log);
        var board = items.RuneBoard;
        board.SetLevel(20);

        Assert.Equal(3, log.Count);
        Assert.Contains(log, l => l.Contains("rune board slot 1") && l.Contains("a rune for 'test.strike' is placed already"));
        Assert.False(board.IsUnusable(0));
        Assert.Equal(RuneSlotStatus.Counts, board.SlotStatus(0, _ => true));
        foreach (var slot in new[] { 1, 2, 3 })
        {
            Assert.True(board.IsUnusable(slot));
            Assert.Equal(RuneSlotStatus.Unusable, board.SlotStatus(slot, _ => true));
            Assert.Equal(ItemRefusal.Unusable, board.TryRemove(slot, runActive: false));
        }
        Assert.Single(board.Effects(_ => true).Runes);
        SameItems(stored, session.Save(1));
    }

    [Fact]
    public void Items_in_slots_the_data_no_longer_has_are_kept_aside_and_saved_back()
    {
        var session = NewSession(NewCatalog(inventorySlots: 3, runeSlots: 2));
        var log = new List<string>();
        var stored = Stored(
            inventory: [new(2, Item(10, Ore.Id, Rarity.Uncommon)), new(3, Item(11, Sword.Id)), new(499, Item(12, Ore.Id, Rarity.Uncommon))],
            equipment: [new("ring", Item(13, Sword.Id))],
            board: [new(2, Item(14, Rune.Id))]);
        var items = Load(session, 1, stored, log);

        Assert.Equal(4, log.Count);
        Assert.Equal([new StoredSlot(3, Item(11, Sword.Id)), new StoredSlot(499, Item(12, Ore.Id, Rarity.Uncommon))], items.Inventory.Outside);
        Assert.Equal([new StoredWorn("ring", Item(13, Sword.Id))], items.Equipment.Outside);
        Assert.Equal([new StoredSlot(2, Item(14, Rune.Id))], items.RuneBoard.Outside);
        Assert.True(items.Holds(11) && items.Holds(13) && items.Holds(14));
        Assert.True(items.Inventory.IsUnusableItem(13));
        Assert.Equal(1, items.Inventory.CountOf(Ore.Id));
        SameItems(stored, session.Save(1));
    }

    [Fact]
    public void A_chest_with_an_unusable_row_or_more_stacks_than_the_bag_has_slots_stays_pending_and_cant_be_opened()
    {
        var session = NewSession(NewCatalog(inventorySlots: 3));
        var log = new List<string>();
        var unknown = new RewardChest([new(Ore.Id, Rarity.Uncommon, 1), new("gear.gone", Rarity.Rare, 1)]);
        var badRarity = new RewardChest([new(Ore.Id, Rarity.Common, 1)]);
        var tooBig = new RewardChest([.. Enumerable.Repeat(new LootDrop(Sword.Id, Rarity.Common, 1), 4)]);
        var fine = new RewardChest([new(Ore.Id, Rarity.Uncommon, 2)]);
        var stored = Stored(chests: [unknown, badRarity, tooBig, fine]);
        var items = Load(session, 1, stored, log);
        var chests = items.PendingChests;

        Assert.Equal(3, log.Count);
        Assert.Equal(ItemRefusal.UnknownItem, chests.TryOpen(0, items.Inventory, out _));
        Assert.Equal(ItemRefusal.InvalidItem, chests.TryOpen(1, items.Inventory, out _));
        // Too big for even an empty bag: making room can't help, so it isn't "full".
        Assert.Equal(ItemRefusal.Unusable, chests.TryOpen(2, items.Inventory, out _));
        Assert.Equal(4, chests.Chests.Count);
        Assert.Equal(ItemRefusal.None, chests.TryOpen(3, items.Inventory, out _));
        Assert.Equal([unknown, badRarity, tooBig], chests.Chests);
        Assert.Equal(3, session.Save(1).PendingChests.Count);
    }

    [Fact]
    public void A_chest_that_fits_an_empty_bag_but_not_this_one_is_refused_as_full()
    {
        var session = NewSession(NewCatalog(inventorySlots: 2));
        var two = new RewardChest([new(Sword.Id, Rarity.Common, 1), new(Sword.Id, Rarity.Rare, 1)]);
        var items = Load(session, 1, Stored(inventory: [new(0, Item(10, Sword.Id))], chests: [two]));
        Assert.Equal(ItemRefusal.InventoryFull, items.PendingChests.TryOpen(0, items.Inventory, out _));
    }

    [Fact]
    public void A_chest_that_fits_no_bag_beside_its_unusable_items_is_unusable_not_full()
    {
        var session = NewSession();
        var gone = Enumerable.Range(0, 3).Select(i => new StoredSlot(i, Item(10 + i, "gear.gone"))).ToList();
        var chest = new RewardChest([.. Enumerable.Repeat(new LootDrop(Sword.Id, Rarity.Common, 1), 38)]);
        var items = Load(session, 1, Stored(inventory: gone, chests: [chest]));
        Assert.Equal(ItemRefusal.Unusable, items.PendingChests.TryOpen(0, items.Inventory, out _));

        var fits = new RewardChest([.. Enumerable.Repeat(new LootDrop(Sword.Id, Rarity.Common, 1), 37)]);
        var other = Load(session, 2, Stored(inventory: [.. gone.Select(s => s with { Item = s.Item with { Id = 20 + s.Slot } }), new(3, Item(30, Sword.Id))], chests: [fits]));
        Assert.Equal(ItemRefusal.InventoryFull, other.PendingChests.TryOpen(0, other.Inventory, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_two_runes_for_one_skill_the_one_in_the_higher_slot_is_unusable_whatever_the_read_order(bool reversed)
    {
        var session = NewSession();
        IReadOnlyList<StoredSlot> board = [new(5, Item(10, Rune.Id)), new(2, Item(11, Rune.Id, Rarity.Rare))];
        var items = Load(session, 1, Stored(board: reversed ? [.. board.Reverse()] : board));
        Assert.False(items.RuneBoard.IsUnusable(2));
        Assert.True(items.RuneBoard.IsUnusable(5));
    }

    public static TheoryData<string, StoredItems, string> BadShapes => new()
    {
        { "chest with no rows", Stored(chests: [new RewardChest([])]), "pending chest 0 has no rows" },
        { "inventory slot twice", Stored(inventory: [new(1, Item(10, Ore.Id, Rarity.Uncommon)), new(1, Item(11, Ore.Id, Rarity.Uncommon))]), "inventory slot 1 is listed twice" },
        { "negative inventory slot", Stored(inventory: [new(-1, Item(10, Ore.Id, Rarity.Uncommon))]), "inventory slot -1 is negative" },
        { "equipment slot twice", Stored(equipment: [new("weapon", Item(10, Sword.Id)), new("weapon", Item(11, Sword.Id))]), "equipment slot 'weapon' is listed twice" },
        { "empty equipment slot id", Stored(equipment: [new("", Item(10, Sword.Id))]), "an equipment slot id is empty" },
        { "rune board slot twice", Stored(board: [new(0, Item(10, Rune.Id)), new(0, Item(11, Rune.Id))]), "rune board slot 0 is listed twice" },
    };

    [Theory]
    [MemberData(nameof(BadShapes))]
    public void A_stored_shape_no_save_can_have_is_refused_with_nothing_loaded(string because, StoredItems stored, string expected)
    {
        var session = NewSession();
        Assert.False(session.TryLoad(1, stored, null, out var items, out var problem), because);
        Assert.Null(items);
        Assert.Contains(expected, problem);
        Assert.Empty(session.Players);
        Assert.Equal(Start, session.Ids.Next);
    }

    [Fact]
    public void The_start_value_is_respected_an_id_below_it_is_kept_and_the_next_issued_is_the_start()
    {
        var session = NewSession();
        var log = new List<string>();
        var items = Load(session, 1, Stored(inventory: [new(0, Item(Start - 1, Sword.Id))]), log);
        Assert.Empty(log);
        Assert.Equal(Start - 1, items.Inventory.Slots[0]!.Id);
        Assert.Equal(Start, session.Ids.Issue());
    }

    [Fact]
    public void Ids_the_authority_hasnt_issued_or_outside_the_range_are_issued_anew()
    {
        var session = NewSession();
        var log = new List<string>();
        var items = Load(session, 1, Stored(inventory: [new(0, Item(Start, Sword.Id)), new(1, Item(0, Sword.Id)), new(2, Item(ItemIdAuthority.MaxNext, Sword.Id))]), log);
        Assert.Equal([Start, Start + 1, Start + 2], items.Inventory.Slots.Take(3).Select(s => s!.Id));
        Assert.Equal(3, log.Count);
        Assert.Contains("is not issued yet", log[0]);
        Assert.Contains("outside the item id range", log[1]);
        Assert.Contains("outside the item id range", log[2]);
    }

    [Fact]
    public void An_id_another_loaded_player_holds_is_given_a_new_one_with_a_line()
    {
        var session = NewSession();
        Load(session, 1, Stored(equipment: [new("weapon", Item(50, Sword.Id))]));
        var log = new List<string>();
        var second = Load(session, 2, Stored(inventory: [new(4, Item(50, Sword.Id, Rarity.Rare)), new(5, Item(51, Sword.Id))], board: [new(0, Item(51, Rune.Id))]), log);

        Assert.Equal(Start, second.Inventory.Slots[4]!.Id);
        Assert.Equal(Rarity.Rare, second.Inventory.Slots[4]!.Rarity);
        Assert.Equal(51, second.Inventory.Slots[5]!.Id);
        Assert.Equal(Start + 1, second.RuneBoard.Slots[0]!.Id);
        Assert.Equal(2, log.Count);
        Assert.Contains("player 2: item 50 (gear.test_sword) in inventory slot 4: its id is also held by player 1; given id 100", log[0]);
        Assert.Contains("is held twice by this player", log[1]);
        Assert.Equal(50, session.For(1).Equipment.In("weapon")!.Id);
    }

    [Fact]
    public void A_server_gives_no_items_to_a_player_it_has_not_loaded()
    {
        var session = NewSession();
        Assert.Throws<InvalidOperationException>(() => session.For(1));
        Assert.Throws<InvalidOperationException>(() => session.PendingChestsFor(1));
        Assert.Throws<InvalidOperationException>(() => session.EnhancementOf(1));

        // A refused load leaves the player unloaded, so nothing empty can be saved over their stored items.
        Assert.False(session.TryLoad(1, Stored(inventory: [new(0, Item(50, Sword.Id)), new(0, Item(51, Sword.Id))]), null, out _, out _));
        Assert.Throws<InvalidOperationException>(() => session.For(1));
        Assert.Throws<InvalidOperationException>(() => session.Save(1));
        Assert.Empty(session.Players);

        var loaded = Load(session, 1, Stored(inventory: [new(0, Item(50, Sword.Id))]));
        Assert.Same(loaded, session.For(1));

        // Offline (no id start) a record is still made empty on first use.
        var offline = new ItemSession(NewCatalog(), () => 1);
        Assert.Empty(offline.For(1).Inventory.Slots.OfType<ItemInstance>());
    }

    [Fact]
    public void Setting_the_seed_on_a_server_keeps_the_loaded_enhancement_generators()
    {
        var session = NewSession();
        Load(session, 1, Stored(generator: Generator));
        session.SetSeed(42);
        Assert.Equal(Generator, session.Save(1).Enhancement);
    }

    [Fact]
    public void A_removed_player_no_longer_holds_its_ids()
    {
        var session = NewSession();
        Load(session, 1, Stored(inventory: [new(0, Item(50, Sword.Id))]));
        Assert.True(session.Remove(1));
        var items = Load(session, 2, Stored(inventory: [new(0, Item(50, Sword.Id))]));
        Assert.Equal(50, items.Inventory.Slots[0]!.Id);
        Assert.Equal(2, session.HolderOtherThan(3, 50));
    }

    [Fact]
    public void Loading_needs_started_ids_and_a_player_without_a_record()
    {
        var unstarted = new ItemSession(NewCatalog(), () => 1);
        Assert.Throws<InvalidOperationException>(() => unstarted.TryLoad(1, Stored(), null, out _, out _));
        var session = NewSession();
        Load(session, 1, Stored());
        Assert.Throws<InvalidOperationException>(() => session.TryLoad(1, Stored(), null, out _, out _));
        Assert.Throws<InvalidOperationException>(() => session.StartIds(5));
    }

    [Fact]
    public void The_start_value_comes_once_and_before_any_id_is_issued()
    {
        var ids = new ItemIdAuthority();
        ids.Issue();
        Assert.Throws<InvalidOperationException>(() => ids.StartAt(10));
        var fresh = new ItemIdAuthority();
        fresh.StartAt(10);
        Assert.Throws<InvalidOperationException>(() => fresh.StartAt(20));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ItemIdAuthority().StartAt(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ItemIdAuthority().StartAt(ItemIdAuthority.MaxNext + 1));
    }

    [Fact]
    public void A_next_id_of_two_to_the_53_is_used_up()
    {
        var last = new ItemIdAuthority();
        last.StartAt(ItemIdAuthority.MaxItemId);
        Assert.False(last.IsExhausted);
        Assert.Equal(ItemIdAuthority.MaxItemId, last.Issue());
        Assert.True(last.IsExhausted);
        Assert.Throws<InvalidOperationException>(() => last.Issue());

        var none = new ItemIdAuthority();
        none.StartAt(ItemIdAuthority.MaxNext);
        Assert.True(none.IsExhausted);
        Assert.Throws<InvalidOperationException>(() => none.Issue(Sword, Rarity.Common));
    }

    [Fact]
    public void A_missing_or_broken_generator_is_seeded_anew_with_a_line_and_a_stored_one_continues()
    {
        var session = NewSession();
        var log = new List<string>();
        Load(session, 1, new StoredItems([], [], [], [], null), log);
        Load(session, 2, Stored(generator: new LootRngState(0, 0, 9, 0)), log);
        Load(session, 3, Stored(generator: Generator), log);

        Assert.Equal(2, log.Count);
        Assert.Contains("player 1: no stored enhancement generator; seeded a new one", log);
        Assert.Contains("player 2: the stored enhancement generator has fewer than two non-zero words; seeded a new one", log);
        foreach (var player in new long[] { 1, 2 }) Assert.True(session.Save(player).Enhancement!.Value.NonZeroWords >= 2);
        Assert.NotEqual(session.Save(1).Enhancement, session.Save(2).Enhancement);

        Assert.True(LootRng.TryRestore(Generator, out var expected));
        Assert.Equal(expected.NextUInt64(), session.EnhancementOf(3).NextUInt64());
        Assert.Equal(expected.State, session.Save(3).Enhancement);
    }

    [Fact]
    public void An_item_picked_up_with_an_id_another_live_player_holds_gets_a_new_id()
    {
        var session = NewSession();
        var thrower = Load(session, 1, Stored(inventory: [new(0, Item(50, Sword.Id))]));
        var taker = Load(session, 2, Stored());
        var room = new GroundBounds(-10, -10, 10, 10);
        var floor = new GroundLoot(session.Catalog, session.Ids);
        Assert.Equal(ItemRefusal.None, floor.DropFromInventory(1, thrower.Inventory, 0, Vector3.Zero, room, 0, out var drop));
        // A third player loaded with the same id stands in for the thrower's slot that still holds it (thrown items stay saved).
        Load(session, 3, Stored(inventory: [new(0, Item(50, Sword.Id))]));

        var log = new List<string>();
        floor.Arriving = (player, item) => session.Arriving(player, item, log: log.Add);
        var outcome = Assert.Single(floor.Claim(1, [new GroundClaim(2, taker.Inventory, drop!.Place)]));

        Assert.Equal(ClaimResult.Took, outcome.Result);
        Assert.Equal(Start, taker.Inventory.Slots[0]!.Id);
        Assert.Equal(Sword.Id, taker.Inventory.Slots[0]!.DefinitionId);
        Assert.Equal(["player 2: arriving item 50 (gear.test_sword) is also held by player 3; given id 100"], log);
        Assert.Empty(floor.Drops);
    }

    [Fact]
    public void A_partial_pick_up_issues_no_arrival_id_and_logs_no_line()
    {
        var session = NewSession(NewCatalog(inventorySlots: 1));
        var thrower = Load(session, 1, Stored(inventory: [new(0, Item(50, Ore.Id, Rarity.Uncommon, count: 10))]));
        var taker = Load(session, 2, Stored(inventory: [new(0, Item(60, Ore.Id, Rarity.Uncommon, count: ItemData.DefaultMaxStack - 4))]));
        var floor = new GroundLoot(session.Catalog, session.Ids);
        Assert.Equal(ItemRefusal.None, floor.DropFromInventory(1, thrower.Inventory, 0, Vector3.Zero, new GroundBounds(-10, -10, 10, 10), 0, out var drop));
        Load(session, 3, Stored(inventory: [new(0, Item(50, Ore.Id, Rarity.Uncommon, count: 10))]));

        var log = new List<string>();
        var next = session.Ids.Next;
        floor.Arriving = (player, item) => session.Arriving(player, item, log: log.Add);
        var outcome = Assert.Single(floor.Claim(1, [new GroundClaim(2, taker.Inventory, drop!.Place)]));

        Assert.Equal(ClaimResult.Took, outcome.Result);
        Assert.Equal(4, outcome.Taken);
        Assert.Equal(ItemData.DefaultMaxStack, taker.Inventory.Slots[0]!.Count);
        Assert.Equal(next, session.Ids.Next);
        Assert.Empty(log);
        Assert.Equal(50, Assert.Single(floor.Drops).Item.Id);
    }

    [Fact]
    public void A_pick_up_nobody_else_holds_keeps_its_id()
    {
        var session = NewSession();
        var thrower = Load(session, 1, Stored(inventory: [new(0, Item(50, Ore.Id, Rarity.Uncommon, count: 10))]));
        var taker = Load(session, 2, Stored());
        var floor = new GroundLoot(session.Catalog, session.Ids) { Arriving = (player, item) => session.Arriving(player, item) };
        Assert.Equal(ItemRefusal.None, floor.DropFromInventory(1, thrower.Inventory, 0, Vector3.Zero, new GroundBounds(-10, -10, 10, 10), 0, out var drop));
        floor.Claim(1, [new GroundClaim(2, taker.Inventory, drop!.Place)]);
        Assert.Equal(50, taker.Inventory.Slots[0]!.Id);
    }

    [Fact]
    public void A_traded_item_keeps_its_id_while_the_giver_still_holds_it_but_not_when_a_third_player_does()
    {
        var session = NewSession();
        var sword = Item(50, Sword.Id);
        Load(session, 1, Stored(inventory: [new(0, sword)]));
        Load(session, 2, Stored());

        Assert.Same(sword, session.Arriving(2, sword, tradeCounterpart: 1));
        var log = new List<string>();
        var picked = session.Arriving(2, sword, log: log.Add);
        Assert.Equal(Start, picked.Id);
        Assert.Single(log);

        Load(session, 3, Stored(inventory: [new(0, Item(60, Sword.Id))]));
        Assert.Equal(Start + 1, session.Arriving(2, Item(60, Sword.Id), tradeCounterpart: 1).Id);
    }

    [Fact]
    public void Chest_200_is_given_and_chest_201_is_refused_with_the_cap()
    {
        var session = NewSession();
        var chests = Load(session, 1, Stored()).PendingChests;
        Assert.Equal(ItemTuning.MaxPendingChestsLimit, chests.Cap);
        for (var i = 0; i < 199; i++) Assert.Equal(ItemRefusal.None, chests.TryAdd(new RewardChest([new(Ore.Id, Rarity.Uncommon, 1)])));
        var last = new RewardChest([new(Ore.Id, Rarity.Uncommon, 1)]);
        Assert.Equal(ItemRefusal.None, chests.TryAdd(last));
        Assert.Equal(200, chests.Chests.Count);
        Assert.Equal(ItemRefusal.AlreadyHeld, chests.TryAdd(last));
        Assert.Equal(ItemRefusal.ChestCap, chests.TryAdd(new RewardChest([new(Ore.Id, Rarity.Uncommon, 1)])));
        Assert.Equal(0, chests.Add([new RewardChest([new(Ore.Id, Rarity.Uncommon, 1)])]));
        Assert.Equal(200, chests.Chests.Count);
    }

    [Fact]
    public void A_lower_cap_from_the_data_refuses_earlier_and_a_load_keeps_every_stored_chest_past_it()
    {
        var catalog = new ItemCatalog([Ore], new ItemTuning { MaxPendingChests = 2 });
        var session = NewSession(catalog);
        var stored = Stored(chests: [.. Enumerable.Range(0, 3).Select(_ => new RewardChest([new(Ore.Id, Rarity.Uncommon, 1)]))]);
        var items = Load(session, 1, stored);
        Assert.Equal(3, items.PendingChests.Chests.Count);
        Assert.Equal(ItemRefusal.ChestCap, items.PendingChests.TryAdd(new RewardChest([new(Ore.Id, Rarity.Uncommon, 1)])));
        Assert.Equal(3, session.Save(1).PendingChests.Count);
    }
}
