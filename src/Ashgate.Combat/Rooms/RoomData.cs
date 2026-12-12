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
/// A room's wave data, engine-free. A room with no waves is a corridor and never seals.
/// The client loads it from a data file; <see cref="Sanitized"/> checks it against
/// the enemy kinds that exist and the room's spawn points.
/// </summary>
public sealed record RoomData
{
    /// <summary>The longest delay data may set before a wave: 60 s at the 60 Hz physics tick.</summary>
    public const int MaxDelayTicks = 3600;

    /// <summary>Run in order. Each starts only after every enemy of the one before is dead.</summary>
    public IReadOnlyList<WaveData> Waves { get; init; } = [];

    /// <summary>
    /// A copy that only holds spawns whose kind is in <paramref name="knownKinds"/> and whose
    /// spawn point is in <paramref name="spawnPointIds"/>, with one problem line per skipped
    /// spawn or fixed value. A wave left with no spawns is dropped, so it can't stall the room.
    /// </summary>
    public RoomData Sanitized(IReadOnlySet<string> knownKinds, IReadOnlySet<string> spawnPointIds, out List<string> problems)
    {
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
                found.Add($"wave {w} {nameof(WaveData.DelayTicks)} {delay} must be between 0 and {MaxDelayTicks}; using 0");
                delay = 0;
            }
            waves.Add(new WaveData { Spawns = spawns, DelayTicks = delay });
        }

        if (source.Count > 0 && waves.Count == 0) found.Add("no wave is left; the room is a corridor and never seals");
        problems = found;
        return new RoomData { Waves = waves };
    }
}
