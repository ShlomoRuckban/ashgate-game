using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Trading;

/// <summary>
/// Trades between two players on one server (plan assumption 11): a request and its answer, then each side offers and
/// withdraws bag items (not worn gear, placed runes or unusable stored items), both lock (any offer change unlocks both),
/// both confirm, and the items swap in one step when both bags have room for what they receive once their own offer is
/// gone; else the confirm is refused with a reason and both sides are unlocked. A lock or confirm names the offer revision
/// the client saw, so one sent before the last offer change is refused (<see cref="TradeRefusal.Stale"/>). Items
/// keep their ids and arrive whole (a stack doesn't merge into stacks of its kind). An offered item is frozen
/// (<see cref="FreezeReason.Trade"/>), so the item requests refuse to change it, and confirm re-checks every offered item
/// is still in its slot as offered. Town, position and range come from the caller (<see cref="TradeContext"/>): a trade
/// starts within <see cref="TradeLimits.Range"/> and stays open within <see cref="TradeLimits.KeepRange"/>;
/// <see cref="Watch"/> ends a trade whose sides left town, moved apart or were frozen, and <see cref="Leave"/> ends a
/// leaving player's. A swap saves both characters in two phases through
/// <see cref="CharacterSaves.BeginTrade(Guid, Guid, StoredItems, StoredItems, Guid?)"/>: first each record as it was with
/// the received items added (each given item stays in its slot, the received ones take the free bag slots, then stored
/// slots past the bag), then both after the swap. A side whose received items needed slots past the bag saves its second
/// phase first, and a swap that would put both sides' received items past their bags is refused, so a crash anywhere
/// leaves every traded item in a usable slot of some stored record. A side can't start a trade until its last trade's
/// saves finished, so an item is in at most two stored records (its giver's and its receiver's). Cooldowns and the rate
/// limit count per character, so a relog (a new player id) doesn't clear them. Not thread-safe (the server's main
/// thread). Cost: a confirm copies both players' stored items once; <see cref="Watch"/> (each tick) checks each open
/// trade, request and cooldown once and drops the old ticks of each character's rate window (at most
/// <see cref="TradeLimits.MaxActionsPerSecond"/>), copies nothing, and allocates only the list of trades it ended
/// (estimates, unmeasured).
/// </summary>
public sealed class TradeRules
{
    private readonly CharacterSaves _saves;
    private readonly ItemSession _session;
    private readonly Action<string>? _log;
    private readonly Dictionary<long, Trade> _trades = [];
    private readonly Dictionary<long, TradeRequest> _requests = [];
    // Keyed by character, not player id: a relog gets a new player id and must not clear these.
    private readonly Dictionary<(Guid From, Guid To), long> _declined = [];
    private readonly Dictionary<(Guid From, Guid To), long> _prompted = [];
    private readonly Dictionary<Guid, RateWindow> _actions = [];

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

    /// <summary>Nothing open, waiting or cooling down: <see cref="Watch"/> would do nothing.</summary>
    public bool Idle => _trades.Count == 0 && _requests.Count == 0 && _declined.Count == 0 && _prompted.Count == 0 && _actions.Count == 0;

