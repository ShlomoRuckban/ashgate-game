namespace Ashgate.Combat.Items;

/// <summary>
/// Issues item instance ids: one counter for every player's inventory (a session in M6, the server in M8), never one per
/// player, so no two items anywhere share an id and an item keeps its id when it changes hands. Ids are 1 to
/// <see cref="MaxItemId"/> (the backend's limit); a server starts the counter from the backend's next id
/// (<see cref="StartAt"/>) before any item is loaded or issued.
/// </summary>
public sealed class ItemIdAuthority
{
    /// <summary>The highest item id (2^53 − 1, the backend's limit: exact in every JSON client).</summary>
    public const long MaxItemId = 9_007_199_254_740_991;

    /// <summary>The highest next id (2^53): at it every id is used up.</summary>
    public const long MaxNext = MaxItemId + 1;

    private bool _issued;

    /// <param name="next">The first id to issue (a saved counter); kept to 1 to <see cref="MaxNext"/>.</param>
    public ItemIdAuthority(long next = 1)
    {
        Next = Math.Clamp(next, 1, MaxNext);
    }

    /// <summary>The id <see cref="Issue()"/> gives next.</summary>
    public long Next { get; private set; }

    /// <summary>True once <see cref="StartAt"/> set the start value.</summary>
    public bool Started { get; private set; }

    /// <summary>True when every id up to <see cref="MaxItemId"/> is issued: <see cref="Issue()"/> then throws.</summary>
    public bool IsExhausted => Next > MaxItemId;

    /// <summary>
    /// Sets the first id to issue (the backend's next id, later a range's start), once, before any id is issued, so no
    /// issued id can be one a stored item already has.
    /// </summary>
    /// <exception cref="InvalidOperationException">An id was issued already, or the start was set already.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="next"/> is outside 1 to <see cref="MaxNext"/>.</exception>
    public void StartAt(long next)
    {
        if (_issued) throw new InvalidOperationException("ids were issued already; the start value must come first");
        if (Started) throw new InvalidOperationException($"the start value is set already ({Next})");
        if (next < 1 || next > MaxNext) throw new ArgumentOutOfRangeException(nameof(next), next, $"the next item id must be 1 to {MaxNext}");
        Next = next;
        Started = true;
    }

    /// <exception cref="InvalidOperationException">Every id is used up (<see cref="IsExhausted"/>).</exception>
    public long Issue()
    {
        if (IsExhausted) throw new InvalidOperationException($"item ids are used up (the next id is {Next})");
        _issued = true;
        return Next++;
    }

    /// <summary>A new item of <paramref name="definition"/> with a fresh id; a material always gets its definition's rarity.</summary>
    /// <exception cref="ArgumentException">The item can't exist (<see cref="ItemInstance.Problem"/>), for example a bad count.</exception>
    /// <exception cref="InvalidOperationException">Every id is used up (<see cref="IsExhausted"/>).</exception>
    public ItemInstance Issue(ItemData definition, Rarity rarity, int count = 1)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Kind == ItemKind.Material) rarity = definition.Rarity;
        if (IsExhausted) throw new InvalidOperationException($"item ids are used up (the next id is {Next})");
        var item = new ItemInstance(Next, definition.Id, rarity) { Count = count };
        if (item.Problem(definition) is { } problem) throw new ArgumentException(problem, nameof(count));
        _issued = true;
        Next++;
        return item;
    }
}
