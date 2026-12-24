using System.Numerics;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Trading;
using static Ashgate.Online.Tests.Trading.TradeWorld;

namespace Ashgate.Online.Tests.Trading;

/// <summary>The trade rules: requests, offers, locks, the swap in one step, the freeze, cancels and the two-phase save.</summary>
public class TradeRulesTests
{
    private static (TradeWorld W, Trader A, Trader B) Pair(ItemState[]? a = null, ItemState[]? b = null, TradeLimits? limits = null)
    {
        var w = new TradeWorld(limits);
        var ta = w.Add(1, "Anna", a ?? [Item(10, Ore, 5), Item(11, Sword)]);
        var tb = w.Add(2, "Bram", b ?? [Item(20, Sword), Item(21, Ore, 3)]);
        w.Settle();
        return (w, ta, tb);
    }

    private static int WriteCount(TradeWorld w) => w.Memory.Log.Count(e => e.Call is StoreCall.SetProgress or StoreCall.SetSkills or StoreCall.SetItems);

    [Fact]
    public void A_swap_of_a_stack_and_a_gear_item_lands_in_one_step_with_the_ids_kept()
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);

        var done = w.Complete(a, b);

        Assert.Equal(TradeRefusal.None, done.Refusal);
        Assert.Equal(TradeEnd.Completed, done.Ended!.Reason);
        Assert.Equal([20L], done.Swap!.ReceivedByA.Select(i => i.Id));
        Assert.Equal([10L], done.Swap.ReceivedByB.Select(i => i.Id));
        Assert.Equal([11L, 20L], Bag(a).Select(i => i.Id).Order());
        // The ore arrives whole beside B's own ore stack: no merge, so it keeps its id and count.
        Assert.Contains(Bag(b), i => i is { Id: 10, Count: 5 });
        Assert.Contains(Bag(b), i => i is { Id: 21, Count: 3 });
        Assert.DoesNotContain(Bag(b), i => i.Id == 20);
        Assert.Null(w.Rules.TradeOf(1));
        Assert.Empty(a.Player.FrozenItems);
        Assert.Empty(b.Player.FrozenItems);
        Assert.Equal(1, a.Player.Revision);
        Assert.Equal(1, b.Player.Revision);

        w.Run(20);
        Assert.Empty(w.Alerts);
        Assert.Equal([11L, 20L], w.StoredIds(a).Order());
        Assert.Equal([10L, 21L], w.StoredIds(b).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_swap_that_wouldnt_fit_a_bag_is_refused_and_nothing_moves(bool aIsFull)
    {
        // The full side gives one item and would receive two.
        ItemState[] full = [Item(10, Sword), Item(11, Sword), Item(12, Sword), Item(13, Sword), Item(14, Sword), Item(15, Sword)];
        ItemState[] other = [Item(20, Sword), Item(21, Sword)];
        var (w, a, b) = aIsFull ? Pair(full, other) : Pair(other.Select(i => i with { Id = i.Id - 10 }).ToArray(), full.Select(i => i with { Id = i.Id + 10 }).ToArray());
        var fullSide = aIsFull ? a : b;
        var otherSide = aIsFull ? b : a;
        var before = (State(a), State(b));
        var writes = WriteCount(w);
        var trade = w.Open(a, b);
        w.Offer(fullSide, Bag(fullSide)[0].Id);
        w.Offer(otherSide, Bag(otherSide)[0].Id);
        w.Offer(otherSide, Bag(otherSide)[1].Id);

        var refused = w.Complete(a, b);

        // B confirms second, so A's full bag is the partner's.
        Assert.Equal(aIsFull ? TradeRefusal.PartnerBagFull : TradeRefusal.OwnBagFull, refused.Refusal);
        Assert.Null(refused.Ended);
        Assert.Same(trade, w.Rules.TradeOf(1));
        Assert.False(trade.A.Locked || trade.B.Locked || trade.A.Confirmed || trade.B.Confirmed);
        Assert.Equal(before, (State(a), State(b)));
        w.Run(20);
        Assert.Equal(writes, WriteCount(w));
    }

    [Fact]
    public void A_bag_with_room_only_once_its_own_offer_is_gone_takes_the_swap()
    {
        ItemState[] full = [Item(10, Sword), Item(11, Sword), Item(12, Sword), Item(13, Sword), Item(14, Sword), Item(15, Sword)];
        var (w, a, b) = Pair(full, [Item(20, Sword)]);
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);

        Assert.Equal(TradeRefusal.None, w.Complete(a, b).Refusal);

        Assert.Contains(Bag(a), i => i.Id == 20);
        Assert.Equal(TradeWorld.BagSlots, Bag(a).Count);
        w.Run(20);
        Assert.Empty(w.Alerts);
    }

    [Fact]
    public void A_change_after_both_locked_unlocks_both()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        w.LockBoth(a, b);
        Assert.Equal(TradeRefusal.None, w.Confirm(a).Refusal);
        Assert.True(trade.A.Confirmed);

        w.Offer(b, 20);

        Assert.False(trade.A.Locked || trade.B.Locked || trade.A.Confirmed);
        Assert.Equal(TradeRefusal.NotLocked, w.Confirm(b).Refusal);
        w.LockBoth(a, b);
        Assert.Equal(TradeRefusal.None, w.Rules.Withdraw(1, 10, w.Context()).Refusal);
        Assert.False(trade.A.Locked || trade.B.Locked);
        Assert.Equal(FreezeReason.None, a.Player.ItemFreeze(10));
    }

    [Fact]
    public void Worn_gear_a_placed_rune_and_unusable_items_cant_be_offered()
    {
        var w = new TradeWorld();
        var a = w.Add(1, "Anna",
            [
                new InventorySlotState(0, Item(10, Sword)),
                new InventorySlotState(1, Item(11, Rune)),
                new InventorySlotState(2, new ItemState(12, "gear.gone", Ashgate.BackendClient.Rarity.Rare, 0, 1)),
                new InventorySlotState(TradeWorld.BagSlots + 3, Item(13, Sword)),
            ]);
        var b = w.Add(2, "Bram", Item(20, Sword));
        w.Settle();
        Assert.Equal(ItemRefusal.None, a.Player.Items.Equipment.TryEquip(0));
        Assert.Equal(ItemRefusal.None, a.Player.Items.RuneBoard.TryPlace(1, false, out _));
        w.Open(a, b);

        Assert.Equal(TradeRefusal.NotInBag, w.Rules.Offer(1, 10, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.NotInBag, w.Rules.Offer(1, 11, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.Unusable, w.Rules.Offer(1, 12, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.Unusable, w.Rules.Offer(1, 13, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.ItemNotHeld, w.Rules.Offer(1, 20, w.Context()).Refusal);
        Assert.Empty(w.Rules.TradeOf(1)!.A.Offer);
        Assert.Empty(a.Player.FrozenItems);
    }

    [Fact]
    public void An_item_offered_twice_frozen_for_something_else_or_past_the_offer_cap_is_refused()
    {
        var (w, a, b) = Pair(limits: new TradeLimits { MaxOfferItems = 1 });
        w.Open(a, b);
        a.Player.FreezeItem(11, FreezeReason.ThrownDrop);

        Assert.Equal(TradeRefusal.ItemFrozen, w.Rules.Offer(1, 11, w.Context()).Refusal);
        w.Offer(a, 10);
        Assert.Equal(TradeRefusal.AlreadyOffered, w.Rules.Offer(1, 10, w.Context()).Refusal);
        a.Player.ThawItem(11, FreezeReason.ThrownDrop);
        Assert.Equal(TradeRefusal.OfferFull, w.Rules.Offer(1, 11, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.NotOffered, w.Rules.Withdraw(1, 11, w.Context()).Refusal);
    }

    [Fact]
    public void While_offered_an_enhance_split_equip_or_drop_of_the_item_is_refused()
    {
        var (w, a, b) = Pair();
        var handler = new RequestHandler();
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(a, 11);
        var before = State(a);
        var tick = 5000L;
        RequestResult Send(PlayerRequest r) => handler.Handle(a.Player, r, new RequestContext(tick += 60) { InTown = true });

        foreach (var request in new PlayerRequest[] { new EnhanceRequest(11), new SplitRequest(10, 2), new EquipRequest(11), new DropRequest(10, 1) })
        {
            var result = Send(request);
            Assert.Equal(RequestRefusal.ItemFrozen, result.Refusal);
            Assert.Equal(FreezeReason.Trade, result.Freeze);
        }
        // An enhance of another item would use up the offered ore stack.
        Assert.Equal(ItemRefusal.None, a.Player.Items.Inventory.TryAdd(w.Session.Ids.Issue(Sword, Ashgate.Combat.Items.Rarity.Rare)).Refusal);
        var other = Bag(a).Single(i => i.Id >= TradeWorld.StartId).Id;
        Assert.Equal(RequestRefusal.ItemFrozen, Send(new EnhanceRequest(other)).Refusal);

        w.Rules.Cancel(1);
        Assert.Equal(RequestRefusal.None, Send(new SplitRequest(10, 2)).Refusal);
        Assert.NotEqual(before, State(a));
    }

    public static TheoryData<string> Bypasses() => ["split", "move", "enhance level"];

    [Theory]
    [MemberData(nameof(Bypasses))]
    public void An_offered_item_changed_anyway_fails_confirm_and_nothing_moves(string bypass)
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(a, 11);
        w.Offer(b, 20);
        var bag = a.Player.Items.Inventory;
        // Straight on the inventory, past the request freeze.
        switch (bypass)
        {
            case "split":
                Assert.Equal(ItemRefusal.None, bag.TrySplit(0, 2, out _));
                break;
            case "move":
                Assert.Equal(ItemRefusal.None, bag.TryMove(0, 4));
                break;
            default:
                Assert.Equal(ItemRefusal.None, bag.TryTake(1, out var sword));
                Assert.True(bag.TryAdd(sword! with { Level = 1 }).Done);
                break;
        }
        var before = (State(a), State(b));
        var writes = WriteCount(w);

        var refused = w.Complete(a, b);

        Assert.Equal(TradeRefusal.ItemChanged, refused.Refusal);
        Assert.Equal(before, (State(a), State(b)));
        var changed = bypass == "enhance level" ? 11L : 10L;
        Assert.DoesNotContain(trade.A.Offer, o => o.Item.Id == changed);
        Assert.Equal(FreezeReason.None, a.Player.ItemFreeze(changed));
        Assert.False(trade.A.Locked || trade.B.Locked);
        w.Run(20);
        Assert.Equal(writes, WriteCount(w));
    }

    public static TheoryData<string> CancelPoints() => ["requested", "accepted", "offered", "locked", "one confirmed"];

    [Theory]
    [MemberData(nameof(CancelPoints))]
    public void A_cancel_at_any_step_leaves_both_inventories_as_they_were(string point)
    {
        var (w, a, b) = Pair();
        var before = (State(a), State(b));
        var writes = WriteCount(w);
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        if (point != "requested")
        {
            Assert.True(w.Rules.Accept(b, 1, w.Context()).Done);
            if (point != "accepted")
            {
                w.Offer(a, 10);
                w.Offer(b, 20);
            }
            if (point is "locked" or "one confirmed") w.LockBoth(a, b);
            if (point == "one confirmed") Assert.True(w.Confirm(a).Done);
        }

        var ended = w.Rules.Leave(2);

        Assert.Equal(point == "requested" ? null : TradeEnd.Disconnected, ended?.Reason);
        Assert.Null(w.Rules.RequestFrom(1));
        Assert.Null(w.Rules.TradeOf(1));
        Assert.Equal(before, (State(a), State(b)));
        Assert.Empty(a.Player.FrozenItems);
        Assert.Empty(b.Player.FrozenItems);
        w.Run(20);
        Assert.Equal(writes, WriteCount(w));
    }

    [Fact]
    public void Walking_out_of_range_leaving_town_or_a_ready_check_ends_the_trade_and_nothing_moves()
    {
        var (w, a, b) = Pair();
        var before = (State(a), State(b));

        var trade = w.Open(a, b);
        w.Offer(a, 10);
        Assert.Empty(w.Rules.Watch(w.Context()));
        w.Positions[2] = new Vector3(1 + TradeLimits.DefaultKeepRange + 0.01f, 0, 0);
        Assert.Equal(TradeEnd.OutOfRange, Assert.Single(w.Rules.Watch(w.Context())).Reason);
        Assert.Empty(a.Player.FrozenItems);

        w.Positions[2] = new Vector3(2, 0, 0);
        w.Open(a, b);
        w.InTown.Remove(1);
        var left = Assert.Single(w.Rules.Watch(w.Context()));
        Assert.Equal((TradeEnd.LeftTown, 1L), (left.Reason, left.By!.Value));
        w.InTown.Add(1);

        w.Open(a, b);
        b.Player.Freeze(FreezeReason.DungeonStart);
        var ready = Assert.Single(w.Rules.Watch(w.Context()));
        Assert.Equal((TradeEnd.ReadyCheck, 2L), (ready.Reason, ready.By!.Value));

        Assert.NotSame(trade, ready.Trade);
        Assert.Equal(before, (State(a), State(b)));
    }

    [Fact]
    public void A_request_needs_two_free_players_in_town_and_in_range()
    {
        var (w, a, b) = Pair();
        var c = w.Add(3, "Cato", Item(30, Sword));
        w.Settle();

        Assert.Equal(TradeRefusal.SelfTrade, w.Rules.Request(a, a, w.Context()).Refusal);
        w.InTown.Remove(2);
        Assert.Equal(TradeRefusal.NotInTown, w.Rules.Request(a, b, w.Context()).Refusal);
        w.InTown.Add(2);
        w.Positions.Remove(2);
        Assert.Equal(TradeRefusal.NotInWorld, w.Rules.Request(a, b, w.Context()).Refusal);
        w.Positions[2] = new Vector3(1 + TradeLimits.DefaultRange, 0, 0);
        Assert.True(w.Rules.Request(a, b, w.Context()).Done, "the range's edge counts as in range");
        w.Positions[2] = new Vector3(1 + TradeLimits.DefaultRange + 0.01f, 0, 0);
        Assert.Equal(TradeRefusal.OutOfRange, w.Rules.Request(a, b, w.Context()).Refusal);
        w.Positions[2] = new Vector3(2, 0, 0);
        a.Player.Freeze(FreezeReason.DungeonStart);
        Assert.Equal(TradeRefusal.PlayerFrozen, w.Rules.Request(a, b, w.Context()).Refusal);
        a.Player.Thaw(FreezeReason.DungeonStart);

        w.Open(a, b);
        Assert.Equal(TradeRefusal.AlreadyTrading, w.Rules.Request(a, c, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.PartnerBusy, w.Rules.Request(c, b, w.Context()).Refusal);
    }

    [Fact]
    public void A_request_can_be_accepted_once_declined_and_expires()
    {
        var (w, a, b) = Pair();

        Assert.Equal(TradeRefusal.NoSuchRequest, w.Rules.Accept(b, 1, w.Context()).Refusal);
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        Assert.Equal(TradeRefusal.NoSuchRequest, w.Rules.Accept(a, 2, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.None, w.Rules.Decline(b, 1, w.Tick));
        Assert.Equal(TradeRefusal.NoSuchRequest, w.Rules.Accept(b, 1, w.Context()).Refusal);
        w.Wait(TradeLimits.DefaultDeclineCooldownTicks);

        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        var late = new TradeContext(w.Tick + TradeLimits.DefaultRequestTimeoutTicks + 1) { InTown = w.InTown, Positions = w.Positions };
        Assert.Equal(TradeRefusal.NoSuchRequest, w.Rules.Accept(b, 1, late).Refusal);

        w.Wait(TradeLimits.DefaultPromptCooldownTicks);
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        var watched = new TradeContext(w.Tick + TradeLimits.DefaultRequestTimeoutTicks + 1) { InTown = w.InTown, Positions = w.Positions };
        w.Rules.Watch(watched);
        Assert.Null(w.Rules.RequestFrom(1));
    }

    [Fact]
    public void Trade_messages_past_the_rate_limit_are_refused_and_a_cancel_still_goes_through()
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        var context = w.Context();
        for (var i = 0; i < TradeLimits.DefaultMaxActionsPerSecond; i++) w.Rules.Lock(1, w.Rules.TradeOf(1)!.OfferRevision, context);

        Assert.Equal(TradeRefusal.RateLimited, w.Rules.Lock(1, w.Rules.TradeOf(1)!.OfferRevision, context).Refusal);
        Assert.NotNull(w.Rules.Cancel(1));
    }

    [Fact]
    public void Nothing_offered_on_either_side_is_refused_at_confirm()
    {
        var (w, a, b) = Pair();
        w.Open(a, b);

        Assert.Equal(TradeRefusal.NothingOffered, w.Complete(a, b).Refusal);
    }

    [Fact]
    public void Saves_that_cant_take_the_trade_refuse_it_with_a_reason_and_end_it()
    {
        var (w, a, b) = Pair();
        var before = (State(a), State(b));
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        // Another writer: B's next write meets a 409 and its saves stop for good.
        w.Memory.ForeignWrite(b.CharacterId);
        b.Player.Items.Inventory.TryMove(1, 5);
        w.Saves.Save(b.CharacterId);
        w.Run(5);
        Assert.NotNull(w.Saves.StopReason(b.CharacterId));
        b.Player.Items.Inventory.TryMove(5, 1);

        var refused = w.Complete(a, b);

        Assert.Equal(TradeRefusal.SavesBlocked, refused.Refusal);
        Assert.Equal(TradeEnd.SavesBlocked, refused.Ended!.Reason);
        Assert.Equal(before, (State(a), State(b)));
        Assert.Empty(a.Player.FrozenItems);
        Assert.Equal(TradeRefusal.SavesBlocked, w.Rules.Request(a, b, w.Context()).Refusal);
    }

    [Fact]
    public void A_received_item_whose_id_the_receiver_already_holds_gets_a_new_id()
    {
        var (w, a, b) = Pair();
        // A duplicate made by hand: B holds a copy of A's sword id.
        Assert.True(b.Player.Items.Inventory.TryAdd(new ItemInstance(11, Sword.Id, Ashgate.Combat.Items.Rarity.Rare)).Done);
        w.Open(a, b);
        w.Offer(a, 11);

        var done = w.Complete(a, b);

        var arrived = Assert.Single(done.Swap!.ReceivedByB);
        Assert.True(arrived.Id >= TradeWorld.StartId);
        Assert.Single(Bag(b), i => i.Id == 11);
        Assert.Contains(w.Lines, l => l.Contains("traded item 11") && l.Contains($"given id {arrived.Id}"));
        w.Run(20);
        Assert.DoesNotContain(w.Alerts, x => x.Kind == SaveAlertKind.Refused);
    }

    // Two-phase save. Writes: the first phase of A and of B, then the second phase of each (plus what follows).

    private static void AssertNothingLost(TradeWorld w, Trader a, Trader b, params long[] traded)
    {
        var stored = w.StoredIds(a).Concat(w.StoredIds(b)).ToList();
        foreach (var id in traded) Assert.Contains(id, stored);
        Assert.Equal(w.StoredIds(a).Count, w.StoredIds(a).Distinct().Count());
        Assert.Equal(w.StoredIds(b).Count, w.StoredIds(b).Distinct().Count());
        Assert.DoesNotContain(w.Alerts, x => x.Kind is SaveAlertKind.Refused or SaveAlertKind.UnexplainedConflict);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void With_the_store_stopping_after_the_kth_write_every_traded_item_is_in_a_stored_record(int k)
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.Crash.Arm(k);

        Assert.True(w.Complete(a, b).Done);
        w.Run(50);

        AssertNothingLost(w, a, b, 10, 20);
        if (k == 2)
        {
            // Both first phases landed: each record holds what it gave and what it received.
            Assert.Contains(10L, w.StoredIds(a));
            Assert.Contains(20L, w.StoredIds(a));
            Assert.Contains(10L, w.StoredIds(b));
            Assert.Contains(20L, w.StoredIds(b));
        }
        if (k == 4)
        {
            Assert.Equal([11L, 20L], w.StoredIds(a).Order());
            Assert.Equal([10L, 21L], w.StoredIds(b).Order());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void With_an_equip_by_one_side_and_the_store_stopping_after_the_kth_write_every_traded_item_is_in_a_stored_record(int k)
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        w.Offer(a, 11);
        w.Offer(b, 21);
        w.Crash.Arm(k);
        Assert.True(w.Complete(a, b).Done);

        var equip = new RequestHandler().Handle(b.Player, new EquipRequest(11), new RequestContext(w.Tick) { InTown = true });
        Assert.Equal(RequestRefusal.None, equip.Refusal);
        w.Saves.Save(b.CharacterId);
        w.Run(50);

        AssertNothingLost(w, a, b, 11, 21);
        if (k == 4)
        {
            Assert.Equal([10L, 21L], w.StoredIds(a).Order());
            Assert.Equal(11L, Assert.Single(w.Memory.Stored(b.CharacterId)!.Value.Items.Equipment).Item.Id);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void With_a_disconnect_between_the_phases_and_the_store_stopping_after_the_kth_write_every_traded_item_is_in_a_stored_record(int k)
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.Crash.Arm(k);
        Assert.True(w.Complete(a, b).Done);
        w.Run();

        w.Rules.Leave(1);
        w.Saves.Release(a.CharacterId);
        w.Run(50);

        AssertNothingLost(w, a, b, 10, 20);
    }

    [Fact]
    public void A_disconnected_sides_second_phase_waits_for_the_others_first_phase()
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.Memory.Inject(b.CharacterId, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Unreachable));
        Assert.True(w.Complete(a, b).Done);
        w.Rules.Leave(1);
        w.Saves.Release(a.CharacterId);

        w.Run(w.Saves.Tuning.FirstResendDelayTicks - 1);

        // A's first phase landed; its second waits for B's first phase, so A still holds what it gave.
        Assert.Contains(10L, w.StoredIds(a));
        Assert.True(w.Saves.IsHeld(a.CharacterId));
        w.Run(50);
        Assert.False(w.Saves.IsHeld(a.CharacterId));
        Assert.Equal([11L, 20L], w.StoredIds(a).Order());
        Assert.Equal([10L, 21L], w.StoredIds(b).Order());
        Assert.DoesNotContain(w.Alerts, x => x.Kind is SaveAlertKind.Refused or SaveAlertKind.UnexplainedConflict);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void A_give_back_waits_for_the_first_trades_saves_and_never_stores_an_id_twice_or_loses_anything(int? k)
    {
        var (w, a, b) = Pair();
        if (k is { } writes) w.Crash.Arm(writes);
        else w.Memory.HoldWrites();
        w.Open(a, b);
        w.Offer(a, 11);
        w.Offer(b, 21);
        Assert.True(w.Complete(a, b).Done);
        // Before the first trade's saves finished, B can't give the sword back.
        w.Wait(w.Rules.Limits.PromptCooldownTicks);
        Assert.Equal(TradeRefusal.SavesBlocked, w.Rules.Request(b, a, w.Context()).Refusal);

        if (k is null)
        {
            w.Memory.ReleaseHeld();
            w.RunUntilSettled();
        }
        w.Run(100);
        var finished = !w.Saves.InOpenTrade(a.CharacterId) && !w.Saves.InOpenTrade(b.CharacterId);
        // A store that stopped before both second phases keeps the first trade open for good, so the give-back stays refused.
        Assert.Equal(k is null or >= 4, finished);
        if (finished)
        {
            w.Open(b, a);
            w.Offer(b, 11);
            Assert.True(w.Complete(b, a).Done);
            Assert.Single(Bag(a), i => i.Id == 11);
            Assert.DoesNotContain(Bag(b), i => i.Id == 11);
            if (k is null) w.RunUntilSettled();
            w.Run(100);
        }

        AssertNothingLost(w, a, b, 11, 21);
        if (k is null)
        {
            Assert.Empty(w.Alerts);
            Assert.Equal([10L, 11L, 21L], w.StoredIds(a).Order());
            Assert.Equal([20L], w.StoredIds(b));
        }
    }

    [Fact]
    public void A_chained_trade_waits_until_the_first_trades_saves_finished_so_an_item_is_never_in_three_records()
    {
        var (w, a, b) = Pair();
        var c = w.Add(3, "Cato", Item(30, Sword));
        w.Settle();
        w.Memory.HoldWrites();
        // B gives sword 20 to A; before those saves land, A tries to pass it on to C.
        w.Open(b, a);
        w.Offer(b, 20);
        Assert.True(w.Complete(b, a).Done);
        w.Wait(w.Rules.Limits.PromptCooldownTicks);

        Assert.Equal(TradeRefusal.SavesBlocked, w.Rules.Request(a, c, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.SavesBlocked, w.Rules.Request(c, b, w.Context()).Refusal);
        Assert.True(w.Saves.InOpenTrade(a.CharacterId) && w.Saves.InOpenTrade(b.CharacterId));
        Assert.False(w.Saves.InOpenTrade(c.CharacterId));

        w.Memory.ReleaseHeld();
        w.RunUntilSettled();
        w.Open(a, c);
        w.Offer(a, 20);
        Assert.True(w.Complete(a, c).Done);
        w.Run(100);

        Assert.Equal([c.CharacterId], new[] { a, b, c }.Where(t => w.StoredIds(t).Contains(20)).Select(t => t.CharacterId));
    }

    [Fact]
    public void Mutual_requests_open_the_trade()
    {
        var (w, a, b) = Pair();
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);

        var mutual = w.Rules.Request(b, a, w.Context());

        Assert.True(mutual.Done);
        var trade = Assert.IsType<Trade>(mutual.Trade);
        Assert.Equal((1L, 2L), (trade.A.PlayerId, trade.B.PlayerId));
        Assert.Same(trade, w.Rules.TradeOf(1));
        Assert.Same(trade, w.Rules.TradeOf(2));
        Assert.Null(w.Rules.RequestFrom(1));
        Assert.Null(w.Rules.RequestFrom(2));
    }

    [Fact]
    public void Watch_with_an_open_trade_that_stays_open_allocates_nothing()
    {
        var (w, a, b) = Pair();
        w.Open(a, b);
        w.Offer(a, 10);
        var context = w.Context();
        w.Rules.Watch(context);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) w.Rules.Watch(context);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotNull(w.Rules.TradeOf(1));
    }

    [Fact]
    public void A_lock_or_confirm_for_a_view_the_partner_changed_since_is_stale_and_nothing_moves()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.LockBoth(a, b);
        Assert.True(w.Confirm(a).Done);
        var seenByB = trade.OfferRevision;
        var before = (State(a), State(b));

        // A swaps the ore for the sword and locks again before B's client shows it.
        Assert.True(w.Rules.Withdraw(1, 10, w.Context()).Done);
        w.Offer(a, 11);
        Assert.True(w.Lock(a).Done);

        Assert.Equal(TradeRefusal.Stale, w.Rules.Lock(2, seenByB, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.Stale, w.Rules.Confirm(2, seenByB, w.Context()).Refusal);
        Assert.Same(trade, w.Rules.TradeOf(2));
        Assert.False(trade.B.Locked || trade.B.Confirmed);
        Assert.Equal(before, (State(a), State(b)));
    }

    [Fact]
    public void The_trade_revision_goes_up_by_one_per_change_and_the_offer_revision_per_offer_change()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        var seen = new List<(int, int)> { (trade.Revision, trade.OfferRevision) };

        w.Offer(a, 10);
        seen.Add((trade.Revision, trade.OfferRevision));
        w.Offer(b, 20);
        seen.Add((trade.Revision, trade.OfferRevision));
        w.Lock(a);
        seen.Add((trade.Revision, trade.OfferRevision));
        w.Lock(a);
        seen.Add((trade.Revision, trade.OfferRevision));
        w.Lock(b);
        seen.Add((trade.Revision, trade.OfferRevision));
        w.Confirm(a);
        seen.Add((trade.Revision, trade.OfferRevision));
        w.Rules.Withdraw(1, 10, w.Context());
        seen.Add((trade.Revision, trade.OfferRevision));

        Assert.Equal([(0, 0), (1, 1), (2, 2), (3, 2), (3, 2), (4, 2), (5, 2), (6, 3)], seen);
    }

    [Fact]
    public void Both_locking_and_both_confirming_on_the_same_view_pass_and_the_swap_completes()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        // Both clients show the same view and click in the same round trip.
        var view = trade.OfferRevision;

        Assert.True(w.Rules.Lock(1, view, w.Context()).Done);
        Assert.True(w.Rules.Lock(2, view, w.Context()).Done);
        Assert.True(w.Rules.Confirm(1, view, w.Context()).Done);
        var done = w.Rules.Confirm(2, view, w.Context());

        Assert.Equal(TradeEnd.Completed, done.Ended!.Reason);
        Assert.Contains(Bag(a), i => i.Id == 20);
        Assert.Contains(Bag(b), i => i.Id == 10);
    }

    [Fact]
    public void A_changed_item_leaving_its_offer_makes_older_views_stale()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.LockBoth(a, b);
        Assert.True(w.Confirm(a).Done);
        var view = trade.OfferRevision;
        // A split made past the freeze (as in the bypass test) changes A's offered ore.
        Assert.Equal(ItemRefusal.None, a.Player.Items.Inventory.TrySplit(0, 2, out _));

        Assert.Equal(TradeRefusal.ItemChanged, w.Confirm(b).Refusal);
        Assert.Equal(view + 1, trade.OfferRevision);
        Assert.Equal(TradeRefusal.Stale, w.Rules.Lock(2, view, w.Context()).Refusal);
    }

    [Fact]
    public void The_same_request_again_changes_nothing_and_says_so()
    {
        var (w, a, b) = Pair();
        var c = w.Add(3, "Cato", Item(30, Sword));
        w.Settle();
        Assert.False(w.Rules.Request(a, b, w.Context()).Repeat);
        var first = w.Rules.RequestFrom(1);

        var again = w.Rules.Request(a, b, w.Context());

        Assert.True(again.Done);
        Assert.True(again.Repeat);
        Assert.Same(first, w.Rules.RequestFrom(1));
        var other = w.Rules.Request(a, c, w.Context());
        Assert.False(other.Repeat);
        Assert.Equal(3, w.Rules.RequestFrom(1)!.To.PlayerId);
    }

    [Fact]
    public void The_same_request_again_after_the_prompt_cooldown_prompts_again_and_restarts_the_timeout()
    {
        var (w, a, b) = Pair();
        var first = w.Context();
        Assert.True(w.Rules.Request(a, b, first).Done);
        Assert.True(w.Rules.Request(a, b, w.Context()).Repeat);
        w.Wait(TradeLimits.DefaultPromptCooldownTicks);

        var later = w.Context();
        var again = w.Rules.Request(a, b, later);

        Assert.True(again.Done);
        Assert.False(again.Repeat);
        Assert.Equal(later.Tick, w.Rules.RequestFrom(1)!.Tick);
        // Past the first request's timeout, within the second's.
        w.Wait((int)(first.Tick + TradeLimits.DefaultRequestTimeoutTicks - w.Tick));
        Assert.True(w.Rules.Accept(b, 1, w.Context()).Done);
    }

    [Fact]
    public void A_character_in_an_open_trade_under_another_player_id_cant_start_another()
    {
        var (w, a, b) = Pair();
        var replacing = w.Add(3, "Anna", Item(30, Sword));
        var c = w.Add(4, "Cato", Item(40, Sword));
        w.Settle();
        w.Open(a, b);
        // A replacing join: A's character under player id 3 while its trade under id 1 is still open.
        var aAgain = new Trader(replacing.Player, a.CharacterId, a.Name);

        Assert.Equal(TradeRefusal.AlreadyTrading, w.Rules.Request(aAgain, c, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.PartnerBusy, w.Rules.Request(c, aAgain, w.Context()).Refusal);
    }

    [Fact]
    public void The_trade_takes_each_side_from_the_call_that_opened_it()
    {
        var (w, a, b) = Pair();
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        var renamedB = new Trader(b.Player, b.CharacterId, "Bram the Second");

        var accepted = w.Rules.Accept(renamedB, 1, w.Context());

        Assert.Equal("Bram the Second", TradeViewMessage.For(accepted.Trade!, 1).PartnerName);
        w.Rules.Cancel(1);

        w.Wait(TradeLimits.DefaultPromptCooldownTicks);
        Assert.True(w.Rules.Request(b, a, w.Context()).Done);
        var renamedA = new Trader(a.Player, a.CharacterId, "Anna the Second");
        var mutual = w.Rules.Request(renamedA, renamedB, w.Context());

        Assert.Equal("Anna the Second", TradeViewMessage.For(mutual.Trade!, 2).PartnerName);
        Assert.Equal("Bram the Second", TradeViewMessage.For(mutual.Trade!, 1).PartnerName);
    }

    [Fact]
    public void After_a_decline_the_asker_cant_ask_that_player_again_until_the_cooldown_passed()
    {
        var (w, a, b) = Pair();
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        Assert.Equal(TradeRefusal.None, w.Rules.Decline(b, 1, w.Tick));

        Assert.Equal(TradeRefusal.RecentlyDeclined, w.Rules.Request(a, b, w.Context()).Refusal);
        Assert.True(w.Rules.Request(b, a, w.Context()).Done, "the cooldown is for the asker of the declined request only");
        w.Wait(TradeLimits.DefaultDeclineCooldownTicks);
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
    }

    [Fact]
    public void The_swap_check_refuses_sides_that_moved_out_of_range_and_nothing_moves()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.LockBoth(a, b);
        Assert.True(w.Confirm(a).Done);
        var before = (State(a), State(b));
        w.Positions[2] = new Vector3(100, 0, 0);

        Assert.Equal(TradeRefusal.OutOfRange, w.Confirm(b).Refusal);
        Assert.Equal(before, (State(a), State(b)));
        Assert.Same(trade, w.Rules.TradeOf(1));
        Assert.False(trade.A.Locked || trade.B.Locked);
    }

    [Fact]
    public void A_trade_opened_at_the_edge_of_the_range_stays_open_until_the_keep_range()
    {
        var (w, a, b) = Pair();
        w.Positions[2] = new Vector3(1 + 4.9f, 0, 0);
        var trade = w.Open(a, b);

        w.Positions[2] = new Vector3(1 + 5.5f, 0, 0);
        Assert.Empty(w.Rules.Watch(w.Context()));
        Assert.Same(trade, w.Rules.TradeOf(1));
        w.Offer(a, 10);
        w.Offer(b, 20);
        Assert.True(w.Complete(a, b).Done, "the swap check uses the keep range too");
        w.Settle();

        w.Positions[2] = new Vector3(1 + 4.9f, 0, 0);
        var second = w.Open(a, b);
        w.Positions[2] = new Vector3(1 + 8.1f, 0, 0);
        var ended = Assert.Single(w.Rules.Watch(w.Context()));
        Assert.Equal((TradeEnd.OutOfRange, second), (ended.Reason, ended.Trade));
    }

    [Fact]
    public void A_frozen_player_cant_offer_withdraw_lock_or_confirm()
    {
        var (w, a, b) = Pair();
        var trade = w.Open(a, b);
        w.Offer(a, 10);
        a.Player.Freeze(FreezeReason.DungeonStart);

        Assert.Equal(TradeRefusal.PlayerFrozen, w.Rules.Offer(1, 11, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.PlayerFrozen, w.Rules.Withdraw(1, 10, w.Context()).Refusal);
        Assert.Equal(TradeRefusal.PlayerFrozen, w.Lock(a).Refusal);
        Assert.Equal(TradeRefusal.PlayerFrozen, w.Confirm(a).Refusal);
        Assert.Single(trade.A.Offer);
        Assert.False(trade.A.Locked);
    }

    [Fact]
    public void Watch_with_nothing_open_returns_the_same_empty_list()
    {
        var (w, _, _) = Pair();

        Assert.Same(w.Rules.Watch(w.Context()), w.Rules.Watch(w.Context()));
        Assert.Empty(w.Rules.Watch(w.Context()));
    }

    private static bool UsablyStored(TradeWorld w, Trader side, long id)
    {
        var items = w.Memory.Stored(side.CharacterId)!.Value.Items;
        return items.Inventory.Any(s => s.Item.Id == id && s.Slot < TradeWorld.BagSlots) || items.Equipment.Any(s => s.Item.Id == id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void With_a_full_bag_and_the_store_stopping_after_the_kth_write_every_traded_item_stays_usable_in_a_stored_record(int k)
    {
        // A's bag is full: it gives one item and receives one, so its first phase lays the received one past the bag.
        ItemState[] full = [Item(10, Sword), Item(11, Sword), Item(12, Sword), Item(13, Sword), Item(14, Sword), Item(15, Sword)];
        var (w, a, b) = Pair(full, [Item(20, Ore, 4), Item(21, Sword)]);
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.Crash.Arm(k);

        Assert.True(w.Complete(a, b).Done);
        w.Run(50);

        foreach (var id in new long[] { 10, 20 })
            Assert.True(UsablyStored(w, a, id) || UsablyStored(w, b, id), $"item {id} is in no usable stored slot after {k} writes");
        AssertNothingLost(w, a, b, 10, 20);
        foreach (var side in new[] { a, b })
            foreach (var own in w.Memory.Stored(side.CharacterId)!.Value.Items.Inventory.Where(s => s.Item.Id is not (10 or 20)))
                Assert.True(own.Slot < TradeWorld.BagSlots, $"player {side.PlayerId}'s own item {own.Item.Id} lies past the bag");
    }

    [Fact]
    public void A_first_phase_with_no_stored_slot_left_is_refused_before_anything_moves()
    {
        const int cap = ItemTuning.MaxInventorySlots;
        var w = new TradeWorld(bagSlots: cap);
        var a = w.Add(1, "Anna", Enumerable.Range(0, cap).Select(i => Item(100 + i, Sword)).ToArray());
        var b = w.Add(2, "Bram", Item(700, Sword), Item(701, Sword));
        w.Settle();
        var trade = w.Open(a, b);
        w.Offer(a, 100);
        w.Offer(a, 101);
        w.Offer(b, 700);
        w.Offer(b, 701);
        var before = (State(a), State(b));
        var writes = WriteCount(w);

        var refused = w.Complete(a, b);

        // Room after the swap, but A's first phase would need two stored slots past the 500 the backend has.
        Assert.Equal(TradeRefusal.PartnerBagFull, refused.Refusal);
        Assert.Same(trade, w.Rules.TradeOf(1));
        Assert.Equal(before, (State(a), State(b)));
        w.Run(20);
        Assert.Equal(writes, WriteCount(w));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 1)]
    [InlineData(3, 2)]
    public void With_both_bags_full_a_swap_is_refused_before_any_id_or_write_and_nothing_moves(int k, int count)
    {
        // Both bags full, each side swaps count for count: both first phases would lay the received items past the bag.
        var (w, a, b) = Pair([Item(10, Sword), Item(11, Sword), Item(12, Sword), Item(13, Sword), Item(14, Sword), Item(15, Sword)],
            [Item(20, Sword), Item(21, Sword), Item(22, Sword), Item(23, Sword), Item(24, Sword)]);
        // B's sixth item is a hand-made copy of A's sword 15, so its arrival at A would need a new id.
        Assert.True(b.Player.Items.Inventory.TryAdd(new ItemInstance(15, Sword.Id, Ashgate.Combat.Items.Rarity.Rare)).Done);
        var trade = w.Open(a, b);
        for (var i = 0; i < count; i++) w.Offer(a, 10 + i);
        w.Offer(b, 15);
        if (count == 2) w.Offer(b, 20);
        var before = (State(a), State(b));
        var writes = WriteCount(w);
        var next = w.Session.Ids.Next;
        w.Crash.Arm(k);

        var refused = w.Complete(a, b);

        // Equal free slots (none): named for the confirming side, B.
        Assert.Equal(TradeRefusal.OwnBagFull, refused.Refusal);
        Assert.Null(refused.Ended);
        Assert.Same(trade, w.Rules.TradeOf(1));
        Assert.False(trade.A.Locked || trade.B.Locked);
        Assert.Equal(before, (State(a), State(b)));
        Assert.Equal(next, w.Session.Ids.Next);
        Assert.DoesNotContain(w.Lines, l => l.Contains("given id"));
        w.Run(20);
        Assert.Equal(writes, WriteCount(w));
    }

    [Fact]
    public void With_both_bags_too_full_the_refusal_names_the_side_with_fewer_free_slots()
    {
        // A is full; B has one free slot. Each gives two and receives two, so both first phases go past the bag.
        var (w, a, b) = Pair([Item(10, Sword), Item(11, Sword), Item(12, Sword), Item(13, Sword), Item(14, Sword), Item(15, Sword)],
            [Item(20, Sword), Item(21, Sword), Item(22, Sword), Item(23, Sword), Item(24, Sword)]);
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(a, 11);
        w.Offer(b, 20);
        w.Offer(b, 21);

        Assert.Equal(TradeRefusal.PartnerBagFull, w.Complete(a, b).Refusal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void With_the_receivers_bag_full_on_the_second_side_and_the_store_stopping_after_the_kth_write_every_traded_item_stays_usable(int k)
    {
        // B's bag is full and A's has room, so only B's first phase lays its received item past the bag. B is loaded first:
        // the saves then step A's queue last, so unless B is made to save first, A's second phase would go first.
        var w = new TradeWorld();
        var b = w.Add(2, "Bram", Item(20, Sword), Item(21, Sword), Item(22, Sword), Item(23, Sword), Item(24, Sword), Item(25, Sword));
        var a = w.Add(1, "Anna", Item(10, Ore, 4), Item(11, Sword));
        w.Settle();
        w.Open(a, b);
        w.Offer(a, 10);
        w.Offer(b, 20);
        w.Crash.Arm(k);

        Assert.True(w.Complete(a, b).Done);
        w.Run(50);

        foreach (var id in new long[] { 10, 20 })
            Assert.True(UsablyStored(w, a, id) || UsablyStored(w, b, id), $"item {id} is in no usable stored slot after {k} writes");
        AssertNothingLost(w, a, b, 10, 20);
    }

    [Fact]
    public void Asking_someone_else_in_between_doesnt_prompt_the_same_player_again_within_the_prompt_cooldown()
    {
        var (w, a, b) = Pair(limits: new TradeLimits { MaxActionsPerSecond = TradeLimits.MaxMaxActionsPerSecond });
        var c = w.Add(3, "Cato", Item(30, Sword));
        w.Settle();
        var start = w.Tick + 1;
        var promptsToB = 0;

        for (var tick = start; tick < start + TradeLimits.DefaultPromptCooldownTicks; tick++)
        {
            var context = new TradeContext(tick) { InTown = w.InTown, Positions = w.Positions };
            var to = (tick - start) % 2 == 0 ? b : c;
            var result = w.Rules.Request(a, to, context);
            if (to == b && result.Done && !result.Repeat) promptsToB++;
            else if (to == b) Assert.Equal(TradeRefusal.AskedRecently, result.Refusal);
        }

        Assert.Equal(1, promptsToB);
        var after = new TradeContext(start + TradeLimits.DefaultPromptCooldownTicks) { InTown = w.InTown, Positions = w.Positions };
        Assert.True(w.Rules.Request(a, b, after).Done);
    }

    [Fact]
    public void A_decline_counts_toward_the_rate_limit()
    {
        var (w, a, b) = Pair();
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        var context = w.Context();
        for (var i = 0; i < TradeLimits.DefaultMaxActionsPerSecond; i++) w.Rules.Accept(b, 99, context);

        Assert.Equal(TradeRefusal.RateLimited, w.Rules.Decline(b, 1, context.Tick));
        Assert.NotNull(w.Rules.RequestFrom(1));
    }

    [Fact]
    public void A_relog_with_a_new_player_id_keeps_the_decline_cooldown_and_the_rate_window()
    {
        var (w, a, b) = Pair();
        var other = w.Add(3, "Cato", Item(30, Sword));
        w.Settle();
        Assert.True(w.Rules.Request(a, b, w.Context()).Done);
        Assert.Equal(TradeRefusal.None, w.Rules.Decline(b, 1, w.Tick));
        w.Rules.Leave(1);
        // The same character back under another player id.
        var relogged = new Trader(other.Player, a.CharacterId, a.Name);

        Assert.Equal(TradeRefusal.RecentlyDeclined, w.Rules.Request(relogged, b, w.Context()).Refusal);

        var context = w.Context();
        for (var i = 0; i < TradeLimits.DefaultMaxActionsPerSecond; i++) w.Rules.Accept(b, 99, context);
        w.Rules.Leave(2);
        var bRelogged = new Trader(other.Player, b.CharacterId, b.Name);
        Assert.Equal(TradeRefusal.RateLimited, w.Rules.Accept(bRelogged, 1, context).Refusal);
    }

    [Fact]
    public void Bad_limits_fall_back_to_their_defaults_and_big_ones_are_capped()
    {
        var bad = new TradeLimits
        {
            Range = float.NaN, KeepRange = float.PositiveInfinity, MaxOfferItems = 0, RequestTimeoutTicks = -1, MaxActionsPerSecond = 0,
            DeclineCooldownTicks = -5, PromptCooldownTicks = 0,
        }.Sanitized();
        Assert.Equal(new TradeLimits(), bad);
        Assert.Equal(20f, new TradeLimits { Range = 20f, KeepRange = 8f }.Sanitized().KeepRange);
        Assert.Equal(TradeLimits.MaxRange, new TradeLimits { KeepRange = 1e9f }.Sanitized().KeepRange);

        var big = new TradeLimits
        {
            Range = 1e9f, MaxOfferItems = 1000, RequestTimeoutTicks = int.MaxValue, MaxActionsPerSecond = int.MaxValue, DeclineCooldownTicks = int.MaxValue,
            PromptCooldownTicks = int.MaxValue,
        }.Sanitized();
        Assert.Equal((TradeLimits.MaxRange, TradeLimits.MaxMaxOfferItems, TradeLimits.MaxRequestTimeoutTicks, TradeLimits.MaxMaxActionsPerSecond, TradeLimits.MaxDeclineCooldownTicks, TradeLimits.MaxPromptCooldownTicks),
            (big.Range, big.MaxOfferItems, big.RequestTimeoutTicks, big.MaxActionsPerSecond, big.DeclineCooldownTicks, big.PromptCooldownTicks));
    }
}
