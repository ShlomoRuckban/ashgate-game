using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Requests;

/// <summary>
/// Applies item and skill requests to the server's own <see cref="ServerPlayer"/> with the same engine-free rules the M6
/// windows called from their buttons, taking whether a run is going, where the player is and their level from the server
/// (<see cref="RequestContext"/>, <see cref="ServerPlayer.Level"/>), never from the request. Before any rule: the rate limit,
/// a frozen player, then for an item request that the id is one of the player's own items, in the place the request needs,
/// and not frozen. The client gets the result and, when it changed something, the new state (<see cref="PlayerStateMessages"/>).
/// The caller recomputes what items add to the player (max MP, skill numbers) after a changed result, as the M6 windows did.
/// </summary>
public sealed class RequestHandler
{
    public RequestHandler(RequestLimits? limits = null)
    {
        Limits = (limits ?? new RequestLimits()).Sanitized();
    }

    public RequestLimits Limits { get; }

    public RequestResult Handle(ServerPlayer player, PlayerRequest request, RequestContext context)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        // The live game grants EXP on the shared LevelProgress, so the item level is caught up here whichever path changed it.
        var levelMoved = player.CatchUpItemLevel();
        if (!player.TakeRequest(context.Tick, Limits.MaxPerSecond))
            return Refused(player, request, RequestRefusal.RateLimited) with { Changed = levelMoved };
        if (player.PlayerFreeze is var frozen and not FreezeReason.None)
            return Refused(player, request, RequestRefusal.PlayerFrozen) with { Freeze = frozen, Changed = levelMoved };

