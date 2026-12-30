using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Online.Loot;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Requests;
using Ashgate.Online.Tests.Trading;
using static Ashgate.Online.Tests.Loot.LootWorld;

namespace Ashgate.Online.Tests.Loot;

/// <summary>A thrown item's reserved, frozen slot and the order of the taker's and the thrower's saves (plan assumption 17).</summary>
public class ThrownItemsTests
{
    private const long Limit = 900;

    [Fact]
    public void A_thrown_item_stays_in_its_slot_frozen_with_a_copy_of_the_same_id_on_the_floor()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);

        var result = w.Send(A, new DropRequest(helm.Id, 1));

        Assert.Equal(RequestRefusal.None, result.Refusal);
        Assert.False(result.Changed);
        var drop = result.Dropped!;
        Assert.Equal(helm, drop.Item);
        Assert.Equal(A, drop.ThrownBy);
        Assert.Equal([drop], w.Floor.Drops);
        Assert.Equal(helm, w.Bag(A).Slots[0]);
        Assert.Equal(FreezeReason.ThrownDrop, w[A].ItemFreeze(helm.Id));
        Assert.Equal(new ThrownItem(drop.Id, A, helm.Id, ThrowStage.OnFloor, null), Assert.Single(w.Thrown.Items));
        Assert.Equal(A, w.Thrown.ThrowerOfItem(helm.Id));
    }

    [Fact]
    public void A_split_an_enhance_an_equip_or_a_second_throw_naming_the_reserved_slot_is_refused()
    {
        var w = new LootWorld();
        var ore = w.Give(A, RequestWorld.Ore, 6);
        var helm = w.Give(A, RequestWorld.Helm);
        w.Throw(A, ore);
        w.Throw(A, helm);

        foreach (PlayerRequest request in new PlayerRequest[]
                 {
                     new SplitRequest(ore.Id, 2), new EquipRequest(helm.Id), new DropRequest(ore.Id, 1), new DropRequest(helm.Id, 1),
                 })
        {
            var refused = w.Send(A, request);
            Assert.Equal(RequestRefusal.ItemFrozen, refused.Refusal);
            Assert.Equal(FreezeReason.ThrownDrop, refused.Freeze);
        }
        Assert.Equal(2, w.Floor.Drops.Count);
    }

    [Fact]
    public void Throwing_part_of_a_stack_splits_it_into_a_new_slot_that_is_reserved_while_the_rest_stays_free()
    {
        var w = new LootWorld();
        var ore = w.Give(A, RequestWorld.Ore, 6);

        var result = w.Send(A, new DropRequest(ore.Id, 2));

        Assert.Equal(RequestRefusal.None, result.Refusal);
        Assert.True(result.Changed);
        var part = w.Bag(A).Slots[1]!;
        Assert.Equal(2, part.Count);
        Assert.NotEqual(ore.Id, part.Id);
        Assert.Equal(part, result.Dropped!.Item);
        Assert.Equal(4, w.Bag(A).Slots[0]!.Count);
        Assert.Equal(FreezeReason.None, w[A].ItemFreeze(ore.Id));
        Assert.Equal(FreezeReason.ThrownDrop, w[A].ItemFreeze(part.Id));
    }

    [Fact]
    public void Throwing_part_of_a_stack_with_a_full_bag_or_no_item_id_left_is_refused_and_nothing_changes()
    {
        var full = new LootWorld(inventorySlots: 1);
        var ore = full.Give(A, RequestWorld.Ore, 6);
        Assert.Equal(RequestRefusal.InventoryFull, full.Send(A, new DropRequest(ore.Id, 2)).Refusal);

        var noIds = new LootWorld(ids: 1);
        var last = noIds.Give(A, RequestWorld.Ore, 6);
        Assert.Equal(RequestRefusal.NoItemIds, noIds.Send(A, new DropRequest(last.Id, 2)).Refusal);
        Assert.Equal(RequestRefusal.None, noIds.Send(A, new DropRequest(last.Id, 6)).Refusal);

        Assert.Empty(full.Floor.Drops);
        Assert.Equal(6, full.Bag(A).Slots[0]!.Count);
        Assert.Equal(FreezeReason.None, full[A].ItemFreeze(ore.Id));
    }

    [Fact]
    public void A_throw_at_the_cap_a_trade_blocked_character_and_a_throw_in_town_are_refused_before_anything_changes()
    {
        var w = new LootWorld(inventorySlots: 30);
        var ore = w.Give(A, RequestWorld.Ore, 20);
        for (var i = 0; i < w.Floor.Tuning.MaxThrownDropsPerPlayer; i++) w.Throw(A, w.Bag(A).Slots[0]!, 1);
        var free = w.Bag(A).Slots[0]!;
        var drops = w.Floor.Drops.Count;

        Assert.Equal(RequestRefusal.ThrowLimit, w.Send(A, new DropRequest(free.Id, 1)).Refusal);
        Assert.Equal(RequestRefusal.ThrowLimit, w.Send(A, new DropRequest(free.Id, free.Count)).Refusal);
        var helm = w.Give(B, RequestWorld.Helm);
        Assert.Equal(RequestRefusal.SavesBlocked, w.Send(B, new DropRequest(helm.Id, 1), w.Context(savesBlocked: true)).Refusal);
        Assert.Equal(RequestRefusal.DropInTown, w.Send(B, new DropRequest(helm.Id, 1), w.Context(inTown: true)).Refusal);

        Assert.Equal(drops, w.Floor.Drops.Count);
        Assert.Equal(free, w.Bag(A).Slots[0]);
        Assert.Equal(FreezeReason.None, w[B].ItemFreeze(helm.Id));
        Assert.Equal(ore.Id, free.Id);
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
        Assert.Empty(a.Player.FrozenItems);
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
    public void The_throwers_slot_is_released_only_after_the_takers_write_holding_it_was_asked_for_and_settled()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);
        w.Settle(10, Press(B, 0));
        var revision = w[A].Revision;

        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Settled)), w.Find));
        Assert.Equal([B], w.Thrown.TakersWaiting);
        w.Thrown.TakerWriteAsked(B);
        Assert.Empty(w.Thrown.TakersWaiting);
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Pending)), w.Find));
        Assert.True(w.Bag(A).Holds(helm.Id));

        var released = Assert.Single(w.Thrown.Update(Writes((B, WriteState.Settled)), w.Find));

        Assert.Equal(new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.Removed), released);
        Assert.False(w.Bag(A).Holds(helm.Id));
        Assert.True(w.Bag(B).Holds(helm.Id));
        Assert.Equal(FreezeReason.None, w[A].ItemFreeze(helm.Id));
        Assert.Equal(revision + 1, w[A].Revision);
        Assert.Empty(w.Thrown.Items);
    }

    [Fact]
    public void A_taker_whose_writes_stopped_keeps_the_throwers_slot_reserved()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        w.Throw(A, helm);
        w.Settle(10, Press(B, 0));
        w.Thrown.TakerWriteAsked(B);

        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Stopped)), w.Find));
        Assert.Equal(FreezeReason.ThrownDrop, w[A].ItemFreeze(helm.Id));
    }

    [Fact]
    public void A_leaving_thrower_gets_an_untaken_item_back_in_its_slot_in_the_same_step()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);

        var leave = w.Thrown.BeginLeave(A, 50, w.Find);

        Assert.Equal([new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.Returned)], leave.Returned);
        Assert.Empty(leave.TakersToFlush);
        Assert.Empty(w.Floor.Drops);
        Assert.Equal(helm, w.Bag(A).Slots[0]);
        Assert.Equal(FreezeReason.None, w[A].ItemFreeze(helm.Id));
        Assert.True(w.Thrown.Leave(A, 50, Limit, Writes(), w.Find, out var rest));
        Assert.Empty(rest);
        Assert.False(w.Thrown.IsLeaving(A));
    }

    [Fact]
    public void A_leaving_thrower_waits_for_the_flushed_takers_write_then_is_saved_without_the_item()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);
        w.Settle(10, Press(B, 0));

        var leave = w.Thrown.BeginLeave(A, 50, w.Find);
        Assert.Equal([B], leave.TakersToFlush);
        // A queue settled from an older write doesn't count: the write holding the item hasn't been asked for.
        Assert.False(w.Thrown.Leave(A, 51, Limit, Writes((B, WriteState.Settled)), w.Find, out var none));
        Assert.Empty(none);
        Assert.Equal(RequestRefusal.PlayerFrozen, w.Thrown.Throw(w[A], 0, 1, Vector3.Zero, Room, 51, out _));
        w.Thrown.TakerWriteAsked(B);
        Assert.False(w.Thrown.Leave(A, 52, Limit, Writes((B, WriteState.Pending)), w.Find, out _));
        Assert.Empty(w.Thrown.Update(Writes((B, WriteState.Settled)), w.Find));
        Assert.True(w.Bag(A).Holds(helm.Id));

        Assert.True(w.Thrown.Leave(A, 53, Limit, Writes((B, WriteState.Settled)), w.Find, out var released));

        Assert.Equal([new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.Removed)], released);
        Assert.False(w.Bag(A).Holds(helm.Id));
        Assert.True(w.Bag(B).Holds(helm.Id));
    }

    [Fact]
    public void A_leaving_thrower_keeps_the_item_when_the_takers_writes_stopped_or_the_settle_limit_passed()
    {
        foreach (var stopped in new[] { true, false })
        {
            var w = new LootWorld();
            var helm = w.Give(A, RequestWorld.Helm);
            var drop = w.Throw(A, helm);
            w.Settle(10, Press(B, 0));
            w.Thrown.BeginLeave(A, 50, w.Find);
            w.Thrown.TakerWriteAsked(B);
            var writes = Writes((B, stopped ? WriteState.Stopped : WriteState.Pending));
            if (!stopped) Assert.False(w.Thrown.Leave(A, 50 + Limit - 1, Limit, writes, w.Find, out _));

            Assert.True(w.Thrown.Leave(A, stopped ? 51 : 50 + Limit, Limit, writes, w.Find, out var released));

            Assert.Equal([new ThrowRelease(A, helm.Id, drop.Id, ReleaseKind.KeptBoth)], released);
            Assert.True(w.Bag(A).Holds(helm.Id));
            Assert.True(w.Bag(B).Holds(helm.Id));
            Assert.Equal(FreezeReason.None, w[A].ItemFreeze(helm.Id));
        }
    }

    [Fact]
    public void Leave_before_begin_leave_is_a_programming_error_and_taken_needs_a_thrown_item_on_the_floor()
    {
        var w = new LootWorld();
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Leave(A, 1, Limit, Writes(), w.Find, out _));
        var plain = w.Lay(RequestWorld.Helm, 0);
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Taken(plain.Id, B));
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);
        Assert.Throws<InvalidOperationException>(() => w.Thrown.Taken(drop.Id, A));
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
}
