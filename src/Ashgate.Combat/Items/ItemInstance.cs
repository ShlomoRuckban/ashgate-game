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

    /// <summary>
    /// Why this item can't exist as an instance of <paramref name="definition"/>, or null when it can: an id from the
    /// authority (above 0), the definition's id, a known rarity (a material's own rarity), a count of 1 to the stack max
    /// (gear and runes: 1), and a level of at least 0 (only gear has one).
    /// </summary>
    public string? Problem(ItemData definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (Id <= 0) return $"item id {Id} must be above 0";
        if (definition.Id != DefinitionId) return $"item {Id} is a '{DefinitionId}', not a '{definition.Id}'";
        if (!Enum.IsDefined(Rarity)) return $"item {Id} has an unknown rarity {Rarity}";
        if (definition.Kind == ItemKind.Material && Rarity != definition.Rarity)
            return $"item {Id} is {Rarity}, but every '{DefinitionId}' is {definition.Rarity}";
        var maxStack = definition.Kind == ItemKind.Material ? definition.MaxStack ?? ItemData.DefaultMaxStack : 1;
        if (Count < 1 || Count > maxStack) return $"item {Id} count {Count} must be 1 to {maxStack}";
        if (Level < 0) return $"item {Id} level {Level} must be at least 0";
        if (Level > 0 && definition.Kind != ItemKind.Gear) return $"item {Id} level {Level}: only gear has a level";
        return null;
    }

    /// <summary>This item's stats: its definition's at its rarity, scaled by its enhancement <see cref="Level"/> (<see cref="EnhancementTuning.Scaled"/>).</summary>
    public ItemStats Stats(ItemData definition, EnhancementTuning enhancement)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(enhancement);
        if (definition.Id != DefinitionId) throw new ArgumentException($"item {Id} is a '{DefinitionId}', not a '{definition.Id}'", nameof(definition));
        return enhancement.Scaled(definition.StatsAt(Rarity), Level);
    }
}