    /// <summary>
    /// <paramref name="from"/> asks <paramref name="to"/> to trade; a request from <paramref name="from"/> to someone else
    /// still waiting is replaced. The same request again within the prompt cooldown changes nothing
    /// (<see cref="TradeResult.Repeat"/>: no new prompt); after it, it prompts again and the request's timeout starts over. Refused for a rate limit, the same player, a frozen or busy side, <paramref name="to"/> declining
    /// <paramref name="from"/> within the cooldown, <paramref name="from"/> prompting <paramref name="to"/> again within the
    /// prompt cooldown (<see cref="TradeRefusal.AskedRecently"/>, also with a request to someone else in between), a place
    /// check (<see cref="TradeRefusal.NotInTown"/>, <see cref="TradeRefusal.NotInWorld"/>, <see cref="TradeRefusal.OutOfRange"/>,
    /// at <see cref="TradeLimits.Range"/>) or a side the saves can't trade (also one whose last trade's saves haven't
    /// finished). When <paramref name="to"/>'s own request to <paramref name="from"/> is waiting, this accepts it: the
    /// trade opens, with <paramref name="to"/> as its asker (<see cref="TradeResult.Trade"/>).
    /// </summary>
    public TradeResult Request(Trader from, Trader to, TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(context);
        if (!TakeAction(from.CharacterId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (from.PlayerId == to.PlayerId || from.CharacterId == to.CharacterId) return Refused(TradeRefusal.SelfTrade);
        if (CanStart(from, to, context) is var refusal and not TradeRefusal.None) return Refused(refusal);
        if (_requests.TryGetValue(to.PlayerId, out var theirs) && theirs.To.PlayerId == from.PlayerId && !Expired(theirs, context.Tick))
            return new TradeResult(TradeRefusal.None, Open(to, from));
        var pair = (from.CharacterId, to.CharacterId);
        if (_declined.TryGetValue(pair, out var declined))
        {
            if (!Over(declined, context.Tick, Limits.DeclineCooldownTicks)) return Refused(TradeRefusal.RecentlyDeclined);
            _declined.Remove(pair);
        }
        if (_requests.TryGetValue(from.PlayerId, out var waiting) && waiting.To.PlayerId == to.PlayerId && !Expired(waiting, context.Tick)
            && _prompted.TryGetValue(pair, out var last) && !Over(last, context.Tick, Limits.PromptCooldownTicks))
            return new TradeResult(TradeRefusal.None, null) { Repeat = true };
        if (_prompted.TryGetValue(pair, out var prompted))
        {
            if (!Over(prompted, context.Tick, Limits.PromptCooldownTicks)) return Refused(TradeRefusal.AskedRecently);
            _prompted.Remove(pair);
        }
        _requests[from.PlayerId] = new TradeRequest(from, to, context.Tick);
        _prompted[pair] = context.Tick;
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
        if (!TakeAction(to.CharacterId, context.Tick)) return Refused(TradeRefusal.RateLimited);
        if (!_requests.TryGetValue(fromPlayer, out var request) || request.To.PlayerId != to.PlayerId) return Refused(TradeRefusal.NoSuchRequest);
        if (Expired(request, context.Tick))
        {
            _requests.Remove(fromPlayer);
            return Refused(TradeRefusal.NoSuchRequest);
        }
        // From the answerer's side: the asker is the partner.
        if (CanStart(to, request.From, context) is var refusal and not TradeRefusal.None) return Refused(refusal);
        return new TradeResult(TradeRefusal.None, Open(request.From, to));
    }

    // Opens a checked request's trade; both sides' waiting requests go. The answerer is the Trader of the current call.
    private Trade Open(Trader asker, Trader answerer)
    {
        _requests.Remove(asker.PlayerId);
        _requests.Remove(answerer.PlayerId);
        var trade = new Trade(asker, answerer);
        _trades[trade.A.PlayerId] = trade;
        _trades[trade.B.PlayerId] = trade;
        return trade;
    }

    /// <summary>
    /// <paramref name="to"/> turns down the waiting request from <paramref name="fromPlayer"/>, who can't ask
    /// <paramref name="to"/> again until the cooldown (<see cref="TradeLimits.DeclineCooldownTicks"/>) passed. Counts toward
    /// <paramref name="to"/>'s rate limit.
    /// </summary>
    public TradeRefusal Decline(Trader to, long fromPlayer, long tick)
    {
        ArgumentNullException.ThrowIfNull(to);
        if (!TakeAction(to.CharacterId, tick)) return TradeRefusal.RateLimited;
        if (!_requests.TryGetValue(fromPlayer, out var request) || request.To.PlayerId != to.PlayerId) return TradeRefusal.NoSuchRequest;
        _requests.Remove(fromPlayer);
        _declined[(request.From.CharacterId, to.CharacterId)] = tick;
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
        trade.OfferRevision++;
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
        trade.OfferRevision++;
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>
    /// The player locks their side (again: nothing changes). <paramref name="revision"/> is the
    /// <see cref="Trade.OfferRevision"/> the player saw; another one is refused as <see cref="TradeRefusal.Stale"/>.
    /// </summary>
    public TradeResult Lock(long playerId, int revision, TradeContext context)
    {
        if (Acting(playerId, context, out var trade) is { } refused) return refused;
        if (trade!.OfferRevision != revision) return Refused(TradeRefusal.Stale, trade);
        var side = trade.SideOf(playerId);
        if (!side.Locked)
        {
            side.Locked = true;
            trade.Revision++;
        }
        return new TradeResult(TradeRefusal.None, trade);
    }

    /// <summary>
    /// The player confirms the offers they saw at <paramref name="revision"/> (another <see cref="Trade.OfferRevision"/>:
    /// <see cref="TradeRefusal.Stale"/>), once both sides locked. The second confirm swaps the items (<see cref="TradeResult.Swap"/>, the trade ends
    /// <see cref="TradeEnd.Completed"/>) or is refused, nothing moving: a frozen side, a side out of town or range, nothing
    /// offered, an offered item changed (it leaves the offer), a bag without room (after the swap, for the first save phase,
    /// or both bags too full to take the received items in their first phases), or saves that can't take the trade (the
    /// trade ends). A refused swap unlocks both sides and issues no item id.
    /// </summary>
    public TradeResult Confirm(long playerId, int revision, TradeContext context)
    {
        if (Acting(playerId, context, out var trade) is { } refused) return refused;
        if (trade!.OfferRevision != revision) return Refused(TradeRefusal.Stale, trade);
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
        // The swap check just asked CanBeginTrade, so a refusal here is a broken invariant (nothing moved yet).
        if (_saves.BeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId, plan!.FirstA, plan.FirstB, plan.SavesFirst) is null)
            throw new InvalidOperationException("the saves refused a checked trade");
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
    /// The player leaves the server: their open trade ends <see cref="TradeEnd.Disconnected"/> and their requests (sent and
    /// received) go. Their cooldowns and rate window stay (by character, so a relog doesn't clear them) until
    /// <see cref="Watch"/> finds them over.
    /// </summary>
    public TradeEnded? Leave(long playerId)
    {
        var ended = Cancel(playerId, TradeEnd.Disconnected);
        foreach (var (from, request) in _requests)
            if (from == playerId || request.To.PlayerId == playerId) _requests.Remove(from);
        return ended;
    }

    /// <summary>
    /// Once per tick or on movement: ends every open trade whose sides are no longer both in town, in the world and within
    /// <see cref="TradeLimits.KeepRange"/>, were frozen (<see cref="TradeEnd.ReadyCheck"/> for the archway's), or can no
    /// longer be saved; drops expired requests, cooldowns that passed and rate windows with nothing left in them. Allocates
    /// only the list of trades it ended (none: a shared empty list).
    /// </summary>
    public IReadOnlyList<TradeEnded> Watch(TradeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var tick = context.Tick;
        if (Idle) return [];
        // Removing while enumerating a dictionary leaves the enumerator valid, so nothing is copied.
        foreach (var (from, request) in _requests)
            if (Expired(request, tick)) _requests.Remove(from);
        foreach (var (pair, at) in _declined)
            if (Over(at, tick, Limits.DeclineCooldownTicks)) _declined.Remove(pair);
        foreach (var (pair, at) in _prompted)
            if (Over(at, tick, Limits.PromptCooldownTicks)) _prompted.Remove(pair);
        foreach (var (character, window) in _actions)
        {
            var ticks = window.Ticks;
            while (ticks.Count > 0 && ticks.Peek() <= tick - TradeLimits.WindowTicks) ticks.Dequeue();
            if (ticks.Count == 0) _actions.Remove(character);
        }
        if (_trades.Count == 0) return [];
        List<TradeEnded>? ended = null;
        // Each trade is listed under both players; it's looked at under its asker's id only.
        foreach (var (playerId, trade) in _trades)
        {
            if (playerId != trade.A.PlayerId || WatchEnd(trade, context) is not { } end) continue;
            (ended ??= []).Add(End(trade, end.Reason, end.By));
        }
        if (ended is null) return [];
        return ended;
    }

    private (TradeEnd Reason, long? By)? WatchEnd(Trade trade, TradeContext context)
    {
        if ((Frozen(trade.A) ?? Frozen(trade.B)) is { } frozen) return frozen;
        switch (Place(trade.A.Trader, trade.B.Trader, context, Limits.KeepRange))
        {
            case TradeRefusal.NotInTown:
                return (TradeEnd.LeftTown, context.InTown.Contains(trade.A.PlayerId) ? trade.B.PlayerId : trade.A.PlayerId);
            case TradeRefusal.NotInWorld or TradeRefusal.OutOfRange:
                return (TradeEnd.OutOfRange, null);
        }
        return _saves.CanBeginTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId) ? null : (TradeEnd.SavesBlocked, null);

        static (TradeEnd Reason, long? By)? Frozen(TradeSide side) => side.Trader.Player.PlayerFreeze switch
        {
            FreezeReason.None => null,
            FreezeReason.DungeonStart => (TradeEnd.ReadyCheck, side.PlayerId),
            _ => (TradeEnd.PlayerFrozen, side.PlayerId),
        };
    }

    // The checks every action in a trade starts with: an open trade (outside one there's no character to count it for),
    // the rate limit, a frozen player.
    private TradeResult? Acting(long playerId, TradeContext context, out Trade? trade)
    {
        ArgumentNullException.ThrowIfNull(context);
        trade = TradeOf(playerId);
        if (trade is null) return Refused(TradeRefusal.NotTrading);
        if (!TakeAction(trade.SideOf(playerId).Trader.CharacterId, context.Tick)) return Refused(TradeRefusal.RateLimited, trade);
        if (trade.SideOf(playerId).Trader.Player.PlayerFreeze != FreezeReason.None) return Refused(TradeRefusal.PlayerFrozen, trade);
        return null;
    }

    private TradeRefusal CanStart(Trader self, Trader partner, TradeContext context)
    {
        if (self.Player.PlayerFreeze != FreezeReason.None) return TradeRefusal.PlayerFrozen;
        if (Trading(self)) return TradeRefusal.AlreadyTrading;
        if (Trading(partner) || partner.Player.PlayerFreeze != FreezeReason.None) return TradeRefusal.PartnerBusy;
        if (Place(self, partner, context, Limits.Range) is var place and not TradeRefusal.None) return place;
        return SavesCanTrade(self.CharacterId, partner.CharacterId) ? TradeRefusal.None : TradeRefusal.SavesBlocked;
    }

    // By character too: a replacing join gives the same character a new player id while its old trade may still be open.
    private bool Trading(Trader trader)
    {
        if (_trades.ContainsKey(trader.PlayerId)) return true;
        foreach (var trade in _trades.Values)
            if (trade.A.Trader.CharacterId == trader.CharacterId || trade.B.Trader.CharacterId == trader.CharacterId) return true;
        return false;
    }

    // A side whose last trade's saves haven't finished can't start another: a chain of unsettled trades could leave an item
    // in three stored records after a crash (and a blocked save would spread along the chain).
    private bool SavesCanTrade(Guid a, Guid b) => _saves.CanBeginTrade(a, b) && !_saves.InOpenTrade(a) && !_saves.InOpenTrade(b);

    private static TradeRefusal Place(Trader a, Trader b, TradeContext context, float range)
    {
        if (!context.InTown.Contains(a.PlayerId) || !context.InTown.Contains(b.PlayerId)) return TradeRefusal.NotInTown;
        if (!context.Positions.TryGetValue(a.PlayerId, out var pa) || !context.Positions.TryGetValue(b.PlayerId, out var pb)
            || !Finite(pa) || !Finite(pb)) return TradeRefusal.NotInWorld;
        return Vector3.DistanceSquared(pa, pb) <= range * range ? TradeRefusal.None : TradeRefusal.OutOfRange;

        static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }

    private bool Expired(TradeRequest request, long tick) => tick - request.Tick > Limits.RequestTimeoutTicks;

    // A tick below the cooldown's start (another server's clock) ends it too.
    private static bool Over(long at, long tick, int ticks) => tick - at >= ticks || tick < at;

    /// <summary>A checked swap: the items each side receives (with their ids now) and both first save phases.</summary>
    private sealed record SwapPlan(IReadOnlyList<ItemInstance> ToA, IReadOnlyList<ItemInstance> ToB, StoredItems FirstA, StoredItems FirstB, Guid? SavesFirst);

    // Every check of the swap, from the confirming side's view, before anything moves; a changed item leaves its offer here.
    private TradeRefusal SwapProblem(Trade trade, TradeSide confirming, TradeContext context, out SwapPlan? plan)
    {
        plan = null;
        var partner = confirming == trade.A ? trade.B : trade.A;
        if (trade.A.Trader.Player.PlayerFreeze != FreezeReason.None || trade.B.Trader.Player.PlayerFreeze != FreezeReason.None)
            return confirming.Trader.Player.PlayerFreeze != FreezeReason.None ? TradeRefusal.PlayerFrozen : TradeRefusal.PartnerBusy;
        if (Place(trade.A.Trader, trade.B.Trader, context, Limits.KeepRange) is var place and not TradeRefusal.None) return place;
        if (trade.A.Offered.Count == 0 && trade.B.Offered.Count == 0) return TradeRefusal.NothingOffered;
        var changed = DropChanged(trade.A) | DropChanged(trade.B);
        if (changed)
        {
            trade.OfferRevision++;
            return TradeRefusal.ItemChanged;
        }
        if (!HasRoom(confirming, partner)) return TradeRefusal.OwnBagFull;
        if (!HasRoom(partner, confirming)) return TradeRefusal.PartnerBagFull;

        var storedA = _session.Save(trade.A.PlayerId);
        var storedB = _session.Save(trade.B.PlayerId);
        var slotsA = FirstPhaseSlots(trade.A, storedA, trade.B.Offered.Count, out var pastBagA);
        var slotsB = FirstPhaseSlots(trade.B, storedB, trade.A.Offered.Count, out var pastBagB);
        if (slotsA is null || slotsB is null)
            return (slotsA is null) == (confirming == trade.A) ? TradeRefusal.OwnBagFull : TradeRefusal.PartnerBagFull;
        // Both past their bags: whichever second phase goes first, a crash after it leaves the other side's received items
        // only past a bag. Named for the side with fewer free slots (the confirming one on a tie).
        if (pastBagA && pastBagB)
            return partner.Trader.Player.Items.Inventory.FreeSlots < confirming.Trader.Player.Items.Inventory.FreeSlots
                ? TradeRefusal.PartnerBagFull : TradeRefusal.OwnBagFull;
        if (!SavesCanTrade(trade.A.Trader.CharacterId, trade.B.Trader.CharacterId)) return TradeRefusal.SavesBlocked;

        // Every refusal is behind us: only now are new ids issued (and logged).
        var toA = trade.B.Offered.Select(o => Arriving(trade.A, o.Item, trade.B)).ToList();
        var toB = trade.A.Offered.Select(o => Arriving(trade.B, o.Item, trade.A)).ToList();
        // A side whose received items lie past its bag in its first phase can't use them, so its second phase goes first.
        var savesFirst = pastBagA ? trade.A.Trader.CharacterId : pastBagB ? trade.B.Trader.CharacterId : (Guid?)null;
        plan = new SwapPlan(toA, toB, FirstPhase(storedA, slotsA, toA), FirstPhase(storedB, slotsB, toB), savesFirst);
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
    /// The stored slots the side's first save phase lays <paramref name="count"/> received items in: its items stay as they
    /// are (each given item in its own slot), the received ones take the free bag slots, then stored slots past the bag
    /// (<paramref name="pastBag"/>); null when the stored slots run out.
    /// </summary>
    private static List<int>? FirstPhaseSlots(TradeSide side, StoredItems stored, int count, out bool pastBag)
    {
        pastBag = false;
        var taken = stored.Inventory.Select(s => s.Slot).ToHashSet();
        var bagSize = side.Trader.Player.Items.Inventory.Slots.Count;
        var slots = new List<int>(count);
        var next = 0;
        for (var i = 0; i < count; i++)
        {
            while (next < ItemTuning.MaxInventorySlots && taken.Contains(next)) next++;
            if (next >= ItemTuning.MaxInventorySlots) return null;
            pastBag |= next >= bagSize;
            slots.Add(next++);
        }
        return slots;
    }

    private static StoredItems FirstPhase(StoredItems stored, List<int> slots, IReadOnlyList<ItemInstance> received)
    {
        var inventory = stored.Inventory.ToList();
        for (var i = 0; i < received.Count; i++) inventory.Add(new StoredSlot(slots[i], received[i]));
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

    private bool TakeAction(Guid characterId, long tick)
    {
        if (!_actions.TryGetValue(characterId, out var window)) _actions[characterId] = window = new RateWindow();
        var ticks = window.Ticks;
        // A tick below the newest (another server's clock) starts the window over.
        if (ticks.Count > 0 && tick < window.Newest) ticks.Clear();
        while (ticks.Count > 0 && ticks.Peek() <= tick - TradeLimits.WindowTicks) ticks.Dequeue();
        if (ticks.Count >= Limits.MaxActionsPerSecond) return false;
        ticks.Enqueue(tick);
        window.Newest = tick;
        return true;
    }

    // The newest tick is kept beside the queue: Queue has no allocation-free way to read its last element.
    private sealed class RateWindow
    {
        public readonly Queue<long> Ticks = new();
        public long Newest;
    }

    private static TradeResult Refused(TradeRefusal refusal, Trade? trade = null) => new(refusal, trade);
}
