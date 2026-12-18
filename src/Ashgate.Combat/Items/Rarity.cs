namespace Ashgate.Combat.Items;

/// <summary>
/// An item's rarity, shared by gear, runes and materials, lowest first, so tiers compare with &lt; and &gt;
/// (placeholder names; design.md names only Mythic, for runes).
/// </summary>
public enum Rarity
{
    Common,
    Uncommon,
    Rare,
    Epic,
    Mythic,
}

/// <summary>What an item is: equippable gear, a stackable material, or a rune for the rune board.</summary>
public enum ItemKind
{
    Gear,
    Material,
    Rune,
}

public static class Rarities
{
    /// <summary>Every tier, lowest first.</summary>
    public static IReadOnlyList<Rarity> All { get; } = Enum.GetValues<Rarity>();

    public static int Count => All.Count;
}
