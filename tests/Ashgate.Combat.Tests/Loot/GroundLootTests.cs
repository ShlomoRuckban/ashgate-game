using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Tests.Items;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>Shared ground drops: scatter, range, claims on one tick, partial pickups and dropping from the inventory (M6 plan, assumption 9).</summary>
public class GroundLootTests
{
    private static readonly GroundBounds Room = new(-10, -10, 10, 10);

    private static ItemData Ore => InventoryTests.Ore;

    private static ItemCatalog Catalog(int slots = 4) => InventoryTests.Catalog(slots);

    private sealed class World
    {
        public World(int slots = 4, GroundLootTuning? tuning = null)
        {
            Ids = new ItemIdAuthority();
            Catalog = GroundLootTests.Catalog(slots);
            Floor = new GroundLoot(Catalog, Ids, tuning);
        }

        public ItemIdAuthority Ids { get; }
        public ItemCatalog Catalog { get; }
        public GroundLoot Floor { get; }

        public Inventory NewInventory() => new(Catalog, Ids);

        /// <summary>Lays one item at <paramref name="x"/>, <paramref name="z"/> (height <paramref name="y"/>) through a player's drop.</summary>
        public GroundDrop Lay(string definitionId, float x, float z, int count = 1, float y = 0, Rarity rarity = Rarity.Rare)
        {
            var carrier = NewInventory();
            Assert.True(Catalog.TryGet(definitionId, out var definition));
            Assert.True(carrier.TryAdd(Ids.Issue(definition, rarity, count)).Done);
            Assert.Equal(ItemRefusal.None, Floor.DropFromInventory(99, carrier, 0, new Vector3(x, y, z), Room, 0, out var drop));
            return drop!;
        }

        public void FillWithSwords(Inventory inventory, int free = 0)
        {
            Assert.True(Catalog.TryGet(ItemDataTests.Sword.Id, out var sword));
            while (inventory.FreeSlots > free) Assert.True(inventory.TryAdd(Ids.Issue(sword, Rarity.Common)).Done);
        }
    }

    private static GroundClaim At(long player, Inventory inventory, float x, float z = 0, float y = 0) => new(player, inventory, new Vector3(x, y, z));

    private static ClaimOutcome For(IReadOnlyList<ClaimOutcome> outcomes, long player) => outcomes.Single(o => o.PlayerId == player);

    [Fact]
    public void Two_players_claiming_one_drop_on_one_tick_the_nearer_gets_it()
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var (near, far) = (w.NewInventory(), w.NewInventory());

        var outcomes = w.Floor.Claim(5, [At(1, far, 1.5f), At(2, near, 0, 0.5f)]);

