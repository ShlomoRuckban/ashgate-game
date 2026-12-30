using Ashgate.Online.Protocol;

namespace Ashgate.Online.Rooms;

/// <summary>Why a player is moved.</summary>
public enum RoomMoveReason
{
    /// <summary>A living connected player outside the sealed room: on the seal, a report, a first join, a reconnect or a revive.</summary>
    OutsideSealedRoom,

    /// <summary>A reconnect while the party's room is past the player's own room (forward only).</summary>
    PartyAhead,

    /// <summary>A reconnect at a pose with no floor below it.</summary>
    NoFloor,
}

/// <summary>
/// A move the server decided: put <see cref="PlayerId"/> at <see cref="To"/>, the entry of room <see cref="Room"/> (null: the
/// dungeon's entry). The glue sends it as the forced state; the membership already counts the player at <see cref="To"/>.
/// </summary>
public readonly record struct RoomMove(long PlayerId, PresencePose To, int? Room, RoomMoveReason Reason);

/// <summary>
/// Which room each dungeon player is in and who is moved where (plan M8.6c, assumptions 5, 9 and 15), engine-free. A player is in
/// a room while its pose is inside the room's bounds; its own room is the last room whose bounds it entered (when one pose enters
/// several, the furthest), so a pose in a corridor between rooms keeps a room. Only living connected players count for a room and
/// its enemies (<see cref="Counts"/>: the seal, the gate's check, enemy targets); a dropped or dead one doesn't. The party's room
/// is the sealed room while one is sealed, otherwise the furthest own room among the counted players, always computed without the
/// player being placed. Moves: when a room seals, every counted player outside it goes to its entry; after that, any counted
/// player outside the sealed room (a report, a first join, a revive whose body is outside) goes to its entry. A reconnecting
/// living player goes to the party room's entry when a room is sealed and it is outside it, when the party room is past its own
/// room, or when its pose has no floor below it (a player inside the sealed room is never moved out, a player ahead keeps its
/// pose); with no party room a no-floor pose goes to the dungeon's entry and any other pose is kept. A dead player is never
/// moved; it comes back dead at its body's pose. Seals hold while players drop (a paused run keeps its rooms' seal state). Give it
/// only poses the server accepted (stale reports skipped by the caller). Cost: one bounds check per room per report (a dungeon has
/// a handful of rooms) and one per player on a seal (estimate, unmeasured); state is one entry per player, removed by <see cref="Left"/>.
/// </summary>
public sealed class RoomMembership
{
    private readonly DungeonLayout _layout;
    private readonly Dictionary<long, Member> _members = [];

    private sealed class Member(int rooms)
    {
        public PresencePose Pose;
        public bool Living = true;
        public bool Connected = true;
        public int? OwnRoom;
        public readonly bool[] Inside = new bool[rooms];
    }

    public RoomMembership(DungeonLayout layout) => _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    public DungeonLayout Layout => _layout;

    /// <summary>The sealed room's index, or null while none is sealed.</summary>
    public int? SealedRoom { get; private set; }

    public bool Knows(long playerId) => _members.ContainsKey(playerId);

    /// <summary>The player's own room (null: unknown, or no room entered yet).</summary>
    public int? OwnRoom(long playerId) => _members.TryGetValue(playerId, out var m) ? m.OwnRoom : null;

    /// <summary>Living and connected: the only players a room (its seal and gate) and its enemies (their targets) may count.</summary>
    public bool Counts(long playerId) => _members.TryGetValue(playerId, out var m) && Counts(m);

    /// <summary>Whether a counted player's pose is inside room <paramref name="room"/>.</summary>
    public bool CountedInside(long playerId, int room) =>
        _members.TryGetValue(playerId, out var m) && Counts(m) && InRange(room) && _layout.Rooms[room].Bounds.Contains(m.Pose);

    /// <summary>Whether any counted player is inside room <paramref name="room"/> (the check when its entry gate has closed).</summary>
    public bool AnyCountedInside(int room)
    {
        foreach (var id in _members.Keys)
            if (CountedInside(id, room)) return true;
        return false;
    }

    /// <summary>The sealed room, else the furthest own room among the counted players other than <paramref name="without"/>; null if none.</summary>
    public int? PartyRoom(long? without = null)
    {
        if (SealedRoom is { } sealedRoom) return sealedRoom;
        int? furthest = null;
        foreach (var (id, m) in _members)
            if (id != without && Counts(m) && m.OwnRoom is { } own && (furthest is null || own > furthest)) furthest = own;
        return furthest;
    }

    /// <summary>A player's first join at <paramref name="pose"/>, living and connected. A known player is a reconnect: use <see cref="Reconnect"/>.</summary>
    /// <returns>The move to the sealed room's entry when one is sealed and the pose is outside it; else null (also for a known player, unchanged).</returns>
    public RoomMove? Join(long playerId, PresencePose pose)
    {
        if (_members.ContainsKey(playerId)) return null;
        var m = new Member(_layout.Rooms.Count);
        _members[playerId] = m;
        Place(m, pose);
        return KeepInsideSealed(playerId, m);
    }

