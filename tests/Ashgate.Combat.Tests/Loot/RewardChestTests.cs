using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Run;
using Ashgate.Combat.Tests.Items;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>Reward chests: the count per grade, the seeded contents per player, and opening into the inventory (M6 plan, assumption 14).</summary>
public class RewardChestTests
{
    private const ulong Node1 = 101;
    private const ulong Node2 = 102;
    private const long Player1 = 1;
    private const long Player2 = 2;
    private const long Start = 100;
    private const long End = 600;
    private const ulong Seed = 12345;

    // Default chest rewards: S 4, A 3, B 2, C 1, D 1.
    private static readonly GradeTuning Tuning = new()
    {
        ClearTimeTicks = new GradeLimits(1000, 2000, 3000, 4000),
        MaxCombo = new GradeLimits(50, 30, 20, 10),
        DamageTaken = new GradeLimits(0.5, 1.0, 2.0, 3.0),
        RevivesUsed = new GradeLimits(0, 1, 2, 3),
    };

    private static ItemCatalog Catalog(int slots = 40) => InventoryTests.Catalog(slots);

    private static DropTable RawTable(int rolls = 3) => new()
    {
        Rolls = rolls,
        NothingWeight = 10,
        Entries =
        [
            new DropEntry { ItemId = ItemDataTests.Sword.Id, Weight = 20 },
            new DropEntry { ItemId = InventoryTests.Ore.Id, Weight = 40, MinCount = 1, MaxCount = 5 },
            new DropEntry { ItemId = ItemDataTests.Rune.Id, Weight = 10 },
            new DropEntry { ItemId = InventoryTests.Helm.Id, Weight = 20 },
        ],
        RarityWeights = [50, 25, 15, 7, 3],
    };

    private static DropTable Table(ItemCatalog catalog, int rolls = 3)
    {
        var table = RunChests.SanitizeTable(RawTable(rolls), catalog, "chest", out var problems);
        Assert.Empty(problems);
        return table;
    }

    /// <summary>A cleared run (ended on <see cref="End"/>) where each player's max combo sets their grade (cleared in 500 ticks, no damage): S 50, A 20, B 0.</summary>
    private static RunTracker Cleared(params (ulong Node, int Combo)[] players)
    {
        var run = new RunTracker(Start, players.Select(p => p.Node), 3);
        foreach (var (node, combo) in players)
            if (combo > 0) Assert.True(run.RecordMaxCombo(node, combo, Start + 1));
        Assert.True(run.RecordCleared(End));
        return run;
    }

    private static RunChests Chests(RunTracker run, ulong seed = Seed, ItemCatalog? catalog = null)
    {
        catalog ??= Catalog();
        return new RunChests(run, Tuning, Table(catalog), catalog, seed);
    }

    private const long Final = End + 2;

    [Theory]
    [InlineData(500, 50, 0, 0, Grade.S, 4)]
    [InlineData(500, 20, 0, 0, Grade.A, 3)]
    [InlineData(500, 0, 0, 0, Grade.B, 2)] // a D in combo caps at B
    [InlineData(3500, 10, 3, 3, Grade.C, 1)]
    [InlineData(5000, 0, 4, 3, Grade.D, 1)]
    public void Each_grade_gives_its_chest_count(int clearTicks, int combo, int damageBars, int revives, Grade grade, int chests)
    {
        var run = new RunTracker(Start, [Node1], 3);
        if (combo > 0) Assert.True(run.RecordMaxCombo(Node1, combo, Start + 1));
        if (damageBars > 0) Assert.True(run.RecordDamage(Node1, damageBars * 100, 100, Start + 2));
        for (var i = 0; i < revives; i++)
        {
            Assert.True(run.RecordDied(Node1, Start + 10 + 2 * i));
            Assert.True(run.RecordRevive(Node1, Start + 11 + 2 * i));
        }
        Assert.True(run.RecordCleared(Start + clearTicks));
        Assert.Equal(grade, run.FinalGrade(Node1, Tuning)!.Overall);
        Assert.Equal(chests, Chests(run).Claim(Node1, Player1, run.EndTick + 2).Count);
    }

    [Fact]
    public void Two_players_with_different_grades_get_their_own_counts()
    {
        var chests = Chests(Cleared((Node1, 50), (Node2, 0)));
        Assert.Equal(4, chests.Claim(Node1, Player1, Final).Count);
        Assert.Equal(2, chests.Claim(Node2, Player2, Final).Count);
    }

