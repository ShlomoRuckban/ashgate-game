using System.Numerics;
using Ashgate.Combat.Items;

namespace Ashgate.Combat.Loot;

/// <summary>A rectangle on the floor (X and Z, metres), edges included: a room drops land in, or a blocked area such as a pillar.</summary>
public readonly record struct GroundBounds(float MinX, float MinZ, float MaxX, float MaxZ)
{
    /// <summary>True when every edge is a finite number and each min is at most its max.</summary>
    public bool IsValid => float.IsFinite(MinX) && float.IsFinite(MinZ) && float.IsFinite(MaxX) && float.IsFinite(MaxZ) && MinX <= MaxX && MinZ <= MaxZ;

    public bool Contains(float x, float z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;

    /// <summary>
    /// The rectangle moved in by <paramref name="margin"/> on every side (out for a negative margin). An axis narrower than twice
    /// the margin shrinks to its middle line, so the result stays valid.
    /// </summary>
    public GroundBounds Inset(float margin)
    {
        static (float Min, float Max) Axis(float min, float max, float m)
        {
            if (max - min >= 2 * m) return (min + m, max - m);
            var mid = (min + max) / 2;
            return (mid, mid);
        }
        var (minX, maxX) = Axis(MinX, MaxX, margin);
        var (minZ, maxZ) = Axis(MinZ, MaxZ, margin);
        return new GroundBounds(minX, minZ, maxX, maxZ);
    }

    /// <summary>The area of the rectangle (0 for a line or a point).</summary>
    public float Area => (MaxX - MinX) * (MaxZ - MinZ);
}

/// <summary>
/// The floor rectangles of one scene that ground drops can lie in (M6 plan, assumption 9; M6.2a hand-off): the rooms, the other
/// walkable areas (corridors and door gaps, each its own rectangle) and, only in a scene with no inner walls, one floor-wide
/// rectangle. <see cref="AreaAt"/> names the rectangle a point lies in, rooms first, so where a room and another area overlap
/// the room's wins. The rectangles are kept as given, so the same room always gives the same value (the throw cap matches
/// rooms by value).
/// </summary>
public sealed class GroundAreas
{
    public GroundAreas(IReadOnlyList<GroundBounds> rooms, IReadOnlyList<GroundBounds> others, GroundBounds? floor = null)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        ArgumentNullException.ThrowIfNull(others);
        foreach (var r in rooms.Concat(others))
            if (!r.IsValid) throw new ArgumentException($"area {r} must be finite with each min at most its max");
        if (floor is { IsValid: false } f) throw new ArgumentException($"floor {f} must be finite with each min at most its max", nameof(floor));
        Rooms = [.. rooms];
        Others = [.. others];
        Floor = floor;
    }

    public IReadOnlyList<GroundBounds> Rooms { get; }

    public IReadOnlyList<GroundBounds> Others { get; }

    /// <summary>The floor-wide rectangle of a scene with no inner walls, or null.</summary>
    public GroundBounds? Floor { get; }

    /// <summary>
    /// The rectangle (X, Z) lies in: the first room holding it, else the first other area, else the floor; null when none does.
    /// <paramref name="isRoom"/> says whether it is a room.
    /// </summary>
    public GroundBounds? AreaAt(float x, float z, out bool isRoom)
    {
        isRoom = true;
        foreach (var r in Rooms)
            if (r.Contains(x, z)) return r;
        isRoom = false;
        foreach (var a in Others)
            if (a.Contains(x, z)) return a;
        return Floor is { } f && f.Contains(x, z) ? f : null;
    }
}

/// <summary>
/// One item lying on the floor: <see cref="Id"/> is the drop's own id on this floor, <see cref="Item"/> keeps its instance id,
/// <see cref="LandedTick"/> is the tick it landed, and <see cref="Room"/> the room it lies in: only a player standing inside
/// that room can pick it up, so walls and sealed gates hold. <see cref="ThrownBy"/> is the player who dropped it from their
/// inventory (null for kill drops); it counts toward that player's throw cap while it lies here.
/// </summary>
public sealed record GroundDrop(long Id, ItemInstance Item, Vector3 Place, long LandedTick, GroundBounds Room, long? ThrownBy = null);

