using Ashgate.Combat.Items;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// Item id ranges: the PC's authority hands ranges to other processes and never issues inside one; a process started in a
/// range issues only from its ranges and refuses once they run out; which ids may already be stored under each.
/// </summary>
public class ItemIdRangeTests
{
    private static ItemData Sword => ItemDataTests.Sword;

    private static ItemData Ore => ItemDataTests.Ore;

    private static ItemSession NewSession()
    {
        ulong next = 7000;
        return new ItemSession(new ItemCatalog([Sword, Ore]), () => ++next);
    }

    private static StoredItems Bag(params long[] ids) =>
        new([.. ids.Select((id, slot) => new StoredSlot(slot, new ItemInstance(id, Sword.Id, Rarity.Common)))], [], [], [], null);

    [Fact]
    public void The_authority_never_issues_an_id_inside_a_range_it_handed_out()
    {
        var ids = new ItemIdAuthority();
        ids.StartAt(100);
        var issued = new List<long>();
        var handed = new List<(long First, long End)>();
        for (var round = 0; round < 50; round++)
        {
            issued.Add(ids.Issue());
            Assert.True(ids.TryReserve(7 + round, out var first));
            handed.Add((first, first + 7 + round));
            issued.Add(ids.Issue());
        }

        Assert.Equal(issued.Count, issued.Distinct().Count());
        Assert.DoesNotContain(issued, id => handed.Any(r => id >= r.First && id < r.End));
        // The ranges don't overlap one another either.
        Assert.All(handed.Zip(handed.Skip(1)), p => Assert.True(p.First.End <= p.Second.First));
    }

    [Fact]
    public void A_range_is_handed_out_only_by_a_started_unranged_authority_with_enough_ids_left()
    {
        Assert.False(new ItemIdAuthority().TryReserve(10, out _));

        var ranged = new ItemIdAuthority();
        ranged.StartInRange(10, 100);
        Assert.False(ranged.TryReserve(10, out _));

        var nearlyDone = new ItemIdAuthority();
        nearlyDone.StartAt(ItemIdAuthority.MaxItemId - 4);
        Assert.False(nearlyDone.TryReserve(6, out _));
        Assert.False(nearlyDone.TryReserve(0, out _));
        Assert.Equal(ItemIdAuthority.MaxItemId - 4, nearlyDone.Next);
        Assert.True(nearlyDone.TryReserve(5, out var first));
        Assert.Equal(ItemIdAuthority.MaxItemId - 4, first);
        Assert.True(nearlyDone.IsExhausted);
    }

    [Fact]
    public void A_ranged_process_issues_only_from_its_ranges_in_order_and_refuses_once_they_run_out()
    {
        var ids = new ItemIdAuthority();
        ids.StartInRange(1000, 3);
        ids.AddRange(5000, 2);
        Assert.True(ids.Ranged);
        Assert.Equal(5, ids.Remaining);

        Assert.Equal([1000, 1001, 1002, 5000, 5001], Enumerable.Range(0, 5).Select(_ => ids.Issue()));
        Assert.True(ids.IsExhausted);
        Assert.Equal(0, ids.Remaining);
        Assert.Throws<InvalidOperationException>(() => ids.Issue());
        Assert.Throws<InvalidOperationException>(() => ids.Issue(Ore, Rarity.Uncommon));

        // A refill after it ran out issues again.
        ids.AddRange(9000, 1);
        Assert.Equal(9000, ids.Issue());
    }

    [Fact]
    public void A_range_must_be_inside_the_id_bounds_and_must_not_overlap_one_held()
    {
        var ids = new ItemIdAuthority();
        Assert.Throws<ArgumentOutOfRangeException>(() => ids.StartInRange(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => ids.StartInRange(10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ids.StartInRange(ItemIdAuthority.MaxItemId, 2));
        Assert.False(ids.Started);
        Assert.Throws<InvalidOperationException>(() => ids.AddRange(10, 10));

        ids.StartInRange(100, 10);
        Assert.Throws<InvalidOperationException>(() => ids.StartInRange(500, 10));
        ids.AddRange(200, 10);
        Assert.Throws<InvalidOperationException>(() => ids.AddRange(105, 10));
        Assert.Throws<InvalidOperationException>(() => ids.AddRange(195, 6));
        Assert.Equal(20, ids.Remaining);

        var linear = new ItemIdAuthority();
        linear.StartAt(5);
        Assert.Throws<InvalidOperationException>(() => linear.AddRange(100, 10));
    }

    [Fact]
    public void Only_ids_the_authority_would_still_issue_count_as_unissued()
    {
        var town = new ItemIdAuthority();
        town.StartAt(100);
        Assert.True(town.TryReserve(50, out _));
        // Ids handed out (100 to 149) may be stored by the dungeon that holds them.
        Assert.False(town.IsUnissued(99));
        Assert.False(town.IsUnissued(120));
        Assert.True(town.IsUnissued(150));

        var dungeon = new ItemIdAuthority();
        dungeon.StartInRange(100, 50);
        dungeon.AddRange(300, 10);
        dungeon.Issue();
        Assert.False(dungeon.IsUnissued(100));
        Assert.True(dungeon.IsUnissued(101));
        Assert.True(dungeon.IsUnissued(305));
        // Ids the town issued after handing the range out, above it, may be stored already.
        Assert.False(dungeon.IsUnissued(200));
        Assert.False(dungeon.IsUnissued(5000));
        Assert.False(dungeon.IsUnissued(0));
    }

    [Fact]
    public void A_dungeon_load_keeps_ids_the_town_issued_above_its_range_and_renews_one_inside_its_own_unissued_range()
    {
        var session = NewSession();
        session.StartIdsInRange(1000, 100);
        var log = new List<string>();

        Assert.True(session.TryLoad(1, Bag(50, 4000, 1050), log.Add, out var items, out var problem), problem);

        Assert.Equal([50, 4000, 1000], items.Inventory.Slots.Take(3).Select(s => s!.Id));
        Assert.Contains("item 1050 (gear.test_sword) in inventory slot 2: its id is not issued yet; given id 1000", Assert.Single(log, l => l.Contains("given id")));
    }

    [Fact]
    public void A_ranged_inventory_takes_an_item_the_town_issued_above_its_range_and_refuses_one_from_its_own_unissued_range()
    {
        var session = NewSession();
        session.StartIdsInRange(1000, 100);
        Assert.True(session.TryLoad(1, Bag(), null, out var items, out _));

        Assert.Equal(ItemRefusal.None, items.Inventory.TryAdd(new ItemInstance(4000, Sword.Id, Rarity.Common)).Refusal);
        Assert.Equal(ItemRefusal.InvalidItem, items.Inventory.TryAdd(new ItemInstance(1050, Sword.Id, Rarity.Common)).Refusal);
    }

    [Theory]
    [InlineData(ItemIdAuthority.MaxNext)]
    [InlineData(long.MaxValue)]
    public void An_inventory_refuses_an_id_above_the_max_under_the_town_and_a_ranged_authority(long id)
    {
        var town = new ItemIdAuthority();
        town.StartAt(100);
        var dungeon = new ItemIdAuthority();
        dungeon.StartInRange(1000, 100);

        foreach (var ids in new[] { town, dungeon })
        {
            var inventory = new Inventory(new ItemCatalog([Sword, Ore]), ids);
            var item = new ItemInstance(id, Sword.Id, Rarity.Common);
            Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAdd(item).Refusal);
            Assert.Equal(ItemRefusal.InvalidItem, inventory.TryAddAll([item]));        }
    }
}