        Assert.Equal([2L, 1L], outcomes.Select(o => o.PlayerId));
        Assert.Equal(new ClaimOutcome(2, 5, ClaimResult.Took, drop, 1), outcomes[0]);
        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Nothing), outcomes[1]);
        Assert.Equal(drop.Item, near.Slots[0]);
        Assert.Empty(w.Floor.Drops);
    }

    [Fact]
    public void At_equal_distance_the_lower_player_id_gets_the_drop_whatever_the_claim_order()
    {
        foreach (var reversed in new[] { false, true })
        {
            var w = new World();
            var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
            var (one, two) = (w.NewInventory(), w.NewInventory());
            GroundClaim[] claims = [At(2, two, -1), At(1, one, 1)];
            if (reversed) Array.Reverse(claims);

            var outcomes = w.Floor.Claim(5, claims);

            Assert.Equal(ClaimResult.Took, For(outcomes, 1).Result);
            Assert.Equal(drop.Item, one.Slots[0]);
            Assert.Equal(ClaimResult.Nothing, For(outcomes, 2).Result);
        }
    }

    [Fact]
    public void With_two_drops_in_range_of_both_the_winner_takes_the_nearer_and_the_loser_the_other()
    {
        var w = new World();
        var a = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var b = w.Lay(ItemDataTests.Sword.Id, 1, 0);
        var (winner, loser) = (w.NewInventory(), w.NewInventory());

        var outcomes = w.Floor.Claim(5, [At(2, loser, 0.6f), At(1, winner, 0.2f)]);

        Assert.Equal(a.Item, winner.Slots[0]);
        Assert.Equal(b.Item, loser.Slots[0]);
        Assert.Equal(a, For(outcomes, 1).From);
        Assert.Equal(b, For(outcomes, 2).From);
        Assert.Empty(w.Floor.Drops);
    }

    [Fact]
    public void A_winner_whose_inventory_is_full_passes_the_drop_to_the_next_claim()
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var (full, next) = (w.NewInventory(), w.NewInventory());
        w.FillWithSwords(full);

        var outcomes = w.Floor.Claim(5, [At(2, next, 1), At(1, full, 0.1f)]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Full), For(outcomes, 1));
        Assert.Equal(ClaimResult.Took, For(outcomes, 2).Result);
        Assert.Equal(drop.Item, next.Slots[0]);
        // The full player's claim settled last: by its distance to a drop that fits, of which it has none.
        Assert.Equal([2L, 1L], outcomes.Select(o => o.PlayerId));
    }

    [Fact]
    public void Claims_settle_by_each_players_distance_to_their_own_nearest_drop_not_by_distance_to_one_drop()
    {
        // Drop A at x 0, drop B at x 2.9. Player 1 at x 1 (A 1.0, B 1.9), player 2 at x 3.3 (B 0.4, A out of range), player 3 at
        // x -0.5 (A 0.5, B out of range). By each player's nearest: 2 (0.4), 3 (0.5), 1 (1.0), so 2 takes B, 3 takes A and 1 gets
        // nothing. By distance to A alone it would be 3, 1, 2: 3 takes A, 1 takes B, 2 gets nothing.
        var w = new World();
        var a = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var b = w.Lay(ItemDataTests.Sword.Id, 2.9f, 0);
        var (one, two, three) = (w.NewInventory(), w.NewInventory(), w.NewInventory());

        var outcomes = w.Floor.Claim(5, [At(1, one, 1), At(2, two, 3.3f), At(3, three, -0.5f)]);

        Assert.Equal([2L, 3L, 1L], outcomes.Select(o => o.PlayerId));
        Assert.Equal(b.Item, two.Slots[0]);
        Assert.Equal(a.Item, three.Slots[0]);
        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Nothing), outcomes[2]);
        Assert.Equal(4, one.FreeSlots);
    }

    [Fact]
    public void With_room_for_five_of_a_twelve_stack_the_player_takes_five_and_a_seven_stack_stays_with_its_id_and_place()
    {
        var w = new World();
        var drop = w.Lay(Ore.Id, 0.5f, 0.5f, count: 12);
        var player = w.NewInventory();
        Assert.True(w.Catalog.TryGet(Ore.Id, out var ore));
        var own = w.Ids.Issue(ore, Rarity.Common, 15);
        Assert.True(player.TryAdd(own).Done);
        w.FillWithSwords(player);

        var outcomes = w.Floor.Claim(5, [At(1, player, 0)]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Took, drop, 5), outcomes[0]);
        Assert.Equal(7, outcomes[0].LeftOnGround);
        Assert.Equal(own with { Count = 20 }, player.Slots[0]);
        var left = Assert.Single(w.Floor.Drops);
        Assert.Equal(drop with { Item = drop.Item with { Count = 7 } }, left);
    }

    [Fact]
    public void A_partial_pickups_remainder_is_taken_by_a_later_claim_on_the_same_tick()
    {
        var w = new World();
        var drop = w.Lay(Ore.Id, 0, 0, count: 12);
        var (first, second) = (w.NewInventory(), w.NewInventory());
        Assert.True(w.Catalog.TryGet(Ore.Id, out var ore));
        Assert.True(first.TryAdd(w.Ids.Issue(ore, Rarity.Common, 15)).Done);
        w.FillWithSwords(first);

        var outcomes = w.Floor.Claim(5, [At(2, second, 1), At(1, first, 0.2f)]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Took, drop, 5), outcomes[0]);
        Assert.Equal(new ClaimOutcome(2, 5, ClaimResult.Took, drop with { Item = drop.Item with { Count = 7 } }, 7), outcomes[1]);
        // The remainder went whole into an empty slot, so it keeps the drop's original instance id.
        Assert.Equal(drop.Item with { Count = 7 }, second.Slots[0]);
        Assert.Empty(w.Floor.Drops);
    }

    [Theory]
    [InlineData(2.01f, 0f, 0f)]
    [InlineData(1.5f, 1.5f, 0f)]
    [InlineData(0f, 0f, 1.51f)]
    [InlineData(0f, 0f, -1.51f)]
    public void A_claim_out_of_range_horizontally_or_past_the_height_limit_takes_nothing(float dx, float dz, float dy)
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var player = w.NewInventory();

        var outcomes = w.Floor.Claim(5, [At(1, player, dx, dz, dy)]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Nothing), outcomes[0]);
        Assert.Equal([drop], w.Floor.Drops);
        Assert.Equal(4, player.FreeSlots);
    }

    [Theory]
    [InlineData(2f, 0f, 0f)]
    [InlineData(0f, 0f, 1.5f)]
    [InlineData(1.2f, -1.2f, -1.4f)]
    public void A_claim_at_the_edge_of_range_takes_the_drop(float dx, float dz, float dy)
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var player = w.NewInventory();

        Assert.Equal(ClaimResult.Took, w.Floor.Claim(5, [At(1, player, dx, dz, dy)])[0].Result);
        Assert.Equal(drop.Item, player.Slots[0]);
    }

    [Fact]
    public void A_claim_in_range_of_two_drops_takes_the_nearest_measured_horizontally()
    {
        var w = new World();
        w.Lay(ItemDataTests.Sword.Id, 1.5f, 0);
        // Higher up but nearer on the floor plan: height doesn't count towards nearness, only towards the limit.
        var near = w.Lay(ItemDataTests.Sword.Id, -1f, 0, y: 1.4f);
        var player = w.NewInventory();

        Assert.Equal(near, w.Floor.Claim(5, [At(1, player, 0)])[0].From);
        Assert.Equal(near.Item, player.Slots[0]);
        Assert.Single(w.Floor.Drops);
    }

    [Fact]
    public void A_claim_with_drops_in_range_that_dont_fit_is_full_and_one_with_none_in_range_is_nothing()
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var (full, empty) = (w.NewInventory(), w.NewInventory());
        w.FillWithSwords(full);

        var outcomes = w.Floor.Claim(5, [At(1, full, 0), At(2, empty, 5)]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Full), For(outcomes, 1));
        Assert.Equal(new ClaimOutcome(2, 5, ClaimResult.Nothing), For(outcomes, 2));
        Assert.Equal([drop], w.Floor.Drops);
    }

    [Fact]
    public void A_refused_add_means_doesnt_fit_and_the_claim_takes_the_next_drop_never_a_throw()
    {
        // The player's inventory knows no ore (another catalog, same id counter), so the nearer ore is refused and the sword taken.
        var w = new World();
        w.Lay(Ore.Id, 0.1f, 0, count: 3);
        var sword = w.Lay(ItemDataTests.Sword.Id, 1, 0);
        var player = new Inventory(new ItemCatalog([ItemDataTests.Sword]), w.Ids);

        var outcome = w.Floor.Claim(5, [At(1, player, 0)])[0];

        Assert.Equal(sword, outcome.From);
        Assert.Equal(sword.Item, player.Slots[0]);
        Assert.Equal(ClaimResult.Full, w.Floor.Claim(6, [At(1, player, 0)])[0].Result);
    }

    [Fact]
    public void An_inventory_from_another_id_counter_is_refused_before_anything_changes()
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var good = w.NewInventory();
        var stranger = new Inventory(w.Catalog, new ItemIdAuthority());
        Assert.True(w.Catalog.TryGet(ItemDataTests.Sword.Id, out var sword));
        Assert.True(stranger.TryAdd(stranger.Ids.Issue(sword, Rarity.Common)).Done);

        Assert.Throws<ArgumentException>(() => w.Floor.Claim(5, [At(1, good, 0), At(2, stranger, 0.1f)]));
        Assert.Throws<ArgumentException>(() => w.Floor.DropFromInventory(2, stranger, 0, Vector3.Zero, Room, 5, out _));

        Assert.Equal([drop], w.Floor.Drops);
        Assert.Equal(4, good.FreeSlots);
        Assert.Equal(3, stranger.FreeSlots);
    }

    [Fact]
    public void Two_claims_by_one_player_on_one_tick_are_refused_before_anything_changes()
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var player = w.NewInventory();

        Assert.Throws<ArgumentException>(() => w.Floor.Claim(5, [At(1, player, 0), At(1, player, 0.5f)]));
        Assert.Equal([drop], w.Floor.Drops);
    }

    [Fact]
    public void Two_players_sharing_one_inventory_on_one_tick_are_refused_before_anything_changes()
    {
        // Each claim's room is worked out once per tick, so two claims on one inventory with one free slot could both take a drop.
        var w = new World();
        var first = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var second = w.Lay(ItemDataTests.Sword.Id, 0.5f, 0);
        var shared = w.NewInventory();
        w.FillWithSwords(shared, free: 1);

        Assert.Throws<ArgumentException>(() => w.Floor.Claim(5, [At(1, shared, 0), At(2, shared, 0.5f)]));
        Assert.Equal([first, second], w.Floor.Drops);
        Assert.Equal(1, shared.FreeSlots);
    }

    [Fact]
    public void The_drops_list_is_a_read_only_view_of_the_floor()
    {
        var w = new World();
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);

        Assert.False(w.Floor.Drops is List<GroundDrop>);
        Assert.Throws<NotSupportedException>(() => ((IList<GroundDrop>)w.Floor.Drops).Clear());
        Assert.Equal([drop], w.Floor.Drops);
    }

    [Fact]
    public void When_every_cell_is_blocked_every_drop_lands_on_the_death_point()
    {
        var w = new World();
        var area = new GroundBounds(0, 0, 2, 2);

        var landed = w.Floor.Scatter(new LootRng(5), [new LootDrop(ItemDataTests.Sword.Id, Rarity.Common, 1), new LootDrop(ItemDataTests.Sword.Id, Rarity.Rare, 1)],
            new Vector3(1, 0.5f, 1), area, 3, blocked: [new GroundBounds(-1, -1, 3, 3)]);

        Assert.All(landed, d => Assert.Equal(new Vector3(1, 0.5f, 1), d.Place));
    }

    [Fact]
    public void The_default_scatter_radius_reaches_twenty_nine_grid_steps()
    {
        // 1.5 / 0.05 in single precision is just under 30, so the grid has 29 steps each way: drops reach 1.45 m. The gap is off, since
        // 2000 drops 0.5 m apart can't fit and would search out to the pick-up range.
        var w = new World(tuning: new GroundLootTuning { MinDropGap = 0 });
        var drops = Enumerable.Repeat(new LootDrop(ItemDataTests.Sword.Id, Rarity.Common, 1), 2000).ToList();
        var landed = w.Floor.Scatter(new LootRng(11), drops, Vector3.Zero, Room, 0);

        var farthest = landed.Max(d => MathF.Max(MathF.Abs(d.Place.X), MathF.Abs(d.Place.Z)));
        Assert.InRange(farthest, 1.449f, 1.451f);
    }

    [Fact]
    public void Dropping_from_the_inventory_lays_the_item_at_the_players_feet_with_its_id_and_anyone_may_take_it()
    {
        var w = new World();
        var (owner, other) = (w.NewInventory(), w.NewInventory());
        Assert.True(w.Catalog.TryGet(ItemDataTests.Sword.Id, out var swordData));
        var sword = w.Ids.Issue(swordData, Rarity.Epic);
        Assert.True(owner.TryAdd(sword).Done);
        var feet = new Vector3(3, 0.25f, -2);

        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, 0, feet, Room, 40, out var drop));

        Assert.Equal(new GroundDrop(drop!.Id, sword, feet, 40, Room, ThrownBy: 1), drop);
        Assert.Equal([drop], w.Floor.Drops);
        Assert.Null(owner.Slots[0]);
        w.Floor.Claim(41, [At(2, other, 3, -2, 0.25f)]);
        Assert.Equal(sword, other.Slots[0]);
    }

    [Fact]
    public void Dropping_part_of_a_stack_gives_the_part_on_the_floor_a_new_id_and_the_part_left_keeps_the_original()
    {
        var w = new World();
        var owner = w.NewInventory();
        Assert.True(w.Catalog.TryGet(Ore.Id, out var ore));
        var stack = w.Ids.Issue(ore, Rarity.Common, 12);
        Assert.True(owner.TryAdd(stack).Done);

        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, 0, 5, Vector3.Zero, Room, 1, out var drop));

        Assert.Equal(stack with { Count = 7 }, owner.Slots[0]);
        Assert.Equal(5, drop!.Item.Count);
        Assert.NotEqual(stack.Id, drop.Item.Id);
        Assert.Equal(ItemRefusal.EmptySlot, w.Floor.DropFromInventory(1, owner, 1, Vector3.Zero, Room, 1, out var none));
        Assert.Null(none);
        Assert.Equal(ItemRefusal.BadCount, w.Floor.DropFromInventory(1, owner, 0, 8, Vector3.Zero, Room, 1, out _));
        Assert.Single(w.Floor.Drops);
    }

    [Fact]
    public void Settle_puts_a_drop_on_the_floor_below_it_and_range_uses_the_settled_height()
    {
        var w = new World();
        var drops = w.Floor.Scatter(new LootRng(3), [new LootDrop(ItemDataTests.Sword.Id, Rarity.Rare, 1)], new Vector3(0, 4, 0), Room, 9);
        var player = w.NewInventory();
        Assert.Equal(ClaimResult.Nothing, w.Floor.Claim(10, [At(1, player, drops[0].Place.X, drops[0].Place.Z)])[0].Result);

        Assert.True(w.Floor.Settle(drops[0].Id, 0));
        Assert.False(w.Floor.Settle(999, 0));
        Assert.False(w.Floor.Settle(drops[0].Id, float.NaN));

        Assert.Equal(drops[0].Place with { Y = 0 }, w.Floor.Drops[0].Place);
        Assert.Equal(ClaimResult.Took, w.Floor.Claim(11, [At(1, player, drops[0].Place.X, drops[0].Place.Z)])[0].Result);
    }

    private static LootDrop[] SomeDrops(int count) =>
        [.. Enumerable.Range(0, count).Select(i => i % 2 == 0 ? new LootDrop(ItemDataTests.Sword.Id, (Rarity)(i % 5), 1) : new LootDrop(Ore.Id, Rarity.Uncommon, 1 + i % 20))];

    [Fact]
    public void Scattered_drops_all_lie_inside_the_bounds_and_the_radius_on_the_grid()
    {
        var bounds = new GroundBounds(0, 0, 10, 4);
        Vector3[] deaths = [new(5, 1, 2), new(0, 0, 0), new(10, 0, 4), new(9.97f, 0, 0.02f), new(-3, 0, 7), new(5, 0, 2.001f)];
        for (ulong seed = 1; seed <= 50; seed++)
        {
            foreach (var death in deaths)
            {
                var w = new World();
                var drops = w.Floor.Scatter(new LootRng(seed), SomeDrops(12), death, bounds, 0);
                Assert.Equal(12, drops.Count);
                var (cx, cz) = (Math.Clamp(death.X, 0, 10), Math.Clamp(death.Z, 0, 4));
                foreach (var d in drops)
                {
                    Assert.True(bounds.Contains(d.Place.X, d.Place.Z), $"seed {seed}, death {death}: {d.Place} outside {bounds}");
                    Assert.Equal(death.Y, d.Place.Y);
                    var (sx, sz) = ((d.Place.X - cx) / 0.05, (d.Place.Z - cz) / 0.05);
                    Assert.True(Math.Abs(sx - Math.Round(sx)) < 1e-3 && Math.Abs(sz - Math.Round(sz)) < 1e-3, $"{d.Place} off the grid");
                    // The radius, or out to the pick-up range (40 steps) when no cell inside the radius keeps the gap (a corner).
                    Assert.True(Math.Round(sx) * Math.Round(sx) + Math.Round(sz) * Math.Round(sz) <= 40 * 40, $"{d.Place} outside the pick-up range");
                }
            }
        }
    }

    [Fact]
    public void Scattered_drops_spread_over_the_whole_disc_not_just_one_side()
    {
        var w = new World();
        var drops = w.Floor.Scatter(new LootRng(11), SomeDrops(400), Vector3.Zero, Room, 0);
        Assert.Contains(drops, d => d.Place.X > 1f);
        Assert.Contains(drops, d => d.Place.X < -1f);
        Assert.Contains(drops, d => d.Place.Z > 1f);
        Assert.Contains(drops, d => d.Place.Z < -1f);
        Assert.True(drops.Select(d => d.Place).Distinct().Count() > 300);
    }

    [Fact]
    public void The_same_seed_gives_the_same_places_and_another_seed_other_places()
    {
        static Vector3[] Places(ulong seed) => [.. new World().Floor.Scatter(new LootRng(seed), SomeDrops(6), new Vector3(1, 0, 1), Room, 0).Select(d => d.Place)];
        Assert.Equal(Places(42), Places(42));
        Assert.NotEqual(Places(42), Places(43));
    }

    private static (uint X, uint Z)[] Bits(IEnumerable<GroundDrop> drops) =>
        [.. drops.Select(d => (BitConverter.SingleToUInt32Bits(d.Place.X), BitConverter.SingleToUInt32Bits(d.Place.Z)))];

    [Fact]
    public void Scatter_places_for_a_seed_are_pinned()
    {
        // Worked out by a separate reference implementation (generator and grid scatter in Python), not copied from this code. That
        // reference has no gap between drops, so the gap is off here; with it off the places are the ones from before it existed.
        var w = new World(tuning: new GroundLootTuning { MinDropGap = 0 });
        var rng = new LootRng(LootRng.Derive(1, LootRng.SharedPlayerId, LootStream.GroundLoot));
        var open = w.Floor.Scatter(rng, SomeDrops(3), new Vector3(0.3f, 1.2f, -0.7f), new GroundBounds(-5, -5, 5, 5), 0);
        Assert.Equal([(0x3ECCCCCDu, 0xBE199998u), (0xBE199999u, 0x3F0CCCCDu), (0x3F266667u, 0xBF400000u)], Bits(open));

        var corner = w.Floor.Scatter(new LootRng(LootRng.Derive(7, LootRng.SharedPlayerId, LootStream.Session)), SomeDrops(4), new Vector3(9.9f, 0, 9.8f), new GroundBounds(0, 0, 10, 10), 0);
        Assert.Equal([(0x41140000u, 0x41180000u), (0x411CCCCCu, 0x41133333u), (0x410E6666u, 0x4114CCCDu), (0x411C0000u, 0x411B3333u)], Bits(corner));
    }

    [Fact]
    public void Drops_of_one_death_keep_the_minimum_gap_from_each_other()
    {
        var gap = new GroundLootTuning().MinDropGap;
        Assert.Equal(0.5f, gap);
        for (ulong seed = 1; seed <= 300; seed++)
        {
            var drops = new World().Floor.Scatter(new LootRng(seed), SomeDrops(6), new Vector3(1, 0, 1), Room, 0);
            for (var i = 0; i < drops.Count; i++)
                for (var j = i + 1; j < drops.Count; j++)
                {
                    var (dx, dz) = (drops[i].Place.X - drops[j].Place.X, drops[i].Place.Z - drops[j].Place.Z);
                    Assert.True(MathF.Sqrt(dx * dx + dz * dz) >= gap - 1e-4f, $"seed {seed}: drops {i} and {j} are {MathF.Sqrt(dx * dx + dz * dz):0.000} m apart");
                }
        }
    }

    [Fact]
    public void Drops_of_two_deaths_at_one_point_keep_the_minimum_gap_from_each_other()
    {
        var gap = new GroundLootTuning().MinDropGap;
        for (ulong seed = 1; seed <= 300; seed++)
        {
            var w = new World();
            var rng = new LootRng(seed);
            w.Floor.Scatter(rng, SomeDrops(3), new Vector3(1, 0, 1), Room, 0);
            w.Floor.Scatter(rng, SomeDrops(3), new Vector3(1, 0, 1), Room, 0);
            var drops = w.Floor.Drops;
            Assert.Equal(6, drops.Count);
            for (var i = 0; i < drops.Count; i++)
                for (var j = i + 1; j < drops.Count; j++)
                {
                    var (dx, dz) = (drops[i].Place.X - drops[j].Place.X, drops[i].Place.Z - drops[j].Place.Z);
                    Assert.True(MathF.Sqrt(dx * dx + dz * dz) >= gap - 1e-4f, $"seed {seed}: drops {i} and {j} are {MathF.Sqrt(dx * dx + dz * dz):0.000} m apart");
                }
        }
    }

    [Fact]
    public void Ten_deaths_in_a_corner_keep_the_minimum_gap_out_to_the_pickup_range()
    {
        // A quarter disc of the 1.45 m radius holds about 7 to 10 drops 0.5 m apart; the rest search further out, inside the area.
        var t = new GroundLootTuning();
        var bounds = new GroundBounds(0, 0, 10, 10);
        for (ulong seed = 1; seed <= 50; seed++)
        {
            var w = new World();
            var rng = new LootRng(seed);
            for (var i = 0; i < 10; i++) w.Floor.Scatter(rng, SomeDrops(1), new Vector3(0.3f, 0, 0.3f), bounds, 0);
            var drops = w.Floor.Drops;
            Assert.Equal(10, drops.Count);
            for (var i = 0; i < drops.Count; i++)
            {
                Assert.True(bounds.Contains(drops[i].Place.X, drops[i].Place.Z));
                var (cx, cz) = (drops[i].Place.X - 0.3f, drops[i].Place.Z - 0.3f);
                Assert.True(MathF.Sqrt(cx * cx + cz * cz) <= t.PickupRange + 1e-3f, $"seed {seed}: drop {i} beyond the pick-up range");
                for (var j = i + 1; j < drops.Count; j++)
                {
                    var (dx, dz) = (drops[i].Place.X - drops[j].Place.X, drops[i].Place.Z - drops[j].Place.Z);
                    Assert.True(MathF.Sqrt(dx * dx + dz * dz) >= t.MinDropGap - 1e-4f, $"seed {seed}: drops {i} and {j} are {MathF.Sqrt(dx * dx + dz * dz):0.000} m apart");
                }
            }
        }
    }

    [Fact]
    public void The_wider_gap_search_stays_within_the_step_cap_at_the_widest_legal_data()
    {
        // Legal data: a 20 m pick-up range at the finest 0.01 m step, and a gap no cell inside the 1.5 m radius can keep, so the
        // second drop searches out. Uncapped that ring is 2000 steps (millions of cells); capped it is 200.
        var tuning = new GroundLootTuning { PickupRange = 20, ScatterStep = 0.01f, MinDropGap = 4 };
        Assert.Equal(tuning, tuning.Sanitized(out _));
        var floor = new GroundLoot(Catalog(), new ItemIdAuthority(), tuning);
        var cap = 2L * GroundLootTuning.MaxScatterSteps + 1;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var drops = floor.Scatter(new LootRng(1), SomeDrops(2), new Vector3(20, 0, 20), new GroundBounds(0, 0, 40, 40), 0);
        watch.Stop();
        Assert.Equal(2, drops.Count);
        Assert.InRange(floor.LastScatterCells, 1, cap * cap);
        Assert.True(watch.Elapsed.TotalSeconds < 5, $"took {watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void A_drop_lying_in_another_room_does_not_push_the_scatter_away()
    {
        // The same draws with and without a drop in a neighbouring room give the same places: only the death's own room counts.
        var own = new GroundBounds(0, 0, 4, 4);
        var other = new GroundBounds(4.01f, 0, 8, 4);
        var plain = new World().Floor.Scatter(new LootRng(9), SomeDrops(3), new Vector3(3.9f, 0, 2), own, 0);
        var w = new World();
        var lying = w.Floor.Scatter(new LootRng(4), SomeDrops(1), new Vector3(4.1f, 0, 2), other, 0);
        Assert.True(other.Contains(lying[0].Place.X, lying[0].Place.Z));
        var beside = w.Floor.Scatter(new LootRng(9), SomeDrops(3), new Vector3(3.9f, 0, 2), own, 0);
        Assert.Equal(plain.Select(d => d.Place), beside.Select(d => d.Place));
    }

    [Fact]
    public void When_the_gap_can_not_be_kept_the_fallback_still_places_every_drop_inside_the_area()
    {
        // 1 m by 1 m holds far fewer than 12 drops 0.5 m apart: the rest fall back to the nearest free cells, still inside.
        var bounds = new GroundBounds(0, 0, 1, 1);
        var drops = new World().Floor.Scatter(new LootRng(3), SomeDrops(12), new Vector3(0.5f, 0, 0.5f), bounds, 0);
        Assert.Equal(12, drops.Count);
        Assert.All(drops, d => Assert.True(bounds.Contains(d.Place.X, d.Place.Z)));
        Assert.Equal(12, drops.Select(d => d.Place).Distinct().Count());
    }

    [Fact]
    public void Scatter_issues_each_drop_a_new_item_from_the_session_counter_and_a_material_keeps_its_own_rarity()
    {
        var w = new World();
        var drops = w.Floor.Scatter(new LootRng(5), [new LootDrop(ItemDataTests.Sword.Id, Rarity.Mythic, 1), new LootDrop(Ore.Id, Rarity.Common, 4)], Vector3.Zero, Room, 77);

        Assert.Equal([1L, 2L], drops.Select(d => d.Item.Id));
        Assert.Equal(3, w.Ids.Next);
        Assert.Equal(new ItemInstance(1, ItemDataTests.Sword.Id, Rarity.Mythic), drops[0].Item);
        Assert.Equal(new ItemInstance(2, Ore.Id, Ore.Rarity) { Count = 4 }, drops[1].Item);
        Assert.All(drops, d => Assert.Equal(77, d.LandedTick));
        Assert.Equal(drops, w.Floor.Drops);
    }

    [Fact]
    public void Scatter_refuses_bad_bounds_death_points_and_drops_before_issuing_anything()
    {
        var w = new World();
        var sword = new LootDrop(ItemDataTests.Sword.Id, Rarity.Rare, 1);
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(1), [sword], Vector3.Zero, new GroundBounds(1, 0, 0, 1), 0));
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(1), [sword], Vector3.Zero, new GroundBounds(0, float.NaN, 1, 1), 0));
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(1), [sword], new Vector3(float.PositiveInfinity, 0, 0), Room, 0));
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(1), [sword, new LootDrop("nope", Rarity.Rare, 1)], Vector3.Zero, Room, 0));
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(1), [sword, new LootDrop(Ore.Id, Rarity.Common, 21)], Vector3.Zero, Room, 0));
        Assert.Empty(w.Floor.Drops);
        Assert.Equal(1, w.Ids.Next);
    }

    [Fact]
    public void A_zero_scatter_radius_lands_every_drop_on_the_death_point()
    {
        var floor = new GroundLoot(Catalog(), new ItemIdAuthority(), new GroundLootTuning { ScatterRadius = 0 });
        var drops = floor.Scatter(new LootRng(1), SomeDrops(5), new Vector3(2, 0, 3), Room, 0);
        Assert.All(drops, d => Assert.Equal(new Vector3(2, 0, 3), d.Place));
    }

    [Theory]
    [InlineData(nameof(GroundLootTuning.PickupRange), -1f)]
    [InlineData(nameof(GroundLootTuning.PickupRange), float.NaN)]
    [InlineData(nameof(GroundLootTuning.PickupHeight), 21f)]
    [InlineData(nameof(GroundLootTuning.ScatterRadius), float.PositiveInfinity)]
    [InlineData(nameof(GroundLootTuning.ScatterStep), 0f)]
    [InlineData(nameof(GroundLootTuning.ScatterStep), 2f)]
    [InlineData(nameof(GroundLootTuning.MinDropGap), -0.1f)]
    [InlineData(nameof(GroundLootTuning.MinDropGap), float.NaN)]
    public void A_bad_tuning_value_goes_back_to_its_default_with_one_line(string name, float value)
    {
        var raw = name switch
        {
            nameof(GroundLootTuning.PickupRange) => new GroundLootTuning { PickupRange = value },
            nameof(GroundLootTuning.PickupHeight) => new GroundLootTuning { PickupHeight = value },
            nameof(GroundLootTuning.ScatterRadius) => new GroundLootTuning { ScatterRadius = value },
            nameof(GroundLootTuning.MinDropGap) => new GroundLootTuning { MinDropGap = value },
            _ => new GroundLootTuning { ScatterStep = value },
        };
        var floor = new GroundLoot(Catalog(), new ItemIdAuthority(), raw);
        Assert.Equal(new GroundLootTuning(), floor.Tuning);
        Assert.StartsWith(name, Assert.Single(floor.TuningProblems));
        new GroundLootTuning().Sanitized(out var clean);
        Assert.Empty(clean);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_001)]
    public void A_bad_throw_cap_goes_back_to_its_default_with_one_line(int value)
    {
        var floor = new GroundLoot(Catalog(), new ItemIdAuthority(), new GroundLootTuning { MaxThrownDropsPerPlayer = value });
        Assert.Equal(16, floor.Tuning.MaxThrownDropsPerPlayer);
        Assert.StartsWith(nameof(GroundLootTuning.MaxThrownDropsPerPlayer), Assert.Single(floor.TuningProblems));
    }

    [Fact]
    public void A_scatter_radius_of_more_than_two_hundred_steps_is_capped_with_one_line()
    {
        var floor = new GroundLoot(Catalog(), new ItemIdAuthority(), new GroundLootTuning { ScatterRadius = 20, ScatterStep = 0.01f });
        Assert.Equal((float)(0.01f * 200.0), floor.Tuning.ScatterRadius);
        Assert.Equal(0.01f, floor.Tuning.ScatterStep);
        Assert.StartsWith(nameof(GroundLootTuning.ScatterRadius), Assert.Single(floor.TuningProblems));
        new GroundLootTuning { ScatterRadius = 2, ScatterStep = 0.01f }.Sanitized(out var atCap);
        Assert.Empty(atCap);
    }

    [Fact]
    public void Claim_from_outside_the_drops_room_takes_nothing()
    {
        // A player at a sealed gate just outside the room is within 2 m of a drop by the wall, but the wall is between them.
        var w = new World();
        var drops = w.Floor.Scatter(new LootRng(1), [new LootDrop(ItemDataTests.Sword.Id, Rarity.Rare, 1)], new Vector3(0, 0, -9.8f), Room, 0,
            [new GroundBounds(-10, -9.5f, 10, 10)]);
        var drop = Assert.Single(drops);
        Assert.True(drop.Place.Z < -9.5f, $"setup: the drop must lie by the wall, at {drop.Place}");
        var player = w.NewInventory();

        Assert.Equal(new ClaimOutcome(1, 1, ClaimResult.Nothing), w.Floor.Claim(1, [At(1, player, drop.Place.X, -10.8f)])[0]);
        Assert.False(w.Floor.InRange(new Vector3(drop.Place.X, 0, -10.8f), drop));

        Assert.Equal(ClaimResult.Took, w.Floor.Claim(2, [At(1, player, drop.Place.X, -9.0f)])[0].Result);
        Assert.Equal(drop.Item, player.Slots[0]);
    }

    [Fact]
    public void A_drop_from_the_inventory_belongs_to_the_room_the_caller_names_and_lands_inside_it()
    {
        var w = new World();
        var owner = w.NewInventory();
        Assert.True(w.Catalog.TryGet(ItemDataTests.Sword.Id, out var sword));
        Assert.True(owner.TryAdd(w.Ids.Issue(sword, Rarity.Common)).Done);
        var room = new GroundBounds(0, 0, 5, 5);

        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, 0, new Vector3(5.3f, 0, 2), room, 1, out var drop));

        Assert.Equal(new Vector3(5, 0, 2), drop!.Place);
        Assert.Equal(room, drop.Room);
        Assert.Throws<ArgumentException>(() => w.Floor.DropFromInventory(1, owner, 0, Vector3.Zero, new GroundBounds(1, 0, 0, 1), 1, out _));
        var other = w.NewInventory();
        Assert.Equal(ClaimResult.Nothing, w.Floor.Claim(2, [At(2, other, 5.5f, 2)])[0].Result);
        Assert.Equal(ClaimResult.Took, w.Floor.Claim(3, [At(2, other, 4.5f, 2)])[0].Result);
    }

    [Fact]
    public void Scattered_drops_never_land_inside_a_blocked_area_and_the_same_seed_gives_the_same_places()
    {
        var pillar = new GroundBounds(4.25f, 0.25f, 5.75f, 1.75f);
        Vector3[] Places(ulong seed) =>
            [.. new World().Floor.Scatter(new LootRng(seed), SomeDrops(200), new Vector3(4.2f, 0, 1), Room, 0, [pillar]).Select(d => d.Place)];

        var places = Places(9);
        Assert.All(places, p => Assert.False(pillar.Contains(p.X, p.Z), $"{p} inside the pillar"));
        Assert.All(places, p => Assert.True(Room.Contains(p.X, p.Z)));
        Assert.Equal(places, Places(9));
        Assert.Throws<ArgumentException>(() => new World().Floor.Scatter(new LootRng(1), SomeDrops(1), Vector3.Zero, Room, 0, [new GroundBounds(1, 0, 0, 1)]));
    }

    [Fact]
    public void When_every_draw_is_blocked_drops_take_distinct_free_cells_nearest_the_death_point_not_the_death_point()
    {
        // The death point stands in a pillar; three more rectangles leave four free cells inside the radius (29 whole steps of
        // 0.05 m: 1.5 / 0.05f rounds down to 29), all due west: steps (-28, -1), (-28, 0), (-28, 1) and (-29, 0). Random draws
        // almost never hit them, so drops come from the fallback, which must avoid the pillar and give each drop its own cell,
        // nearest first (ties: the lower Z step). The gap is off: the four cells lie within 0.1 m of each other, so with it the
        // second drop would search out past the radius (covered by the corner tests).
        var w = new World(tuning: new GroundLootTuning { MinDropGap = 0 });
        GroundBounds[] blocked = [new(-1.37f, -10, 10, 10), new(-10, -10, 10, -0.06f), new(-10, 0.06f, 10, 10)];
        var drops = w.Floor.Scatter(new LootRng(4), SomeDrops(3), Vector3.Zero, Room, 0, blocked);
        static Vector3 Cell(int dx, int dz) => new((float)(dx * (double)0.05f), 0, (float)(dz * (double)0.05f));
        Assert.Equal([Cell(-28, 0), Cell(-28, -1), Cell(-28, 1)], drops.Select(d => d.Place));
        Assert.All(drops, d => Assert.DoesNotContain(blocked, b => b.Contains(d.Place.X, d.Place.Z)));
    }

    private static Inventory OreCarrier(World w, int stacks = 5)
    {
        var owner = w.NewInventory();
        Assert.True(w.Catalog.TryGet(Ore.Id, out var ore));
        for (var i = 0; i < stacks; i++) Assert.True(owner.TryAdd(w.Ids.Issue(ore, Rarity.Common, 20)).Done);
        return owner;
    }

    private static ItemRefusal ThrowOne(World w, long player, Inventory owner, long tick) =>
        w.Floor.DropFromInventory(player, owner, Array.FindIndex([.. owner.Slots], s => s is not null), 1, Vector3.Zero, Room, tick, out _);

    [Fact]
    public void Throwing_one_ore_at_a_time_stops_at_the_players_throw_cap_with_a_refusal()
    {
        var w = new World(slots: 5);
        var owner = OreCarrier(w);
        Assert.Equal(16, w.Floor.Tuning.MaxThrownDropsPerPlayer);

        var results = Enumerable.Range(0, 99).Select(i => ThrowOne(w, 1, owner, i)).ToList();

        Assert.Equal(16, results.Count(r => r == ItemRefusal.None));
        Assert.All(results.Skip(16), r => Assert.Equal(ItemRefusal.ThrowLimit, r));
        Assert.Equal(16, w.Floor.Drops.Count);
        Assert.All(w.Floor.Drops, d => Assert.Equal(1L, d.ThrownBy));
        Assert.Equal(100 - 16, owner.Slots.Sum(s => s?.Count ?? 0));
    }

    [Fact]
    public void Kill_drops_never_block_a_throw()
    {
        var w = new World(slots: 5);
        var landed = w.Floor.Scatter(new LootRng(1), SomeDrops(100), Vector3.Zero, Room, 0);
        Assert.All(landed, d => Assert.Null(d.ThrownBy));
        var owner = OreCarrier(w);

        Assert.Equal(ItemRefusal.None, ThrowOne(w, 1, owner, 1));
        Assert.Equal(101, w.Floor.Drops.Count);
    }

    [Fact]
    public void One_players_throws_dont_block_another()
    {
        var w = new World(slots: 5);
        var (one, two) = (OreCarrier(w), OreCarrier(w));
        for (var i = 0; i < 16; i++) Assert.Equal(ItemRefusal.None, ThrowOne(w, 1, one, i));
        Assert.Equal(ItemRefusal.ThrowLimit, ThrowOne(w, 1, one, 16));

        Assert.Equal(ItemRefusal.None, ThrowOne(w, 2, two, 17));
    }

    [Fact]
    public void A_pickup_frees_the_throwers_count_and_a_remainder_keeps_counting()
    {
        var w = new World(slots: 5);
        var owner = OreCarrier(w);
        for (var i = 0; i < 15; i++) Assert.Equal(ItemRefusal.None, ThrowOne(w, 1, owner, i));
        // The 16th throw is a whole stack of 20; a picker with room for only part of it leaves a remainder that still counts.
        var stackSlot = Array.FindLastIndex([.. owner.Slots], s => s is { Count: 20 });
        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, stackSlot, new Vector3(5, 0, 5), Room, 15, out var stack));
        Assert.Equal(ItemRefusal.ThrowLimit, ThrowOne(w, 1, owner, 16));

        var picker = w.NewInventory();
        Assert.True(w.Catalog.TryGet(Ore.Id, out var ore));
        Assert.True(picker.TryAdd(w.Ids.Issue(ore, Rarity.Common, 15)).Done);
        w.FillWithSwords(picker);
        Assert.Equal(5, w.Floor.Claim(17, [At(2, picker, 5, 5)])[0].Taken);
        var remainder = w.Floor.Drops.Single(d => d.Id == stack!.Id);
        Assert.Equal((15, 1L), (remainder.Item.Count, remainder.ThrownBy!.Value));
        Assert.Equal(ItemRefusal.ThrowLimit, ThrowOne(w, 1, owner, 18));

        var other = w.NewInventory();
        Assert.Equal(ClaimResult.Took, w.Floor.Claim(19, [At(3, other, 0, 0)])[0].Result);
        Assert.Equal(ItemRefusal.None, ThrowOne(w, 1, owner, 20));
    }

    [Fact]
    public void A_bad_slot_says_so_even_at_the_throw_cap()
    {
        var w = new World(slots: 5);
        var owner = OreCarrier(w, stacks: 4);
        for (var i = 0; i < 16; i++) Assert.Equal(ItemRefusal.None, ThrowOne(w, 1, owner, i));

        Assert.Equal(ItemRefusal.NoSuchSlot, w.Floor.DropFromInventory(1, owner, 9, Vector3.Zero, Room, 20, out _));
        Assert.Equal(ItemRefusal.EmptySlot, w.Floor.DropFromInventory(1, owner, 4, 1, Vector3.Zero, Room, 20, out _));
        Assert.Equal(ItemRefusal.BadCount, w.Floor.DropFromInventory(1, owner, 0, 0, Vector3.Zero, Room, 20, out _));
        Assert.Equal(ItemRefusal.BadCount, w.Floor.DropFromInventory(1, owner, 0, 21, Vector3.Zero, Room, 20, out _));
        Assert.Equal(ItemRefusal.ThrowLimit, w.Floor.DropFromInventory(1, owner, 0, 1, Vector3.Zero, Room, 20, out _));
    }

    [Fact]
    public void Throws_left_in_another_room_dont_count()
    {
        // Throwing is the only way to discard: discards left in earlier rooms mustn't lock a full-bag player out of later loot.
        var w = new World(slots: 5);
        var owner = OreCarrier(w);
        var (roomA, roomB) = (new GroundBounds(-10, -10, 10, 10), new GroundBounds(20, -10, 40, 10));
        for (var i = 0; i < 16; i++) Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, 0, 1, Vector3.Zero, roomA, i, out _));

        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, 0, 1, new Vector3(30, 0, 0), roomB, 16, out _));
        Assert.Equal(ItemRefusal.ThrowLimit, w.Floor.DropFromInventory(1, owner, 0, 1, Vector3.Zero, roomA, 17, out _));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void A_throw_by_a_player_id_below_one_is_refused_before_anything_changes(long playerId)
    {
        var w = new World(slots: 5);
        var owner = OreCarrier(w, stacks: 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => w.Floor.DropFromInventory(playerId, owner, 0, 1, Vector3.Zero, Room, 0, out _));
        Assert.Empty(w.Floor.Drops);
        Assert.Equal(20, owner.Slots[0]!.Count);
    }

    [Fact]
    public void A_pickup_room_that_doesnt_hold_the_scatter_area_is_refused_before_any_id_is_issued()
    {
        var w = new World();
        var next = w.Ids.Next;
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(1), SomeDrops(2), Vector3.Zero, Room, 0, room: new GroundBounds(-9.75f, -9.75f, 9.75f, 9.75f)));
        Assert.Equal(next, w.Ids.Next);
        Assert.Empty(w.Floor.Drops);
    }

    [Fact]
    public void A_player_hugging_the_wall_picks_up_a_drop_scattered_in_the_inset_area()
    {
        // The scatter area is the room inset by 0.5 m; the drop still belongs to the full room, so a claim at z 9.65 (outside the
        // inset, inside the room) reaches it.
        var w = new World();
        var area = new GroundBounds(-9.5f, -9.5f, 9.5f, 9.5f);
        var drop = Assert.Single(w.Floor.Scatter(new LootRng(2), SomeDrops(1), new Vector3(0, 0, 9.5f), area, 0, room: Room));
        Assert.Equal(Room, drop.Room);
        Assert.True(area.Contains(drop.Place.X, drop.Place.Z));
        var player = w.NewInventory();

        Assert.Equal(ClaimResult.Took, w.Floor.Claim(1, [At(1, player, drop.Place.X, 9.65f)])[0].Result);
        Assert.Throws<ArgumentException>(() => w.Floor.Scatter(new LootRng(2), SomeDrops(1), Vector3.Zero, area, 0, room: new GroundBounds(1, 0, 0, 1)));
    }

    [Fact]
    public void An_item_thrown_in_the_air_is_settled_by_the_caller_like_a_kill_drop()
    {
        var w = new World();
        var owner = w.NewInventory();
        Assert.True(w.Catalog.TryGet(ItemDataTests.Sword.Id, out var sword));
        Assert.True(owner.TryAdd(w.Ids.Issue(sword, Rarity.Common)).Done);
        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(1, owner, 0, new Vector3(1, 3, 1), Room, 1, out var drop));
        var picker = w.NewInventory();
        Assert.Equal(ClaimResult.Nothing, w.Floor.Claim(2, [At(2, picker, 1, 1)])[0].Result);

        Assert.True(w.Floor.Settle(drop!.Id, 0));

        Assert.Equal(ClaimResult.Took, w.Floor.Claim(3, [At(2, picker, 1, 1)])[0].Result);
    }

    [Fact]
    public void A_claim_whose_fitting_drops_in_range_were_all_taken_earlier_that_tick_gets_nothing_not_full()
    {
        var w = new World();
        w.Lay(ItemDataTests.Sword.Id, 0, 0);
        w.Lay(ItemDataTests.Sword.Id, 0.5f, 0);
        var (one, two, three) = (w.NewInventory(), w.NewInventory(), w.NewInventory());

        var outcomes = w.Floor.Claim(5, [At(1, one, 0), At(2, two, 0.6f), At(3, three, 1.5f)]);

        Assert.Equal([ClaimResult.Took, ClaimResult.Took, ClaimResult.Nothing], outcomes.Select(o => o.Result));
        Assert.Equal(3, outcomes[2].PlayerId);
    }

    [Fact]
    public void Claim_order_ignores_drops_that_dont_fit_the_player()
    {
        // Player 1 stands 0.1 m from a sword they have no slot for and 1.5 m from ore that tops up their stack; player 2 stands
        // 1.0 m from the ore. Player 1's nearest drop that fits is 1.5 m away, so player 2 settles first and takes the ore.
        var w = new World();
        w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var ore = w.Lay(Ore.Id, 1.6f, 0, count: 3);
        var (one, two) = (w.NewInventory(), w.NewInventory());
        Assert.True(w.Catalog.TryGet(Ore.Id, out var oreData));
        Assert.True(one.TryAdd(w.Ids.Issue(oreData, Rarity.Common, 5)).Done);
        w.FillWithSwords(one);

        var outcomes = w.Floor.Claim(5, [At(1, one, 0.1f), At(2, two, 2.6f)]);

        Assert.Equal([2L, 1L], outcomes.Select(o => o.PlayerId));
        Assert.Equal(ore, outcomes[0].From);
        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Full), outcomes[1]);
    }

    [Fact]
    public void Count_per_definition_across_every_holder_and_the_floor_stays_the_same_and_ids_stay_unique_on_every_claim_tick()
    {
        var w = new World(slots: 5);
        var rng = new LootRng(2024);
        var inventories = Enumerable.Range(0, 4).Select(_ => w.NewInventory()).ToArray();
        Assert.True(w.Catalog.TryGet(Ore.Id, out var ore));
        Assert.True(inventories[0].TryAdd(w.Ids.Issue(ore, Rarity.Common, 18)).Done);
        Assert.True(inventories[1].TryAdd(w.Ids.Issue(ore, Rarity.Common, 9)).Done);
        w.FillWithSwords(inventories[2], free: 1);
        var bounds = new GroundBounds(-3, -3, 3, 3);
        w.Floor.Scatter(rng, SomeDrops(30), Vector3.Zero, bounds, 0);
        w.Floor.Scatter(rng, SomeDrops(15), new Vector3(2, 0, -2), bounds, 0);

        Dictionary<string, int> Totals() =>
            inventories.SelectMany(i => i.Slots).OfType<ItemInstance>().Concat(w.Floor.Drops.Select(d => d.Item))
                .GroupBy(i => i.DefinitionId).ToDictionary(g => g.Key, g => g.Sum(i => i.Count));
        void AssertIdsUnique()
        {
            var ids = inventories.SelectMany(i => i.Slots).OfType<ItemInstance>().Concat(w.Floor.Drops.Select(d => d.Item)).Select(i => i.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.All(ids, id => Assert.True(id < w.Ids.Next));
            var dropIds = w.Floor.Drops.Select(d => d.Id).ToList();
            Assert.Equal(dropIds.Count, dropIds.Distinct().Count());
        }

        var start = Totals();
        var took = 0;
        var partial = 0;
        for (var tick = 1; tick <= 200 && w.Floor.Drops.Count > 0; tick++)
        {
            // Every few ticks someone drops something back, so stacks split and items change hands through the floor.
            if (tick % 7 == 0)
            {
                var dropper = inventories[tick % 4];
                var slot = Array.FindIndex([.. dropper.Slots], s => s is not null);
                if (slot >= 0)
                {
                    var count = dropper.Slots[slot]!.Count;
                    Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(tick % 4 + 1, dropper, slot, Math.Max(1, count / 2), new Vector3(rng.Next(-30, 30) / 10f, 0, rng.Next(-30, 30) / 10f), bounds, tick, out _));
                }
            }
            var claims = inventories.Select((inv, i) => At(i + 1, inv, rng.Next(-30, 30) / 10f, rng.Next(-30, 30) / 10f)).ToList();
            var outcomes = w.Floor.Claim(tick, claims);
            took += outcomes.Count(o => o.Result == ClaimResult.Took);
            partial += outcomes.Count(o => o.Result == ClaimResult.Took && o.LeftOnGround > 0);
            Assert.Equal(start, Totals());
            AssertIdsUnique();
        }
        Assert.True(took > 20, $"only {took} pickups: the run didn't exercise claims");
        Assert.True(partial > 0, "no partial pickup happened: the run didn't exercise remainders");
    }

    [Fact]
    public void A_drop_a_claims_filter_refuses_is_left_out_of_its_order_and_its_take_and_another_player_still_gets_it()
    {
        var w = new World();
        var near = w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var far = w.Lay(ItemDataTests.Sword.Id, 1.2f, 0);
        var (filtered, other) = (w.NewInventory(), w.NewInventory());

        var outcomes = w.Floor.Claim(5, [At(1, filtered, 0.1f) with { CanTake = d => d.Id != near.Id }, At(2, other, 0.5f)]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Took, far, 1), For(outcomes, 1));
        Assert.Equal(new ClaimOutcome(2, 5, ClaimResult.Took, near, 1), For(outcomes, 2));
        Assert.Equal([2L, 1L], outcomes.Select(o => o.PlayerId));
    }

    [Fact]
    public void A_refused_drop_that_wouldnt_fit_doesnt_make_the_claim_full()
    {
        var w = new World(slots: 1);
        w.Lay(ItemDataTests.Sword.Id, 0, 0);
        var bag = w.NewInventory();
        w.FillWithSwords(bag);

        var outcomes = w.Floor.Claim(5, [At(1, bag, 0) with { CanTake = _ => false }]);

        Assert.Equal(new ClaimOutcome(1, 5, ClaimResult.Nothing), outcomes.Single());
        Assert.Single(w.Floor.Drops);
    }

    [Fact]
    public void Laying_a_thrown_copy_leaves_the_bag_as_it_was_and_counts_toward_the_throw_cap()
    {
        var w = new World(tuning: new GroundLootTuning { MaxThrownDropsPerPlayer = 2 });
        var bag = w.NewInventory();
        Assert.True(w.Catalog.TryGet(ItemDataTests.Sword.Id, out var sword));
        var item = w.Ids.Issue(sword, Rarity.Rare);
        Assert.True(bag.TryAdd(item).Done);
        var revision = bag.Revision;

        Assert.Equal(ItemRefusal.None, w.Floor.LayThrown(1, item, new Vector3(30, 0, 0), Room, 7, out var drop));
        Assert.Equal(new GroundDrop(drop!.Id, item, new Vector3(10, 0, 0), 7, Room, 1), drop);
        Assert.Equal(item, bag.Slots[0]);
        Assert.Equal(revision, bag.Revision);
        Assert.Equal(ItemRefusal.None, w.Floor.LayThrown(1, item, Vector3.Zero, Room, 7, out _));
        Assert.True(w.Floor.AtThrowLimit(1, Room));
        Assert.Equal(ItemRefusal.ThrowLimit, w.Floor.LayThrown(1, item, Vector3.Zero, Room, 7, out var refused));
        Assert.Null(refused);
        Assert.False(w.Floor.AtThrowLimit(2, Room));
        Assert.Equal(ItemRefusal.ThrowLimit, w.Floor.DropFromInventory(1, bag, 0, Vector3.Zero, Room, 7, out _));
    }

    [Fact]
    public void Laying_an_unknown_item_is_refused_and_removing_a_drop_takes_it_off_the_floor_once()
    {
        var w = new World();
        Assert.Equal(ItemRefusal.UnknownItem, w.Floor.LayThrown(1, new ItemInstance(5, "no.such", Rarity.Common), Vector3.Zero, Room, 0, out var none));
        Assert.Null(none);
        var drop = w.Lay(ItemDataTests.Sword.Id, 0, 0);

        Assert.True(w.Floor.Remove(drop.Id));
        Assert.Empty(w.Floor.Drops);
        Assert.False(w.Floor.Remove(drop.Id));
    }
}
