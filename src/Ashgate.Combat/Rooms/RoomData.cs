namespace Ashgate.Combat.Rooms;

/// <summary>One enemy of a wave: its kind (an enemy data id, for example "grunt") and the spawn point id it appears at.</summary>
public sealed record WaveSpawn(string Kind, string SpawnPointId);

/// <summary>
/// One wave of a room. It starts <see cref="DelayTicks"/> world ticks after the
/// room seals (the first wave) or after the last enemy of the wave before dies.
/// </summary>
public sealed record WaveData
{
    public IReadOnlyList<WaveSpawn> Spawns { get; init; } = [];

    /// <summary>World ticks between the trigger (seal or last death) and this wave's spawn. 0 = the same tick.</summary>
    public int DelayTicks { get; init; }
}

/// <summary>
/// A room's wave data, engine-free. A room authored with no waves is a corridor and never seals.
/// The client loads it from a data file; <see cref="Sanitized"/> checks it against
/// the enemy kinds that exist and the room's spawn points.
/// </summary>
public sealed record RoomData
{
    /// <summary>The longest delay data may set before a wave: 5 s at the 60 Hz physics tick.</summary>
    public const int MaxDelayTicks = 300;

    /// <summary>Run in order. Each starts only after every enemy of the one before is dead.</summary>
    public IReadOnlyList<WaveData> Waves { get; init; } = [];

    /// <summary>
    /// Set by <see cref="Sanitized"/> when the data had waves and all of them were dropped. Such a
    /// room is still a combat room: it seals and clears on the same tick, so a run can't get stuck on it.
    /// </summary>
    public bool AllWavesDropped { get; init; }

    /// <summary>
    /// Whether clearing the room opens its exit gate. Off for a room whose exit leads nowhere (a dungeon's final room).
    /// A corridor (no waves) never seals, and its exit is always open.
    /// </summary>
    public bool ExitOpensOnClear { get; init; } = true;

    /// <summary>
    /// A copy that only holds spawns whose kind is in <paramref name="knownKinds"/> and whose
    /// spawn point is in <paramref name="spawnPointIds"/> and not used earlier in the same wave,
    /// with one problem line per skipped spawn or fixed value. A wave left with no spawns is
    /// dropped, so it can't stall the room. Delays are clamped into 0 to <see cref="MaxDelayTicks"/>.
    /// </summary>
    public RoomData Sanitized(IReadOnlySet<string> knownKinds, IReadOnlySet<string> spawnPointIds, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(knownKinds);
        ArgumentNullException.ThrowIfNull(spawnPointIds);
        var found = new List<string>();
        var source = Waves;
        if (source is null)
        {
            found.Add($"{nameof(Waves)} is missing; the room is a corridor");
            source = [];
        }

        var waves = new List<WaveData>(source.Count);
        for (var w = 0; w < source.Count; w++)
        {
            var wave = source[w];
            if (wave is null)
            {
                found.Add($"wave {w} is missing; dropped");
                continue;
            }

            var spawns = new List<WaveSpawn>();
            var usedPoints = new HashSet<string>();
            var sourceSpawns = wave.Spawns ?? [];
            for (var s = 0; s < sourceSpawns.Count; s++)
            {
                var spawn = sourceSpawns[s];
                if (spawn is null)
                {
                    found.Add($"wave {w} spawn {s} is missing; skipped");
                    continue;
                }
                if (string.IsNullOrEmpty(spawn.Kind) || !knownKinds.Contains(spawn.Kind))
                {
                    found.Add($"wave {w} spawn {s}: unknown enemy kind '{spawn.Kind}'; skipped");
                    continue;
                }
                if (string.IsNullOrEmpty(spawn.SpawnPointId) || !spawnPointIds.Contains(spawn.SpawnPointId))
                {
                    found.Add($"wave {w} spawn {s}: missing spawn point '{spawn.SpawnPointId}'; skipped");
                    continue;
                }
                if (!usedPoints.Add(spawn.SpawnPointId))
                {
                    found.Add($"wave {w} spawn {s}: spawn point '{spawn.SpawnPointId}' is already used in this wave; skipped");
                    continue;
                }
                spawns.Add(spawn);
            }

            if (spawns.Count == 0)
            {
                found.Add($"wave {w} has no valid spawns; dropped");
                continue;
            }

            var delay = wave.DelayTicks;
            if (delay < 0 || delay > MaxDelayTicks)
            {
                var clamped = Math.Clamp(delay, 0, MaxDelayTicks);
                found.Add($"wave {w} {nameof(WaveData.DelayTicks)} {delay} must be between 0 and {MaxDelayTicks}; using {clamped}");
                delay = clamped;
            }
            waves.Add(new WaveData { Spawns = spawns, DelayTicks = delay });
        }

        var allDropped = waves.Count == 0 && (source.Count > 0 || AllWavesDropped);
        if (source.Count > 0 && waves.Count == 0) found.Add("no wave is left; the room seals and clears on the same tick");
        problems = found;
        return new RoomData { Waves = waves, AllWavesDropped = allDropped, ExitOpensOnClear = ExitOpensOnClear };
    }
}
