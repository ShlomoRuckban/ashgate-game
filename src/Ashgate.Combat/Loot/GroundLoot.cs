using System.Numerics;
using Ashgate.Combat.Items;

namespace Ashgate.Combat.Loot;

/// <summary>A rectangle on the floor (X and Z, metres), edges included: the room drops must land in.</summary>
public readonly record struct GroundBounds(float MinX, float MinZ, float MaxX, float MaxZ)
{
    /// <summary>True when every edge is a finite number and each min is at most its max.</summary>
    public bool IsValid => float.IsFinite(MinX) && float.IsFinite(MinZ) && float.IsFinite(MaxX) && float.IsFinite(MaxZ) && MinX <= MaxX && MinZ <= MaxZ;

    public bool Contains(float x, float z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
}

/// <summary>
/// One item lying on the floor: <see cref="Id"/> is the drop's own id on this floor, <see cref="Item"/> keeps its instance id,
/// and <see cref="LandedTick"/> is the tick it landed.
/// </summary>
public sealed record GroundDrop(long Id, ItemInstance Item, Vector3 Place, long LandedTick);

/// <summary>One player pressing pick up: who, their inventory and where they stand.</summary>
public sealed record GroundClaim(long PlayerId, Inventory Inventory, Vector3 Place);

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
    /// <summary>Most draws for one drop's place before it lands on the death point itself (each draw lands far more often than not).</summary>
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
    }

    public ItemCatalog Catalog { get; }

    /// <summary>The session's id counter; every inventory that claims or drops here must use this one.</summary>
    public ItemIdAuthority Ids { get; }

    public GroundLootTuning Tuning { get; }

    /// <summary>One line per tuning value that was replaced.</summary>
    public IReadOnlyList<string> TuningProblems { get; }

    /// <summary>Every drop on the floor, oldest first.</summary>
    public IReadOnlyList<GroundDrop> Drops => _drops;

    /// <summary>
    /// True when a player standing at <paramref name="player"/> reaches a drop at <paramref name="drop"/>: horizontal distance
    /// up to <see cref="GroundLootTuning.PickupRange"/> and a height difference up to <see cref="GroundLootTuning.PickupHeight"/>.
    /// </summary>
    public bool InRange(Vector3 player, Vector3 drop) =>
        HorizontalDistanceSquared(player, drop) <= Tuning.PickupRange * Tuning.PickupRange
        && MathF.Abs(drop.Y - player.Y) <= Tuning.PickupHeight;

    /// <summary>
    /// Lands <paramref name="drops"/> (one death's roll) around <paramref name="deathPoint"/> inside <paramref name="bounds"/>,
    /// each a new item from <see cref="Ids"/>, at the death point's height (the caller settles them with <see cref="Settle"/>).
    /// Places come from <paramref name="rng"/> in list order: for each drop, whole grid steps (X, then Z) inside
    /// <see cref="GroundLootTuning.ScatterRadius"/> and the bounds, redrawn until one is both. A death point outside the bounds
    /// is moved to the nearest point inside them first.
    /// </summary>
    /// <exception cref="ArgumentException">The bounds or the death point aren't valid, or a drop isn't a valid item of the catalog.</exception>
    public IReadOnlyList<GroundDrop> Scatter(LootRng rng, IReadOnlyList<LootDrop> drops, Vector3 deathPoint, GroundBounds bounds, long tick)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(drops);
        if (!bounds.IsValid) throw new ArgumentException($"bounds {bounds} must be finite with each min at most its max", nameof(bounds));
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
        var landed = new List<GroundDrop>(drops.Count);
        for (var i = 0; i < drops.Count; i++)
        {
            var (x, z) = ScatterPlace(rng, cx, cz, bounds);
            var item = Ids.Issue(definitions[i], drops[i].Rarity, drops[i].Count);
            var drop = new GroundDrop(_nextDropId++, item, new Vector3(x, deathPoint.Y, z), tick);
            _drops.Add(drop);
            landed.Add(drop);
        }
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
    /// Takes <paramref name="count"/> of the item in <paramref name="slot"/> out of <paramref name="inventory"/> and lays it at
    /// <paramref name="feet"/> as a drop anyone may pick up. The whole stack keeps its instance id; a part gets a new id and the
    /// part left in the slot keeps the original (<see cref="Inventory.TryTake(int, int, out ItemInstance?)"/>).
    /// </summary>
    /// <exception cref="ArgumentException">The inventory uses another id counter than <see cref="Ids"/>, or <paramref name="feet"/> isn't finite.</exception>
    public ItemRefusal DropFromInventory(Inventory inventory, int slot, int count, Vector3 feet, long tick, out GroundDrop? drop)
    {
        drop = null;
        CheckAuthority(inventory);
        if (!float.IsFinite(feet.X) || !float.IsFinite(feet.Y) || !float.IsFinite(feet.Z)) throw new ArgumentException($"place {feet} must be finite", nameof(feet));
        var refusal = inventory.TryTake(slot, count, out var item);
        if (refusal != ItemRefusal.None) return refusal;
        drop = new GroundDrop(_nextDropId++, item!, feet, tick);
        _drops.Add(drop);
        return ItemRefusal.None;
    }

    /// <summary>Drops the whole item in <paramref name="slot"/>; see <see cref="DropFromInventory(Inventory, int, int, Vector3, long, out GroundDrop?)"/>.</summary>
    public ItemRefusal DropFromInventory(Inventory inventory, int slot, Vector3 feet, long tick, out GroundDrop? drop)
    {
        CheckAuthority(inventory);
        var count = inventory.SlotRefusal(slot) == ItemRefusal.None ? inventory.Slots[slot]!.Count : 1;
        return DropFromInventory(inventory, slot, count, feet, tick, out drop);
    }

    /// <summary>
    /// Settles every pick-up press of one tick, one per player. Order: each player's horizontal distance to their own nearest
    /// drop in range that fits them (measured before any claim), shortest first, then the lowest player id; players with no such
    /// drop come last. Each claim then takes the nearest drop in range still on the floor that fits (ties: the lower drop id). A
    /// material stack that fits only in part is taken in part: the part taken goes into the inventory (a new id where it lands in
    /// a new slot) and the rest stays as a smaller drop with the same id and place, open to later claims. A refused add always
    /// means "doesn't fit": the drop passes on. A claim that takes nothing is <see cref="ClaimResult.Full"/> when a drop in range
    /// at the start of the tick didn't fit it, otherwise <see cref="ClaimResult.Nothing"/>.
    /// </summary>
    /// <returns>One outcome per claim, in the order they settled.</returns>
    /// <exception cref="ArgumentException">
    /// Checked before anything changes: an inventory uses another id counter than <see cref="Ids"/>, or two claims name one player.
    /// </exception>
    public IReadOnlyList<ClaimOutcome> Claim(long tick, IReadOnlyList<GroundClaim> claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        var players = new HashSet<long>();
        foreach (var claim in claims)
        {
            ArgumentNullException.ThrowIfNull(claim);
            CheckAuthority(claim.Inventory);
            if (!players.Add(claim.PlayerId)) throw new ArgumentException($"player {claim.PlayerId} has two claims on tick {tick}", nameof(claims));
        }

        var order = claims
            .Select(c => (
                Claim: c,
                Distance: Nearest(c, _ => true) is { } d ? HorizontalDistanceSquared(c.Place, d.Place) : float.PositiveInfinity,
                SawUnfit: _drops.Any(d => InRange(c.Place, d.Place) && !Fits(c.Inventory, d.Item))))
            .OrderBy(e => e.Distance)
            .ThenBy(e => e.Claim.PlayerId)
            .ToList();

        var outcomes = new List<ClaimOutcome>(order.Count);
        foreach (var (claim, _, sawUnfit) in order) outcomes.Add(SettleClaim(claim, tick, sawUnfit));
        return outcomes;
    }

    /// <param name="sawUnfit">A drop in range at the start of the tick didn't fit this player: with nothing taken, that is "full", not "nothing".</param>
    private ClaimOutcome SettleClaim(GroundClaim claim, long tick, bool sawUnfit)
    {
        var refused = new HashSet<long>();
        while (Nearest(claim, d => !refused.Contains(d.Id)) is { } drop)
        {
            var result = claim.Inventory.TryAddPart(drop.Item);
            if (!result.Done)
            {
                refused.Add(drop.Id);
                continue;
            }
            var index = _drops.IndexOf(drop);
            if (result.Left is null) _drops.RemoveAt(index);
            else _drops[index] = drop with { Item = result.Left };
            return new ClaimOutcome(claim.PlayerId, tick, ClaimResult.Took, drop, result.Taken);
        }
        return new ClaimOutcome(claim.PlayerId, tick, sawUnfit || refused.Count > 0 ? ClaimResult.Full : ClaimResult.Nothing);
    }

    /// <summary>The nearest drop in range of <paramref name="claim"/> that fits its inventory and passes <paramref name="filter"/> (ties: the lower drop id).</summary>
    private GroundDrop? Nearest(GroundClaim claim, Func<GroundDrop, bool> filter)
    {
        GroundDrop? best = null;
        var bestDistance = float.PositiveInfinity;
        foreach (var drop in _drops)
        {
            if (!InRange(claim.Place, drop.Place) || !filter(drop) || !Fits(claim.Inventory, drop.Item)) continue;
            var distance = HorizontalDistanceSquared(claim.Place, drop.Place);
            if (best is null || distance < bestDistance || (distance == bestDistance && drop.Id < best.Id))
                (best, bestDistance) = (drop, distance);
        }
        return best;
    }

    private static bool Fits(Inventory inventory, ItemInstance item) => inventory.RoomFor(item) > 0 && !inventory.Holds(item.Id);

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
    /// One place on the grid around (<paramref name="cx"/>, <paramref name="cz"/>), which must be inside the bounds: whole steps
    /// drawn in the bounds' step range, kept when inside the radius (integer test) and the bounds. Only whole numbers are drawn
    /// and the place is one multiply and add per axis, so it is the same on every machine (no trigonometry).
    /// </summary>
    private (float X, float Z) ScatterPlace(LootRng rng, float cx, float cz, GroundBounds bounds)
    {
        double step = Tuning.ScatterStep;
        var n = (int)Math.Floor(Tuning.ScatterRadius / step);
        int Steps(double value) => (int)Math.Clamp(value, -n, n);
        var minDx = Steps(Math.Ceiling((bounds.MinX - cx) / step));
        var maxDx = Steps(Math.Floor((bounds.MaxX - cx) / step));
        var minDz = Steps(Math.Ceiling((bounds.MinZ - cz) / step));
        var maxDz = Steps(Math.Floor((bounds.MaxZ - cz) / step));
        for (var attempt = 0; attempt < MaxScatterAttempts; attempt++)
        {
            var dx = rng.Next(minDx, maxDx);
            var dz = rng.Next(minDz, maxDz);
            if ((long)dx * dx + (long)dz * dz > (long)n * n) continue;
            var x = (float)(cx + dx * step);
            var z = (float)(cz + dz * step);
            if (bounds.Contains(x, z)) return (x, z);
        }
        return (cx, cz);
    }
}
