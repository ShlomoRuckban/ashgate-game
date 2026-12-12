namespace Ashgate.Combat.Rooms;

/// <summary>
/// Watches one living enemy for being outside its room: it counts as out of bounds on the
/// <see cref="RoomTuning.OutOfBoundsTicks"/>-th tick in a row outside. Any tick inside starts the count again.
/// </summary>
public sealed class OutOfBoundsWatch
{
    private readonly int _ticks;
    private int _count;

    public OutOfBoundsWatch(RoomTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        _ticks = Math.Max(tuning.OutOfBoundsTicks, 1);
    }

    /// <summary>Ticks in a row it has been outside.</summary>
    public int Count => _count;

    /// <summary>One tick. Returns true on the tick it counts as out of bounds; the count then starts again.</summary>
    public bool Step(bool inside)
    {
        if (inside)
        {
            _count = 0;
            return false;
        }
        if (++_count < _ticks) return false;
        _count = 0;
        return true;
    }

    public void Clear() => _count = 0;
}
