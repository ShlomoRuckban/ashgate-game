namespace Ashgate.Online.Sessions;

/// <summary>
/// The legs the game's travels between the town and a dungeon take, counted across travels (each travel is a new node, and a
/// dungeon that drops the player without a goodbye starts a new one): past <see cref="MaxLegs"/> the next leg is refused, so a
/// town and a dungeon that keep sending the character back and forth can't loop. The count starts afresh once the player stayed
/// in one scene for the settle time, when the player or a server chooses a trip, and when the world is left. Counted in game
/// ticks, never the wall clock.
/// </summary>
public sealed class TravelLegs(int maxLegs)
{
    private long? _enteredTick;

    public int MaxLegs { get; } = maxLegs > 0 ? maxLegs : throw new ArgumentOutOfRangeException(nameof(maxLegs));

    /// <summary>Legs taken since the count last started afresh.</summary>
    public int Taken { get; private set; }

    /// <summary>
    /// A travel leg starts at <paramref name="tick"/>: false once <see cref="MaxLegs"/> were taken without the player staying
    /// <paramref name="settleTicks"/> in the scene it last entered.
    /// </summary>
    public bool TryLeg(long tick, long settleTicks)
    {
        if (_enteredTick is { } entered && tick - entered >= settleTicks) Taken = 0;
        _enteredTick = null;
        if (Taken >= MaxLegs) return false;
        Taken++;
        return true;
    }

    /// <summary>The player entered the town or a dungeon at <paramref name="tick"/>.</summary>
    public void Entered(long tick) => _enteredTick = tick;

    /// <summary>The world was left, or the player or a server chose the next trip: the count starts from 0.</summary>
    public void Reset()
    {
        Taken = 0;
        _enteredTick = null;
    }
}