/// <summary>
/// One player pressing pick up: who, their inventory and where they stand. <see cref="CanTake"/>, when set, names the drops
/// this claim may take at all (a server's own checks: landed by the claim's tick, not a frozen stack); a drop it refuses is
/// as good as absent for this claim (not in its order distance, not "full"). Null: every drop.
/// </summary>
public sealed record GroundClaim(long PlayerId, Inventory Inventory, Vector3 Place)
{
    public Func<GroundDrop, bool>? CanTake { get; init; }
}

public enum ClaimResult
{
    /// <summary>The player took a drop, whole or in part.</summary>
    Took,

    /// <summary>Nothing taken, and a drop in range at the start of the tick didn't fit the player's inventory ("Inventory full").</summary>
    Full,

    /// <summary>Nothing taken, and every drop in range fitted (earlier claims took them) or none was in range.</summary>
    Nothing,
}

/// <summary>
/// What one claim did on <see cref="Tick"/>. On <see cref="ClaimResult.Took"/>, <see cref="From"/> is the drop as it was before
/// the claim and <see cref="Taken"/> how many of it went into the inventory; the rest stays on the floor.
/// </summary>
public sealed record ClaimOutcome(long PlayerId, long Tick, ClaimResult Result, GroundDrop? From = null, int Taken = 0)
{
    public int LeftOnGround => From is null ? 0 : From.Item.Count - Taken;
}

/// <summary>
/// The shared drops on one floor (design.md, Gear and loot: mob drops are shared on the ground, whoever presses R first takes
/// it; M6 plan, assumption 9). Drops land scattered by the loot generator; claims on one tick settle in a fixed order; a claim
/// takes from the floor and adds to the inventory in one call. Every item that lands here gets its id from the floor's
/// <see cref="ItemIdAuthority"/>, the same one every player's inventory uses.
/// </summary>
public sealed class GroundLoot
{
    /// <summary>Most draws for one drop's place before it takes the nearest free grid cell instead (each draw lands far more often than not).</summary>
    public const int MaxScatterAttempts = 64;

    private readonly List<GroundDrop> _drops = [];
    private long _nextDropId = 1;

    public GroundLoot(ItemCatalog catalog, ItemIdAuthority ids, GroundLootTuning? tuning = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(ids);
        Catalog = catalog;
        Ids = ids;
        Tuning = (tuning ?? new GroundLootTuning()).Sanitized(out var problems);
        TuningProblems = problems;
        Drops = _drops.AsReadOnly();
    }

    public ItemCatalog Catalog { get; }

    /// <summary>The session's id counter; every inventory that claims or drops here must use this one.</summary>
    public ItemIdAuthority Ids { get; }

    /// <summary>
    /// What a picked-up item becomes as it arrives in the claimant's bag (player id, item): a server sets it to
    /// <see cref="ItemSession.Arriving"/>, so an item whose id another live player holds gets a new one. Asked only when the
    /// whole item is about to be added (a part taken gets a new id or merges anyway). Null: unchanged.
    /// </summary>
    public Func<long, ItemInstance, ItemInstance>? Arriving { get; set; }

    public GroundLootTuning Tuning { get; }

    /// <summary>
    /// Cells the last <see cref="Scatter"/> call's fallback lists held (0 when every draw kept). Each fallback draw then scans
    /// up to that many cells, each against the nearby drops, so the scan costs this count times the nearby drops. Building the
    /// lists visits up to (2 x steps + 1)² grid positions (steps: the widest ring used, at most
    /// <see cref="GroundLootTuning.MaxScatterSteps"/>), each checked against every blocked footprint.
    /// </summary>
    public int LastScatterCells { get; private set; }

    /// <summary>One line per tuning value that was replaced.</summary>
    public IReadOnlyList<string> TuningProblems { get; }

    /// <summary>Every drop on the floor, oldest first (a read-only view: callers can't change the floor through it).</summary>
    public IReadOnlyList<GroundDrop> Drops { get; }

