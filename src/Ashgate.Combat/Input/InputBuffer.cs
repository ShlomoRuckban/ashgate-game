namespace Ashgate.Combat.Input;

/// <summary>
/// Remembers recent commands so that a press made slightly too early still
/// counts (design: "Short input buffer (~0.3 s)"). Two uses:
/// <list type="bullet">
/// <item><see cref="TryConsume"/>: gameplay takes a buffered press once the
/// character is free to act, if it is at most <see cref="WindowTicks"/> old.</item>
/// <item><see cref="Chain"/>: the run of recent presses that sequence matching
/// reads, where each press follows the one before within the window.</item>
/// </list>
/// Time is physics ticks, never wall-clock time.
/// </summary>
public sealed class InputBuffer
{
    /// <summary>Most commands kept; older ones drop off.</summary>
    public const int DefaultCapacity = 32;

    private readonly List<Entry> _entries = [];
    private readonly int _capacity;

    public InputBuffer(int windowTicks, int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(windowTicks);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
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

    public int Count => _entries.Count;

    /// <summary>Adds a command. Ticks must not go backwards.</summary>
    public void Add(InputCommand command)
    {
        if (_entries.Count > 0 && command.Tick < _entries[^1].Command.Tick)
            throw new ArgumentException($"tick {command.Tick} is before the newest buffered tick {_entries[^1].Command.Tick}", nameof(command));
        _entries.Add(new Entry(command));
        if (_entries.Count > _capacity) _entries.RemoveAt(0);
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
    /// The current run of presses, oldest first: empty when the newest press is
    /// older than the window at <paramref name="now"/>; otherwise it goes back
    /// from the newest press while each gap to the next press is within the window.
    /// </summary>
    public IReadOnlyList<InputCommand> Chain(long now)
    {
        if (_entries.Count == 0 || !IsLive(_entries[^1].Command, now)) return [];
        var start = _entries.Count - 1;
        while (start > 0 && _entries[start].Command.Tick - _entries[start - 1].Command.Tick <= WindowTicks) start--;
        var chain = new InputCommand[_entries.Count - start];
        for (var i = start; i < _entries.Count; i++) chain[i - start] = _entries[i].Command;
        return chain;
    }

    public void Clear() => _entries.Clear();

    private bool IsLive(InputCommand c, long now) => now >= c.Tick && now - c.Tick <= WindowTicks;

    private sealed class Entry(InputCommand command)
    {
        public InputCommand Command { get; } = command;
        public bool Consumed { get; set; }
    }
}
