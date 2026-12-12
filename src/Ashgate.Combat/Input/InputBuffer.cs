namespace Ashgate.Combat.Input;

/// <summary>
/// Remembers recent commands so that a press made slightly too early still
/// counts (design: "Short input buffer (~0.3 s)"). Two uses:
/// <list type="bullet">
/// <item><see cref="TryConsume"/>: gameplay takes a buffered press once the
/// character is free to act, if it is at most <see cref="WindowTicks"/> old.</item>
/// <item><see cref="Chain"/>: the run of recent presses that sequence matching
/// reads, where each press follows the one before within <see cref="SequenceGapTicks"/>.
/// Once a sequence fires, <see cref="EndChain"/> uses up the presses it matched.</item>
/// </list>
/// Time is the owner's gameplay ticks, never wall-clock time.
/// </summary>
public sealed class InputBuffer
{
    /// <summary>Most commands kept; older ones drop off.</summary>
    public const int DefaultCapacity = 32;

    private readonly List<Entry> _entries = [];
    private readonly int _capacity;

    // Index of the first entry that may still belong to a chain; EndChain moves it past every entry.
    private int _chainStart;

    /// <param name="windowTicks">How long a press stays consumable.</param>
    /// <param name="sequenceGapTicks">Longest gap between two steps of a sequence; defaults to <paramref name="windowTicks"/>.</param>
    /// <param name="capacity">Most commands kept.</param>
    public InputBuffer(int windowTicks, int? sequenceGapTicks = null, int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(windowTicks);
        if (sequenceGapTicks is { } gap) ArgumentOutOfRangeException.ThrowIfNegative(gap, nameof(sequenceGapTicks));
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        SequenceGapTicks = sequenceGapTicks ?? windowTicks;
        WindowTicks = windowTicks;
        _capacity = capacity;
    }

    /// <summary>
    /// Window length in ticks from seconds, rounded to the nearest tick
    /// (0.3 s at 60 ticks per second is 18 ticks).
    /// </summary>
    public static int TicksFor(double seconds, int ticksPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerSecond, 1);
        return (int)Math.Round(seconds * ticksPerSecond, MidpointRounding.AwayFromZero);
    }

    public int WindowTicks { get; }

    /// <summary>Longest gap between two presses of one <see cref="Chain"/>.</summary>
    public int SequenceGapTicks { get; }

    public int Count => _entries.Count;

    /// <summary>Adds a command. Ticks must not go backwards.</summary>
    public void Add(InputCommand command)
    {
        if (_entries.Count > 0 && command.Tick < _entries[^1].Command.Tick)
            throw new ArgumentException($"tick {command.Tick} is before the newest buffered tick {_entries[^1].Command.Tick}", nameof(command));
        _entries.Add(new Entry(command));
        if (_entries.Count > _capacity)
        {
            _entries.RemoveAt(0);
            if (_chainStart > 0) _chainStart--;
        }
    }

    public void AddRange(IEnumerable<InputCommand> commands)
    {
        foreach (var c in commands) Add(c);
    }

    /// <summary>
    /// Takes the oldest unconsumed command matching <paramref name="match"/>
    /// that is at most <see cref="WindowTicks"/> old at <paramref name="now"/>.
    /// A consumed command is never returned again but stays in <see cref="Chain"/>.
    /// </summary>
    public bool TryConsume(long now, Func<InputCommand, bool> match, out InputCommand command)
    {
        foreach (var e in _entries)
        {
            if (e.Consumed || !IsLive(e.Command, now) || !match(e.Command)) continue;
            e.Consumed = true;
            command = e.Command;
            return true;
        }
        command = default;
        return false;
    }

    public bool TryConsume(long now, CommandKind kind, out InputCommand command) =>
        TryConsume(now, c => c.Kind == kind, out command);

    /// <summary>
    /// The newest unconsumed command matching <paramref name="match"/> that is at
    /// most <see cref="WindowTicks"/> old at <paramref name="now"/>, without consuming it.
    /// </summary>
    public bool TryPeekNewest(long now, Func<InputCommand, bool> match, out InputCommand command)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            if (e.Consumed || !IsLive(e.Command, now) || !match(e.Command)) continue;
            command = e.Command;
            return true;
        }
        command = default;
        return false;
    }

    /// <summary>Consumes every unconsumed command matching <paramref name="match"/>, whatever its age.</summary>
    public void ConsumeAll(Func<InputCommand, bool> match)
    {
        foreach (var e in _entries)
            if (!e.Consumed && match(e.Command)) e.Consumed = true;
    }

    /// <summary>
    /// The current run of presses, oldest first: empty when the newest press is
    /// more than <see cref="WindowTicks"/> old at <paramref name="now"/>;
    /// otherwise it goes back from the newest press while each gap to the next
    /// press is within <see cref="SequenceGapTicks"/>, stopping at the last <see cref="EndChain"/>.
    /// </summary>
    public IReadOnlyList<InputCommand> Chain(long now)
    {
        if (_entries.Count <= _chainStart) return [];
        var newest = _entries[^1].Command.Tick;
        if (now < newest || now - newest > WindowTicks) return [];
        var start = _entries.Count - 1;
        while (start > _chainStart && _entries[start].Command.Tick - _entries[start - 1].Command.Tick <= SequenceGapTicks) start--;
        var chain = new InputCommand[_entries.Count - start];
        for (var i = start; i < _entries.Count; i++) chain[i - start] = _entries[i].Command;
        return chain;
    }

    /// <summary>True when the newest press, the one a <see cref="Chain"/> ends with, has been consumed.</summary>
    public bool NewestIsConsumed => _entries.Count > 0 && _entries[^1].Consumed;

    /// <summary>
    /// Call when a sequence fires: its <paramref name="matchedPresses"/> newest presses
    /// and every older attack click are consumed, and the next <see cref="Chain"/> starts
    /// with the next press, so neither the sequence nor a click before it can fire again.
    /// Other buffered presses (a dodge, jump or guard pressed before the sequence) stay consumable.
    /// </summary>
    public void EndChain(int matchedPresses)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(matchedPresses);
        var firstMatched = Math.Max(0, _entries.Count - matchedPresses);
        for (var i = 0; i < _entries.Count; i++)
            if (i >= firstMatched || _entries[i].Command.Kind is CommandKind.AttackLeft or CommandKind.AttackRight)
                _entries[i].Consumed = true;
        _chainStart = _entries.Count;
    }

    public void Clear()
    {
        _entries.Clear();
        _chainStart = 0;
    }

    private bool IsLive(InputCommand c, long now) => now >= c.Tick && now - c.Tick <= WindowTicks;

    private sealed class Entry(InputCommand command)
    {
        public InputCommand Command { get; } = command;
        public bool Consumed { get; set; }
    }
}