    [Fact]
    public void A_player_out_of_revives_at_the_clear_still_gets_their_grade_s_chests()
    {
        var run = new RunTracker(Start, [Node1, Node2], 0);
        Assert.True(run.RecordMaxCombo(Node1, 50, Start + 1));
        Assert.True(run.RecordMaxCombo(Node2, 50, Start + 1));
        Assert.True(run.RecordDied(Node2, Start + 5));
        Assert.True(run.StatsOf(Node2)!.IsOut);
        Assert.True(run.RecordCleared(End));
        var chests = Chests(run);
        var expected = Tuning.RewardFor(run.FinalGrade(Node2, Tuning)!.Overall).Chests;
        Assert.True(expected > 0);
        Assert.Equal(expected, chests.Claim(Node2, Player2, Final).Count);
    }

    [Fact]
    public void A_failed_run_gives_no_chests()
    {
        var run = new RunTracker(Start, [Node1], 0);
        Assert.True(run.RecordDied(Node1, Start + 5));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        var chests = Chests(run);
        Assert.Empty(chests.Claim(Node1, Player1, Start + 1000));
        Assert.False(chests.HasClaimed(Player1));
    }

    [Fact]
    public void Nothing_is_claimed_before_the_grade_is_final_or_while_running()
    {
        var running = new RunTracker(Start, [Node1], 3);
        var whileRunning = Chests(running);
        Assert.Empty(whileRunning.Claim(Node1, Player1, Start + 10));
        Assert.False(whileRunning.HasClaimed(Player1));

        var chests = Chests(Cleared((Node1, 50)));
        Assert.Empty(chests.Claim(Node1, Player1, End + 1));
        Assert.False(chests.HasClaimed(Player1));
        Assert.Equal(4, chests.Claim(Node1, Player1, Final).Count);
    }

    [Fact]
    public void Claiming_twice_gives_nothing_more_by_either_id()
    {
        var chests = Chests(Cleared((Node1, 50)));
        var first = chests.Claim(Node1, Player1, Final);
        Assert.Equal(4, first.Count);
        Assert.Empty(chests.Claim(Node1, Player1, Final + 100));
        Assert.Empty(chests.Claim(Node1, Player2, Final));
        Assert.Same(first, chests.ClaimedChests(Player1));
        Assert.Null(chests.ClaimedChests(Player2));
    }

    [Fact]
    public void A_player_not_in_the_run_gets_nothing_and_claims_nothing()
    {
        var chests = Chests(Cleared((Node1, 50)));
        Assert.Empty(chests.Claim(Node2, Player2, Final));
        Assert.False(chests.HasClaimed(Player2));
    }

    [Fact]
    public void One_seed_gives_pinned_contents()
    {
        var chest = Chests(Cleared((Node1, 50))).Claim(Node1, Player1, Final)[0];
        LootDrop[] pinned =
        [
            new(ItemDataTests.Sword.Id, Rarity.Epic, 1),
            new(ItemDataTests.Rune.Id, Rarity.Epic, 1),
            new(ItemDataTests.Sword.Id, Rarity.Common, 1),
        ];
        Assert.Equal(pinned, chest.Contents);
    }

    [Fact]
    public void The_same_seed_gives_each_player_the_same_contents_twice_and_another_seed_other_contents()
    {
        static List<LootDrop> All(RunChests chests, ulong node, long player) => [.. chests.Claim(node, player, Final).SelectMany(c => c.Contents)];

        var first = Chests(Cleared((Node1, 50), (Node2, 50)));
        var second = Chests(Cleared((Node1, 50), (Node2, 50)));
        var p1 = All(first, Node1, Player1);
        Assert.NotEmpty(p1);
        Assert.Equal(p1, All(second, Node1, Player1));
        Assert.Equal(All(first, Node2, Player2), All(second, Node2, Player2));

        Assert.NotEqual(p1, All(Chests(Cleared((Node1, 50)), Seed + 1), Node1, Player1));
    }

    [Fact]
    public void A_player_s_chests_come_in_order_from_one_generator_never_reseeded_per_chest()
    {
        var catalog = Catalog();
        var chests = Chests(Cleared((Node1, 50)), catalog: catalog).Claim(Node1, Player1, Final);
        Assert.True(chests.Count >= 3);
        Assert.Equal(3, chests.Take(3).Select(c => string.Join(",", c.Contents)).Distinct().Count());

        var rng = new LootRng(LootRng.Derive(Seed, Player1, LootStream.Chest));
        var table = Table(catalog);
        foreach (var chest in chests) Assert.Equal(table.Roll(rng, catalog), chest.Contents);
    }

