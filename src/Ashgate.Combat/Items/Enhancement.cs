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

    private static EnhanceResult Attempt(Inventory inventory, ItemInstance item, LootRng rng, Action<ItemInstance> store)
    {
        var catalog = inventory.Catalog;
        var tuning = catalog.Enhancement;
        // Never refused in practice: the inventory and equipment hold catalog items only, and the catalog doesn't change.
        if (!catalog.TryGet(item.DefinitionId, out var definition)) return EnhanceResult.Refused(EnhanceRefusal.UnknownItem, item);
        if (definition.Kind != ItemKind.Gear) return EnhanceResult.Refused(EnhanceRefusal.NotGear, item);
        if (item.Level >= tuning.MaxLevel) return EnhanceResult.Refused(EnhanceRefusal.MaxLevel, item);
        if (tuning.ChanceFrom(item.Level) <= 0) return EnhanceResult.Refused(EnhanceRefusal.NoChance, item);
        if (!catalog.TryGet(tuning.MaterialId, out var material) || material.Kind != ItemKind.Material)
            return EnhanceResult.Refused(EnhanceRefusal.UnknownMaterial, item);
        var cost = tuning.MaterialsFrom(item.Level);
        if (inventory.CountOf(material.Id) < cost) return EnhanceResult.Refused(EnhanceRefusal.NotEnoughMaterials, item);

        inventory.RemoveMaterials(material.Id, cost);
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