    /// <summary>A report's accepted pose. Ignored for an unknown or dropped player.</summary>
    /// <returns>The move to the sealed room's entry when the player counts and the pose is outside it; else null.</returns>
    public RoomMove? Report(long playerId, PresencePose pose)
    {
        if (!_members.TryGetValue(playerId, out var m) || !m.Connected) return null;
        Place(m, pose);
        return KeepInsideSealed(playerId, m);
    }

    /// <summary>
    /// Room <paramref name="room"/> sealed (its flow's Sealed event): every counted player outside it is moved to its entry, by
    /// player id. Ignored (no moves) while another room is sealed or for a room the layout doesn't have.
    /// </summary>
    public IReadOnlyList<RoomMove> Seal(int room)
    {
        if (!InRange(room) || (SealedRoom is { } other && other != room)) return [];
        SealedRoom = room;
        var moves = new List<RoomMove>();
        foreach (var id in _members.Keys.Order())
            if (KeepInsideSealed(id, _members[id]) is { } move) moves.Add(move);
        return moves;
    }

    /// <summary>Room <paramref name="room"/> is no longer sealed (cleared). Ignored for any other room.</summary>
    public void Unseal(int room)
    {
        if (SealedRoom == room) SealedRoom = null;
    }

    /// <summary>The player's connection ended: it is held, no longer counted, its own room and pose kept. Seals hold.</summary>
    public void Dropped(long playerId)
    {
        if (_members.TryGetValue(playerId, out var m)) m.Connected = false;
    }

    /// <summary>
    /// The player is back (a reconnect or a relogin) at its held pose <paramref name="pose"/>; <paramref name="hasFloor"/>: the
    /// navigable level has floor below it. Its life state is the one it dropped with.
    /// </summary>
    /// <returns>Where a living player is moved (the rules in the class summary), or null when it keeps its pose, is dead, or is unknown.</returns>
    public RoomMove? Reconnect(long playerId, PresencePose pose, bool hasFloor)
    {
        if (!_members.TryGetValue(playerId, out var m)) return null;
        var party = PartyRoom(without: playerId);
        m.Connected = true;
        Place(m, pose);
        if (!m.Living) return null;
        if (party is not { } room) return hasFloor ? null : MoveTo(playerId, m, null, RoomMoveReason.NoFloor);
        if (SealedRoom is not null)
        {
            if (!_layout.Rooms[room].Bounds.Contains(m.Pose)) return MoveTo(playerId, m, room, RoomMoveReason.OutsideSealedRoom);
            return hasFloor ? null : MoveTo(playerId, m, room, RoomMoveReason.NoFloor);
        }
        if (m.OwnRoom is not { } own || room > own) return MoveTo(playerId, m, room, RoomMoveReason.PartyAhead);
        return hasFloor ? null : MoveTo(playerId, m, room, RoomMoveReason.NoFloor);
    }

    /// <summary>The player died: no longer counted until revived; its body stays at its pose.</summary>
    public void Died(long playerId)
    {
        if (_members.TryGetValue(playerId, out var m)) m.Living = false;
    }

    /// <summary>The player revived at its body's pose <paramref name="body"/>.</summary>
    /// <returns>The move to the sealed room's entry when it is connected, a room is sealed and the body is outside it; else null.</returns>
    public RoomMove? Revived(long playerId, PresencePose body)
    {
        if (!_members.TryGetValue(playerId, out var m)) return null;
        m.Living = true;
        Place(m, body);
        return KeepInsideSealed(playerId, m);
    }

    /// <summary>The player left the run (saved and let go): forgotten.</summary>
    public void Left(long playerId) => _members.Remove(playerId);

    private static bool Counts(Member m) => m.Living && m.Connected;

    private bool InRange(int room) => room >= 0 && room < _layout.Rooms.Count;

    private RoomMove? KeepInsideSealed(long playerId, Member m)
    {
        if (SealedRoom is not { } room || !Counts(m)) return null;
        var bounds = _layout.Rooms[room].Bounds;
        // A room with no valid bounds contains nobody, so its entry wouldn't either: moving there would never end.
        if (!bounds.IsValid || bounds.Contains(m.Pose)) return null;
        return MoveTo(playerId, m, room, RoomMoveReason.OutsideSealedRoom);
    }

    private RoomMove MoveTo(long playerId, Member m, int? room, RoomMoveReason reason)
    {
        var to = room is { } r ? _layout.Rooms[r].Entry : _layout.Entry;
        Place(m, to);
        if (room is not null) m.OwnRoom = room;
        return new RoomMove(playerId, to, room, reason);
    }

    // Own room: the furthest room this pose is inside and the last one wasn't.
    private void Place(Member m, PresencePose pose)
    {
        m.Pose = pose;
        int? entered = null;
        for (var i = 0; i < m.Inside.Length; i++)
        {
            var inside = _layout.Rooms[i].Bounds.Contains(pose);
            if (inside && !m.Inside[i]) entered = i;
            m.Inside[i] = inside;
        }
        if (entered is not null) m.OwnRoom = entered;
    }
}
