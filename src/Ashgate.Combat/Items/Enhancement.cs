using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Items;

/// <summary>Why an enhancement attempt was refused (<see cref="None"/>: it was made).</summary>
public enum EnhanceRefusal
{
    None,

    /// <summary>Enhancing is allowed outside a run only.</summary>
    DuringRun,

    /// <summary>No inventory slot with that number.</summary>
    NoSuchSlot,

    /// <summary>No equipment slot with that id.</summary>
    UnknownEquipmentSlot,

    /// <summary>The slot holds nothing.</summary>
    EmptySlot,

    /// <summary>The item's definition isn't in the catalog.</summary>
    UnknownItem,

    /// <summary>Only gear can be enhanced.</summary>
    NotGear,

    /// <summary>The item is already at the highest level.</summary>
    MaxLevel,

    /// <summary>The data gives the next level a 0% chance, so an attempt could only cost materials.</summary>
    NoChance,

    /// <summary>The enhancement material named by the tuning isn't a material in the catalog (a data problem).</summary>
    UnknownMaterial,

    /// <summary>The inventory holds fewer materials than the attempt costs.</summary>
    NotEnoughMaterials,

    /// <summary>The item is a stored one that doesn't fit the current data (<see cref="ItemRefusal.Unusable"/>): it stays as stored.</summary>
    Unusable,
}

/// <summary>
/// What an attempt did: <see cref="Succeeded"/>, the levels before and after, the materials used up and the item as it is now
/// (the same id). A refused attempt changes nothing and uses no materials.
/// </summary>
public sealed record EnhanceResult(EnhanceRefusal Refusal, bool Succeeded, int LevelBefore, int LevelAfter, int MaterialsUsed, ItemInstance? Item)
{
    public bool Attempted => Refusal == EnhanceRefusal.None;

    internal static EnhanceResult Refused(EnhanceRefusal refusal, ItemInstance? item = null) =>
        new(refusal, false, item?.Level ?? 0, item?.Level ?? 0, 0, item);
}

/// <summary>
/// What an attempt would be (<see cref="Enhancement.Offer"/>): <see cref="Refusal"/> (<see cref="EnhanceRefusal.None"/>: it can
/// be made), the item's level now, the chance to reach the next one, the materials it costs of <see cref="MaterialId"/> and
/// how many the inventory holds, and the level a failure leaves. Chance and cost are 0 at the max level.
/// </summary>
public sealed record EnhanceOffer(EnhanceRefusal Refusal, int Level, int ChancePercent, int Materials, int MaterialsHeld, string MaterialId, int LevelOnFailure)
{
    public bool CanAttempt => Refusal == EnhanceRefusal.None;

    /// <summary>True when a failure would also cost a level.</summary>
    public bool FailureLosesLevel => LevelOnFailure < Level;
}

/// <summary>
/// Enhancement attempts (M6 plan, assumption 11) on gear in a player's inventory or worn by them, with the rules of the
/// catalog's <see cref="ItemCatalog.Enhancement"/>. Each attempt uses up its materials, then makes one roll
/// (<c>NextBelow(100)</c>) on the player's enhancement generator: success raises the level by one; a failure costs the materials only, or from
/// <see cref="EnhancementTuning.LevelLossFromTarget"/> on also one level, never below +0. The item is never destroyed or
/// removed and keeps its id.
/// </summary>
public static class Enhancement
{
    /// <summary>
    /// The enhancement generator for <paramref name="playerId"/> (1 and up), from a seed drawn fresh for this session
    /// (<see cref="LootStream.Enhancement"/>). Never pass a seed derived from stable values alone, or the stream restarts at
    /// the same point each session; a saved state continues with <see cref="LootRng.TryRestore"/> instead.
    /// </summary>
    public static LootRng NewGenerator(ulong sessionSeed, long playerId)
    {
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1");
        return new LootRng(LootRng.Derive(sessionSeed, playerId, LootStream.Enhancement));
    }

