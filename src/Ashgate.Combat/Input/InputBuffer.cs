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

    // The last chain Chain returned, for the entries as they were (_changes counts Add, EndChain and Clear). The array is never
    // written after it is made, so while neither the entries nor the chain's ends changed the same one is returned again.
    private int _changes;
    private (int Changes, int Oldest, int Newest, InputCommand[] Chain)? _lastChain;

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

    /// <summary>Adds a command. Ticks must not go backwards. A command that isn't buffered (<see cref="IsBuffered"/>) is ignored.</summary>
    public void Add(InputCommand command)
    {
        if (!IsBuffered(command)) return;
        if (_entries.Count > 0 && command.Tick < _entries[^1].Command.Tick)
            throw new ArgumentException($"tick {command.Tick} is before the newest buffered tick {_entries[^1].Command.Tick}", nameof(command));
        _changes++;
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

    /// <summary>
    /// <see cref="TryConsume(long, Func{InputCommand, bool}, out InputCommand)"/> with the predicate's data passed in, so a static
    /// predicate allocates nothing (the motor asks every tick).
    /// </summary>
    public bool TryConsume<TState>(long now, TState state, Func<InputCommand, TState, bool> match, out InputCommand command)
    {
        foreach (var e in _entries)
        {
            if (e.Consumed || !IsLive(e.Command, now) || !match(e.Command, state)) continue;
            e.Consumed = true;
            command = e.Command;
            return true;
        }
        command = default;
        return false;
    }

    public bool TryConsume(long now, CommandKind kind, out InputCommand command) =>
        TryConsume(now, kind, static (c, kind) => c.Kind == kind, out command);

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

    /// <summary><see cref="TryPeekNewest(long, Func{InputCommand, bool}, out InputCommand)"/> with the predicate's data passed in, so a static predicate allocates nothing.</summary>
    public bool TryPeekNewest<TState>(long now, TState state, Func<InputCommand, TState, bool> match, out InputCommand command)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            if (e.Consumed || !IsLive(e.Command, now) || !match(e.Command, state)) continue;
            command = e.Command;
            return true;
        }
        command = default;
        return false;
    }

    /// <summary>
    /// The unconsumed live commands, newest first, for a <c>foreach</c> that allocates nothing (no predicate closure).
    /// Don't add to the buffer while walking it.
    /// </summary>
    public NewestFirstEnumerator NewestFirst(long now) => new(this, now);

    /// <summary>Walks <see cref="NewestFirst"/>; a struct, so a <c>foreach</c> over it allocates nothing.</summary>
    public struct NewestFirstEnumerator
    {
        private readonly InputBuffer _buffer;
        private readonly long _now;
        private int _index;

        internal NewestFirstEnumerator(InputBuffer buffer, long now)
        {
            _buffer = buffer;
            _now = now;
            _index = buffer._entries.Count;
            Current = default;
        }

        public InputCommand Current { get; private set; }

        public readonly NewestFirstEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            while (--_index >= 0)
            {
                var e = _buffer._entries[_index];
                if (e.Consumed || !_buffer.IsLive(e.Command, _now)) continue;
                Current = e.Command;
                return true;
            }
            return false;
        }
    }

    /// <summary>Consumes every unconsumed command matching <paramref name="match"/>, whatever its age.</summary>
    public void ConsumeAll(Func<InputCommand, bool> match)
    {
        foreach (var e in _entries)
            if (!e.Consumed && match(e.Command)) e.Consumed = true;
    }

    /// <summary><see cref="ConsumeAll(Func{InputCommand, bool})"/> with the predicate's data passed in, so a static predicate allocates nothing.</summary>
    public void ConsumeAll<TState>(TState state, Func<InputCommand, TState, bool> match)
    {
        foreach (var e in _entries)
            if (!e.Consumed && match(e.Command, state)) e.Consumed = true;
    }

    /// <summary>
    /// The current run of presses, oldest first, skillbar keys left out (<see cref="IsChainLink"/>): empty when the newest press is
    /// more than <see cref="WindowTicks"/> old at <paramref name="now"/>;
    /// otherwise it goes back from the newest press while each gap to the next
    /// press is within <see cref="SequenceGapTicks"/>, stopping at the last <see cref="EndChain"/>.
    /// </summary>
    public IReadOnlyList<InputCommand> Chain(long now)
    {
        // Walks the entries in place: the motor asks every tick, so nothing is allocated unless a chain is returned.
        var newestIndex = PreviousLink(_entries.Count);
        if (newestIndex < 0) return [];
        var newest = _entries[newestIndex].Command.Tick;
        if (now < newest || now - newest > WindowTicks) return [];
        var count = 1;
        var oldestIndex = newestIndex;
        for (var prev = PreviousLink(oldestIndex); prev >= 0; prev = PreviousLink(prev))
        {
            if (_entries[oldestIndex].Command.Tick - _entries[prev].Command.Tick > SequenceGapTicks) break;
            oldestIndex = prev;
            count++;
        }
        if (_lastChain is { } last && last.Changes == _changes && last.Oldest == oldestIndex && last.Newest == newestIndex) return last.Chain;
        var chain = new InputCommand[count];
        var n = 0;
        for (var i = oldestIndex; i <= newestIndex; i++)
            if (IsChainLink(_entries[i].Command)) chain[n++] = _entries[i].Command;
        _lastChain = (_changes, oldestIndex, newestIndex, chain);
        return chain;
    }

    // The index of the last chain link before index, not before the last EndChain; -1 when there is none.
    private int PreviousLink(int index)
    {
        for (var i = index - 1; i >= _chainStart; i--)
            if (IsChainLink(_entries[i].Command)) return i;
        return -1;
    }

    /// <summary>True when the newest press, the one a <see cref="Chain"/> ends with, has been consumed.</summary>
    public bool NewestIsConsumed
    {
        get
        {
            for (var i = _entries.Count - 1; i >= 0; i--)
                if (IsChainLink(_entries[i].Command)) return _entries[i].Consumed;
            return false;
        }
    }

    /// <summary>
    /// Skillbar key and pick-up presses take no part in chains, so a key pressed with or after a sequence's last click, or an R
    /// between its steps, doesn't break it.
    /// </summary>
    public static bool IsChainLink(InputCommand c) => c.Kind is not (CommandKind.Skill or CommandKind.PickUp);

    /// <summary>A pick-up press is decided on the tick it is pressed (M6 plan, assumption 9), so it never enters the buffer.</summary>
    public static bool IsBuffered(InputCommand c) => c.Kind != CommandKind.PickUp;

    /// <summary>
    /// Call when a sequence fires: its <paramref name="matchedPresses"/> newest chain presses
    /// and every older attack click are consumed, and the next <see cref="Chain"/> starts
    /// with the next press, so neither the sequence nor a click before it can fire again.
    /// Other buffered presses (a dodge, jump or guard pressed before the sequence, a skillbar key) stay consumable.
    /// </summary>
    public void EndChain(int matchedPresses)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(matchedPresses);
        var left = matchedPresses;
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var c = _entries[i].Command;
            var matched = left > 0 && IsChainLink(c);
            if (matched) left--;
            if (matched || c.Kind is CommandKind.AttackLeft or CommandKind.AttackRight) _entries[i].Consumed = true;
        }
        _chainStart = _entries.Count;
        _changes++;
    }

    public void Clear()
    {
        _entries.Clear();
        _chainStart = 0;
        _changes++;
    }

    private bool IsLive(InputCommand c, long now) => now >= c.Tick && now - c.Tick <= WindowTicks;

    private sealed class Entry(InputCommand command)
    {
        public InputCommand Command { get; } = command;
        public bool Consumed { get; set; }
    }
}
