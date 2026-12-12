namespace Ashgate.Combat.Timing;

/// <summary>
/// One character's gameplay tick. Its presses, buffer ages and frame data
/// count this tick, not the shared world tick, so pausing it (hit-stop)
/// freezes that character alone: while paused, nothing it owns ages.
/// The owner calls <see cref="Advance"/> once per world tick.
/// </summary>
public sealed class GameplayClock(long start = 0)
{
    /// <summary>The current gameplay tick.</summary>
    public long Tick { get; private set; } = start;

    /// <summary>While true, <see cref="Advance"/> leaves <see cref="Tick"/> where it is.</summary>
    public bool Paused { get; set; }

    /// <summary>Hit-stop of this character, counted on the shared world tick.</summary>
    public HitStop HitStop { get; } = new();

    /// <summary>Moves to the next gameplay tick unless paused; returns whether it moved. Ignores <see cref="HitStop"/>.</summary>
    public bool Advance()
    {
        if (Paused) return false;
        Tick++;
        return true;
    }

    /// <summary>Moves to the next gameplay tick unless paused or in hit-stop on world tick <paramref name="worldTick"/>.</summary>
    public bool Advance(long worldTick) => !HitStop.Holds(worldTick) && Advance();
}
