using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Run;
using Ashgate.Combat.Tests.Items;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>
/// Reward chests after a cleared run: the count from each player's own grade, contents seeded per stable player id so no
/// player's chests depend on another's, and opening only when everything fits, so loot never lands on the floor.
/// </summary>
public class RewardChestTests
{
    private const ulong Node1 = 101;
    private const ulong Node2 = 102;
    private const ulong Stranger = 999;
    private const long Player1 = 1;
    private const long Player2 = 2;
    private const long Start = 100;
    private const long End = 600;
    private const long Final = End + 2;
    private const ulong Seed = 12345;

    private static readonly Dictionary<ulong, long> Roster = new() { [Node1] = Player1, [Node2] = Player2 };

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
        Entries =
        [
            new DropEntry { ItemId = ItemDataTests.Sword.Id, Weight = 20 },
            new DropEntry { ItemId = InventoryTests.Ore.Id, Weight = 40, MinCount = 1, MaxCount = 5 },
            new DropEntry { ItemId = ItemDataTests.Rune.Id, Weight = 10 },
            new DropEntry { ItemId = InventoryTests.Helm.Id, Weight = 20 },
        ],
        RarityWeights = [50, 25, 15, 7, 3],
    };

    private static DropTable Sanitize(DropTable raw, ItemCatalog catalog, out List<string> problems)
    {
        Assert.True(RunChests.TrySanitizeTable(raw, catalog, "chest", out var table, out problems), string.Join("\n", problems));
        return table;
    }

    private static DropTable Table(ItemCatalog catalog, int rolls = 3)
    {
        var table = Sanitize(RawTable(rolls), catalog, out var problems);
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

    private static RunChests Chests(RunTracker run, ulong seed = Seed, ItemCatalog? catalog = null, Dictionary<ulong, long>? roster = null)
    {
        catalog ??= Catalog();
        return new RunChests(run, Tuning, Table(catalog), catalog, seed, roster ?? RosterOf(run));
    }

    /// <summary>The test roster's players that are in <paramref name="run"/>.</summary>
    private static Dictionary<ulong, long> RosterOf(RunTracker run) => Roster.Where(r => run.StatsOf(r.Key) is not null).ToDictionary();

    private static PendingChests PendingFor(long playerId) => new(playerId, new ItemIdAuthority());

    /// <summary>Claims for <paramref name="node"/> into a fresh holder of its roster player (or a stranger's).</summary>
    private static IReadOnlyList<RewardChest> Take(RunChests chests, ulong node, long tick = Final) =>
        chests.Claim(node, tick, PendingFor(chests.Roster.TryGetValue(node, out var id) ? id : 99));

    private static List<LootDrop> All(IEnumerable<RewardChest> chests) => [.. chests.SelectMany(c => c.Contents)];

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
        var runChests = Chests(run);
        var pending = PendingFor(Player1);
        Assert.Equal(chests, runChests.Claim(Node1, run.EndTick + 2, pending).Count);
        Assert.Equal(chests, pending.Chests.Count);
        Assert.Equal(grade, runChests.ClaimedGrade(Player1));
    }

    [Fact]
    public void Two_players_with_different_grades_get_their_own_counts()
    {
        var chests = Chests(Cleared((Node1, 50), (Node2, 0)));
        Assert.Equal(4, Take(chests, Node1).Count);
        Assert.Equal(2, Take(chests, Node2).Count);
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
        var expected = Tuning.RewardFor(run.FinalGrade(Node2, Tuning)!.Overall).Chests;
        Assert.True(expected > 0);
        Assert.Equal(expected, Take(Chests(run), Node2).Count);
    }

    [Fact]
    public void A_failed_run_gives_no_chests()
    {
        var run = new RunTracker(Start, [Node1], 0);
        Assert.True(run.RecordDied(Node1, Start + 5));
        Assert.Equal(RunOutcome.Failed, run.Outcome);
        var chests = Chests(run);
        Assert.Empty(Take(chests, Node1, Start + 1000));
        Assert.Empty(chests.ClaimAll(Start + 1000, PendingFor));
        Assert.False(chests.HasClaimed(Player1));
    }

    [Fact]
    public void Nothing_is_claimed_before_the_grade_is_final_or_while_running()
    {
        var whileRunning = Chests(new RunTracker(Start, [Node1], 3));
        Assert.Empty(Take(whileRunning, Node1, Start + 10));
        Assert.False(whileRunning.HasClaimed(Player1));

        var chests = Chests(Cleared((Node1, 50)));
        Assert.Empty(Take(chests, Node1, End + 1));
        Assert.Empty(chests.ClaimAll(End + 1, PendingFor));
        Assert.False(chests.HasClaimed(Player1));
        Assert.Equal(4, Take(chests, Node1).Count);
    }

    [Fact]
    public void Claiming_twice_gives_nothing_more()
    {
        var chests = Chests(Cleared((Node1, 50)));
        var pending = PendingFor(Player1);
        var first = chests.Claim(Node1, Final, pending);
        Assert.Equal(4, first.Count);
        Assert.Empty(chests.Claim(Node1, Final + 100, pending));
        Assert.Empty(chests.ClaimAll(Final + 100, id => id == Player1 ? pending : PendingFor(id)));
        Assert.Equal(4, pending.Chests.Count);
        Assert.Same(first, chests.ClaimedChests(Player1));
        Assert.Null(chests.ClaimedChests(Player2));
    }

    [Fact]
    public void Handing_claimed_chests_over_again_never_adds_them_twice()
    {
        var chests = Chests(Cleared((Node1, 50)));
        var pending = PendingFor(Player1);
        var result = chests.Claim(Node1, Final, pending);
        Assert.Equal(0, pending.Add(result));
        Assert.Equal(0, pending.Add(chests.ClaimedChests(Player1)!));
        Assert.Equal(Tuning.RewardS.Chests, pending.Chests.Count);

        // An opened chest can't come back either.
        var inventory = new Inventory(Catalog(), new ItemIdAuthority());
        var holder = new PendingChests(Player1, inventory.Ids);
        Assert.Equal(1, holder.Add([result[0]]));
        Assert.Equal(ItemRefusal.None, holder.TryOpen(0, inventory, out _));
        var revision = holder.Revision;
        Assert.Equal(0, holder.Add([result[0]]));
        Assert.Empty(holder.Chests);
        Assert.Equal(revision, holder.Revision);
    }

    [Fact]
    public void A_player_not_on_the_roster_gets_nothing_and_claims_nothing()
    {
        var chests = Chests(Cleared((Node1, 50), (Node2, 50)));
        Assert.Empty(chests.Claim(Stranger, Final, PendingFor(Player2)));
        Assert.False(chests.HasClaimed(Player2));
    }

    [Fact]
    public void Claim_all_gives_every_roster_player_their_chests_in_the_scene_or_not()
    {
        var chests = Chests(Cleared((Node1, 50), (Node2, 0)));
        var holders = new Dictionary<long, PendingChests>();
        PendingChests Holder(long id) => holders.TryGetValue(id, out var h) ? h : holders[id] = PendingFor(id);

        // Player 1 claimed while in the scene; player 2 left, and gets theirs from the claim for everyone.
        Assert.Equal(4, chests.Claim(Node1, Final, Holder(Player1)).Count);
        var given = chests.ClaimAll(Final + 30, Holder);
        Assert.Equal(Player2, Assert.Single(given.Keys));
        Assert.Equal(2, given[Player2].Given.Count);
        Assert.Equal(0, given[Player2].RefusedForCap);
        Assert.Equal(2, Holder(Player2).Chests.Count);
        Assert.Equal(4, Holder(Player1).Chests.Count);
        Assert.Empty(chests.ClaimAll(Final + 60, Holder));
    }

    [Fact]
    public void A_claim_by_run_id_goes_to_its_roster_player_and_never_into_another_player_s_chests()
    {
        var chests = Chests(Cleared((Node1, 50), (Node2, 50)));
        Assert.Throws<ArgumentException>(() => chests.Claim(Node1, Final, PendingFor(Player2)));
        Assert.False(chests.HasClaimed(Player1));
        Assert.False(chests.HasClaimed(Player2));
        Assert.Equal(4, chests.Claim(Node1, Final, PendingFor(Player1)).Count);
        Assert.True(chests.HasClaimed(Player1));
        Assert.False(chests.HasClaimed(Player2));
    }

    [Fact]
    public void A_second_node_of_one_player_left_off_the_roster_doesn_t_stop_that_player_s_chests()
    {
        // Two player nodes with one PlayerId: the roster comes from the players merged by PlayerId, so it names one node.
        var run = Cleared((10, 50), (11, 50));
        var catalog = Catalog();
        var chests = new RunChests(run, Tuning, Table(catalog), catalog, Seed, new Dictionary<ulong, long> { [10] = Player1 });
        var given = chests.ClaimAll(Final, PendingFor);
        Assert.Equal(4, given[Player1].Given.Count);
        Assert.Empty(chests.Claim(11, Final, PendingFor(Player1)));
    }

    [Fact]
    public void A_claim_past_the_chest_cap_reports_only_the_chests_given_and_counts_the_refused_ones()
    {
        // Grade A gives 3 chests; player 1 holds 199 of 200 already, player 2 none.
        var chests = Chests(Cleared((Node1, 20), (Node2, 20)));
        var full = PendingFor(Player1);
        for (var i = 0; i < 199; i++) Assert.Equal(ItemRefusal.None, full.TryAdd(new RewardChest([new(InventoryTests.Ore.Id, Rarity.Uncommon, 1)])));
        var empty = PendingFor(Player2);

        var given = chests.ClaimAll(Final, id => id == Player1 ? full : empty);
        var one = Assert.Single(given[Player1].Given);
        Assert.Equal(2, given[Player1].RefusedForCap);
        Assert.Equal(200, full.Chests.Count);
        Assert.Same(one, full.Chests[^1]);
        Assert.Same(one, Assert.Single(chests.ClaimedChests(Player1)!));
        Assert.Equal(2, chests.ClaimedRefusedForCap(Player1));
        Assert.Equal(3, given[Player2].Given.Count);
        Assert.Equal(0, given[Player2].RefusedForCap);
        Assert.Null(chests.ClaimedRefusedForCap(99));
    }

    [Fact]
    public void Claim_all_on_a_server_skips_a_roster_player_with_no_record_and_the_others_still_get_their_chests()
    {
        const ulong node3 = 103;
        var run = Cleared((Node1, 50), (node3, 50), (Node2, 0));
        var catalog = Catalog();
        var roster = new Dictionary<ulong, long> { [Node1] = Player1, [node3] = 3, [Node2] = Player2 };
        var chests = new RunChests(run, Tuning, Table(catalog), catalog, Seed, roster);
        ulong seed = 7000;
        var session = new ItemSession(catalog, () => ++seed);
        session.StartIds(1);
        foreach (var id in new[] { Player1, Player2 })
            Assert.True(session.TryLoad(id, new StoredItems([], [], [], [], new LootRngState(1, 2, 3, 4)), null, out _, out var problem), problem);

        // Player 3 left and was saved before the clear: no record, so no chests, and no throw for the players after them.
        var given = chests.ClaimAll(Final, session.LoadedPendingChestsFor);
        Assert.Equal([Player1, Player2], given.Keys.Order());
        Assert.Equal(4, given[Player1].Given.Count);
        Assert.Equal(2, given[Player2].Given.Count);
        Assert.False(chests.HasClaimed(3));

        Assert.Empty(chests.ClaimAll(Final + 1, session.LoadedPendingChestsFor));
        Assert.Equal(4, session.For(Player1).PendingChests.Chests.Count);
        Assert.Equal(2, session.For(Player2).PendingChests.Chests.Count);
    }

    [Fact]
    public void An_invalid_roster_is_refused()
    {
        var run = Cleared((Node1, 50), (Node2, 50));
        var catalog = Catalog();
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, Table(catalog), catalog, Seed, new Dictionary<ulong, long> { [Node1] = 1, [Node2] = 1 }));
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, Table(catalog), catalog, Seed, new Dictionary<ulong, long> { [Node1] = 0 }));
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, Table(catalog), catalog, Seed, new Dictionary<ulong, long> { [Node1] = 1, [99] = 2 }));
    }

    [Fact]
    public void The_claimed_grade_and_count_stay_when_a_late_event_changes_the_final_grade()
    {
        // S with one revive used; a second death on the clear tick makes it A.
        var run = new RunTracker(Start, [Node1], 3);
        Assert.True(run.RecordMaxCombo(Node1, 50, Start + 1));
        Assert.True(run.RecordDied(Node1, Start + 10));
        Assert.True(run.RecordRevive(Node1, Start + 11));
        Assert.True(run.RecordCleared(End));
        Assert.Equal(Grade.S, run.FinalGrade(Node1, Tuning)!.Overall);

        var chests = Chests(run);
        var pending = PendingFor(Player1);
        Assert.Equal(4, chests.Claim(Node1, Final, pending).Count);
        var report = chests.ClaimedReport(Player1)!;
        Assert.True(run.RecordDied(Node1, End));
        Assert.Equal(Grade.A, run.FinalGrade(Node1, Tuning)!.Overall);

        Assert.Equal(Grade.S, chests.ClaimedGrade(Player1));
        Assert.Same(report, chests.ClaimedReport(Player1));
        Assert.Equal((Grade.S, Grade.S, Grade.S, Grade.A, 1), (report.ClearTime, report.MaxCombo, report.DamageTaken, report.RevivesUsed, report.Values.RevivesUsed));
        Assert.Equal(2, run.FinalGrade(Node1, Tuning)!.Values.RevivesUsed);
        Assert.Equal(4, chests.ClaimedChests(Player1)!.Count);
        Assert.Equal(4, pending.Chests.Count);
    }

    [Fact]
    public void One_seed_gives_pinned_contents()
    {
        var chest = Take(Chests(Cleared((Node1, 50))), Node1)[0];
        LootDrop[] pinned =
        [
            new(InventoryTests.Ore.Id, Rarity.Uncommon, 2),
            new(InventoryTests.Ore.Id, Rarity.Uncommon, 5),
            new(InventoryTests.Ore.Id, Rarity.Uncommon, 4),
        ];
        Assert.Equal(pinned, chest.Contents);
    }

    [Fact]
    public void The_same_seed_gives_each_player_the_same_contents_twice_and_another_seed_other_contents()
    {
        var first = Chests(Cleared((Node1, 50), (Node2, 50)));
        var second = Chests(Cleared((Node1, 50), (Node2, 50)));
        var p1 = All(Take(first, Node1));
        Assert.NotEmpty(p1);
        Assert.Equal(p1, All(Take(second, Node1)));
        Assert.Equal(All(Take(first, Node2)), All(Take(second, Node2)));

        Assert.NotEqual(p1, All(Take(Chests(Cleared((Node1, 50)), Seed + 1), Node1)));
    }

    [Fact]
    public void A_player_s_chests_come_in_order_from_one_generator_never_reseeded_per_chest()
    {
        var catalog = Catalog();
        var chests = Take(Chests(Cleared((Node1, 50)), catalog: catalog), Node1);
        Assert.True(chests.Count >= 3);
        Assert.Equal(3, chests.Take(3).Select(c => string.Join(",", c.Contents)).Distinct().Count());

        var rng = new LootRng(LootRng.Derive(Seed, Player1, LootStream.Chest));
        var table = Table(catalog);
        foreach (var chest in chests) Assert.Equal(table.Roll(rng, catalog), chest.Contents);
    }

    [Fact]
    public void Two_players_chests_are_rolled_independently()
    {
        // Player 2 alone, then player 1 claiming and opening every chest before player 2 claims: player 2's chests match.
        var alone = All(Take(Chests(Cleared((Node1, 50), (Node2, 50))), Node2));

        var catalog = Catalog();
        var chests = Chests(Cleared((Node1, 50), (Node2, 50)), catalog: catalog);
        var ids = new ItemIdAuthority();
        var pending = new PendingChests(Player1, ids);
        chests.Claim(Node1, Final, pending);
        var inventory = new Inventory(catalog, ids);
        while (pending.Chests.Count > 0) Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out _));
        var after = All(Take(chests, Node2));

        Assert.Equal(alone, after);
        Assert.NotEqual(alone, All(Take(Chests(Cleared((Node1, 50), (Node2, 50))), Node1)));
    }

    [Fact]
    public void The_same_player_id_gives_the_same_contents_whatever_its_node_instance_id()
    {
        var before = Take(Chests(Cleared((Node1, 50))), Node1);
        var later = Take(Chests(Cleared((Node2, 50)), roster: new() { [Node2] = Player1 }), Node2);
        Assert.Equal(All(before), All(later));
    }

    // Chest tables.

    [Fact]
    public void A_chest_table_rolling_more_than_the_inventory_size_is_cut_to_it_with_one_line()
    {
        var catalog = Catalog(slots: 4);
        var table = Sanitize(RawTable(rolls: 9), catalog, out var problems);
        Assert.Equal(4, table.Rolls);
        Assert.Contains("Rolls 9", Assert.Single(problems));

        var atSize = Sanitize(RawTable(rolls: 4), catalog, out var none);
        Assert.Equal(4, atSize.Rolls);
        Assert.Empty(none);
    }

    [Fact]
    public void A_chest_table_loses_its_nothing_weight_and_rolls_at_least_once_with_a_line_each()
    {
        var table = Sanitize(RawTable(rolls: 0) with { NothingWeight = 5 }, Catalog(), out var problems);
        Assert.Equal(0, table.NothingWeight);
        Assert.Equal(1, table.Rolls);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("NothingWeight 5") && p.Contains("lower Rolls"));
        Assert.Contains(problems, p => p.Contains("Rolls 0"));
    }

    [Fact]
    public void A_chest_table_with_no_weighted_entry_is_refused()
    {
        var raw = RawTable() with { Entries = [new DropEntry { ItemId = ItemDataTests.Sword.Id, Weight = 0 }] };
        Assert.False(RunChests.TrySanitizeTable(raw, Catalog(), "chest", out var table, out var problems));
        Assert.Null(table);
        Assert.Contains(problems, p => p.Contains("refused"));
    }

    [Fact]
    public void Every_chest_holds_at_least_one_item()
    {
        var catalog = Catalog();
        var table = Sanitize(RawTable(rolls: 0) with { NothingWeight = 1000 }, catalog, out _);
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var run = Cleared((Node1, 50));
            var chests = Take(new RunChests(run, Tuning, table, catalog, seed, RosterOf(run)), Node1);
            Assert.Equal(4, chests.Count);
            Assert.All(chests, c => Assert.NotEmpty(c.Contents));
        }
    }

    [Fact]
    public void A_table_that_is_not_a_chest_table_is_refused()
    {
        var catalog = Catalog(slots: 4);
        var run = Cleared((Node1, 50));
        var roster = RosterOf(run);
        var clean = Table(catalog, rolls: 2);
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, clean with { Rolls = 9 }, catalog, Seed, roster));
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, clean with { Rolls = 0 }, catalog, Seed, roster));
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, clean with { NothingWeight = 1 }, catalog, Seed, roster));
        Assert.Throws<ArgumentException>(() => new RunChests(run, Tuning, clean with { Entries = [] }, catalog, Seed, roster));
    }

    [Fact]
    public void A_chest_at_the_roll_cap_always_fits_an_empty_inventory()
    {
        var catalog = Catalog(slots: 4);
        var table = Sanitize(RawTable(rolls: 50), catalog, out _);
        for (ulong seed = 1; seed <= 200; seed++)
        {
            var ids = new ItemIdAuthority();
            var pending = new PendingChests(Player1, ids);
            var run = Cleared((Node1, 50));
            new RunChests(run, Tuning, table, catalog, seed, RosterOf(run)).Claim(Node1, Final, pending);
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
        var pending = new PendingChests(Player1, ids);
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
        var pending = new PendingChests(Player1, new ItemIdAuthority());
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
        Assert.Equal(0, pending.Add([]));
        Assert.Equal(revision, pending.Revision);
        Assert.Equal(ItemRefusal.None, pending.TryOpen(0, inventory, out _));
        Assert.Same(b, Assert.Single(pending.Chests));
    }

    [Fact]
    public void Two_chests_with_the_same_contents_are_two_chests()
    {
        var (_, pending) = Holder(4);
        Assert.Equal(2, pending.Add([HandChest, HandChest]));
        Assert.Equal(2, pending.Chests.Count);
    }
}
