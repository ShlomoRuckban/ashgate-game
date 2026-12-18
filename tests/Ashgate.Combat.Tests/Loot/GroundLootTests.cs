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
        public World(int slots = 4)
        {
            Ids = new ItemIdAuthority();
            Catalog = GroundLootTests.Catalog(slots);
            Floor = new GroundLoot(Catalog, Ids);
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
            Assert.Equal(ItemRefusal.None, Floor.DropFromInventory(carrier, 0, new Vector3(x, y, z), 0, out var drop));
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
        Assert.Throws<ArgumentException>(() => w.Floor.DropFromInventory(stranger, 0, Vector3.Zero, 5, out _));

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
    public void Dropping_from_the_inventory_lays_the_item_at_the_players_feet_with_its_id_and_anyone_may_take_it()
    {
        var w = new World();
        var (owner, other) = (w.NewInventory(), w.NewInventory());
        Assert.True(w.Catalog.TryGet(ItemDataTests.Sword.Id, out var swordData));
        var sword = w.Ids.Issue(swordData, Rarity.Epic);
        Assert.True(owner.TryAdd(sword).Done);
        var feet = new Vector3(3, 0.25f, -2);

        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(owner, 0, feet, 40, out var drop));

        Assert.Equal(new GroundDrop(drop!.Id, sword, feet, 40), drop);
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

        Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(owner, 0, 5, Vector3.Zero, 1, out var drop));

        Assert.Equal(stack with { Count = 7 }, owner.Slots[0]);
        Assert.Equal(5, drop!.Item.Count);
        Assert.NotEqual(stack.Id, drop.Item.Id);
        Assert.Equal(ItemRefusal.EmptySlot, w.Floor.DropFromInventory(owner, 1, Vector3.Zero, 1, out var none));
        Assert.Null(none);
        Assert.Equal(ItemRefusal.BadCount, w.Floor.DropFromInventory(owner, 0, 8, Vector3.Zero, 1, out _));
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
                    Assert.True(Math.Round(sx) * Math.Round(sx) + Math.Round(sz) * Math.Round(sz) <= 30 * 30, $"{d.Place} outside the radius");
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
        // Worked out by a separate reference implementation (generator and grid scatter in Python), not copied from this code.
        var w = new World();
        var rng = new LootRng(LootRng.Derive(1, LootRng.SharedPlayerId, LootStream.GroundLoot));
        var open = w.Floor.Scatter(rng, SomeDrops(3), new Vector3(0.3f, 1.2f, -0.7f), new GroundBounds(-5, -5, 5, 5), 0);
        Assert.Equal([(0x3ECCCCCDu, 0xBE199998u), (0xBE199999u, 0x3F0CCCCDu), (0x3F266667u, 0xBF400000u)], Bits(open));

        var corner = w.Floor.Scatter(new LootRng(LootRng.Derive(7, LootRng.SharedPlayerId, LootStream.Session)), SomeDrops(4), new Vector3(9.9f, 0, 9.8f), new GroundBounds(0, 0, 10, 10), 0);
        Assert.Equal([(0x41140000u, 0x41180000u), (0x411CCCCCu, 0x41133333u), (0x410E6666u, 0x4114CCCDu), (0x411C0000u, 0x411B3333u)], Bits(corner));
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
    public void A_bad_tuning_value_goes_back_to_its_default_with_one_line(string name, float value)
    {
        var raw = name switch
        {
            nameof(GroundLootTuning.PickupRange) => new GroundLootTuning { PickupRange = value },
            nameof(GroundLootTuning.PickupHeight) => new GroundLootTuning { PickupHeight = value },
            nameof(GroundLootTuning.ScatterRadius) => new GroundLootTuning { ScatterRadius = value },
            _ => new GroundLootTuning { ScatterStep = value },
        };
        var floor = new GroundLoot(Catalog(), new ItemIdAuthority(), raw);
        Assert.Equal(new GroundLootTuning(), floor.Tuning);
        Assert.StartsWith(name, Assert.Single(floor.TuningProblems));
        new GroundLootTuning().Sanitized(out var clean);
        Assert.Empty(clean);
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
                    Assert.Equal(ItemRefusal.None, w.Floor.DropFromInventory(dropper, slot, Math.Max(1, count / 2), new Vector3(rng.Next(-30, 30) / 10f, 0, rng.Next(-30, 30) / 10f), tick, out _));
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
}
