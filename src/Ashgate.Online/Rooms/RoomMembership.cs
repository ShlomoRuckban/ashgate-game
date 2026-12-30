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
/// Which room each dungeon player is in and who is moved where, engine-free: the server keeps a living connected player inside a
/// sealed room, so the room can never seal with nobody inside, and a reconnect can't be used to skip ahead or get lost. A player is in
/// a room while its pose is inside the room's bounds; its own room is the last room whose bounds it entered (when one pose enters
/// several, the furthest), so a pose in a corridor between rooms keeps a room. Only living connected players count for a room and
/// its enemies (<see cref="Counts"/>: the seal, the gate's check, enemy targets); a dropped or dead one doesn't. The party's room
/// is the sealed room while one is sealed, otherwise the furthest own room among the counted players, always computed without the
/// player being placed. Moves: when a room seals, every counted player outside it goes to its entry; after that, any counted
/// player outside the sealed room (a report, a first join, a revive whose body is outside) goes to its entry. Each moved player gets
/// its own free spot by the entry (<see cref="EntrySpots"/>), so bodies don't land on each other. A reconnecting
/// living player goes to the party room's entry when a room is sealed and it is outside it, when the party room is past its own
/// room, or when its pose has no floor below it (a player inside the sealed room is never moved out, a player ahead keeps its
/// pose); with no party room a no-floor pose goes to the dungeon's entry and any other pose is kept. A dead player is never
/// moved; it comes back dead at its body's pose. A sealed room whose bounds aren't valid contains nobody, so nobody is moved into it
/// (a no-floor reconnect then goes to the dungeon's entry). A move to the dungeon's entry clears the player's own room. Seals hold while players drop (a paused run keeps its rooms' seal state). Give it
/// only poses the server accepted (stale reports skipped by the caller). Cost: one bounds check per room per report (a dungeon has
/// a handful of rooms), one per player on a seal, and one distance per player per spot tried on a move (estimate, unmeasured); state is one entry per player, removed by <see cref="Left"/>.
/// </summary>
public sealed class RoomMembership
{
    private readonly DungeonLayout _layout;
    private readonly EntrySpots _spots;
    private readonly Dictionary<long, Member> _members = [];

    private sealed class Member(int rooms)
    {
        public PresencePose Pose;
        public bool Living = true;
        public bool Connected = true;
        public int? OwnRoom;
        public readonly bool[] Inside = new bool[rooms];
    }

    /// <param name="spots">The entry spots' tuning (null: the defaults); sanitized, its problems in <see cref="Problems"/>.</param>
    public RoomMembership(DungeonLayout layout, EntrySpots? spots = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _spots = (spots ?? new EntrySpots()).Sanitized(out var problems);
        Problems = problems;
    }

    public DungeonLayout Layout => _layout;

    public EntrySpots Spots => _spots;

    /// <summary>Values fixed while sanitizing the entry spots' tuning.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The player's pose as the membership holds it (after any move), or null for an unknown player.</summary>
    public PresencePose? PoseOf(long playerId) => _members.TryGetValue(playerId, out var m) ? m.Pose : null;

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

    /// <summary>
    /// A player's join at <paramref name="pose"/>. A new player joins living and connected; a known one (dropped, or a relogin)
    /// is back, as <see cref="Reconnect"/> with <paramref name="hasFloor"/>, so a join can never leave it uncounted.
    /// </summary>
    /// <returns>For a new player, the move to the sealed room's entry when one is sealed and the pose is outside it; else null.</returns>
    public RoomMove? Join(long playerId, PresencePose pose, bool hasFloor = true)
    {
        if (_members.ContainsKey(playerId)) return Reconnect(playerId, pose, hasFloor);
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
            if (!_layout.Rooms[room].Bounds.IsValid) return hasFloor ? null : MoveTo(playerId, m, null, RoomMoveReason.NoFloor);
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
        if (room is not { } r)
        {
            // Back at the start: no room entered any more, or a partner's later reconnect would be sent on to this one's old room.
            Array.Clear(m.Inside);
            m.OwnRoom = null;
            Place(m, _layout.Entry);
            return new RoomMove(playerId, _layout.Entry, null, reason);
        }
        var to = FreeSpot(playerId, _layout.Rooms[r]);
        Place(m, to);
        m.OwnRoom = r;
        return new RoomMove(playerId, to, r, reason);
    }

    // The first spot by the entry inside the bounds that no other player's body is on; the entry itself if all are taken.
    private PresencePose FreeSpot(long playerId, RoomPlace place)
    {
        var entry = place.Entry;
        var rightX = MathF.Cos(entry.Yaw);
        var rightZ = -MathF.Sin(entry.Yaw);
        for (var i = 0; i < _spots.Count; i++)
        {
            var offset = _spots.Offset(i);
            var spot = entry with { X = entry.X + rightX * offset, Z = entry.Z + rightZ * offset };
            if (spot.IsInRange && place.Bounds.Contains(spot) && !Taken(playerId, spot)) return spot;
        }
        return entry;
    }

    private bool Taken(long playerId, PresencePose spot)
    {
        var near = _spots.TakenDistance * _spots.TakenDistance;
        foreach (var (id, other) in _members)
        {
            if (id == playerId) continue;
            var dx = other.Pose.X - spot.X;
            var dz = other.Pose.Z - spot.Z;
            if (dx * dx + dz * dz < near && MathF.Abs(other.Pose.Y - spot.Y) <= EntrySpots.SameFloorHeight) return true;
        }
        return false;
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
