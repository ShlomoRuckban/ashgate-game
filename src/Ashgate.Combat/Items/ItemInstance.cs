namespace Ashgate.Combat.Items;

/// <summary>
/// One owned item: <see cref="Id"/> is issued by the authority (one counter for every player) and stays with the item;
/// <see cref="DefinitionId"/> names its <see cref="ItemData"/>. Gear has an enhancement <see cref="Level"/>, materials a
/// <see cref="Count"/> (gear and runes: 1).
/// </summary>
public sealed record ItemInstance(long Id, string DefinitionId, Rarity Rarity)
{
    /// <summary>Gear's enhancement level (0 for anything else).</summary>
    public int Level { get; init; }

    /// <summary>Items in this stack, at least 1 (gear and runes: 1).</summary>
    public int Count { get; init; } = 1;

    /// <summary>This item's stats: its definition's at its rarity (the enhancement level doesn't scale them yet).</summary>
    public ItemStats Stats(ItemData definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Id != DefinitionId) throw new ArgumentException($"item {Id} is a '{DefinitionId}', not a '{definition.Id}'", nameof(definition));
        return definition.StatsAt(Rarity);
    }
}
