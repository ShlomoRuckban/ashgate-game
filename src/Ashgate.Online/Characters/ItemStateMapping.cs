using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Backend = Ashgate.BackendClient;

namespace Ashgate.Online.Characters;

/// <summary>
/// The game's item shapes to and from the backend's (contract <c>v1</c>): items, slots, chests and the enhancement
/// generator map field for field, so a stored state read and written back is unchanged.
/// </summary>
public static class ItemStateMapping
{
    /// <summary>The game's rarity for the backend's (the same five tiers, by name).</summary>
    public static Rarity ToGame(Backend.Rarity rarity) => rarity switch
    {
        Backend.Rarity.Common => Rarity.Common,
        Backend.Rarity.Uncommon => Rarity.Uncommon,
        Backend.Rarity.Rare => Rarity.Rare,
        Backend.Rarity.Epic => Rarity.Epic,
        Backend.Rarity.Mythic => Rarity.Mythic,
        _ => throw new ArgumentOutOfRangeException(nameof(rarity), rarity, "unknown backend rarity"),
    };

    /// <summary>The backend's rarity for the game's.</summary>
    public static Backend.Rarity ToBackend(Rarity rarity) => rarity switch
    {
        Rarity.Common => Backend.Rarity.Common,
        Rarity.Uncommon => Backend.Rarity.Uncommon,
        Rarity.Rare => Backend.Rarity.Rare,
        Rarity.Epic => Backend.Rarity.Epic,
        Rarity.Mythic => Backend.Rarity.Mythic,
        _ => throw new ArgumentOutOfRangeException(nameof(rarity), rarity, "unknown game rarity"),
    };

    /// <summary>A game server's item read as the game's stored items (the version is the caller's).</summary>
    public static StoredItems ToStored(Backend.ItemStateResponse state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new StoredItems(
            [.. state.Inventory.Select(s => new StoredSlot(s.Slot, ToGame(s.Item)))],
            [.. state.Equipment.Select(s => new StoredWorn(s.Slot, ToGame(s.Item)))],
            [.. state.RuneBoard.Select(s => new StoredSlot(s.Slot, ToGame(s.Item)))],
            [.. state.PendingChests.Select(c => new RewardChest([.. c.Contents.Select(r => new LootDrop(r.DefinitionId, ToGame(r.Rarity), r.Count))]))],
            state.EnhancementRng is { } rng ? new LootRngState(rng.S0, rng.S1, rng.S2, rng.S3) : null);
    }

    /// <summary>
    /// The item write for <paramref name="stored"/> at <paramref name="version"/>. The contract requires a generator on every
    /// item write, and a loaded record always has one (a missing one is seeded at load).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="stored"/> has no generator.</exception>
    public static Backend.ItemStateRequest ToRequest(StoredItems stored, uint version)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (stored.Enhancement is not { } rng) throw new ArgumentException("an item write needs the enhancement generator", nameof(stored));
        return new Backend.ItemStateRequest(
            [.. stored.Inventory.Select(s => new Backend.InventorySlotState(s.Slot, ToBackend(s.Item)))],
            [.. stored.Equipment.Select(s => new Backend.EquipmentSlotState(s.Slot, ToBackend(s.Item)))],
            [.. stored.RuneBoard.Select(s => new Backend.RuneBoardSlotState(s.Slot, ToBackend(s.Item)))],
            [.. stored.PendingChests.Select(c => new Backend.ChestState([.. c.Contents.Select(r => new Backend.ChestItemState(r.DefinitionId, ToBackend(r.Rarity), r.Count))]))],
            new Backend.RngState(rng.S0, rng.S1, rng.S2, rng.S3),
            version);
    }

    private static ItemInstance ToGame(Backend.ItemState item) =>
        new(item.Id, item.DefinitionId, ToGame(item.Rarity)) { Level = item.Level, Count = item.Count };

    private static Backend.ItemState ToBackend(ItemInstance item) =>
        new(item.Id, item.DefinitionId, ToBackend(item.Rarity), item.Level, item.Count);
}
