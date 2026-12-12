namespace Ashgate.Combat.Timing;

/// <summary>
/// One character's hit-stop, kept as "frozen through world tick <see cref="Until"/>".
/// A hit resolved on world tick W with N hit-stop ticks freezes the character
/// on world ticks W + 1 to W + N. Overlapping hit-stops take the longest
/// remaining one, never the sum (ADR 0004), whatever their source (dealt or taken).
/// Freezes from received hits (<see cref="StartReceived"/>) are also capped by the
/// <see cref="Budget"/>; dealt ones (<see cref="Start"/>) never are and don't use it.
/// </summary>
public sealed class HitStop
{
    // World ticks frozen by received hits, as inclusive runs in time order, kept for one window.
    private readonly List<(long From, long To)> _received = [];
    private FreezeBudget _budget = new();

    // The last world tick frozen by a dealt hit (Start).
    private long _dealtUntil = long.MinValue;

    /// <summary>The last frozen world tick (<see cref="long.MinValue"/> when none was ever started).</summary>
    public long Until { get; private set; } = long.MinValue;

    /// <summary>The cap on freezes from received hits. Bad values are sanitized on set.</summary>
    public FreezeBudget Budget
    {
        get => _budget;
        set => _budget = (value ?? new FreezeBudget()).Sanitized(out _);
    }

    /// <summary>Freezes for the <paramref name="ticks"/> world ticks after <paramref name="hitTick"/>, unless a longer freeze is already running. Not capped: for hits the character deals.</summary>
    public void Start(long hitTick, int ticks)
    {
        if (ticks <= 0) return;
        _dealtUntil = Math.Max(_dealtUntil, hitTick + ticks);
        Until = Math.Max(Until, hitTick + ticks);
    }

    /// <summary>
    /// Freezes for a hit the character received: like <see cref="Start"/>, but each world tick
    /// this adds to the received freeze must leave at most <see cref="FreezeBudget.FrozenTicks"/>
    /// received-frozen ticks in the <see cref="FreezeBudget.WindowTicks"/> ending on it. The freeze
    /// stops at the first tick that would go over. Ticks already frozen by an earlier received hit
    /// aren't counted twice, and ticks a dealt freeze already covers aren't counted at all.
    /// Returns the received-frozen ticks it added.
    /// </summary>
    public int StartReceived(long hitTick, int ticks)
    {
        if (ticks <= 0) return 0;
        var end = hitTick + ticks;
        var from = hitTick + 1;
        if (_received.Count > 0) from = Math.Max(from, _received[^1].To + 1);
        // Ticks a dealt freeze covers are frozen anyway, so they don't use the budget.
        from = Math.Max(from, _dealtUntil + 1);
        var added = 0;
        for (var tick = from; tick <= end; tick++)
        {
            if (ReceivedFrozenBetween(tick - _budget.WindowTicks + 1, tick - 1) + added + 1 > _budget.FrozenTicks) break;
            added++;
        }
        if (added == 0) return 0;
        var last = from + added - 1;
        if (_received.Count > 0 && _received[^1].To + 1 == from) _received[^1] = (_received[^1].From, last);
        else _received.Add((from, last));
        // Runs that ended a full window before the newest tick can't count again.
        _received.RemoveAll(run => run.To <= last - _budget.WindowTicks);
        Until = Math.Max(Until, last);
        return added;
    }

    /// <summary>World ticks from <paramref name="first"/> to <paramref name="last"/> (inclusive) frozen by received hits.</summary>
    public int ReceivedFrozenBetween(long first, long last)
    {
        long count = 0;
        foreach (var (from, to) in _received)
        {
            var overlap = Math.Min(to, last) - Math.Max(from, first) + 1;
            if (overlap > 0) count += overlap;
        }
        return (int)count;
    }

    /// <summary>Whether the character is frozen on world tick <paramref name="worldTick"/>.</summary>
    public bool Holds(long worldTick) => worldTick <= Until;

    /// <summary>Frozen world ticks still to come after <paramref name="worldTick"/>.</summary>
    public long TicksLeftAfter(long worldTick) => Until == long.MinValue ? 0 : Math.Max(0, Until - worldTick);

    /// <summary>Ends any freeze now and forgets the budget's history (teleports, respawns).</summary>
    public void Clear()
    {
        Until = long.MinValue;
        _dealtUntil = long.MinValue;
        _received.Clear();
    }
}
