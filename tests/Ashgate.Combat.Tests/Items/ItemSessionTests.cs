using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Tests.Items;

/// <summary>The session's items and loot seeds (M6 plan, assumptions 1, 3 and 8): one id authority, seeds set by the test hook.</summary>
public class ItemSessionTests
{
    private static readonly ItemCatalog Catalog = new([ItemDataTests.Sword, ItemDataTests.Ore, ItemDataTests.Rune]);

    private static readonly DropTable Table = new DropTable
    {
        Rolls = 4,
        Entries =
        [
            new DropEntry { ItemId = "gear.test_sword", Weight = 30 },
            new DropEntry { ItemId = "material.test_ore", Weight = 40, MinCount = 1, MaxCount = 3 },
            new DropEntry { ItemId = "rune.test_rune", Weight = 10 },
        ],
        RarityWeights = [50, 25, 15, 7, 3],
    }.Sanitized(Catalog, "test", out _);

    /// <summary>A session whose draws return 1001, 1002, ... in turn; <paramref name="draws"/> counts them.</summary>
    private static ItemSession New(List<ulong>? draws = null)
    {
        ulong next = 1000;
        return new ItemSession(Catalog, () =>
        {
            next++;
            draws?.Add(next);
            return next;
        });
    }

    private static List<ulong> Stream(LootRng rng, int count = 8) => Enumerable.Range(0, count).Select(_ => rng.NextUInt64()).ToList();

    [Fact]
    public void Each_player_gets_one_record_and_every_inventory_issues_from_the_one_authority()
    {
        var session = New();
        var a = session.For(1);
        var b = session.For(2);
        Assert.Same(a, session.For(1));
        Assert.NotSame(a.Inventory, b.Inventory);
        Assert.Same(session.Ids, a.Inventory.Ids);
        Assert.Same(session.Ids, b.Inventory.Ids);
        Assert.Same(a.Inventory, a.Equipment.Inventory);
        Assert.Equal(2, session.Players.Count);

        Assert.True(session.Catalog.TryGet("gear.test_sword", out var sword));
        var first = a.Inventory.Ids.Issue(sword, Rarity.Common);
        var second = b.Inventory.Ids.Issue(sword, Rarity.Common);
        Assert.NotEqual(first.Id, second.Id);
        Assert.True(a.Inventory.TryAdd(first).Done);
        Assert.True(b.Inventory.TryAdd(second).Done);
    }

    [Fact]
    public void Each_player_gets_a_rune_board_on_their_own_inventory_and_the_sessions_sets()
    {
        var sets = new RuneSetCatalog([new RuneSetData { Id = "set.test", Name = "Test", Bonuses = [new ItemStats { SkillDamagePercent = 3 }, null, null, null] }]);
        var session = new ItemSession(Catalog, () => 1, sets);
        var a = session.For(1);
        var b = session.For(2);
        Assert.Same(sets, session.Sets);
        Assert.Same(a.Inventory, a.RuneBoard.Inventory);
        Assert.Same(b.Inventory, b.RuneBoard.Inventory);
        Assert.NotSame(a.RuneBoard, b.RuneBoard);
        Assert.Same(sets, a.RuneBoard.Sets);
        Assert.Equal(1, a.RuneBoard.Level);

        // A rune placed by one player is held by that player only, and the board counts toward the session's set.
        Assert.True(Catalog.TryGet("rune.test_rune", out var definition));
        var rune = a.Inventory.Ids.Issue(definition, Rarity.Common);
        Assert.True(a.Inventory.TryAdd(rune).Done);
        a.RuneBoard.SetLevel(5);
        Assert.Equal(ItemRefusal.None, a.RuneBoard.TryPlace(0, runActive: false, out _));
        Assert.True(a.Inventory.Holds(rune.Id));
        Assert.False(b.Inventory.Holds(rune.Id));
        Assert.Equal(1, a.RuneBoard.Effects(id => id == "test.strike").SetCounts["set.test"]);

        // No sets given: an empty set catalog, so a rune counts toward none.
        Assert.Empty(New().Sets.Sets);
    }

    [Fact]
    public void Each_player_keeps_one_pending_chests_holder_for_the_session_owned_by_them_on_the_one_authority()
    {
        var session = New();
        var a = session.PendingChestsFor(1);
        var b = session.PendingChestsFor(2);
        Assert.Same(a, session.PendingChestsFor(1));
        Assert.Same(a, session.For(1).PendingChests);
        Assert.NotSame(a, b);
        Assert.Equal(1, a.OwnerId);
        Assert.Equal(2, b.OwnerId);

        // A chest handed to one player stays there and opens into that player's inventory, with ids from the session.
        var chest = new RewardChest([new LootDrop("material.test_ore", Rarity.Uncommon, 2)]);
        Assert.Equal(1, a.Add([chest]));
        Assert.Single(session.PendingChestsFor(1).Chests);
        Assert.Empty(b.Chests);
        Assert.Equal(ItemRefusal.None, a.TryOpen(0, session.For(1).Inventory, out var items));
        Assert.True(session.For(1).Inventory.Holds(items[0].Id));
        Assert.Empty(session.PendingChestsFor(1).Chests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Player_ids_below_one_are_refused(long id)
    {
        var session = New();
        Assert.Throws<ArgumentOutOfRangeException>(() => session.For(id));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.EnhancementOf(id));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.PendingChestsFor(id));
        Assert.Empty(session.Players);
    }

