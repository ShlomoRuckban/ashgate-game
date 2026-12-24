using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Trading;

/// <summary>
/// Trades between two players on one server (plan assumption 11): a request and its answer, then each side offers and
/// withdraws bag items (not worn gear, placed runes or unusable stored items), both lock (any offer change unlocks both),
/// both confirm, and the items swap in one step when both bags have room for what they receive once their own offer is
/// gone; else the confirm is refused with a reason and both sides are unlocked. A lock or confirm names the trade revision
/// the client saw, so one sent before the other side's last change is refused (<see cref="TradeRefusal.Stale"/>). Items
/// keep their ids and arrive whole (a stack doesn't merge into stacks of its kind). An offered item is frozen
/// (<see cref="FreezeReason.Trade"/>), so the item requests refuse to change it, and confirm re-checks every offered item
/// is still in its slot as offered. Town, position and range come from the caller (<see cref="TradeContext"/>);
/// <see cref="Watch"/> ends a trade whose sides left town, moved apart or were frozen, and <see cref="Leave"/> ends a
/// leaving player's. A swap saves both characters in two phases through
/// <see cref="CharacterSaves.BeginTrade(Guid, Guid, StoredItems, StoredItems, Guid?)"/>: first each record as it was with
/// the received items added (each given item stays in its slot, the received ones take the free bag slots, then stored
/// slots past the bag), then both after the swap. A side whose received items needed slots past the bag saves its second
/// phase first, so a crash anywhere leaves every traded item in a usable slot of some stored record, twice at worst.
/// Not thread-safe (the server's main thread). Cost: a confirm copies both players' stored items once; <see cref="Watch"/>
/// (each tick) checks each open trade, request and decline cooldown once, and allocates nothing when there are none
/// (estimates, unmeasured).
/// </summary>
public sealed class TradeRules
{
    private readonly CharacterSaves _saves;
    private readonly ItemSession _session;
    private readonly Action<string>? _log;
    private readonly Dictionary<long, Trade> _trades = [];
    private readonly Dictionary<long, TradeRequest> _requests = [];
    private readonly Dictionary<(long From, long To), long> _declined = [];
    private readonly Dictionary<long, Queue<long>> _actions = [];

    public TradeRules(CharacterSaves saves, ItemSession session, TradeLimits? limits = null, Action<string>? log = null)
    {
        _saves = saves ?? throw new ArgumentNullException(nameof(saves));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        Limits = (limits ?? new TradeLimits()).Sanitized();
        _log = log;
    }

    public TradeLimits Limits { get; }

    /// <summary>The open trade <paramref name="playerId"/> is in, or null.</summary>
    public Trade? TradeOf(long playerId) => _trades.GetValueOrDefault(playerId);

    /// <summary>The request <paramref name="playerId"/> sent and is still waiting on, or null.</summary>
    public TradeRequest? RequestFrom(long playerId) => _requests.GetValueOrDefault(playerId);

    /// <summary>The open trades, each once.</summary>
    public IReadOnlyCollection<Trade> Trades => [.. _trades.Values.Distinct()];

