using Ashgate.Online.Protocol;

namespace Ashgate.Online.Dungeon;

/// <summary>
/// A player's life as the dungeon holds it: dead or living, and the revives it has left (null: not counted). Set by a test routine
/// until hits on players, deaths and revives run on the server; a player starts living.
/// </summary>
public readonly record struct DungeonLife(bool Dead, int? RevivesLeft)
{
    public static DungeonLife Living => new(false, null);

    /// <summary>The revives count fits a start pose (<see cref="StartPoseMessage.MaxRevives"/>), or isn't counted.</summary>
    public bool IsInRange => RevivesLeft is null or (>= 0 and <= StartPoseMessage.MaxRevives);
}

/// <summary>Why a player starts where it does (<see cref="DungeonReturn.Choose"/>).</summary>
public enum StartReason
{
    /// <summary>A first join: the dungeon's entry, where its client starts.</summary>
    FirstJoin,

    /// <summary>A reconnect or a relogin takeover: the pose the dungeon held.</summary>
    Held,

    /// <summary>A reconnect or a takeover whose held pose has no floor below it: the dungeon's entry.</summary>
    NoFloor,

    /// <summary>A reconnect or a takeover the dungeon held no pose for: the dungeon's entry.</summary>
    NoHeldPose,
}

/// <summary>Where a joined player starts and why.</summary>
public readonly record struct DungeonStart(PresencePose Pose, StartReason Reason);

/// <summary>
/// Where a player that joined a dungeon starts (plan assumption 5). A first join starts at the dungeon's entry. A reconnect within
/// the window and a relogin takeover start at the pose the dungeon held, so a disconnect is no escape; a held pose with no floor
/// below it (the navigable level's check, a distance from data) goes to the entry instead. Until the rooms run on the server (which
/// then places a returning player by the party's room) nothing else moves the player.
/// </summary>
public static class DungeonReturn
{
    /// <summary>
    /// The start of a player that joined: <paramref name="entry"/> for a first join, else <paramref name="held"/> when
    /// <paramref name="hasFloor"/> finds floor below it, else <paramref name="entry"/>.
    /// </summary>
    public static DungeonStart Choose(bool resumed, PresencePose? held, PresencePose entry, Func<PresencePose, bool> hasFloor)
    {
        ArgumentNullException.ThrowIfNull(hasFloor);
        if (!resumed) return new DungeonStart(entry, StartReason.FirstJoin);
        if (held is not { } pose) return new DungeonStart(entry, StartReason.NoHeldPose);
        return hasFloor(pose) ? new DungeonStart(pose, StartReason.Held) : new DungeonStart(entry, StartReason.NoFloor);
    }

    /// <summary>The message telling the client <paramref name="start"/> and <paramref name="life"/>.</summary>
    public static StartPoseMessage Message(DungeonStart start, DungeonLife life) => new(start.Pose, life.Dead, life.RevivesLeft);
}