    /// <summary>
    /// True when a player standing at <paramref name="player"/> reaches <paramref name="drop"/>: inside the drop's room (X and Z),
    /// a horizontal distance up to <see cref="GroundLootTuning.PickupRange"/> and a height difference up to
    /// <see cref="GroundLootTuning.PickupHeight"/>.
    /// </summary>
    public bool InRange(Vector3 player, GroundDrop drop)
    {
        ArgumentNullException.ThrowIfNull(drop);
        return drop.Room.Contains(player.X, player.Z)
            && HorizontalDistanceSquared(player, drop.Place) <= Tuning.PickupRange * Tuning.PickupRange
            && MathF.Abs(drop.Place.Y - player.Y) <= Tuning.PickupHeight;
    }

    /// <summary>
    /// Lands <paramref name="drops"/> (one death's roll) around <paramref name="deathPoint"/> inside <paramref name="bounds"/> (the
    /// scatter area, for example the room inset by a drop's size) and outside every <paramref name="blocked"/> rectangle (pillars),
    /// each a new item from <see cref="Ids"/>, at the death point's height (the caller settles them with <see cref="Settle"/>).
    /// Each drop belongs to <paramref name="room"/> (the full room box, which must hold the scatter area; default: the scatter
    /// area), so a player hugging the wall still reaches it. Places come from <paramref name="rng"/> in list order: for each drop,
    /// whole grid steps (X, then Z) inside <see cref="GroundLootTuning.ScatterRadius"/> and the area, redrawn until one is inside
    /// both, not blocked and at least <see cref="GroundLootTuning.MinDropGap"/> from every drop this call placed before and every
    /// drop already lying in the same room (so a short beam never hides inside a taller one from another kill); after
    /// <see cref="MaxScatterAttempts"/> draws, the free cell nearest the death point that no earlier fallback of this call took
    /// (one that keeps the gap when there is one; when no cell inside the radius keeps it, the nearest free cell that does, out to
    /// <see cref="GroundLootTuning.PickupRange"/> but at most <see cref="GroundLootTuning.MaxScatterSteps"/> grid steps, else the
    /// next one anyway). When no cell of the area is free (every one blocked), the drop lands on the
    /// death point (moved into the area). A death point outside the area is moved to the nearest point inside it first. The
    /// radius counts whole grid steps, rounded down in single precision: the default 1.5 m at 0.05 m steps is 29 steps, so drops
    /// reach 1.45 m (further only when the gap sends a drop out). Kill drops never count toward a throw cap.
    /// </summary>
    /// <exception cref="ArgumentException">The area, the room, a blocked rectangle or the death point isn't valid, or a drop isn't a valid item of the catalog.</exception>
    public IReadOnlyList<GroundDrop> Scatter(LootRng rng, IReadOnlyList<LootDrop> drops, Vector3 deathPoint, GroundBounds bounds, long tick,
        IReadOnlyList<GroundBounds>? blocked = null, GroundBounds? room = null)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(drops);
        blocked ??= [];
        if (!bounds.IsValid) throw new ArgumentException($"bounds {bounds} must be finite with each min at most its max", nameof(bounds));
        var pickupRoom = room ?? bounds;
        if (!pickupRoom.IsValid) throw new ArgumentException($"room {pickupRoom} must be finite with each min at most its max", nameof(room));
        if (!pickupRoom.Contains(bounds.MinX, bounds.MinZ) || !pickupRoom.Contains(bounds.MaxX, bounds.MaxZ))
            throw new ArgumentException($"room {pickupRoom} must hold the whole scatter area {bounds}", nameof(room));
        foreach (var b in blocked)
            if (!b.IsValid) throw new ArgumentException($"blocked area {b} must be finite with each min at most its max", nameof(blocked));
        if (!float.IsFinite(deathPoint.X) || !float.IsFinite(deathPoint.Y) || !float.IsFinite(deathPoint.Z))
            throw new ArgumentException($"death point {deathPoint} must be finite", nameof(deathPoint));
        var definitions = new List<ItemData>(drops.Count);
        foreach (var drop in drops)
        {
            if (!Catalog.TryGet(drop.DefinitionId, out var definition)) throw new ArgumentException($"drop '{drop.DefinitionId}' isn't in the catalog", nameof(drops));
            var rarity = definition.Kind == ItemKind.Material ? definition.Rarity : drop.Rarity;
            if (new ItemInstance(1, drop.DefinitionId, rarity) { Count = drop.Count }.Problem(definition) is { } problem)
                throw new ArgumentException(problem, nameof(drops));
            definitions.Add(definition);
        }

