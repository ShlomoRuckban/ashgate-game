using Ashgate.Combat.Items;
using Ashgate.Online.Loot;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Tests.Requests;
using static Ashgate.Online.Tests.Loot.LootWorld;

namespace Ashgate.Online.Tests.Loot;

/// <summary>The claim checks and the M6.2a order on the server's floor (plan assumptions 16 and 17, #266's comments).</summary>
public class PickupSettleTests
{
    [Fact]
    public void Two_presses_on_one_tick_for_one_drop_the_nearer_pose_gets_it()
    {
        var w = new LootWorld();
        var drop = w.Lay(RequestWorld.Helm, 0);

        var outcomes = w.Settle(10, Press(A, 1.5f), Press(B, 0.5f));

        Assert.Equal(PickupVerdict.Nothing, outcomes[0].Verdict);
        Assert.Equal(new PickupOutcome(outcomes[1].Press, PickupVerdict.Took, drop, 1), outcomes[1]);
        Assert.True(w.Bag(B).Holds(drop.Item.Id));
        Assert.Empty(w.Floor.Drops);
        Assert.Equal(new PickUpResultMessage(Late, PickupVerdict.Took, drop.Id, 1), outcomes[1].ToMessage());
        Assert.Equal(new PickUpResultMessage(Late, PickupVerdict.Nothing, 0, 0), outcomes[0].ToMessage());
    }

    [Fact]
    public void The_answer_echoes_the_own_tick_the_client_sent_not_the_clamped_one()
    {
        var w = new LootWorld();
        var drop = w.Lay(RequestWorld.Helm, 0);

        var outcome = Assert.Single(w.Settle(10, Press(A, 0, own: Late, sent: Late + 500)));

        Assert.Equal(new PickUpResultMessage(Late + 500, PickupVerdict.Took, drop.Id, 1), outcome.ToMessage());
    }

    [Fact]
    public void A_press_before_the_drops_landed_tick_is_refused_and_the_drop_stays()
    {
        var w = new LootWorld();
        var drop = w.Lay(RequestWorld.Helm, 0, landed: 11);

        var outcome = Assert.Single(w.Settle(10, Press(A, 0, view: 10)));

        Assert.Equal(PickupVerdict.NotLanded, outcome.Verdict);
        Assert.Equal([drop], w.Floor.Drops);
        Assert.Equal(PickupVerdict.Took, Assert.Single(w.Settle(11, Press(A, 0, view: 11, own: 11))).Verdict);
    }

    [Fact]
    public void A_press_takes_a_landed_drop_further_away_over_a_nearer_one_that_landed_after_its_view_tick()
    {
        var w = new LootWorld();
        var later = w.Lay(RequestWorld.Helm, 0, landed: 11);
        var landed = w.Lay(RequestWorld.Cap, 1.5f, landed: 3);

        var outcome = Assert.Single(w.Settle(10, Press(A, 0, view: 10)));

        Assert.Equal(PickupVerdict.Took, outcome.Verdict);
        Assert.Equal(landed, outcome.From);
        Assert.Equal([later], w.Floor.Drops);
    }

    [Fact]
    public void A_press_whose_pose_at_its_own_tick_is_beyond_range_is_refused()
    {
        var w = new LootWorld();
        w.Lay(RequestWorld.Helm, 0);
        var range = w.Floor.Tuning.PickupRange;

        Assert.Equal(PickupVerdict.OutOfRange, Assert.Single(w.Settle(10, Press(A, range + 0.01f))).Verdict);
        Assert.Single(w.Floor.Drops);
        Assert.Equal(PickupVerdict.Took, Assert.Single(w.Settle(11, Press(A, range, view: 11))).Verdict);
    }

    [Fact]
    public void A_full_bag_gets_inventory_full_and_the_drop_stays_for_the_other_player()
    {
        var w = new LootWorld(inventorySlots: 1);
        w.Give(A, RequestWorld.Cap);
        var drop = w.Lay(RequestWorld.Helm, 0);

        var outcomes = w.Settle(10, Press(A, 0), Press(B, 1));

        Assert.Equal(PickupVerdict.InventoryFull, outcomes[0].Verdict);
        Assert.Equal(PickupVerdict.Took, outcomes[1].Verdict);
        Assert.True(w.Bag(B).Holds(drop.Item.Id));
    }

    [Fact]
    public void A_thrower_cant_take_its_own_thrown_item_but_another_player_takes_it_with_its_id()
    {
        var w = new LootWorld();
        var helm = w.Give(A, RequestWorld.Helm);
        var drop = w.Throw(A, helm);

        Assert.Equal(PickupVerdict.Nothing, Assert.Single(w.Settle(10, Press(A, 0))).Verdict);
        Assert.Equal([drop], w.Floor.Drops);

        var took = Assert.Single(w.Settle(Late + 1, Press(B, 0, view: Late + 1)));
        Assert.Equal(PickupVerdict.Took, took.Verdict);
        Assert.True(w.Bag(B).Holds(helm.Id));
        Assert.True(w.Bag(A).Holds(helm.Id));
        Assert.Equal(new ThrownItem(drop.Id, A, helm.Id, ThrowStage.Taken, B), w.Thrown.Of(drop.Id));
    }