    /// <summary>
    /// <paramref name="from"/> asks <paramref name="to"/> to trade; a request from <paramref name="from"/> to someone else
    /// still waiting is replaced, and the same request again changes nothing (<see cref="TradeResult.Repeat"/>: no new
    /// prompt). Refused for a rate limit, the same player, a frozen or busy side, <paramref name="to"/> declining
    /// <paramref name="from"/> within the cooldown, a place check (<see cref="TradeRefusal.NotInTown"/>,
    /// <see cref="TradeRefusal.NotInWorld"/>, <see cref="TradeRefusal.OutOfRange"/>) or a side the saves can't trade.
    /// </summary>
    public TradeResult Request(Trader from, Trader to, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(from.PlayerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (from.PlayerId == to.PlayerId || from.CharacterId == to.CharacterId) return Refused(TradeRefusal.SelfTrade);
        if (_declined.TryGetValue((from.PlayerId, to.PlayerId), out var at))
        {
            if (!DeclineOver(at, context.Tick)) return Refused(TradeRefusal.RecentlyDeclined);
            _declined.Remove((from.PlayerId, to.PlayerId));
        }
        if (CanStart(from, to, context) is var refusal and not TradeRefusal.None) return Refused(refusal);
        if (_requests.TryGetValue(from.PlayerId, out var waiting) && waiting.To.PlayerId == to.PlayerId && !Expired(waiting, context.Tick))
            return new TradeResult(TradeRefusal.None, null) { Repeat = true };
        _requests[from.PlayerId] = new TradeRequest(from, to, context.Tick);
        return new TradeResult(TradeRefusal.None, null);
    }

    /// <summary>
    /// <paramref name="to"/> accepts the waiting request from <paramref name="fromPlayer"/>, which opens the trade (the checks
    /// of <see cref="Request"/> again). Refused with <see cref="TradeRefusal.NoSuchRequest"/> when none waits or it expired.
    /// </summary>
    public TradeResult Accept(Trader to, long fromPlayer, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(to.PlayerId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (!_requests.TryGetValue(fromPlayer, out var request) || request.To.PlayerId != to.PlayerId) return Refused(TradeRefusal.NoSuchRequest);
        if (Expired(request, context.Tick))
        {
            _requests.Remove(fromPlayer);
            return Refused(TradeRefusal.NoSuchRequest);
        }
        // From the answerer's side: the asker is the partner.
        if (CanStart(to, request.From, context) is var refusal and not TradeRefusal.None) return Refused(refusal);
        _requests.Remove(fromPlayer);
        _requests.Remove(to.PlayerId);
        var trade = new Trade(request.From, to);
        _trades[trade.A.PlayerId] = trade;
        _trades[trade.B.PlayerId] = trade;
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>
    /// <paramref name="to"/> turns down the waiting request from <paramref name="fromPlayer"/>, who can't ask
    /// <paramref name="to"/> again until the cooldown (<see cref="TradeLimits.DeclineCooldownTicks"/>) passed.
    /// </summary>
    public TradeRefusal Decline(long to, long fromPlayer, long tick)
    {
        if (!_requests.TryGetValue(fromPlayer, out var request) || request.To.PlayerId != to) return TradeRefusal.NoSuchRequest;
        _requests.Remove(fromPlayer);
        _declined[(fromPlayer, to)] = tick;
        return TradeRefusal.None;
    }

    /// <summary>Adds bag item <paramref name="itemId"/> to the player's offer and freezes it; both sides are unlocked.</summary>
    public TradeResult Offer(long playerId, long itemId, TradeContext context)
    {
        if (Acting(playerId, context, out var trade) is { } refused) return refused;
        var side = trade!.SideOf(playerId);
        var player = side.Trader.Player;
        var bag = player.Items.Inventory;
        var slot = -1;
        for (var i = 0; i < bag.Slots.Count && slot < 0; i++)
            if (bag.Slots[i]?.Id == itemId) slot = i;
        if (slot < 0)
        {
            var refusal = !player.Items.Holds(itemId) ? TradeRefusal.ItemNotHeld
                : player.Items.Inventory.IsUnusableItem(itemId) ? TradeRefusal.Unusable
                : TradeRefusal.NotInBag;
            return Refused(refusal, trade);
        }
        if (bag.IsUnusable(slot)) return Refused(TradeRefusal.Unusable, trade);
        if (side.Offered.Any(o => o.Item.Id == itemId)) return Refused(TradeRefusal.AlreadyOffered, trade);
        if (player.ItemFreeze(itemId) != FreezeReason.None) return Refused(TradeRefusal.ItemFrozen, trade);
        if (side.Offered.Count >= Limits.MaxOfferItems) return Refused(TradeRefusal.OfferFull, trade);
        side.Offered.Add(new OfferedItem(slot, bag.Slots[slot]!));
        player.FreezeItem(itemId, FreezeReason.Trade);
        Unlock(trade);
        trade.Revision++;
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>Takes item <paramref name="itemId"/> out of the player's offer and lifts its trade freeze; both sides are unlocked.</summary>
    public TradeResult Withdraw(long playerId, long itemId, TradeContext context)
    {
        if (Acting(playerId, context, out var trade) is { } refused) return refused;
        var side = trade!.SideOf(playerId);
        var index = side.Offered.FindIndex(o => o.Item.Id == itemId);
        if (index < 0) return Refused(TradeRefusal.NotOffered, trade);
        side.Offered.RemoveAt(index);
        side.Trader.Player.ThawItem(itemId, FreezeReason.Trade);
        Unlock(trade);
        trade.Revision++;
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>
    /// The player locks their side (again: nothing changes). <paramref name="revision"/> is the <see cref="Trade.Revision"/>
    /// the player saw; another one is refused as <see cref="TradeRefusal.Stale"/>.
    /// </summary>
    public TradeResult Lock(long playerId, int revision, TradeContext context)
    {
        if (Acting(playerId, context, out var trade) is { } refused) return refused;
        if (trade!.Revision != revision) return Refused(TradeRefusal.Stale, trade);
        var side = trade.SideOf(playerId);
        if (!side.Locked)
        {
            side.Locked = true;
            trade.Revision++;
        }
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>
    /// The player confirms what they saw at <paramref name="revision"/> (another revision: <see cref="TradeRefusal.Stale"/>),
    /// once both sides locked. The second confirm swaps the items (<see cref="TradeResult.Swap"/>, the trade ends
    /// <see cref="TradeEnd.Completed"/>) or is refused, nothing moving: a frozen side, a side out of town or range, nothing
    /// offered, an offered item changed (it leaves the offer), a bag without room (after the swap, or for the first save
    /// phase), or saves that can't take the trade (the trade ends). A refused swap unlocks both sides.
    /// </summary>
    public TradeResult Confirm(long playerId, int revision, TradeContext context)
    {
        if (Acting(playerId, context, out var trade) is { } refused) return refused;
        if (trade!.Revision != revision) return Refused(TradeRefusal.Stale, trade);
        if (!trade.A.Locked || !trade.B.Locked) return Refused(TradeRefusal.NotLocked, trade);
        var side = trade.SideOf(playerId);
        if (!trade.PartnerOf(playerId).Confirmed)
        {
            if (!side.Confirmed)
            {
                side.Confirmed = true;
                trade.Revision++;
            }
            return new TradeResult(TradeRefusal.None, trade);
        }

        side.Confirmed = true;
        var refusal = SwapProblem(trade, side, context, out var plan);
        if (refusal == TradeRefusal.SavesBlocked)
            return Refused(refusal, trade) with { Ended = End(trade, TradeEnd.SavesBlocked, null) };
        if (refusal != TradeRefusal.None)
        {
            Unlock(trade);
            trade.Revision++;
            return Refused(refusal, trade);
        }
        if (_saves.BeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId, plan!.FirstA, plan.FirstB, plan.SavesFirst) is null)
            return Refused(TradeRefusal.SavesBlocked, trade) with { Ended = End(trade, TradeEnd.SavesBlocked, null) };
        var swap = Swap(trade, plan);
        return new TradeResult(TradeRefusal.None, trade) { Ended = End(trade, TradeEnd.Completed, null), Swap = swap };
    }

    /// <summary>Ends the player's open trade for <paramref name="reason"/> (a cancel, a ready check); nothing moves. Null when there is none.</summary>
    public TradeEnded? Cancel(long playerId, TradeEnd reason = TradeEnd.Cancelled)
    {
        if (reason == TradeEnd.Completed) throw new ArgumentOutOfRangeException(nameof(reason), reason, "only a swap completes a trade");
        return TradeOf(playerId) is { } trade ? End(trade, reason, playerId) : null;
    }

    /// <summary>
    /// The player leaves the server: their open trade ends <see cref="TradeEnd.Disconnected"/>, and their requests (sent and
    /// received), decline cooldowns and rate window go, so nothing of them stays behind.
    /// </summary>
    public TradeEnded? Leave(long playerId)
    {
        var ended = Cancel(playerId, TradeEnd.Disconnected);
        foreach (var (from, request) in _requests.ToList())
            if (from == playerId || request.To.PlayerId == playerId) _requests.Remove(from);
        foreach (var pair in _declined.Keys.ToList())
            if (pair.From == playerId || pair.To == playerId) _declined.Remove(pair);
        _actions.Remove(playerId);
        return ended;
    }

    /// <summary>
    /// Once per tick or on movement: ends every open trade whose sides are no longer both in town, in the world and in range,
    /// were frozen (<see cref="TradeEnd.ReadyCheck"/> for the archway's), or can no longer be saved; drops expired requests
    /// and decline cooldowns.
    /// </summary>
    public IReadOnlyList<TradeEnded> Watch(TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_trades.Count == 0 && _requests.Count == 0 && _declined.Count == 0) return [];
        if (_requests.Count > 0)
            foreach (var (from, request) in _requests.ToList())
                if (Expired(request, context.Tick)) _requests.Remove(from);
        if (_declined.Count > 0)
            foreach (var (pair, at) in _declined.ToList())
                if (DeclineOver(at, context.Tick)) _declined.Remove(pair);
        if (_trades.Count == 0) return [];
        var ended = new List<TradeEnded>();
        foreach (var trade in Trades)
        {
            if (WatchEnd(trade, context) is not { } end) continue;
            ended.Add(End(trade, end.Reason, end.By));
        }
        return ended;
    }

    private (TradeEnd Reason, long? By)? WatchEnd(Trade trade, TradeContext context)
    {
        foreach (var side in new[] { trade.A, trade.B })
            if (side.Trader.Player.PlayerFreeze is var freeze and not FreezeReason.None)
                return (freeze == FreezeReason.DungeonStart ? TradeEnd.ReadyCheck : TradeEnd.PlayerFrozen, side.PlayerId);
        switch (Place(trade.A.Trader, trade.B.Trader, context))
        {
            case TradeRefusal.NotInTown:
                return (TradeEnd.LeftTown, context.InTown.Contains(trade.A.PlayerId) ? trade.B.PlayerId : trade.A.PlayerId);
            case TradeRefusal.NotInWorld or TradeRefusal.OutOfRange:
                return (TradeEnd.OutOfRange, null);
        }
        return _saves.CanBeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId) ? null : (TradeEnd.SavesBlocked, null);
    }

    // The checks every action in a trade starts with: the rate limit, a frozen player, an open trade.
    private TradeResult? Acting(long playerId, TradeContext context, out Trade? trade)
    {
        ArgumentNullException.ThrowIfNull(context);
        trade = TradeOf(playerId);
        if (!TakeAction(playerId, context.Tick)) return Refused(TradeRefusal.RateLimited, trade);
        if (trade is null) return Refused(TradeRefusal.NotTrading);
        if (trade.SideOf(playerId).Trader.Player.PlayerFreeze != FreezeReason.None) return Refused(TradeRefusal.PlayerFrozen, trade);
        return null;
    }

    private TradeRefusal CanStart(Trader self, Trader partner, TradeContext context)
    {
        if (self.Player.PlayerFreeze != FreezeReason.None) return TradeRefusal.PlayerFrozen;
        if (_trades.ContainsKey(self.PlayerId)) return TradeRefusal.AlreadyTrading;
        if (_trades.ContainsKey(partner.PlayerId) || partner.Player.PlayerFreeze != FreezeReason.None) return TradeRefusal.PartnerBusy;
        if (Place(self, partner, context) is var place and not TradeRefusal.None) return place;
        return _saves.CanBeginTrade(self.CharacterId, partner.CharacterId) ? TradeRefusal.None : TradeRefusal.SavesBlocked;
    }

    private TradeRefusal Place(Trader a, Trader b, TradeContext context)
    {
        if (!context.InTown.Contains(a.PlayerId) || !context.InTown.Contains(b.PlayerId)) return TradeRefusal.NotInTown;
        if (!context.Positions.TryGetValue(a.PlayerId, out var pa) || !context.Positions.TryGetValue(b.PlayerId, out var pb)
            || !Finite(pa) || !Finite(pb)) return TradeRefusal.NotInWorld;
        return Vector3.DistanceSquared(pa, pb) <= Limits.Range * Limits.Range ? TradeRefusal.None : TradeRefusal.OutOfRange;

        static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }

    private bool Expired(TradeRequest request, long tick) => tick - request.Tick > Limits.RequestTimeoutTicks;

    // A tick below the decline's (another server's clock) ends the cooldown too.
    private bool DeclineOver(long at, long tick) => tick - at >= Limits.DeclineCooldownTicks || tick < at;

    /// <summary>A checked swap: the items each side receives (with their ids now) and both first save phases.</summary>
    private sealed record SwapPlan(IReadOnlyList<ItemInstance> ToA, IReadOnlyList<ItemInstance> ToB, StoredItems FirstA, StoredItems FirstB, Guid? SavesFirst);

    // Every check of the swap, from the confirming side's view, before anything moves; a changed item leaves its offer here.
    private TradeRefusal SwapProblem(Trade trade, TradeSide confirming, TradeContext context, out SwapPlan? plan)
    {
        plan = null;
        var partner = confirming == trade.A ? trade.B : trade.A;
        if (trade.A.Trader.Player.PlayerFreeze != FreezeReason.None || trade.B.Trader.Player.PlayerFreeze != FreezeReason.None)
            return confirming.Trader.Player.PlayerFreeze != FreezeReason.None ? TradeRefusal.PlayerFrozen : TradeRefusal.PartnerBusy;
        if (Place(trade.A.Trader, trade.B.Trader, context) is var place and not TradeRefusal.None) return place;
        if (trade.A.Offered.Count == 0 && trade.B.Offered.Count == 0) return TradeRefusal.NothingOffered;
        var changed = DropChanged(trade.A) | DropChanged(trade.B);
        if (changed) return TradeRefusal.ItemChanged;
        if (!HasRoom(confirming, partner)) return TradeRefusal.OwnBagFull;
        if (!HasRoom(partner, confirming)) return TradeRefusal.PartnerBagFull;
        if (!_saves.CanBeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId)) return TradeRefusal.SavesBlocked;

        var toA = trade.B.Offered.Select(o => Arriving(trade.A, o.Item, trade.B)).ToList();
        var toB = trade.A.Offered.Select(o => Arriving(trade.B, o.Item, trade.A)).ToList();
        var firstA = FirstPhase(trade.A, toA, out var pastBagA);
        var firstB = FirstPhase(trade.B, toB, out var pastBagB);
        if (firstA is null || firstB is null)
            return (firstA is null) == (confirming == trade.A) ? TradeRefusal.OwnBagFull : TradeRefusal.PartnerBagFull;
        // A side whose received items lie past its bag in its first phase can't use them, so its second phase goes first.
        var savesFirst = pastBagA ? trade.A.Trader.CharacterId : pastBagB ? trade.B.Trader.CharacterId : (Guid?)null;
        plan = new SwapPlan(toA, toB, firstA, firstB, savesFirst);
        return TradeRefusal.None;
    }

    private static bool DropChanged(TradeSide side)
    {
        var player = side.Trader.Player;
        var bag = player.Items.Inventory;
        var changed = side.Offered.Where(o => bag.IsUnusable(o.Slot) || !Equals(bag.Slots[o.Slot], o.Item)).ToList();
        foreach (var offered in changed)
        {
            side.Offered.Remove(offered);
            player.ThawItem(offered.Item.Id, FreezeReason.Trade);
        }
        return changed.Count > 0;
    }

    // Received items each take a slot of their own; the receiver's own offer frees its slots.
    private static bool HasRoom(TradeSide receiver, TradeSide giver) =>
        receiver.Trader.Player.Items.Inventory.FreeSlots + receiver.Offered.Count >= giver.Offered.Count;

    /// <summary>
    /// The side's first save phase: its items as they are (each given item in its own slot) with <paramref name="received"/>
    /// in the free bag slots, then in stored slots past the bag (<paramref name="pastBag"/>); null when the stored slots run out.
    /// </summary>
    private StoredItems? FirstPhase(TradeSide side, IReadOnlyList<ItemInstance> received, out bool pastBag)
    {
        pastBag = false;
        var stored = _session.Save(side.PlayerId);
        var inventory = stored.Inventory.ToList();
        var taken = inventory.Select(s => s.Slot).ToHashSet();
        var bagSize = side.Trader.Player.Items.Inventory.Slots.Count;
        var next = 0;
        foreach (var item in received)
        {
            while (next < ItemTuning.MaxInventorySlots && taken.Contains(next)) next++;
            if (next >= ItemTuning.MaxInventorySlots) return null;
            pastBag |= next >= bagSize;
            taken.Add(next);
            inventory.Add(new StoredSlot(next, item));
        }
        inventory.Sort((x, y) => x.Slot.CompareTo(y.Slot));
        return stored with { Inventory = inventory };
    }

    private TradeSwap Swap(Trade trade, SwapPlan plan)
    {
        var (a, b) = (trade.A, trade.B);
        Take(a);
        Take(b);
        Place(a, plan.ToA);
        Place(b, plan.ToB);
        _saves.Save(a.Trader.CharacterId);
        _saves.Save(b.Trader.CharacterId);
        foreach (var side in new[] { a, b })
        {
            foreach (var offered in side.Offered) side.Trader.Player.ThawItem(offered.Item.Id, FreezeReason.Trade);
            side.Trader.Player.Changed();
        }
        _log?.Invoke($"trade: player {a.PlayerId} gave [{string.Join(", ", a.Offered.Select(o => o.Item.Id))}] and player {b.PlayerId} gave [{string.Join(", ", b.Offered.Select(o => o.Item.Id))}]");
        return new TradeSwap(plan.ToA, plan.ToB);
    }

    // The receiver's own items count too: a copy it already holds (a duplicate) must not land beside it with the same id.
    private ItemInstance Arriving(TradeSide receiver, ItemInstance item, TradeSide giver)
    {
        var items = receiver.Trader.Player.Items;
        if (!items.Holds(item.Id)) return _session.Arriving(receiver.PlayerId, item, giver.PlayerId, _log);
        var renewed = item with { Id = _session.Ids.Issue() };
        _log?.Invoke($"player {receiver.PlayerId}: traded item {item.Id} ({item.DefinitionId}) is also held by this player; given id {renewed.Id}");
        return renewed;
    }

    // The swap check covers what these need (slots as offered, room, ids not held), so a throw here is a broken invariant.
    private static void Take(TradeSide side)
    {
        var bag = side.Trader.Player.Items.Inventory;
        foreach (var offered in side.Offered)
            if (bag.TryTake(offered.Slot, out _) is var refusal and not ItemRefusal.None)
                throw new InvalidOperationException($"a checked offered item couldn't be taken: {refusal}");
    }

    private static void Place(TradeSide side, IReadOnlyList<ItemInstance> received)
    {
        if (side.Trader.Player.Items.Inventory.TryPlaceWhole(received) is var refusal and not ItemRefusal.None)
            throw new InvalidOperationException($"checked received items couldn't be placed: {refusal}");
    }

    private static void Unlock(Trade trade)
    {
        foreach (var side in new[] { trade.A, trade.B })
        {
            side.Locked = false;
            side.Confirmed = false;
        }
    }

    private TradeEnded End(Trade trade, TradeEnd reason, long? by)
    {
        _trades.Remove(trade.A.PlayerId);
        _trades.Remove(trade.B.PlayerId);
        if (reason != TradeEnd.Completed)
            foreach (var side in new[] { trade.A, trade.B })
                foreach (var offered in side.Offered)
                    side.Trader.Player.ThawItem(offered.Item.Id, FreezeReason.Trade);
        return new TradeEnded(trade, reason, by);
    }

    private bool TakeAction(long playerId, long tick)
    {
        if (!_actions.TryGetValue(playerId, out var ticks)) _actions[playerId] = ticks = new Queue<long>();
        // A tick below the newest (another server's clock) starts the window over.
        if (ticks.Count > 0 && tick < ticks.Last()) ticks.Clear();
        while (ticks.Count > 0 && ticks.Peek() <= tick - TradeLimits.WindowTicks) ticks.Dequeue();
        if (ticks.Count >= Limits.MaxActionsPerSecond) return false;
        ticks.Enqueue(tick);
        return true;
    }

    private static TradeResult Refused(TradeRefusal refusal, Trade? trade = null) => new(refusal, trade);
}