        var before = Stamp(player);
        var result = request switch
        {
            DropRequest r when context.Thrown is { } thrown => Throw(player, r, context, thrown),
            DropRequest when context.InDungeon => Refused(player, request, RequestRefusal.DropInDungeon),
            EquipRequest r => Equip(player, r),
            UnequipRequest r => Unequip(player, r),
            SplitRequest r => Split(player, r),
            DropRequest r => Drop(player, r, context),
            EnhanceRequest r => Enhance(player, r, context),
            OpenChestRequest r => OpenChest(player, r),
            PlaceRuneRequest r => PlaceRune(player, r, context),
            RemoveRuneRequest r => RemoveRune(player, r, context),
            UnlockRequest r => Tree(player, r, player.Tree.Unlock(r.SkillId, player.Level.Level, player.Level.SkillPointsEarned)),
            RankUpRequest r => Tree(player, r, player.Tree.RankUp(r.SkillId, player.Level.Level, player.Level.SkillPointsEarned)),
            PickModifierRequest r => Tree(player, r, player.Tree.Pick(r.SkillId, r.ModifierId)),
            ChooseBranchRequest r => Tree(player, r, player.Tree.ChooseBranch(r.Branch, player.Level.Level)),
            ResetTreeRequest r => Reset(player, r, context),
            SetSkillbarSlotRequest r => Result(player, r, RefusalMap.From(player.Bar.Assign(r.Slot, r.SkillId))),
            ClearSkillbarSlotRequest r => ClearSlot(player, r),
            _ => throw new ArgumentException($"unknown request {request.GetType().Name}", nameof(request)),
        };
        var changed = !Stamp(player).Equals(before);
        if (changed) player.Changed();
        return result with { Revision = player.Revision, Changed = changed || levelMoved };
    }

    private static RequestResult Result(ServerPlayer player, PlayerRequest request, RequestRefusal refusal) => new(request.Kind, refusal, player.Revision);

    private static RequestResult Refused(ServerPlayer player, PlayerRequest request, RequestRefusal refusal) => Result(player, request, refusal);

    private enum Place { Bag, Worn, Board }

    /// <summary>Where this player holds item <paramref name="id"/>: a bag slot, a worn slot or a board slot.</summary>
    private static bool TryFind(PlayerItems items, long id, out Place place, out int slot, out string wornSlot)
    {
        place = Place.Bag;
        slot = -1;
        wornSlot = "";
        for (var i = 0; i < items.Inventory.Slots.Count; i++)
            if (items.Inventory.Slots[i]?.Id == id) { slot = i; return true; }
        foreach (var s in items.Equipment.SlotIds)
            if (items.Equipment.In(s)?.Id == id) { place = Place.Worn; wornSlot = s; return true; }
        for (var i = 0; i < items.RuneBoard.Slots.Count; i++)
            if (items.RuneBoard.Slots[i]?.Id == id) { place = Place.Board; slot = i; return true; }
        return false;
    }

    /// <summary>
    /// Null when item <paramref name="id"/> is the player's, in one of <paramref name="allowed"/>, and not frozen; else the refusal.
    /// </summary>
    private static RequestResult? CheckItem(ServerPlayer player, PlayerRequest request, long id, out Place place, out int slot, out string wornSlot, params Place[] allowed)
    {
        // The player's own item kept aside past the data's slots (Outside) is in no slot a rule can name: unusable, not someone else's.
        if (!TryFind(player.Items, id, out place, out slot, out wornSlot))
            return Refused(player, request, player.Items.Holds(id) ? RequestRefusal.Unusable : RequestRefusal.ItemNotHeld);
        if (!allowed.Contains(place)) return Refused(player, request, RequestRefusal.WrongPlace);
        return Frozen(player, request, id);
    }

    private static RequestResult? Frozen(ServerPlayer player, PlayerRequest request, long id) =>
        player.ItemFreeze(id) is var reason and not FreezeReason.None
            ? Refused(player, request, RequestRefusal.ItemFrozen) with { Freeze = reason }
            : null;

    /// <summary>
    /// A frozen bag stack of one of <paramref name="definitionIds"/> (a material a cost or an add would change), or null. For an
    /// add (<paramref name="adding"/>), a thrown item's reserved slot doesn't count: nothing merges into it.
    /// </summary>
    private static RequestResult? FrozenStackOf(ServerPlayer player, PlayerRequest request, IEnumerable<string> definitionIds, bool adding = false)
    {
        var ids = definitionIds.ToHashSet(StringComparer.Ordinal);
        foreach (var item in player.Items.Inventory.Slots)
            if (item is not null && ids.Contains(item.DefinitionId) && !(adding && player.IsReservedForThrow(item.Id))
                && Frozen(player, request, item.Id) is { } refused) return refused;
        return null;
    }

    private static RequestResult Equip(ServerPlayer player, EquipRequest r)
    {
        var items = player.Items;
        if (CheckItem(player, r, r.ItemId, out _, out var slot, out _, Place.Bag) is { } refused) return refused;
        // The gear worn in that slot swaps into the bag, so it changes too.
        if (items.Inventory.Catalog.TryGet(items.Inventory.Slots[slot]!.DefinitionId, out var definition)
            && items.Equipment.In(definition.Slot) is { } worn && Frozen(player, r, worn.Id) is { } wornFrozen) return wornFrozen;
        return Result(player, r, RefusalMap.From(items.Equipment.TryEquip(slot)));
    }

    private static RequestResult Unequip(ServerPlayer player, UnequipRequest r)
    {
        if (CheckItem(player, r, r.ItemId, out _, out _, out var wornSlot, Place.Worn) is { } refused) return refused;
        return Result(player, r, RefusalMap.From(player.Items.Equipment.TryUnequip(wornSlot)));
    }

    private static RequestResult Split(ServerPlayer player, SplitRequest r)
    {
        if (CheckItem(player, r, r.ItemId, out _, out var slot, out _, Place.Bag) is { } refused) return refused;
        if (player.Items.Inventory.Ids.IsExhausted) return Refused(player, r, RequestRefusal.NoItemIds);
        var refusal = player.Items.Inventory.TrySplit(slot, r.Count, out var newSlot);
        return Result(player, r, RefusalMap.From(refusal)) with { Slot = refusal == ItemRefusal.None ? newSlot : -1 };
    }

    private static RequestResult Drop(ServerPlayer player, DropRequest r, RequestContext context)
    {
        if (CheckItem(player, r, r.ItemId, out _, out var slot, out _, Place.Bag) is { } refused) return refused;
        if (context.InTown) return Refused(player, r, RequestRefusal.DropInTown);
        if (context.FloorClosing) return Refused(player, r, RequestRefusal.FloorClosing);
        if (context.Drop is not { Area: { IsValid: true } area } spot || !float.IsFinite(spot.Feet.X) || !float.IsFinite(spot.Feet.Y)
            || !float.IsFinite(spot.Feet.Z)) return Refused(player, r, RequestRefusal.NoGroundHere);
        var refusal = spot.Floor.DropFromInventory(player.PlayerId, player.Items.Inventory, slot, r.Count, spot.Feet, area, context.Tick, out var drop);
        return Result(player, r, RefusalMap.From(refusal)) with { Dropped = refusal == ItemRefusal.None ? drop : null };
    }

    /// <summary>A dungeon drop: the item leaves the bag for the floor, tracked so a taker never loses it (<see cref="Loot.ThrownItems"/>).</summary>
    private static RequestResult Throw(ServerPlayer player, DropRequest r, RequestContext context, Loot.ThrownItems thrown)
    {
        if (CheckItem(player, r, r.ItemId, out _, out var slot, out _, Place.Bag) is { } refused) return refused;
        if (context.InTown) return Refused(player, r, RequestRefusal.DropInTown);
        if (context.SavesBlocked) return Refused(player, r, RequestRefusal.SavesBlocked);
        if (context.FloorClosing) return Refused(player, r, RequestRefusal.FloorClosing);
        if (context.Drop is not { Area: { IsValid: true } area } spot || !float.IsFinite(spot.Feet.X) || !float.IsFinite(spot.Feet.Y)
            || !float.IsFinite(spot.Feet.Z)) return Refused(player, r, RequestRefusal.NoGroundHere);
        if (!ReferenceEquals(spot.Floor, thrown.Floor)) throw new ArgumentException("the drop spot's floor isn't the thrown items' floor", nameof(context));
        var refusal = thrown.Throw(player, slot, r.Count, spot.Feet, area, context.Tick, out var drop);
        return Result(player, r, refusal) with { Dropped = drop };
    }

    private static RequestResult Enhance(ServerPlayer player, EnhanceRequest r, RequestContext context)
    {
        var items = player.Items;
        if (CheckItem(player, r, r.ItemId, out var place, out var slot, out var wornSlot, Place.Bag, Place.Worn) is { } refused) return refused;
        var item = place == Place.Bag ? items.Inventory.Slots[slot]! : items.Equipment.In(wornSlot)!;
        // Only an attempt that would go ahead uses materials; a refused one keeps its own reason, as the window showed.
        if (Enhancement.Offer(items.Inventory, item, context.RunActive).CanAttempt
            && FrozenStackOf(player, r, [items.Inventory.Catalog.Enhancement.MaterialId]) is { } materialFrozen) return materialFrozen;
        var result = place == Place.Bag
            ? Enhancement.TryEnhance(items.Inventory, slot, player.Enhancement, context.RunActive)
            : Enhancement.TryEnhanceWorn(items.Equipment, wornSlot, player.Enhancement, context.RunActive);
        return Result(player, r, RefusalMap.From(result.Refusal)) with { Enhance = result.Attempted ? EnhanceOutcome.From(result) : null };
    }

    private static RequestResult OpenChest(ServerPlayer player, OpenChestRequest r)
    {
        var items = player.Items;
        var pending = items.PendingChests;
        var anyFull = false;
        RequestResult? firstFrozen = null;
        var index = r.Index ?? FirstOpenable(player, r, out anyFull, out firstFrozen);
        if (r.Index is null && firstFrozen is not null && index < 0) return firstFrozen;
        // Contents merge into bag stacks of their kind, so a chest that would open must not touch a frozen stack.
        if (pending.CanOpen(index, items.Inventory) == ItemRefusal.None)
        {
            if (FrozenChestStack(player, r, index) is { } frozen) return frozen;
            if (items.Inventory.Ids.Remaining < pending.Chests[index].Contents.Count) return Refused(player, r, RequestRefusal.NoItemIds);
        }
        var refusal = pending.TryOpen(index, items.Inventory, out var opened);
        // The inventory window said "no room" when any chest was refused only for room, whatever the oldest one's reason.
        if (r.Index is null && refusal != ItemRefusal.None && anyFull) refusal = ItemRefusal.InventoryFull;
        return Result(player, r, RefusalMap.From(refusal)) with { Opened = opened };
    }

    private static RequestResult? FrozenChestStack(ServerPlayer player, PlayerRequest r, int index) =>
        FrozenStackOf(player, r, player.Items.PendingChests.Chests[index].Contents.Select(c => c.DefinitionId), adding: true);

    /// <summary>
    /// The oldest pending chest that fits and touches no frozen stack, as the inventory window chose. When none does: 0 (the
    /// oldest, whose refusal is then shown, or <see cref="ItemRefusal.InventoryFull"/> when <paramref name="anyFull"/>: some
    /// chest is refused only for room); or -1 when some chest fits but only a frozen stack stops it, whose refusal is <paramref name="firstFrozen"/>.
    /// </summary>
    private static int FirstOpenable(ServerPlayer player, PlayerRequest r, out bool anyFull, out RequestResult? firstFrozen)
    {
        var items = player.Items;
        var pending = items.PendingChests;
        anyFull = false;
        firstFrozen = null;
        for (var i = 0; i < pending.Chests.Count; i++)
        {
            var refusal = pending.CanOpen(i, items.Inventory);
            if (refusal == ItemRefusal.None)
            {
                if (FrozenChestStack(player, r, i) is { } frozen)
                {
                    firstFrozen ??= frozen;
                    continue;
                }
                anyFull = false;
                return i;
            }
            anyFull |= refusal == ItemRefusal.InventoryFull;
        }
        return firstFrozen is null ? 0 : -1;
    }

    private static RequestResult PlaceRune(ServerPlayer player, PlaceRuneRequest r, RequestContext context)
    {
        if (CheckItem(player, r, r.ItemId, out _, out var slot, out _, Place.Bag) is { } refused) return refused;
        var refusal = player.Items.RuneBoard.TryPlace(slot, context.RunActive, out var boardSlot);
        return Result(player, r, RefusalMap.From(refusal)) with { Slot = refusal == ItemRefusal.None ? boardSlot : -1 };
    }

    private static RequestResult RemoveRune(ServerPlayer player, RemoveRuneRequest r, RequestContext context)
    {
        if (CheckItem(player, r, r.ItemId, out _, out var boardSlot, out _, Place.Board) is { } refused) return refused;
        return Result(player, r, RefusalMap.From(player.Items.RuneBoard.TryRemove(boardSlot, context.RunActive)));
    }

    // A rank or a branch can be what a kept row was waiting for.
    private static RequestResult Tree(ServerPlayer player, PlayerRequest r, SkillTreeResult result)
    {
        if (result == SkillTreeResult.Done) player.RestoreKeptSkills();
        return Result(player, r, RefusalMap.From(result));
    }

    private static RequestResult Reset(ServerPlayer player, ResetTreeRequest r, RequestContext context)
    {
        var result = player.Tree.Reset(context.RunActive, out var unlearned);
        // A kept row that only lacked points fits once the reset frees them.
        if (result == SkillTreeResult.Done) player.RestoreKeptSkills();
        return Result(player, r, RefusalMap.From(result)) with { Unlearned = unlearned };
    }

    private static RequestResult ClearSlot(ServerPlayer player, ClearSkillbarSlotRequest r)
    {
        if (r.Slot < 1 || r.Slot > Skillbar.SlotCount) return Refused(player, r, RequestRefusal.BadSlot);
        return Result(player, r, player.Bar.Clear(r.Slot) ? RequestRefusal.None : RequestRefusal.SlotAlreadyEmpty);
    }

    /// <summary>What a request can change: the item holders' revisions and the skill state as the client is sent it.</summary>
    private static (int, int, int, int, SkillStateMessage) Stamp(ServerPlayer player)
    {
        var items = player.Items;
        return (items.Inventory.Revision, items.Equipment.Revision, items.RuneBoard.Revision, items.PendingChests.Revision,
            PlayerStateMessages.Skills(player) with { Revision = 0 });
    }
}