    [Fact]
    public void A_thrown_stack_is_taken_only_whole_so_a_bag_with_room_for_part_gets_inventory_full()
    {
        var w = new LootWorld(inventorySlots: 1);
        var ore = w.Give(A, RequestWorld.Ore, 10);
        var drop = w.Throw(A, ore);
        w.Give(B, RequestWorld.Ore, 15);

        Assert.Equal(PickupVerdict.InventoryFull, Assert.Single(w.Settle(10, Press(B, 0))).Verdict);
        Assert.Equal([drop], w.Floor.Drops);
        Assert.Equal(15, w.Bag(B).CountOf(RequestWorld.Ore.Id));
        Assert.Equal(ThrowStage.OnFloor, w.Thrown.Of(drop.Id)!.Stage);
    }

    [Fact]
    public void A_material_drop_goes_into_a_free_slot_past_the_pressers_reserved_thrown_stack_of_its_kind()
    {
        var w = new LootWorld();
        var ore = w.Give(A, RequestWorld.Ore, 5);
        w.Throw(A, ore, x: 5);
        var loose = w.Lay(RequestWorld.Ore, 0, count: 2);

        var outcome = Assert.Single(w.Settle(10, Press(A, 0)));

        Assert.Equal(new PickupOutcome(outcome.Press, PickupVerdict.Took, loose, 2), outcome);
        var bag = w.Bag(A);
        Assert.Contains(ore, bag.Slots);
        Assert.Contains(loose.Item, bag.Slots);
        Assert.DoesNotContain(loose, w.Floor.Drops);
    }

    [Fact]
    public void A_material_drop_with_only_the_reserved_thrown_stack_of_its_kind_to_merge_into_is_inventory_full()
    {
        var w = new LootWorld(inventorySlots: 1);
        var ore = w.Give(A, RequestWorld.Ore, 5);
        w.Throw(A, ore, x: 5);
        var loose = w.Lay(RequestWorld.Ore, 0, count: 2);

        Assert.Equal(PickupVerdict.InventoryFull, Assert.Single(w.Settle(10, Press(A, 0))).Verdict);
        Assert.Contains(ore, w.Bag(A).Slots);
        Assert.Contains(loose, w.Floor.Drops);
    }

    [Fact]
    public void A_gear_drop_still_reaches_a_presser_with_a_frozen_stack()
    {
        var w = new LootWorld();
        var ore = w.Give(A, RequestWorld.Ore, 3);
        w.Throw(A, ore, x: 5);
        var helm = w.Lay(RequestWorld.Helm, 0);

        Assert.Equal(PickupVerdict.Took, Assert.Single(w.Settle(10, Press(A, 0))).Verdict);
        Assert.True(w.Bag(A).Holds(helm.Item.Id));
    }

    [Fact]
    public void With_no_item_id_left_a_take_needing_one_is_refused_and_a_whole_take_still_goes_ahead()
    {
        var w = new LootWorld(inventorySlots: 2, ids: 3);
        w.Give(A, RequestWorld.Ore, 19);
        var part = w.Lay(RequestWorld.Ore, 0, count: 5);
        var whole = w.Lay(RequestWorld.Helm, 5);
        Assert.True(w.Session.Ids.IsExhausted);
        Assert.True(w.Bag(A).TryAdd(new ItemInstance(1, RequestWorld.Cap.Id, RequestWorld.Cap.Rarity)).Done);

        // A's one free slot is gone, so 1 of the 5 would merge and the rest needs a new slot and a new id.
        Assert.Equal(PickupVerdict.NoItemIds, Assert.Single(w.Settle(10, Press(A, 0))).Verdict);
        Assert.Equal([part, whole], w.Floor.Drops);

        Assert.Equal(PickupVerdict.Took, Assert.Single(w.Settle(11, Press(B, 5, view: 11))).Verdict);
        Assert.True(w.Bag(B).Holds(whole.Item.Id));
    }

    [Fact]
    public void A_frozen_presser_takes_nothing_and_a_missing_one_is_voided()
    {
        var w = new LootWorld();
        w.Lay(RequestWorld.Helm, 0);
        w[A].Freeze(FreezeReason.Leaving);

        var outcomes = w.Settle(10, Press(A, 0), Press(77, 0));

        Assert.Equal([PickupVerdict.PlayerFrozen, PickupVerdict.Voided], outcomes.Select(o => o.Verdict));
        Assert.Single(w.Floor.Drops);
    }

    [Fact]
    public void Thrown_items_of_another_floor_are_refused()
    {
        var w = new LootWorld();
        var other = new LootWorld();
        Assert.Throws<ArgumentException>(() => PickupSettle.Settle(w.Floor, new SettledClaims(1, []), w.Find, w.Session, other.Thrown));
    }
}
