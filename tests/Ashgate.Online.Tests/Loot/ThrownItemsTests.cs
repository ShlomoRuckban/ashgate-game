using System.Numerics;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Online.Loot;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Requests;
using Ashgate.Online.Tests.Trading;
using Ashgate.Online.Trading;
using static Ashgate.Online.Tests.Loot.LootWorld;

namespace Ashgate.Online.Tests.Loot;

/// <summary>
/// Thrown items leave the bag grid (SR, 2027-01-02, #411): the slot is free at once, an untaken item is deleted when its
/// thrower leaves, and a taken one stays in the thrower's writes until the taker's write holding it settled.
/// </summary>
public class ThrownItemsTests
{
    private const long Limit = 900;

    [Fact]
    public void A_thrown_item_leaves_the_bag_at_once_and_lies_on_the_floor_with_its_id()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);

        var result = w.Send(A, new DropRequest(helm.Id, 1));

        Assert.Equal(RequestRefusal.None, result.Refusal);
        Assert.True(result.Changed);
        var drop = result.Dropped!;
        Assert.Equal(helm, drop.Item);
        Assert.Equal(A, drop.ThrownBy);
        Assert.Equal([drop], w.Floor.Drops);
        Assert.False(w.Bag(A).Holds(helm.Id));
        Assert.Null(w.Bag(A).Slots[0]);
        Assert.Empty(w[A].FrozenItems);
        Assert.Equal(new ThrownItem(drop.Id, A, helm.Id, ThrowStage.OnFloor, null), Assert.Single(w.Thrown.Items));
        Assert.Empty(w.Thrown.HeldFor(A));
    }

    [Fact]
    public void A_player_with_a_full_bag_throws_an_item_and_can_then_pick_up_another_one()
    {
        var w = new LootWorld(inventorySlots: 1);
        var helm = w.Give(A, RequestWorld.Helm);
        Assert.Equal(0, w.Bag(A).FreeSlots);
        w.Throw(A, helm, x: 5);
        var cap = w.Lay(RequestWorld.Cap, 0);

        var outcome = Assert.Single(w.Settle(10, Press(A, 0)));

        Assert.Equal(PickupVerdict.Took, outcome.Verdict);
        Assert.Equal(cap.Item, w.Bag(A).Slots[0]);
    }

    [Fact]
    public void Throwing_part_of_a_stack_needs_no_free_slot_and_gives_the_thrown_part_a_new_id()
    {
        var w = new LootWorld(inventorySlots: 1);
        var ore = w.Give(A, RequestWorld.Ore, 6);

        var drop = w.Throw(A, ore, 2);

        Assert.Equal(2, drop.Item.Count);
        Assert.NotEqual(ore.Id, drop.Item.Id);
        Assert.Equal(ore with { Count = 4 }, w.Bag(A).Slots[0]);
        Assert.Empty(w[A].FrozenItems);
    }

    [Fact]
    public void Throwing_part_of_a_stack_with_no_item_id_left_is_refused_and_a_whole_stack_still_goes()
    {
        var w = new LootWorld(ids: 1);
        var last = w.Give(A, RequestWorld.Ore, 6);

        Assert.Equal(RequestRefusal.NoItemIds, w.Send(A, new DropRequest(last.Id, 2)).Refusal);
        Assert.Empty(w.Floor.Drops);
        Assert.Equal(last, w.Bag(A).Slots[0]);

        Assert.Equal(RequestRefusal.None, w.Send(A, new DropRequest(last.Id, 6)).Refusal);
        Assert.Equal(last, Assert.Single(w.Floor.Drops).Item);
    }

    [Fact]
    public void A_throw_at_the_cap_a_trade_blocked_character_and_a_throw_in_town_are_refused_before_anything_changes()
    {
        var w = new LootWorld(inventorySlots: 30);
        var ore = w.Give(A, RequestWorld.Ore, 20);
        for (var i = 0; i < w.Floor.Tuning.MaxThrownDropsPerPlayer; i++) w.Throw(A, w.Bag(A).Slots[0]!, 1);
        var left = w.Bag(A).Slots[0]!;
        var drops = w.Floor.Drops.Count;

        Assert.Equal(RequestRefusal.ThrowLimit, w.Send(A, new DropRequest(left.Id, 1)).Refusal);
        Assert.Equal(RequestRefusal.ThrowLimit, w.Send(A, new DropRequest(left.Id, left.Count)).Refusal);
        var helm = w.Give(B, RequestWorld.Helm);
        Assert.Equal(RequestRefusal.SavesBlocked, w.Send(B, new DropRequest(helm.Id, 1), w.Context(savesBlocked: true)).Refusal);
        Assert.Equal(RequestRefusal.DropInTown, w.Send(B, new DropRequest(helm.Id, 1), w.Context(inTown: true)).Refusal);

        Assert.Equal(drops, w.Floor.Drops.Count);
        Assert.Equal(left, w.Bag(A).Slots[0]);
        Assert.Equal(ore.Id, left.Id);
        Assert.True(w.Bag(B).Holds(helm.Id));
    }

    [Fact]
    public void A_throw_by_a_character_whose_saves_stopped_is_refused_before_anything_changes()
    {
        var w = new TradeWorld();
        var a = w.Add(A, "Thrower", TradeWorld.Item(10, TradeWorld.Sword));
        w.Settle();
        Assert.True(w.Saves.CanGiveAway(a.CharacterId), "setup: a settled character can give items away");
        // Another writer: A's next write meets a 409 and its saves stop for good.
        w.Memory.ForeignWrite(a.CharacterId);
        a.Player.Items.Inventory.TryMove(0, 3);
        w.Saves.Save(a.CharacterId);
        w.Run(5);
        Assert.NotNull(w.Saves.StopReason(a.CharacterId));
        var floor = new GroundLoot(w.Session.Catalog, w.Session.Ids);
        var thrown = new ThrownItems(floor);
        var context = new RequestContext(w.Tick)
        {
            InDungeon = true, RunActive = true, Thrown = thrown, SavesBlocked = !w.Saves.CanGiveAway(a.CharacterId),
            Drop = new DropSpot(floor, Vector3.Zero, Room),
        };

        var result = new RequestHandler().Handle(a.Player, new DropRequest(10, 1), context);

        Assert.Equal(RequestRefusal.SavesBlocked, result.Refusal);
        Assert.Empty(floor.Drops);
        Assert.Empty(thrown.Items);
        Assert.True(a.Player.Items.Inventory.Holds(10));
    }

    [Fact]
    public void Without_thrown_items_a_dungeon_drop_is_still_refused_and_the_old_path_still_takes_the_item_out_offline()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        Assert.Equal(RequestRefusal.DropInDungeon, w.Send(A, new DropRequest(helm.Id, 1), w.Context(thrown: false)).Refusal);

        var offline = new RequestContext(1) { Drop = new DropSpot(w.Floor, Vector3.Zero, Room) };
        Assert.Equal(RequestRefusal.None, w.Send(A, new DropRequest(helm.Id, 1), offline).Refusal);
        Assert.False(w.Bag(A).Holds(helm.Id));
        Assert.Empty(w.Thrown.Items);
    }

    [Fact]
    public void The_thrower_picking_its_own_item_back_up_gets_it_with_its_id_and_nothing_is_tracked()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        w.Throw(A, helm);

        Assert.Equal(PickupVerdict.Took, Assert.Single(w.Settle(10, Press(A, 0))).Verdict);

        Assert.Equal(helm, w.Bag(A).Slots[0]);
        Assert.Empty(w.Floor.Drops);
        Assert.Empty(w.Thrown.Items);
        Assert.Empty(w.Thrown.HeldFor(A));
    }

    [Fact]
    public void A_taken_item_is_held_for_the_thrower_until_the_takers_write_holding_it_was_asked_for_and_settled()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);
        w.Settle(10, Press(B, 0));
        var revision = w[A].Revision;
        Assert.Equal([helm], w.Thrown.HeldFor(A));

        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Settled))));
        Assert.Equal([B], w.Thrown.TakersWaiting);
        w.Thrown.TakerWriteAsked(B);
        Assert.Empty(w.Thrown.TakersWaiting);
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Pending))));
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Stopped))));
        Assert.Equal([helm], w.Thrown.HeldFor(A));

        var released = Assert.Single(w.Thrown.Update(Writes((B, WriteState.Settled))));

        Assert.Equal(new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.Removed), released);
        Assert.Empty(w.Thrown.HeldFor(A));
        Assert.False(w.Bag(A).Holds(helm.Id));
        Assert.True(w.Bag(B).Holds(helm.Id));
        Assert.Equal(revision, w[A].Revision);
        Assert.Empty(w.Thrown.Items);
    }

    [Fact]
    public void A_leaving_thrower_has_its_untaken_item_deleted_with_the_floor_drop_in_the_same_step()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);

        var leave = w.Thrown.BeginLeave(A, 50);

        Assert.Equal([new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.Deleted)], leave.Deleted);
        Assert.Empty(leave.TakersToFlush);
        Assert.Empty(w.Floor.Drops);
        Assert.False(w.Bag(A).Holds(helm.Id));
        Assert.Empty(w.Thrown.HeldFor(A));
        Assert.Equal(RequestRefusal.PlayerFrozen, w.Send(A, new DropRequest(w.Give(A, RequestWorld.Cap).Id, 1)).Refusal);
        Assert.True(w.Thrown.Leave(A, 50, Limit, Writes(), out var rest));
        Assert.Empty(rest);
        w.Thrown.Forget(A);
        Assert.False(w.Thrown.IsLeaving(A));
        Assert.Empty(w.Thrown.Items);
    }

    [Fact]
    public void A_leaving_thrower_waits_for_the_flushed_takers_write_then_stops_holding_the_item()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);
        w.Settle(10, Press(B, 0));

        var leave = w.Thrown.BeginLeave(A, 50);
        Assert.Equal([B], leave.TakersToFlush);
        Assert.Empty(leave.Deleted);
        // A queue settled from an older write doesn't count: the write holding the item hasn't been asked for.
        Assert.False(w.Thrown.Leave(A, 51, Limit, Writes((B, WriteState.Settled)), out var none));
        Assert.Empty(none);
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Forget(A));
        w.Thrown.TakerWriteAsked(B);
        Assert.False(w.Thrown.Leave(A, 52, Limit, Writes((B, WriteState.Pending)), out _));
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Settled))));
        Assert.Equal([helm], w.Thrown.HeldFor(A));

        Assert.True(w.Thrown.Leave(A, 53, Limit, Writes((B, WriteState.Settled)), out var released));

        Assert.Equal([new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.Removed)], released);
        Assert.Empty(w.Thrown.HeldFor(A));
        Assert.True(w.Bag(B).Holds(helm.Id));
    }

    [Fact]
    public void A_leaving_thrower_keeps_holding_the_item_when_the_takers_writes_stopped_or_the_settle_limit_passed()
    {
        foreach (var stopped in new[] { true, false })
        {
            var w = new LootWorld();
            var helm = w.Give(A, RequestWorld.Helm);
            var drop = w.Throw(A, helm);
            w.Settle(10, Press(B, 0));
            w.Thrown.BeginLeave(A, 50);
            w.Thrown.TakerWriteAsked(B);
            var writes = Writes((B, stopped ? WriteState.Stopped : WriteState.Pending));
            if (!stopped) Assert.False(w.Thrown.Leave(A, 50 + Limit - 1, Limit, writes, out _));

            Assert.True(w.Thrown.Leave(A, stopped ? 51 : 50 + Limit, Limit, writes, out var released));

            Assert.Equal([new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.KeptBoth)], released);
            Assert.Equal([helm], w.Thrown.HeldFor(A));
            Assert.Equal(ThrowStage.Kept, Assert.Single(w.Thrown.Items).Stage);
            Assert.True(w.Bag(B).Holds(helm.Id));
            w.Thrown.Forget(A);
            Assert.Empty(w.Thrown.HeldFor(A));
        }
    }

    [Fact]
    public void Held_items_go_into_the_lowest_free_stored_slots_and_an_id_the_write_holds_already_is_skipped()
    {
        var w = new LootWorld(inventorySlots: 2);
        var helm = w.Give(A, RequestWorld.Helm);
        var cap = w.Give(A, RequestWorld.Cap);
        w.Throw(A, helm, x: 0);
        w.Throw(A, cap, x: 0);
        w.Settle(10, Press(B, 0));
        w.Settle(Late + 1, Press(C, 0, view: Late + 1));
        var ore = w.Give(A, RequestWorld.Ore, 3);
        Assert.Equal(2, w.Thrown.HeldFor(A).Count);

        var stored = w.Thrown.AddHeld(A, w.Session.Save(A));

        // Slot 0 holds the ore; slot 1 is the bag's last free one, and the other held item goes past the bag.
        Assert.Equal([(0, ore.Id), (1, helm.Id), (2, cap.Id)], stored.Inventory.Select(s => (s.Slot, s.Item.Id)));
        Assert.Null(stored.ShapeProblem());
        var withHelm = w.Session.Save(A) with { Inventory = [new StoredSlot(0, ore), new StoredSlot(5, helm)] };
        Assert.Equal([(0, ore.Id), (1, cap.Id), (5, helm.Id)], w.Thrown.AddHeld(A, withHelm).Inventory.Select(s => (s.Slot, s.Item.Id)));
        Assert.Same(withHelm, w.Thrown.AddHeld(B, withHelm));
    }

    [Fact]
    public void Leave_before_begin_leave_is_a_programming_error_and_taken_needs_a_whole_thrown_item_on_the_floor()
    {
        var w = new LootWorld();
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Leave(A, 1, Limit, Writes(), out _));
        var plain = w.Lay(RequestWorld.Helm, 0);
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Taken(plain.Id, B));
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Taken(drop.Id, B));
    }

    [Fact]
    public void The_save_queue_reads_as_pending_settled_or_stopped_and_a_character_let_go_as_settled()
    {
        var saves = new CharacterSaves(new MemoryCharacterStore());
        Assert.Equal(WriteState.Settled, ThrownItems.WriteStateOf(saves, Guid.NewGuid()));
        Assert.False(saves.IsTradeBlocked(Guid.NewGuid()));
        Assert.False(saves.CanGiveAway(Guid.NewGuid()));
    }

    [Fact]
    public void The_thrower_is_named_for_a_save_at_once_after_a_throw_a_take_and_its_takers_writes_stopping()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var cap = w.Give(A, RequestWorld.Cap);
        w.Throw(A, helm);
        Assert.Equal([A], w.Thrown.ThrowersWaiting);
        w.Thrown.ThrowerWriteAsked(A);
        Assert.Empty(w.Thrown.ThrowersWaiting);

        w.Settle(10, Press(B, 0));
        Assert.Equal([A], w.Thrown.ThrowersWaiting);
        w.Thrown.ThrowerWriteAsked(A);
        w.Thrown.TakerWriteAsked(B);
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Pending))));
        Assert.Empty(w.Thrown.ThrowersWaiting);

        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Stopped))));
        Assert.Equal([A], w.Thrown.ThrowersWaiting);
        w.Thrown.ThrowerWriteAsked(A);
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Stopped))));
        Assert.Empty(w.Thrown.ThrowersWaiting);

        // The thrower's own pick-up: its stored record lacks the item since the throw.
        w.Throw(A, cap);
        w.Thrown.ThrowerWriteAsked(A);
        w.Settle(Late + 1, Press(A, 0, view: Late + 1));
        Assert.Equal([A], w.Thrown.ThrowersWaiting);
    }

    [Fact]
    public void The_thrower_is_named_for_a_save_once_the_takers_write_holding_its_item_settled()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        w.Throw(A, helm);
        w.Settle(10, Press(B, 0));
        w.Thrown.ThrowerWriteAsked(A);
        w.Thrown.TakerWriteAsked(B);
        Assert.Empty(w.Thrown.ThrowersWaiting);

        Assert.Equal(ReleaseKind.Removed, Assert.Single(w.Thrown.Update(Writes((B, WriteState.Settled)))).Kind);

        Assert.Equal([A], w.Thrown.ThrowersWaiting);
    }

    [Fact]
    public void Held_items_past_the_last_stored_slot_are_left_out_with_one_log_line()
    {
        var lines = new List<string>();
        var w = new LootWorld();
        var thrown = new ThrownItems(w.Floor, lines.Add);
        var helm = w.Give(A, RequestWorld.Helm);
        Assert.Equal(RequestRefusal.None, thrown.Throw(w[A], 0, 1, Vector3.Zero, Room, 1, out var drop));
        Assert.Equal(PickupVerdict.Took, Assert.Single(PickupSettle.Settle(w.Floor, new SettledClaims(10, [Press(B, 0)]), w.Find, w.Session, thrown)).Verdict);
        Assert.Equal(ThrowStage.Taken, thrown.Of(drop!.Id)!.Stage);
        var full = w.Session.Save(A) with
        {
            Inventory = [.. Enumerable.Range(0, BackendLimits.InventorySlots).Select(i => new StoredSlot(i, new ItemInstance(10_000 + i, RequestWorld.Ore.Id, RequestWorld.Ore.Rarity)))],
        };

        var stored = thrown.AddHeld(A, full);

        Assert.DoesNotContain(stored.Inventory, s => s.Item.Id == helm.Id);
        Assert.Contains($"item {helm.Id}", Assert.Single(lines));
    }

    /// <summary>
    /// A dungeon floor over <see cref="TradeWorld"/>'s saves and in-memory store, with the thrower's writes carrying held items.
    /// <see cref="Pump"/> saves whoever <see cref="ThrownItems"/> names, as the dungeon will (M8.6h2), so no test saves by hand
    /// outside a leave.
    /// </summary>
    private sealed class StoredFloor
    {
        public StoredFloor()
        {
            World = new TradeWorld();
            Thrower = World.Add(A, "Thrower", TradeWorld.Item(10, TradeWorld.Sword));
            Taker = World.Add(B, "Taker");
            World.Settle();
            Floor = new GroundLoot(World.Session.Catalog, World.Session.Ids) { Arriving = (player, item) => World.Session.Arriving(player, item) };
            Thrown = new ThrownItems(Floor);
            World.Saves.AddToItemWrites = Thrown.AddHeld;
        }

        public TradeWorld World { get; }
        public Trader Thrower { get; }
        public Trader Taker { get; }
        public GroundLoot Floor { get; }
        public ThrownItems Thrown { get; }

        public ServerPlayer? Find(long id) => id == A ? Thrower.Player : id == B ? Taker.Player : null;

        private Trader Of(long id) => id == A ? Thrower : Taker;

        public WriteState Write(long id) => ThrownItems.WriteStateOf(World.Saves, Of(id).CharacterId);

        public void Throw() => Assert.Equal(RequestRefusal.None, Thrown.Throw(Thrower.Player, 0, 1, Vector3.Zero, Room, World.Tick, out _));

        public void Take() =>
            Assert.Equal(PickupVerdict.Took, Assert.Single(PickupSettle.Settle(Floor, new SettledClaims(10, [Press(B, 0)]), Find, World.Session, Thrown)).Verdict);

        /// <summary>One dungeon tick: the saves the thrown items name go out, the store answers, then <see cref="ThrownItems.Update"/>.</summary>
        public void Pump(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                foreach (var taker in Thrown.TakersWaiting)
                {
                    World.Saves.Save(Of(taker).CharacterId);
                    Thrown.TakerWriteAsked(taker);
                }
                foreach (var thrower in Thrown.ThrowersWaiting)
                {
                    World.Saves.Save(Of(thrower).CharacterId);
                    Thrown.ThrowerWriteAsked(thrower);
                }
                World.Run();
                Thrown.Update(Write);
            }
        }

        public bool InThrowers => World.StoredIds(Thrower).Contains(10);
        public bool InTakers => World.StoredIds(Taker).Contains(10);
    }

    [Fact]
    public void An_untaken_thrown_item_is_in_no_record_after_its_thrower_leaves_and_its_floor_drop_is_gone()
    {
        var f = new StoredFloor();
        Assert.True(f.InThrowers, "setup: the thrower's stored record holds the sword");
        f.Throw();
        f.Pump(5);
        // What a dungeon crash now leaves behind: the stored thrower doesn't hold the item on the floor.
        Assert.False(f.InThrowers);

        var leave = f.Thrown.BeginLeave(A, f.World.Tick);
        Assert.True(f.Thrown.Leave(A, f.World.Tick, Limit, f.Write, out _));
        Assert.True(f.World.Saves.Save(f.Thrower.CharacterId));
        f.Pump(5);
        f.Thrown.Forget(A);

        Assert.Equal(ReleaseKind.Deleted, Assert.Single(leave.Deleted).Kind);
        Assert.Empty(f.Floor.Drops);
        Assert.False(f.InThrowers);
        Assert.False(f.InTakers);
        Assert.False(f.Thrower.Player.Items.Inventory.Holds(10));
    }

    [Fact]
    public void A_thrown_item_another_player_took_is_never_missing_from_both_records()
    {
        var f = new StoredFloor();
        f.Throw();
        f.Pump(5);
        Assert.False(f.InThrowers);

        f.Take();
        // From the first tick's writes on (the window before them is the open question on #52), some record holds it.
        for (var i = 0; i < 10; i++)
        {
            f.Pump();
            Assert.True(f.InThrowers || f.InTakers, $"tick {i}: the item is in no record");
        }

        Assert.Empty(f.Thrown.Items);
        Assert.False(f.InThrowers);
        Assert.True(f.InTakers);
    }

    [Fact]
    public void A_thrown_item_is_in_the_throwers_record_while_the_takers_write_waits_to_be_resent()
    {
        var f = new StoredFloor();
        f.Throw();
        f.Pump(5);
        Assert.False(f.InThrowers);
        // The taker's next item write gets no answer, so it waits the resend delay (60 ticks) and goes again.
        f.World.Memory.Inject(f.Taker.CharacterId, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Unreachable));

        f.Take();
        f.Pump(5);

        Assert.Equal(WriteState.Pending, f.Write(B));
        Assert.False(f.InTakers);
        Assert.True(f.InThrowers);

        f.Pump(120);
        Assert.Empty(f.Thrown.Items);
        Assert.True(f.InTakers);
        Assert.False(f.InThrowers);
    }

    [Fact]
    public void A_thrown_item_another_player_took_is_kept_in_the_throwers_record_when_the_takers_saves_stop()
    {
        var f = new StoredFloor();
        f.Throw();
        f.Pump(5);
        Assert.False(f.InThrowers);
        // Another writer: the taker's next write meets a 409 and its saves stop for good.
        f.World.Memory.ForeignWrite(f.Taker.CharacterId);

        f.Take();
        f.Pump(5);

        Assert.Equal(WriteState.Stopped, f.Write(B));
        Assert.False(f.InTakers);
        Assert.True(f.InThrowers);

        f.Thrown.BeginLeave(A, f.World.Tick);
        Assert.True(f.Thrown.Leave(A, f.World.Tick, Limit, f.Write, out var released));
        Assert.Equal(ReleaseKind.KeptBoth, Assert.Single(released).Kind);
        Assert.True(f.World.Saves.Save(f.Thrower.CharacterId));
        f.Pump(5);
        f.Thrown.Forget(A);

        Assert.True(f.InThrowers);
        Assert.False(f.InTakers);
    }
}
