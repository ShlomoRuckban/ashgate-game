namespace Ashgate.Combat.Rooms;

/// <summary>
/// A room's tunable numbers outside its waves: how long its gates take to close and open and how far ahead of them a
/// body stops them closing, when a living enemy counts as stuck or out of the room and is put back at its spawn point,
/// and how far (and how) spawns are pushed from players. Ticks are world ticks. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record RoomTuning
{
    /// <summary>The longest timer data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    /// <summary>The farthest distance data may set, in metres.</summary>
    public const float MaxDistance = 10f;

    /// <summary>The widest gate approach margin data may set, in metres.</summary>
    public const float MaxApproachMargin = 2f;

    /// <summary>The narrowest and widest spacing of the spawn push's rings, in metres.</summary>
    public const float MinRingStep = 0.05f;

    public const float MaxRingStep = 2f;

    /// <summary>Ticks a gate's close motion takes when nothing is in its way (it waits while a body is).</summary>
    public int GateCloseTicks { get; init; } = 30;

    public int GateOpenTicks { get; init; } = 30;

    /// <summary>
    /// How far beyond its slab, on both sides, a closing gate keeps its doorway clear: farther than a dodge moves in one
    /// tick (0.33 m). Measured: a body dodging under a descending edge clipped 7 cm into the slab within one tick.
    /// </summary>
    public float GateApproachMargin { get; init; } = 0.4f;

    /// <summary>Ticks in a row a living enemy that wants to walk may stay within <see cref="StuckDistance"/> of one spot before it is put back.</summary>
    public int StuckTicks { get; init; } = 180;

    /// <summary>How far, in metres, an enemy must get from where it was to count as making progress.</summary>
    public float StuckDistance { get; init; } = 0.5f;

    /// <summary>Ticks in a row a living enemy may be outside the room's bounds before it is put back.</summary>
    public int OutOfBoundsTicks { get; init; } = 15;

    /// <summary>How far, in metres, an enemy's spot is kept from every player when it spawns or is put back.</summary>
    public float SpawnClearance { get; init; } = 1.5f;

    /// <summary>How far apart, in metres, the rings of candidate spots around a spawn point are when it has to be pushed.</summary>
    public float SpawnRingStep { get; init; } = global::Ashgate.Combat.Rooms.SpawnClearance.DefaultRingStep;

    /// <summary>The farthest a spawn point is pushed, in metres (at least one ring).</summary>
    public float SpawnMaxPush { get; init; } = global::Ashgate.Combat.Rooms.SpawnClearance.DefaultMaxPush;

    /// <summary>A copy with each value outside its range replaced by the default, one problem line each.</summary>
    public RoomTuning Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var defaults = new RoomTuning();
        int Ticks(int value, int min, int fallback, string name)
        {
            if (value >= min && value <= MaxTicks) return value;
            found.Add($"{name} {value} must be {min} to {MaxTicks}; using {fallback}");
            return fallback;
        }
        float Metres(float value, float min, float max, float fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }
        var ringStep = Metres(SpawnRingStep, MinRingStep, MaxRingStep, defaults.SpawnRingStep, nameof(SpawnRingStep));
        var result = new RoomTuning
        {
            GateCloseTicks = Ticks(GateCloseTicks, 1, defaults.GateCloseTicks, nameof(GateCloseTicks)),
            GateOpenTicks = Ticks(GateOpenTicks, 1, defaults.GateOpenTicks, nameof(GateOpenTicks)),
            GateApproachMargin = Metres(GateApproachMargin, 0f, MaxApproachMargin, defaults.GateApproachMargin, nameof(GateApproachMargin)),
            StuckTicks = Ticks(StuckTicks, 1, defaults.StuckTicks, nameof(StuckTicks)),
            StuckDistance = Metres(StuckDistance, 0.01f, MaxDistance, defaults.StuckDistance, nameof(StuckDistance)),
            OutOfBoundsTicks = Ticks(OutOfBoundsTicks, 1, defaults.OutOfBoundsTicks, nameof(OutOfBoundsTicks)),
            SpawnClearance = Metres(SpawnClearance, 0f, MaxDistance, defaults.SpawnClearance, nameof(SpawnClearance)),
            SpawnRingStep = ringStep,
            SpawnMaxPush = Metres(SpawnMaxPush, ringStep, MaxDistance, Math.Max(defaults.SpawnMaxPush, ringStep), nameof(SpawnMaxPush)),
        };
        problems = found;
        return result;
    }

    /// <summary>
    /// Problems with this (sanitized) tuning against the enemy kinds a room spawns, by kind: a stuck time longer than a
    /// kind's slot timeout lets a wedged enemy's slot run out (and it start waiting) before the stuck check fires.
    /// </summary>
    public List<string> SlotTimeoutProblems(IReadOnlyDictionary<string, int> slotTimeoutTicksByKind)
    {
        ArgumentNullException.ThrowIfNull(slotTimeoutTicksByKind);
        var found = new List<string>();
        foreach (var (kind, timeout) in slotTimeoutTicksByKind.OrderBy(k => k.Key, StringComparer.Ordinal))
            if (StuckTicks > timeout)
                found.Add($"{nameof(StuckTicks)} {StuckTicks} is longer than kind '{kind}''s slot timeout {timeout}: a wedged enemy loses its slot before it counts as stuck");
        return found;
    }
}
