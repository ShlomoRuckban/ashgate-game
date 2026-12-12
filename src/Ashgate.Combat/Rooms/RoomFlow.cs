namespace Ashgate.Combat.Rooms;

public enum RoomPhase
{
    /// <summary>Not entered yet: the entry gate is open, the exit gate closed (open in a corridor).</summary>
    Open,

    /// <summary>A living player crossed the entry trigger: both gates closed, waves running.</summary>
    Sealed,

    /// <summary>The last wave is dead: both gates open.</summary>
    Cleared,
}

public enum RoomEventKind
{
    Sealed,
    WaveStarted,
    Cleared,
}

/// <summary>An enemy the room wants spawned. The owner reports its death with <see cref="EnemyId"/>.</summary>
public readonly record struct RoomSpawn(int EnemyId, string Kind, string SpawnPointId);

/// <summary>
/// Something the room did on world tick <see cref="Tick"/>. For
/// <see cref="RoomEventKind.WaveStarted"/>, <see cref="WaveIndex"/> and <see cref="Spawns"/>
/// say which wave and what to spawn; otherwise the index is -1 and the list empty.
/// </summary>
public readonly record struct RoomEvent(RoomEventKind Kind, long Tick, int WaveIndex, IReadOnlyList<RoomSpawn> Spawns);

/// <summary>
/// A room's flow, engine-free: Open, then Sealed when a living player crosses the
/// entry trigger, then its waves in order, then Cleared. Events go into the list
/// the caller passes, so the owner can open gates and spawn enemies. Give it sanitized data.
/// </summary>
public sealed class RoomFlow
{
    private readonly HashSet<int> _alive = [];
    private int _nextEnemyId = 1;
    private long _nextWaveTick = -1;

    public RoomFlow(RoomData data)
    {
        Data = data;
    }

    public RoomData Data { get; }

    public RoomPhase Phase { get; private set; } = RoomPhase.Open;

    /// <summary>A room with no waves: it never seals and its exit is open.</summary>
    public bool IsCorridor => Data.Waves.Count == 0;

    /// <summary>Index of the wave that started last, or -1 before the first.</summary>
    public int WaveIndex { get; private set; } = -1;

    /// <summary>The next wave is waiting out its delay.</summary>
    public bool WaveDue => _nextWaveTick >= 0;

    /// <summary>Enemies of the current wave not reported dead yet.</summary>
    public IReadOnlyCollection<int> AliveEnemies => _alive;

    public bool EntryGateOpen => Phase != RoomPhase.Sealed;

    public bool ExitGateOpen => Phase == RoomPhase.Cleared || IsCorridor;

    /// <summary>
    /// A player crossed the entry trigger on <paramref name="tick"/>. Seals the room if the
    /// player is living, the room is still Open and it has waves. Returns true if it sealed.
    /// </summary>
    public bool EntryTriggerCrossed(bool playerLiving, long tick, List<RoomEvent> events)
    {
        if (!playerLiving || Phase != RoomPhase.Open || IsCorridor) return false;
        Phase = RoomPhase.Sealed;
        events.Add(new RoomEvent(RoomEventKind.Sealed, tick, -1, []));
        ScheduleNext(tick, events);
        return true;
    }

    /// <summary>
    /// Enemy <paramref name="enemyId"/> died on <paramref name="tick"/>, whatever state it was
    /// in (spawning in counts). Unknown or already reported ids are ignored (returns false).
    /// The last death of a wave starts the next one (after its delay) or clears the room.
    /// </summary>
    public bool EnemyDied(int enemyId, long tick, List<RoomEvent> events)
    {
        if (!_alive.Remove(enemyId)) return false;
        if (_alive.Count == 0) ScheduleNext(tick, events);
        return true;
    }

    /// <summary>Called every world tick: starts a wave whose delay has run out.</summary>
    public void Update(long tick, List<RoomEvent> events)
    {
        if (_nextWaveTick >= 0 && tick >= _nextWaveTick) StartWave(tick, events);
    }

    private void ScheduleNext(long tick, List<RoomEvent> events)
    {
        var next = WaveIndex + 1;
        if (next >= Data.Waves.Count)
        {
            Phase = RoomPhase.Cleared;
            events.Add(new RoomEvent(RoomEventKind.Cleared, tick, -1, []));
            return;
        }
        _nextWaveTick = tick + Math.Max(0, Data.Waves[next].DelayTicks);
        Update(tick, events);
    }

    private void StartWave(long tick, List<RoomEvent> events)
    {
        _nextWaveTick = -1;
        WaveIndex++;
        var wave = Data.Waves[WaveIndex];
        var spawns = new RoomSpawn[wave.Spawns.Count];
        for (var i = 0; i < spawns.Length; i++)
        {
            var id = _nextEnemyId++;
            spawns[i] = new RoomSpawn(id, wave.Spawns[i].Kind, wave.Spawns[i].SpawnPointId);
            _alive.Add(id);
        }
        events.Add(new RoomEvent(RoomEventKind.WaveStarted, tick, WaveIndex, spawns));
        // Unsanitized data may hold an empty wave; it ends on the tick it starts instead of stalling the room.
        if (spawns.Length == 0) ScheduleNext(tick, events);
    }
}
