namespace Ashgate.Combat.Rooms;

public enum RoomPhase
{
    /// <summary>Not entered yet: the entry gate is open, the exit gate closed (open in a corridor).</summary>
    Open,

    /// <summary>A living player is on the entry trigger: the entry gate is closing. No wave yet.</summary>
    Sealing,

    /// <summary>The entry gate closed with a living player inside: both gates closed, waves running.</summary>
    Sealed,

    /// <summary>The last wave is dead: both gates open.</summary>
    Cleared,
}

public enum RoomEventKind
{
    /// <summary>The entry gate should start closing.</summary>
    SealStarted,

    /// <summary>The entry gate closed with nobody living inside: the room is Open again and the gate should reopen.</summary>
    SealCancelled,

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
/// A room's flow, engine-free: Open, then Sealing when a living player is on the entry
/// trigger, Sealed once the entry gate has closed with a living player inside, then its
/// waves in order, then Cleared. Events go into the list the caller passes, so the owner
/// can move gates and spawn enemies. Give it sanitized data.
/// </summary>
/// <remarks>
/// Only <see cref="Phase"/> and the <see cref="RoomEventKind.Cleared"/> event mean the room is
/// clear: <see cref="AliveEnemies"/> is also empty while the next wave waits out its delay.
/// Enemy ids are unique within one room only.
/// </remarks>
public sealed class RoomFlow
{
    private readonly HashSet<int> _alive = [];
    private int _nextEnemyId = 1;
    private long _nextWaveTick = -1;

    /// <exception cref="ArgumentException">
    /// A wave, a wave's spawn list or a spawn is null, or data marked <see cref="RoomData.AllWavesDropped"/> still has waves.
    /// </exception>
    public RoomFlow(RoomData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Waves is null) throw new ArgumentException("room data has no wave list", nameof(data));
        if (data.AllWavesDropped && data.Waves.Count > 0) throw new ArgumentException("room data marked as all waves dropped still has waves", nameof(data));
        for (var w = 0; w < data.Waves.Count; w++)
        {
            if (data.Waves[w]?.Spawns is not { } spawns) throw new ArgumentException($"wave {w} or its spawn list is null", nameof(data));
            if (spawns.Any(s => s is null)) throw new ArgumentException($"wave {w} has a null spawn", nameof(data));
        }
        Data = data;
    }

    public RoomData Data { get; }

    public RoomPhase Phase { get; private set; } = RoomPhase.Open;

    /// <summary>A room authored with no waves: it never seals and its exit is open.</summary>
    public bool IsCorridor => Data.Waves.Count == 0 && !Data.AllWavesDropped;

    /// <summary>Index of the wave that started last, or -1 before the first.</summary>
    public int WaveIndex { get; private set; } = -1;

    /// <summary>The next wave is waiting out its delay.</summary>
    public bool WaveDue => _nextWaveTick >= 0;

    /// <summary>Enemies of the current wave not reported dead yet.</summary>
    public IReadOnlyCollection<int> AliveEnemies => _alive;

    public bool EntryGateOpen => Phase is RoomPhase.Open or RoomPhase.Cleared;

    public bool ExitGateOpen => (Phase == RoomPhase.Cleared && Data.ExitOpensOnClear) || IsCorridor;

    /// <summary>
    /// The owner calls this on every world tick for each player overlapping the entry trigger,
    /// not only when a body enters it, so a player revived on the trigger still seals the room.
    /// A living player in an Open room with waves starts the seal (the entry gate closes; see
    /// <see cref="EntryGateClosed"/>). In a room whose waves were all dropped by sanitizing, it
    /// seals and clears on this tick. Returns true if the room left Open.
    /// </summary>
    public bool PlayerOnEntryTrigger(bool playerLiving, long tick, List<RoomEvent> events)
    {
        if (!playerLiving || Phase != RoomPhase.Open || IsCorridor) return false;
        if (Data.AllWavesDropped)
        {
            Seal(tick, events);
            return true;
        }
        Phase = RoomPhase.Sealing;
        events.Add(new RoomEvent(RoomEventKind.SealStarted, tick, -1, []));
        return true;
    }

    /// <summary>
    /// The entry gate finished closing on <paramref name="tick"/>. With a living player inside the
    /// room this confirms the seal and starts the first wave (after its delay). With none, the room
    /// goes back to Open and can seal again. Ignored unless the room is Sealing.
    /// </summary>
    public void EntryGateClosed(bool livingPlayerInside, long tick, List<RoomEvent> events)
    {
        if (Phase != RoomPhase.Sealing) return;
        if (livingPlayerInside)
        {
            Seal(tick, events);
            return;
        }
        Phase = RoomPhase.Open;
        events.Add(new RoomEvent(RoomEventKind.SealCancelled, tick, -1, []));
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

    private void Seal(long tick, List<RoomEvent> events)
    {
        Phase = RoomPhase.Sealed;
        events.Add(new RoomEvent(RoomEventKind.Sealed, tick, -1, []));
        ScheduleNext(tick, events);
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