    [Fact]
    public void The_session_seed_is_drawn_once_on_first_use()
    {
        var draws = new List<ulong>();
        var session = New(draws);
        Assert.Empty(draws);
        Assert.Null(session.SessionSeedIfSet);
        Assert.Empty(draws);
        Assert.Equal(1001UL, session.SessionSeed);
        Assert.Equal(1001UL, session.SessionSeedIfSet);
        _ = session.SessionLoot.NextUInt64();
        _ = session.EnhancementOf(1).NextUInt64();
        Assert.Equal(1001UL, session.SessionSeed);
        Assert.Equal([1001UL], draws);
    }

    [Fact]
    public void Set_seed_sets_the_session_every_players_enhancement_and_the_next_run_seed()
    {
        var session = New();
        var p1Before = session.EnhancementOf(1);
        _ = session.SessionLoot.NextUInt64();
        session.SetSeed(77);

        Assert.Equal(77UL, session.SessionSeed);
        Assert.Equal(Stream(new LootRng(LootRng.Derive(77, LootRng.SharedPlayerId, LootStream.Session))), Stream(session.SessionLoot));
        Assert.NotSame(p1Before, session.EnhancementOf(1));
        Assert.Equal(Stream(Enhancement.NewGenerator(77, 1)), Stream(session.EnhancementOf(1)));
        // A player with no generator yet gets one from the same seed.
        Assert.Equal(Stream(Enhancement.NewGenerator(77, 5)), Stream(session.EnhancementOf(5)));
        Assert.NotEqual(Stream(Enhancement.NewGenerator(77, 1)), Stream(Enhancement.NewGenerator(77, 2)));
        Assert.Equal(77UL, session.NextRunSeed);
    }

    [Fact]
    public void One_enhancement_generator_per_player_for_the_session()
    {
        var session = New();
        var rng = session.EnhancementOf(3);
        _ = rng.NextUInt64();
        Assert.Same(rng, session.EnhancementOf(3));
        Assert.NotSame(rng, session.EnhancementOf(4));
    }

    [Fact]
    public void The_same_seed_set_twice_rolls_the_same_drops_outside_a_run()
    {
        var session = New();
        session.SetSeed(12345);
        var first = Table.Roll(session.GroundLoot, Catalog);
        _ = Table.Roll(session.GroundLoot, Catalog);
        session.SetSeed(12345);
        var again = Table.Roll(session.GroundLoot, Catalog);
        Assert.NotEmpty(first);
        Assert.Equal(first, again);
        session.SetSeed(54321);
        Assert.NotEqual(first, Table.Roll(session.GroundLoot, Catalog));
    }

    [Fact]
    public void The_next_run_uses_the_set_seed_once_and_the_run_after_draws_one()
    {
        var draws = new List<ulong>();
        var session = New(draws);
        session.SetSeed(99);

        Assert.Equal(99UL, session.StartRun());
        Assert.True(session.RunSeedWasSet);
        Assert.Null(session.NextRunSeed);
        Assert.Equal(Stream(new LootRng(LootRng.Derive(99, LootRng.SharedPlayerId, LootStream.GroundLoot))), Stream(session.GroundLoot));
        session.EndRun();
        Assert.Null(session.RunSeed);

        Assert.Equal(1001UL, session.StartRun());
        Assert.False(session.RunSeedWasSet);
        Assert.Equal(1001UL, session.RunSeed);
        Assert.Equal([1001UL], draws);
    }

    [Fact]
    public void Ground_loot_rolls_from_the_run_during_a_run_and_from_the_session_outside_one()
    {
        var session = New();
        session.SetSeed(5);
        var sessionLoot = session.SessionLoot;
        Assert.Same(sessionLoot, session.GroundLoot);
        session.StartRun();
        Assert.Same(session.RunLoot, session.GroundLoot);
        Assert.NotSame(sessionLoot, session.GroundLoot);
        // One seed, two uses: the run's stream is not the session's.
        Assert.NotEqual(Stream(session.RunLoot!.Copy()), Stream(sessionLoot.Copy()));
        session.EndRun();
        Assert.Same(sessionLoot, session.GroundLoot);
    }

    [Fact]
    public void A_seed_set_during_a_run_leaves_that_run_its_seed_and_goes_to_the_next()
    {
        var session = New();
        var seed = session.StartRun();
        var runLoot = session.RunLoot;
        session.SetSeed(8);
        Assert.Equal(seed, session.RunSeed);
        Assert.Same(runLoot, session.GroundLoot);
        session.EndRun();
        Assert.Equal(8UL, session.StartRun());
    }
}
