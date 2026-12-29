namespace Ashgate.Combat.Items;

/// <summary>
/// Issues item instance ids: one counter for every player's inventory (a session in M6, the server in M8), never one per
/// player, so no two items anywhere share an id and an item keeps its id when it changes hands. Ids are 1 to
/// <see cref="MaxItemId"/> (the backend's limit). A server starts it before any item is loaded or issued, one of two ways:
/// the id authority of a PC (the town) from the backend's next id (<see cref="StartAt"/>), handing ranges to other processes
/// with <see cref="TryReserve"/> and never issuing inside one; or a process that holds only ranges handed to it (a dungeon,
/// <see cref="StartInRange"/>, more with <see cref="AddRange"/>), which issues only from them and has none left once they run out.
/// </summary>
public sealed class ItemIdAuthority
{
    /// <summary>The highest item id (2^53 − 1, the backend's limit: exact in every JSON client).</summary>
    public const long MaxItemId = 9_007_199_254_740_991;

    /// <summary>The highest next id (2^53): at it every id is used up.</summary>
    public const long MaxNext = MaxItemId + 1;

    // Ranged only: the ranges after the current one, each [First, End), in the order they were added.
    private readonly Queue<(long First, long End)> _later = new();
    private long _end = MaxNext;
    private bool _issued;

    /// <param name="next">The first id to issue (a saved counter); kept to 1 to <see cref="MaxNext"/>.</param>
    public ItemIdAuthority(long next = 1)
    {
        Next = Math.Clamp(next, 1, MaxNext);
    }

    /// <summary>The id <see cref="Issue()"/> gives next (ranged: the next id of the current range, or its end once every range is used up).</summary>
    public long Next { get; private set; }

    /// <summary>True once <see cref="StartAt"/> or <see cref="StartInRange"/> set the start value.</summary>
    public bool Started { get; private set; }

    /// <summary>True when the ids come only from ranges handed to this process (<see cref="StartInRange"/>).</summary>
    public bool Ranged { get; private set; }

    /// <summary>True when no id is left to issue: <see cref="Issue()"/> then throws.</summary>
    public bool IsExhausted => Remaining == 0;

    /// <summary>How many ids are left to issue (ranged: in the current range and every later one).</summary>
    public long Remaining
    {
        get
        {
            var left = _end - Next;
            foreach (var (first, end) in _later) left += end - first;
            return left;
        }
    }

    /// <summary>
    /// Sets the first id to issue (the backend's next id), once, before any id is issued, so no issued id can be one a stored
    /// item already has.
    /// </summary>
    /// <exception cref="InvalidOperationException">An id was issued already, or the start was set already.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="next"/> is outside 1 to <see cref="MaxNext"/>.</exception>
    public void StartAt(long next)
    {
        CheckStart();
        if (next < 1 || next > MaxNext) throw new ArgumentOutOfRangeException(nameof(next), next, $"the next item id must be 1 to {MaxNext}");
        Next = next;
        Started = true;
    }

    /// <summary>
    /// Starts a process that issues only from ranges handed to it: ids <paramref name="first"/> to <paramref name="first"/> +
    /// <paramref name="count"/> − 1 first, then each range from <see cref="AddRange"/>. Once, before any id is issued.
    /// </summary>
    /// <exception cref="InvalidOperationException">An id was issued already, or the start was set already.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The range isn't inside 1 to <see cref="MaxItemId"/>, or is empty.</exception>
    public void StartInRange(long first, long count)
    {
        CheckStart();
        CheckRange(first, count);
        Next = first;
        _end = first + count;
        Ranged = true;
        Started = true;
    }

    /// <summary>
    /// A further range for a ranged process (a refill before the current one runs out): issued once every earlier range is used up.
    /// </summary>
    /// <exception cref="InvalidOperationException">Not ranged, or the range overlaps one this process holds.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The range isn't inside 1 to <see cref="MaxItemId"/>, or is empty.</exception>
    public void AddRange(long first, long count)
    {
        if (!Ranged) throw new InvalidOperationException("only a process started in a range (StartInRange) takes more ranges");
        CheckRange(first, count);
        var end = first + count;
        if (Overlaps(first, end, Next, _end) || _later.Any(r => Overlaps(first, end, r.First, r.End)))
            throw new InvalidOperationException($"the range {first} to {end - 1} overlaps one this process holds");
        if (Next == _end && _later.Count == 0)
        {
            Next = first;
            _end = end;
        }
        else _later.Enqueue((first, end));
    }

    /// <summary>
    /// The PC's id authority hands <paramref name="count"/> ids to another process: ids <paramref name="first"/> to
    /// <paramref name="first"/> + <paramref name="count"/> − 1 are taken from the counter and never issued here. False, with
    /// nothing taken, when fewer ids are left or the authority isn't started (or is ranged).
    /// </summary>
    public bool TryReserve(long count, out long first)
    {
        first = 0;
        if (!Started || Ranged || count < 1 || count > _end - Next) return false;
        first = Next;
        Next += count;
        _issued = true;
        return true;
    }

    /// <summary>
    /// True when <paramref name="id"/> is one this authority would still issue (above the counter, or in a range of its own not
    /// issued yet): no stored item can hold it, so an item claiming it is refused or given a new id. An id outside
    /// 1 to <see cref="MaxItemId"/> is false (the caller checks the bounds).
    /// </summary>
    public bool IsUnissued(long id)
    {
        if (id < 1 || id > MaxItemId) return false;
        if (id >= Next && id < _end) return true;
        foreach (var (first, end) in _later)
            if (id >= first && id < end) return true;
        return false;
    }

    /// <exception cref="InvalidOperationException">Every id is used up (<see cref="IsExhausted"/>).</exception>
    public long Issue()
    {
        Advance();
        if (Next >= _end) throw new InvalidOperationException(Exhausted());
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
        Advance();
        if (Next >= _end) throw new InvalidOperationException(Exhausted());
        var item = new ItemInstance(Next, definition.Id, rarity) { Count = count };
        if (item.Problem(definition) is { } problem) throw new ArgumentException(problem, nameof(count));
        _issued = true;
        Next++;
        return item;
    }

    // A used-up current range gives way to the next one.
    private void Advance()
    {
        if (Next < _end || _later.Count == 0) return;
        (Next, _end) = _later.Dequeue();
    }

    private string Exhausted() => Ranged ? "no item id is left in this process's ranges" : $"item ids are used up (the next id is {Next})";

    private void CheckStart()
    {
        if (_issued) throw new InvalidOperationException("ids were issued already; the start value must come first");
        if (Started) throw new InvalidOperationException($"the start value is set already ({Next})");
    }

    private static void CheckRange(long first, long count)
    {
        if (first < 1 || first > MaxItemId) throw new ArgumentOutOfRangeException(nameof(first), first, $"a range starts at 1 to {MaxItemId}");
        if (count < 1 || count > MaxNext - first) throw new ArgumentOutOfRangeException(nameof(count), count, $"a range holds 1 id or more and ends at {MaxItemId} at most");
    }

    private static bool Overlaps(long a, long aEnd, long b, long bEnd) => a < bEnd && b < aEnd;
}