    [Fact]
    public void Two_players_chests_are_rolled_independently()
    {
        static List<LootDrop> All(IReadOnlyList<RewardChest> chests) => [.. chests.SelectMany(c => c.Contents)];

        // Player 2 alone, then player 1 claiming and opening every chest before player 2 claims: player 2's chests match.
        var alone = All(Chests(Cleared((Node1, 50), (Node2, 50))).Claim(Node2, Player2, Final));

        var catalog = Catalog();
        var chests = Chests(Cleared((Node1, 50), (Node2, 50)), catalog: catalog);
        var ids = new ItemIdAuthority();
        var pending = new PendingChests(ids);
        pending.Add(chests.Claim(Node1, Player1, Final));
        var inventory = new Inventory(catalog, ids);
        while (pending.Chests.Count > 0) Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out _));
        var after = All(chests.Claim(Node2, Player2, Final));

        Assert.Equal(alone, after);
        Assert.NotEqual(alone, All(Chests(Cleared((Node1, 50), (Node2, 50))).Claim(Node1, Player1, Final)));
    }

    [Fact]
    public void The_same_player_id_gives_the_same_contents_whatever_its_node_instance_id()
    {
        var before = Chests(Cleared((Node1, 50))).Claim(Node1, Player1, Final);
        var later = Chests(Cleared((Node2, 50))).Claim(Node2, Player1, Final);
        Assert.Equal(before.SelectMany(c => c.Contents), later.SelectMany(c => c.Contents));
    }

    [Fact]
    public void A_chest_table_rolling_more_than_the_inventory_size_is_cut_to_it_with_one_line()
    {
        var catalog = Catalog(slots: 4);
        var table = RunChests.SanitizeTable(RawTable(rolls: 9), catalog, "chest", out var problems);
        Assert.Equal(4, table.Rolls);
        Assert.Contains("Rolls 9", Assert.Single(problems));

        var atSize = RunChests.SanitizeTable(RawTable(rolls: 4), catalog, "chest", out var none);
        Assert.Equal(4, atSize.Rolls);
        Assert.Empty(none);
    }

    [Fact]
    public void A_table_that_rolls_more_than_the_inventory_size_is_refused_unsanitized()
    {
        var catalog = Catalog(slots: 4);
        var raw = RawTable(rolls: 9).Sanitized(catalog, "chest", out _);
        Assert.Throws<ArgumentException>(() => new RunChests(Cleared((Node1, 50)), Tuning, raw, catalog, Seed));
    }

    [Fact]
    public void A_chest_at_the_roll_cap_always_fits_an_empty_inventory()
    {
        var catalog = Catalog(slots: 4);
        var table = RunChests.SanitizeTable(RawTable(rolls: 50) with { NothingWeight = 0 }, catalog, "chest", out _);
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var chests = new RunChests(Cleared((Node1, 50)), Tuning, table, catalog, seed).Claim(Node1, Player1, Final);
            var ids = new ItemIdAuthority();
            var pending = new PendingChests(ids);
            pending.Add(chests);
            Assert.Equal(ItemRefusal.None, pending.TryOpen(0, new Inventory(catalog, ids), out _));
        }
    }

    // Opening.

    private static RewardChest HandChest => new(
    [
        new LootDrop(ItemDataTests.Sword.Id, Rarity.Rare, 1),
        new LootDrop(InventoryTests.Ore.Id, Rarity.Uncommon, 3),
        new LootDrop(InventoryTests.Ore.Id, Rarity.Uncommon, 2),
    ]);

    private static (Inventory Inventory, PendingChests Pending) Holder(int slots = 4, params RewardChest[] chests)
    {
        var ids = new ItemIdAuthority();
        var pending = new PendingChests(ids);
        pending.Add(chests);
        return (new Inventory(Catalog(slots), ids), pending);
    }

    private static void FillWithHelms(Inventory inventory, int free)
    {
        var helm = inventory.Catalog.TryGet(InventoryTests.Helm.Id, out var d) ? d : throw new KeyNotFoundException();
        while (inventory.FreeSlots > free) Assert.True(inventory.TryAdd(inventory.Ids.Issue(helm, Rarity.Common)).Done);
    }

    [Fact]
    public void Opening_with_room_puts_exactly_the_contents_into_the_inventory_and_the_chest_is_gone()
    {
        var (inventory, pending) = Holder(4, HandChest);
        var revision = pending.Revision;
        Assert.Equal(ItemRefusal.None, pending.CanOpen(0, inventory));
        Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out var items));
        Assert.Equal(3, items.Count);
        Assert.Empty(pending.Chests);
        Assert.Equal(revision + 1, pending.Revision);

        var held = inventory.Slots.OfType<ItemInstance>().ToList();
        Assert.Equal(2, held.Count);
        Assert.Contains(held, i => i.DefinitionId == ItemDataTests.Sword.Id && i.Rarity == Rarity.Rare && i.Count == 1);
        Assert.Contains(held, i => i.DefinitionId == InventoryTests.Ore.Id && i.Count == 5);
        Assert.Equal(held.Count, held.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public void Opening_with_no_room_refuses_and_keeps_the_chest_pending_until_room_is_made()
    {
        var (inventory, pending) = Holder(4, HandChest);
        FillWithHelms(inventory, free: 1);
        var revision = inventory.Revision;
        var nextId = inventory.Ids.Next;

        Assert.Equal(ItemRefusal.InventoryFull, pending.CanOpen(0, inventory));
        Assert.Equal(ItemRefusal.InventoryFull, pending.TryOpen(0, inventory, out var items));
        Assert.Empty(items);
        Assert.Single(pending.Chests);
        Assert.Equal(revision, inventory.Revision);
        Assert.Equal(nextId, inventory.Ids.Next);

        Assert.Equal(ItemRefusal.None, inventory.TryTake(0, out _));
        Assert.Equal(ItemRefusal.None, pending.CanOpen(0, inventory));
        Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out _));
        Assert.Empty(pending.Chests);
    }

    [Fact]
    public void Stacks_already_held_count_as_room()
    {
        var chest = new RewardChest([new LootDrop(InventoryTests.Ore.Id, Rarity.Uncommon, 4)]);
        var (inventory, pending) = Holder(2, chest);
        var ore = inventory.Catalog.TryGet(InventoryTests.Ore.Id, out var d) ? d : throw new KeyNotFoundException();
        Assert.True(inventory.TryAdd(inventory.Ids.Issue(ore, Rarity.Uncommon, 10)).Done);
        FillWithHelms(inventory, free: 0);
        Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out _));
        Assert.Contains(inventory.Slots, i => i?.DefinitionId == InventoryTests.Ore.Id && i.Count == 14);
    }

    [Fact]
    public void An_empty_chest_opens_and_gives_nothing()
    {
        var (inventory, pending) = Holder(4, new RewardChest([]));
        Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out var items));
        Assert.Empty(items);
        Assert.Empty(pending.Chests);
        Assert.Equal(4, inventory.FreeSlots);
    }

    [Fact]
    public void Bad_chests_and_bad_numbers_are_refused_and_the_chests_stay()
    {
        var unknown = new RewardChest([new LootDrop("gear.not_there", Rarity.Common, 1)]);
        var tooMany = new RewardChest([new LootDrop(InventoryTests.Ore.Id, Rarity.Uncommon, 21)]);
        var wrongRarity = new RewardChest([new LootDrop(InventoryTests.Ore.Id, Rarity.Epic, 1)]);
        var (inventory, pending) = Holder(4, unknown, tooMany, wrongRarity);

        Assert.Equal(ItemRefusal.UnknownItem, pending.TryOpen(0, inventory, out _));
        Assert.Equal(ItemRefusal.InvalidItem, pending.TryOpen(1, inventory, out _));
        Assert.Equal(ItemRefusal.InvalidItem, pending.TryOpen(2, inventory, out _));
        Assert.Equal(ItemRefusal.NoSuchChest, pending.TryOpen(3, inventory, out _));
        Assert.Equal(ItemRefusal.NoSuchChest, pending.CanOpen(-1, inventory));
        Assert.Equal(3, pending.Chests.Count);
        Assert.Equal(4, inventory.FreeSlots);
    }

    [Fact]
    public void Opening_into_an_inventory_of_another_id_authority_throws()
    {
        var pending = new PendingChests(new ItemIdAuthority());
        pending.Add([HandChest]);
        var other = new Inventory(Catalog(), new ItemIdAuthority());
        Assert.Throws<ArgumentException>(() => pending.TryOpen(0, other, out _));
        Assert.Throws<ArgumentException>(() => pending.CanOpen(0, other));
        Assert.Single(pending.Chests);
    }

    [Fact]
    public void Chests_keep_their_order_and_adding_none_changes_nothing()
    {
        var a = new RewardChest([new LootDrop(ItemDataTests.Sword.Id, Rarity.Common, 1)]);
        var b = new RewardChest([new LootDrop(InventoryTests.Helm.Id, Rarity.Common, 1)]);
        var (inventory, pending) = Holder(4, a, b);
        var revision = pending.Revision;
        pending.Add([]);
        Assert.Equal(revision, pending.Revision);
        Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out _));
        Assert.Same(b, Assert.Single(pending.Chests));
    }
}
