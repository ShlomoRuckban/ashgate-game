namespace Ashgate.Combat.Damage;

/// <summary>
/// The ids hit claims, hit events and the run name entities by (ADR 0004). A player's id is its stable player id (1 to
/// <see cref="MaxPlayerId"/>), the same in every scene; every other entity (enemies, dummies, hazards, projectiles) gets an
/// id this authority issues, from <see cref="FirstIssued"/> up, so an issued id never equals a player's. One authority per
/// world: the local game in solo, the dungeon server in M8. Id 0 is never an entity (a scripted hit's "no attacker").
/// </summary>
public sealed class EntityIdAuthority
{
    /// <summary>The first issued id (2^62): every id below it is a player's or 0.</summary>
    public const ulong FirstIssued = 1UL << 62;

    /// <summary>The highest player id that is also an entity id.</summary>
    public const long MaxPlayerId = (long)FirstIssued - 1;

    /// <summary>The id <see cref="Issue"/> gives next.</summary>
    public ulong Next { get; private set; } = FirstIssued;

    /// <summary>A fresh id for an entity that isn't a player; never the same twice.</summary>
    /// <exception cref="InvalidOperationException">Every issued id is used up (2^62 of them).</exception>
    public ulong Issue()
    {
        if (Next == ulong.MaxValue) throw new InvalidOperationException("entity ids are used up");
        return Next++;
    }

    /// <summary>Whether <paramref name="playerId"/> can be a player's entity id (1 to <see cref="MaxPlayerId"/>).</summary>
    public static bool IsPlayerIdUsable(long playerId) => playerId is >= 1 and <= MaxPlayerId;

    /// <summary>The entity id of the player with <paramref name="playerId"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="playerId"/> is outside 1 to <see cref="MaxPlayerId"/>.</exception>
    public static ulong ForPlayer(long playerId)
    {
        if (!IsPlayerIdUsable(playerId)) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, $"a player's entity id needs a player id of 1 to {MaxPlayerId}");
        return (ulong)playerId;
    }

    /// <summary>Whether <paramref name="entityId"/> names a player (and so equals that player's id).</summary>
    public static bool IsPlayer(ulong entityId) => entityId is >= 1 and < FirstIssued;
}
