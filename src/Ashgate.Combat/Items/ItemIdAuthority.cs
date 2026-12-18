namespace Ashgate.Combat.Items;

/// <summary>
/// Issues item instance ids: one counter for every player's inventory (a session in M6, the server in M8), never one per
/// player, so no two items anywhere share an id and an item keeps its id when it changes hands.
/// </summary>
public sealed class ItemIdAuthority
{
    /// <param name="next">The first id to issue (a saved counter); at least 1.</param>
    public ItemIdAuthority(long next = 1)
    {
        Next = Math.Max(1, next);
    }

    /// <summary>The id <see cref="Issue()"/> gives next.</summary>
    public long Next { get; private set; }

    public long Issue() => Next++;

    /// <summary>A new item of <paramref name="definition"/> with a fresh id; a material always gets its definition's rarity.</summary>
    /// <exception cref="ArgumentException">The item can't exist (<see cref="ItemInstance.Problem"/>), for example a bad count.</exception>
    public ItemInstance Issue(ItemData definition, Rarity rarity, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Kind == ItemKind.Material) rarity = definition.Rarity;
        var item = new ItemInstance(Next, definition.Id, rarity) { Count = count };
        if (item.Problem(definition) is { } problem) throw new ArgumentException(problem, nameof(count));
        Next++;
        return item;
    }
}