    /// <summary>
    /// One roll from <paramref name="level"/> (below the max): one <c>NextBelow(100)</c> on <paramref name="rng"/>, a success when it lands
    /// under the target level's chance. Returns the level after it.
    /// </summary>
    public static (bool Succeeded, int Level) Roll(EnhancementTuning tuning, int level, LootRng rng)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(rng);
        if (level < 0 || level >= tuning.MaxLevel) throw new ArgumentOutOfRangeException(nameof(level), level, $"must be 0 to {tuning.MaxLevel - 1}");
        if ((int)rng.NextBelow(100) < tuning.ChanceFrom(level)) return (true, level + 1);
        return (false, tuning.FailureLosesLevelFrom(level) ? Math.Max(0, level - 1) : level);
    }

    /// <summary>An attempt on the gear in <paramref name="inventorySlot"/> of <paramref name="inventory"/>, paid from that inventory.</summary>
    public static EnhanceResult TryEnhance(Inventory inventory, int inventorySlot, LootRng rng, bool runActive)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(rng);
        if (runActive) return EnhanceResult.Refused(EnhanceRefusal.DuringRun);
        if (inventorySlot < 0 || inventorySlot >= inventory.Slots.Count) return EnhanceResult.Refused(EnhanceRefusal.NoSuchSlot);
        if (inventory.Slots[inventorySlot] is not { } item) return EnhanceResult.Refused(EnhanceRefusal.EmptySlot);
        return Attempt(inventory, item, rng, enhanced => inventory.Put(inventorySlot, enhanced));
    }

    /// <summary>
    /// An attempt on the gear worn in <paramref name="slot"/>, paid from the player's inventory. A level change is one
    /// equipment change (one revision, the effect sum worked out again), and works with a full inventory.
    /// </summary>
    public static EnhanceResult TryEnhanceWorn(Equipment equipment, string slot, LootRng rng, bool runActive)
    {
        ArgumentNullException.ThrowIfNull(equipment);
        ArgumentNullException.ThrowIfNull(rng);
        if (runActive) return EnhanceResult.Refused(EnhanceRefusal.DuringRun);
        if (slot is null || !equipment.SlotIds.Contains(slot)) return EnhanceResult.Refused(EnhanceRefusal.UnknownEquipmentSlot);
        if (equipment.In(slot) is not { } item) return EnhanceResult.Refused(EnhanceRefusal.EmptySlot);
        return Attempt(equipment.Inventory, item, rng, enhanced => equipment.ReplaceWorn(slot, enhanced));
    }

    /// <summary>
    /// What an attempt on <paramref name="item"/> (in <paramref name="inventory"/> or worn from it) would be, without rolling:
    /// why it would be refused, or its chance, its cost and the level a failure leaves. The same checks as the attempt, so a
    /// button built from it and the request can't disagree.
    /// </summary>
    public static EnhanceOffer Offer(Inventory inventory, ItemInstance? item, bool runActive)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        var tuning = inventory.Catalog.Enhancement;
        var level = item?.Level ?? 0;
        var refusal = item is null ? EnhanceRefusal.EmptySlot : Check(inventory, item, runActive, out _);
        var below = level < tuning.MaxLevel;
        return new EnhanceOffer(refusal, level, below ? tuning.ChanceFrom(level) : 0, below ? tuning.MaterialsFrom(level) : 0,
            inventory.CountOf(tuning.MaterialId), tuning.MaterialId,
            below && tuning.FailureLosesLevelFrom(level) ? Math.Max(0, level - 1) : level);
    }

    private static EnhanceRefusal Check(Inventory inventory, ItemInstance item, bool runActive, out ItemData? material)
    {
        material = null;
        var catalog = inventory.Catalog;
        var tuning = catalog.Enhancement;
        if (runActive) return EnhanceRefusal.DuringRun;
        if (inventory.IsUnusableItem(item.Id)) return EnhanceRefusal.Unusable;
        // Never refused in practice: usable items are catalog items only, and the catalog doesn't change.
        if (!catalog.TryGet(item.DefinitionId, out var definition)) return EnhanceRefusal.UnknownItem;
        if (definition.Kind != ItemKind.Gear) return EnhanceRefusal.NotGear;
        if (item.Level >= tuning.MaxLevel) return EnhanceRefusal.MaxLevel;
        if (tuning.ChanceFrom(item.Level) <= 0) return EnhanceRefusal.NoChance;
        if (!catalog.TryGet(tuning.MaterialId, out material) || material.Kind != ItemKind.Material) return EnhanceRefusal.UnknownMaterial;
        return inventory.CountOf(material.Id) < tuning.MaterialsFrom(item.Level) ? EnhanceRefusal.NotEnoughMaterials : EnhanceRefusal.None;
    }

    private static EnhanceResult Attempt(Inventory inventory, ItemInstance item, LootRng rng, Action<ItemInstance> store)
    {
        if (Check(inventory, item, runActive: false, out var material) is var refusal and not EnhanceRefusal.None)
            return EnhanceResult.Refused(refusal, item);
        var tuning = inventory.Catalog.Enhancement;
        var cost = tuning.MaterialsFrom(item.Level);
        inventory.RemoveMaterials(material!.Id, cost);
        var (succeeded, level) = Roll(tuning, item.Level, rng);
        var after = item;
        if (level != item.Level)
        {
            after = item with { Level = level };
            store(after);
        }
        inventory.Touch();
        return new EnhanceResult(EnhanceRefusal.None, succeeded, item.Level, level, cost, after);
    }
}
