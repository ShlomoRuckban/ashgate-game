namespace Ashgate.Combat.Rooms;

/// <summary>
/// A room's tunable numbers outside its waves: how long its gates take to close and open, when a living enemy counts
/// as stuck or out of the room and is put back at its spawn point, and how far spawns are pushed from players.
/// Ticks are world ticks. <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record RoomTuning
{
    /// <summary>The longest timer data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    /// <summary>The farthest distance data may set, in metres.</summary>
    public const float MaxDistance = 10f;

    /// <summary>Ticks a gate's close motion takes when nothing is in its way (it waits while a body is).</summary>
    public int GateCloseTicks { get; init; } = 30;

    public int GateOpenTicks { get; init; } = 30;

    /// <summary>Ticks in a row a living enemy that wants to walk may stay within <see cref="StuckDistance"/> of one spot before it is put back.</summary>
    public int StuckTicks { get; init; } = 180;

    /// <summary>How far, in metres, an enemy must get from where it was to count as making progress.</summary>
    public float StuckDistance { get; init; } = 0.5f;

    /// <summary>Ticks in a row a living enemy may be outside the room's bounds before it is put back.</summary>
    public int OutOfBoundsTicks { get; init; } = 15;

    /// <summary>How far, in metres, an enemy's spot is kept from every player when it spawns or is put back.</summary>
    public float SpawnClearance { get; init; } = 1.5f;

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
        float Metres(float value, float min, float fallback, string name)
        {
            if (value >= min && value <= MaxDistance) return value;
            found.Add($"{name} {value} must be {min} to {MaxDistance}; using {fallback}");
            return fallback;
        }
        var result = new RoomTuning
        {
            GateCloseTicks = Ticks(GateCloseTicks, 1, defaults.GateCloseTicks, nameof(GateCloseTicks)),
            GateOpenTicks = Ticks(GateOpenTicks, 1, defaults.GateOpenTicks, nameof(GateOpenTicks)),
            StuckTicks = Ticks(StuckTicks, 1, defaults.StuckTicks, nameof(StuckTicks)),
            StuckDistance = Metres(StuckDistance, 0.01f, defaults.StuckDistance, nameof(StuckDistance)),
            OutOfBoundsTicks = Ticks(OutOfBoundsTicks, 1, defaults.OutOfBoundsTicks, nameof(OutOfBoundsTicks)),
            SpawnClearance = Metres(SpawnClearance, 0f, defaults.SpawnClearance, nameof(SpawnClearance)),
        };
        problems = found;
        return result;
    }
}