        var cx = Math.Clamp(deathPoint.X, bounds.MinX, bounds.MaxX);
        var cz = Math.Clamp(deathPoint.Z, bounds.MinZ, bounds.MaxZ);
        var grid = new ScatterGrid(Tuning, cx, cz, bounds, blocked);
        foreach (var lying in _drops)
            if (lying.Room == pickupRoom) grid.KeepGapFrom(lying.Place.X, lying.Place.Z);
        var landed = new List<GroundDrop>(drops.Count);
        for (var i = 0; i < drops.Count; i++)
        {
            var (x, z) = grid.Draw(rng);
            var item = Ids.Issue(definitions[i], drops[i].Rarity, drops[i].Count);
            var drop = new GroundDrop(_nextDropId++, item, new Vector3(x, deathPoint.Y, z), tick, pickupRoom);
            _drops.Add(drop);
            landed.Add(drop);
        }
        LastScatterCells = grid.CellsListed;
        return landed;
    }

    /// <summary>Puts drop <paramref name="dropId"/> at height <paramref name="floorY"/> (the floor below it). False when there is no such drop or the height isn't finite.</summary>
    public bool Settle(long dropId, float floorY)
    {
        var index = _drops.FindIndex(d => d.Id == dropId);
        if (index < 0 || !float.IsFinite(floorY)) return false;
        _drops[index] = _drops[index] with { Place = _drops[index].Place with { Y = floorY } };
        return true;
    }

    /// <summary>
    /// Player <paramref name="playerId"/> takes <paramref name="count"/> of the item in <paramref name="slot"/> out of
    /// <paramref name="inventory"/> and lays it at <paramref name="feet"/> (moved inside <paramref name="room"/> if it lies
    /// outside) as a drop anyone in that room may pick up. The caller settles it with <see cref="Settle"/>, as with kill drops,
    /// so an item thrown in the air doesn't hover. The whole stack keeps its instance id; a part gets a new id and the part left
    /// in the slot keeps the original (<see cref="Inventory.TryTake(int, int, out ItemInstance?)"/>). Refused with
    /// <see cref="ItemRefusal.ThrowLimit"/> when this player's own thrown drops lying in <paramref name="room"/> already number
    /// <see cref="GroundLootTuning.MaxThrownDropsPerPlayer"/> (checked after the slot and the count, so a bad one says so).
    /// </summary>
    /// <exception cref="ArgumentException">The inventory uses another id counter than <see cref="Ids"/>, <paramref name="feet"/> or <paramref name="room"/> isn't valid, or <paramref name="playerId"/> is below 1.</exception>
    public ItemRefusal DropFromInventory(long playerId, Inventory inventory, int slot, int count, Vector3 feet, GroundBounds room, long tick, out GroundDrop? drop)
    {
        drop = null;
        CheckAuthority(inventory);
        if (!float.IsFinite(feet.X) || !float.IsFinite(feet.Y) || !float.IsFinite(feet.Z)) throw new ArgumentException($"place {feet} must be finite", nameof(feet));
        if (!room.IsValid) throw new ArgumentException($"room {room} must be finite with each min at most its max", nameof(room));
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1");
        if (inventory.SlotRefusal(slot) is var slotRefusal and not ItemRefusal.None) return slotRefusal;
        if (count < 1 || count > inventory.Slots[slot]!.Count) return ItemRefusal.BadCount;
        // Per room: throwing is the only way to discard, so throws left behind in earlier rooms mustn't lock a player out here.
        if (AtThrowLimit(playerId, room)) return ItemRefusal.ThrowLimit;
        var refusal = inventory.TryTake(slot, count, out var item);
        if (refusal != ItemRefusal.None) return refusal;
        var place = new Vector3(Math.Clamp(feet.X, room.MinX, room.MaxX), feet.Y, Math.Clamp(feet.Z, room.MinZ, room.MaxZ));
        drop = new GroundDrop(_nextDropId++, item!, place, tick, room, playerId);
        _drops.Add(drop);
        return ItemRefusal.None;
    }

    /// <summary>True when <paramref name="playerId"/>'s own thrown drops lying in <paramref name="room"/> number <see cref="GroundLootTuning.MaxThrownDropsPerPlayer"/> already.</summary>
    public bool AtThrowLimit(long playerId, GroundBounds room) =>
        _drops.Count(d => d.ThrownBy == playerId && d.Room == room) >= Tuning.MaxThrownDropsPerPlayer;

    /// <summary>
    /// Lays a copy of <paramref name="item"/>, which stays where it is (a server's reserved bag slot, plan assumption 17), at
    /// <paramref name="feet"/> (moved inside <paramref name="room"/>) as a drop thrown by <paramref name="playerId"/>, with
    /// <see cref="DropFromInventory(long, Inventory, int, int, Vector3, GroundBounds, long, out GroundDrop?)"/>'s throw cap and
    /// place rules. No inventory changes; the caller settles the drop with <see cref="Settle"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="feet"/> or <paramref name="room"/> isn't valid, or <paramref name="playerId"/> is below 1.</exception>
    public ItemRefusal LayThrown(long playerId, ItemInstance item, Vector3 feet, GroundBounds room, long tick, out GroundDrop? drop)
    {
        ArgumentNullException.ThrowIfNull(item);
        drop = null;
        if (!float.IsFinite(feet.X) || !float.IsFinite(feet.Y) || !float.IsFinite(feet.Z)) throw new ArgumentException($"place {feet} must be finite", nameof(feet));
        if (!room.IsValid) throw new ArgumentException($"room {room} must be finite with each min at most its max", nameof(room));
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1");
        if (!Catalog.TryGet(item.DefinitionId, out _)) return ItemRefusal.UnknownItem;
        if (AtThrowLimit(playerId, room)) return ItemRefusal.ThrowLimit;
        var place = new Vector3(Math.Clamp(feet.X, room.MinX, room.MaxX), feet.Y, Math.Clamp(feet.Z, room.MinZ, room.MaxZ));
        drop = new GroundDrop(_nextDropId++, item, place, tick, room, playerId);
        _drops.Add(drop);
        return ItemRefusal.None;
    }

    /// <summary>Takes drop <paramref name="dropId"/> off the floor without giving it to anyone. False when there is no such drop.</summary>
    public bool Remove(long dropId)
    {
        var index = _drops.FindIndex(d => d.Id == dropId);
        if (index < 0) return false;
        _drops.RemoveAt(index);
        return true;
    }

    /// <summary>Drops the whole item in <paramref name="slot"/>; see <see cref="DropFromInventory(long, Inventory, int, int, Vector3, GroundBounds, long, out GroundDrop?)"/>.</summary>
    public ItemRefusal DropFromInventory(long playerId, Inventory inventory, int slot, Vector3 feet, GroundBounds room, long tick, out GroundDrop? drop)
    {
        CheckAuthority(inventory);
        var count = inventory.SlotRefusal(slot) == ItemRefusal.None ? inventory.Slots[slot]!.Count : 1;
        return DropFromInventory(playerId, inventory, slot, count, feet, room, tick, out drop);
    }

    /// <summary>
    /// Settles every pick-up press of one tick, one per player. Order: each player's horizontal distance to their own nearest
    /// drop in range that fits them (measured before any claim), shortest first, then the lowest player id; players with no such
    /// drop come last. Each claim then takes the nearest drop in range still on the floor that fits (ties: the lower drop id). A
    /// material stack that fits only in part is taken in part: the part taken goes into the inventory (a new id where it lands in
    /// a new slot) and the rest stays as a smaller drop with the same id and place, open to later claims. A refused add always
    /// means "doesn't fit": the drop passes on. A claim that takes nothing is <see cref="ClaimResult.Full"/> when a drop in range
    /// at the start of the tick didn't fit it, otherwise <see cref="ClaimResult.Nothing"/>. A drop a claim's
    /// <see cref="GroundClaim.CanTake"/> refuses is left out of everything that claim looks at. In M8 the server fills each claim's
    /// place and the tick from its own state, never from the client.
    /// </summary>
    /// <returns>One outcome per claim, in the order they settled.</returns>
    /// <exception cref="ArgumentException">
    /// Checked before anything changes: an inventory uses another id counter than <see cref="Ids"/>, two claims name one player,
    /// or two claims share one inventory (each claim's room for an item is worked out once, so a shared one could overfill).
    /// </exception>
    public IReadOnlyList<ClaimOutcome> Claim(long tick, IReadOnlyList<GroundClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var players = new HashSet<long>();
        var inventories = new HashSet<Inventory>(ReferenceEqualityComparer.Instance);
        foreach (var claim in claims)
        {
            ArgumentNullException.ThrowIfNull(claim);
            CheckAuthority(claim.Inventory);
            if (!players.Add(claim.PlayerId)) throw new ArgumentException($"player {claim.PlayerId} has two claims on tick {tick}", nameof(claims));
            if (!inventories.Add(claim.Inventory)) throw new ArgumentException($"player {claim.PlayerId} shares an inventory with another claim on tick {tick}", nameof(claims));
        }

        // A claimant's inventory changes only on its own take, which ends its claim, so its room per item kind holds all tick.
        var order = claims
            .Select(c => new Claimant(c))
            .Select(c => (
                Claimant: c,
                Distance: Nearest(c, _ => true) is { } d ? HorizontalDistanceSquared(c.Claim.Place, d.Place) : float.PositiveInfinity,
                SawUnfit: _drops.Any(d => InRange(c.Claim.Place, d) && c.MayTake(d) && !c.Fits(d.Item))))
            .OrderBy(e => e.Distance)
            .ThenBy(e => e.Claimant.Claim.PlayerId)
            .ToList();

        var outcomes = new List<ClaimOutcome>(order.Count);
        foreach (var (claimant, _, sawUnfit) in order) outcomes.Add(SettleClaim(claimant, tick, sawUnfit));
        return outcomes;
    }

    /// <param name="sawUnfit">A drop in range at the start of the tick didn't fit this player: with nothing taken, that is "full", not "nothing".</param>
    private ClaimOutcome SettleClaim(Claimant claimant, long tick, bool sawUnfit)
    {
        var claim = claimant.Claim;
        var refused = new HashSet<long>();
        while (Nearest(claimant, d => !refused.Contains(d.Id)) is { } drop)
        {
            var arriving = drop.Item;
            // Only an item taken whole keeps its id (a part gets a new one or merges), and only an add that will succeed may issue one.
            if (Arriving is not null && claim.Inventory.AddRefusal(arriving) == ItemRefusal.None && claim.Inventory.RoomFor(arriving) >= arriving.Count)
                arriving = Arriving(claim.PlayerId, arriving);
            var result = claim.Inventory.TryAddPart(arriving);
            if (!result.Done)
            {
                refused.Add(drop.Id);
                continue;
            }
            var index = _drops.IndexOf(drop);
            if (result.Left is null) _drops.RemoveAt(index);
            // The part left on the floor keeps the drop's own id, also when the part taken got a new one on arrival.
            else _drops[index] = drop with { Item = drop.Item with { Count = result.Left.Count } };
            return new ClaimOutcome(claim.PlayerId, tick, ClaimResult.Took, drop, result.Taken);
        }
        return new ClaimOutcome(claim.PlayerId, tick, sawUnfit || refused.Count > 0 ? ClaimResult.Full : ClaimResult.Nothing);
    }

    /// <summary>The nearest drop in range of <paramref name="claimant"/> that fits its inventory and passes <paramref name="filter"/> (ties: the lower drop id).</summary>
    private GroundDrop? Nearest(Claimant claimant, Func<GroundDrop, bool> filter)
    {
        GroundDrop? best = null;
        var bestDistance = float.PositiveInfinity;
        foreach (var drop in _drops)
        {
            if (!InRange(claimant.Claim.Place, drop) || !filter(drop) || !claimant.MayTake(drop) || !claimant.Fits(drop.Item)) continue;
            var distance = HorizontalDistanceSquared(claimant.Claim.Place, drop.Place);
            if (best is null || distance < bestDistance || (distance == bestDistance && drop.Id < best.Id))
                (best, bestDistance) = (drop, distance);
        }
        return best;
    }

    /// <summary>One claim with its room per item kind worked out once (each <see cref="Inventory.RoomFor"/> walks every slot).</summary>
    private sealed class Claimant(GroundClaim claim)
    {
        private readonly Dictionary<(string DefinitionId, Rarity Rarity), bool> _room = [];

        public GroundClaim Claim { get; } = claim;

        public bool MayTake(GroundDrop drop) => Claim.CanTake?.Invoke(drop) != false;

        public bool Fits(ItemInstance item)
        {
            var key = (item.DefinitionId, item.Rarity);
            if (!_room.TryGetValue(key, out var room)) _room[key] = room = Claim.Inventory.RoomFor(item) > 0;
            return room && !Claim.Inventory.Holds(item.Id);
        }
    }

    private void CheckAuthority(Inventory inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        // A second counter would issue ids this floor's items already have.
        if (!ReferenceEquals(inventory.Ids, Ids)) throw new ArgumentException("the inventory uses another item id counter than the floor", nameof(inventory));
    }

    private static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return dx * dx + dz * dz;
    }

    /// <summary>
    /// The scatter grid around (cx, cz), which must be inside the bounds: whole steps in the range the bounds allow, kept when
    /// inside the radius (integer test), inside the bounds and outside every blocked rectangle. Only whole numbers are drawn and a
    /// place is one multiply and add per axis, so it is the same on every machine (no trigonometry).
    /// </summary>
    private sealed class ScatterGrid
    {
        private readonly double _step;
        private readonly int _n, _minDx, _maxDx, _minDz, _maxDz;
        /// <summary>The widest ring the gap search goes out to when no cell inside the radius keeps the gap (the pick-up range).</summary>
        private readonly int _wide;
        private readonly float _cx, _cz;
        private readonly GroundBounds _bounds;
        private readonly IReadOnlyList<GroundBounds> _blocked;
        private readonly double _gapSquared;
        private readonly double _reach;
        private readonly List<(float X, float Z)> _placed = [];
        private List<(float X, float Z)>? _freeByNearness;
        private List<(float X, float Z)>? _wideByNearness;
        private int _fallbacks;

        /// <summary>Cells the fallback lists built so far (0 when no draw fell back).</summary>
        public int CellsListed { get; private set; }

        public ScatterGrid(GroundLootTuning tuning, float cx, float cz, GroundBounds bounds, IReadOnlyList<GroundBounds> blocked)
        {
            _step = tuning.ScatterStep;
            _n = (int)Math.Floor(tuning.ScatterRadius / _step);
            // A zero radius turns the scatter off (everything on the death point), so the gap search never widens then.
            // Capped like the radius: a legal pick-up range at the finest step (20 m at 0.01 m) would otherwise list millions of cells.
            _wide = _n == 0 ? 0 : Math.Max(_n, (int)Math.Min(Math.Floor(tuning.PickupRange / _step), GroundLootTuning.MaxScatterSteps));
            int Steps(double value) => (int)Math.Clamp(value, -_n, _n);
            _minDx = Steps(Math.Ceiling((bounds.MinX - cx) / _step));
            _maxDx = Steps(Math.Floor((bounds.MaxX - cx) / _step));
            _minDz = Steps(Math.Ceiling((bounds.MinZ - cz) / _step));
            _maxDz = Steps(Math.Floor((bounds.MaxZ - cz) / _step));
            (_cx, _cz, _bounds, _blocked) = (cx, cz, bounds, blocked);
            _gapSquared = (double)tuning.MinDropGap * tuning.MinDropGap;
            _reach = _wide * _step + tuning.MinDropGap;
        }

        /// <summary>Keeps the gap from a drop already lying at (x, z); one too far from the centre for any draw to come near is left out.</summary>
        public void KeepGapFrom(float x, float z)
        {
            if (_gapSquared <= 0) return;
            double dx = x - _cx, dz = z - _cz;
            if (dx * dx + dz * dz <= _reach * _reach) _placed.Add((x, z));
        }

        public (float X, float Z) Draw(LootRng rng)
        {
            var place = DrawPlace(rng);
            _placed.Add(place);
            return place;
        }

        private (float X, float Z) DrawPlace(LootRng rng)
        {
            for (var attempt = 0; attempt < MaxScatterAttempts; attempt++)
            {
                var dx = rng.Next(_minDx, _maxDx);
                var dz = rng.Next(_minDz, _maxDz);
                if (Free(dx, dz) is { } place && KeepsGap(place)) return place;
            }
            if (_freeByNearness is null)
            {
                _freeByNearness = FreeByNearness();
                CellsListed += _freeByNearness.Count;
            }
            var count = _freeByNearness.Count;
            if (count == 0) return (_cx, _cz);
            // Each fallback takes the next free cell, so drops that fall back don't stack; past the last one they start over. It
            // skips ahead to the next cell that keeps the gap; when none inside the radius does, it looks further out, nearest
            // first, up to the pick-up range, and only then takes the next cell anyway.
            for (var k = 0; k < count; k++)
            {
                var cell = _freeByNearness[(_fallbacks + k) % count];
                if (!KeepsGap(cell)) continue;
                _fallbacks += k + 1;
                return cell;
            }
            if (_wideByNearness is null)
            {
                _wideByNearness = _wide > _n ? FreeByNearness(_n, _wide) : [];
                CellsListed += _wideByNearness.Count;
            }
            foreach (var cell in _wideByNearness)
                if (KeepsGap(cell)) return cell;
            return _freeByNearness[_fallbacks++ % count];
        }

        private bool KeepsGap((float X, float Z) place)
        {
            foreach (var p in _placed)
            {
                double dx = place.X - p.X, dz = place.Z - p.Z;
                if (dx * dx + dz * dz < _gapSquared) return false;
            }
            return true;
        }

        private (float X, float Z)? Free(int dx, int dz) => Free(dx, dz, _n);

        private (float X, float Z)? Free(int dx, int dz, int steps)
        {
            if ((long)dx * dx + (long)dz * dz > (long)steps * steps) return null;
            var x = (float)(_cx + dx * _step);
            var z = (float)(_cz + dz * _step);
            if (!_bounds.Contains(x, z)) return null;
            foreach (var b in _blocked)
                if (b.Contains(x, z)) return null;
            return (x, z);
        }

        /// <summary>
        /// Every free cell, nearest the centre first (ties: lower Z step, then lower X step). Built once per death and only when a
        /// draw falls back. Together with the wider ring list it stays within <see cref="GroundLootTuning.MaxScatterSteps"/> steps
        /// of the centre: at most 401 x 401 cells, about 160,000 (<see cref="GroundLoot.LastScatterCells"/>), since both the radius and the ring
        /// are capped.
        /// </summary>
        private List<(float X, float Z)> FreeByNearness()
        {
            var cells = new List<(long Distance, int Dz, int Dx, (float X, float Z) Place)>();
            for (var dz = _minDz; dz <= _maxDz; dz++)
                for (var dx = _minDx; dx <= _maxDx; dx++)
                    if (Free(dx, dz) is { } place) cells.Add(((long)dx * dx + (long)dz * dz, dz, dx, place));
            return Ordered(cells);
        }

        /// <summary>
        /// Every free cell more than <paramref name="inner"/> and at most <paramref name="outer"/> steps from the centre and inside the
        /// bounds, nearest first (same ties). Built once per death and only when no cell inside the radius keeps the gap.
        /// </summary>
        private List<(float X, float Z)> FreeByNearness(int inner, int outer)
        {
            int Steps(double value) => (int)Math.Clamp(value, -outer, outer);
            var minDx = Steps(Math.Ceiling((_bounds.MinX - _cx) / _step));
            var maxDx = Steps(Math.Floor((_bounds.MaxX - _cx) / _step));
            var minDz = Steps(Math.Ceiling((_bounds.MinZ - _cz) / _step));
            var maxDz = Steps(Math.Floor((_bounds.MaxZ - _cz) / _step));
            var cells = new List<(long Distance, int Dz, int Dx, (float X, float Z) Place)>();
            for (var dz = minDz; dz <= maxDz; dz++)
                for (var dx = minDx; dx <= maxDx; dx++)
                {
                    var d = (long)dx * dx + (long)dz * dz;
                    if (d > (long)inner * inner && Free(dx, dz, outer) is { } place) cells.Add((d, dz, dx, place));
                }
            return Ordered(cells);
        }

        private static List<(float X, float Z)> Ordered(List<(long Distance, int Dz, int Dx, (float X, float Z) Place)> cells) =>
            [.. cells.OrderBy(c => c.Distance).ThenBy(c => c.Dz).ThenBy(c => c.Dx).Select(c => c.Place)];
    }
}
