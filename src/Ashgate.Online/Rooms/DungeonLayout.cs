using System.Numerics;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Rooms;

/// <summary>
/// A room's bounds: a box around <see cref="Center"/> with half sizes <see cref="Half"/>, turned <see cref="Yaw"/> radians
/// about the up axis (the room's "Bounds" box shape; edges count as inside, as in the game's <c>Room.Contains</c>).
/// </summary>
public readonly record struct RoomBox(Vector3 Center, Vector3 Half, float Yaw)
{
    /// <summary>Whether the box has a finite centre and yaw and finite half sizes above 0; another box contains nothing.</summary>
    public bool IsValid => IsFinite(Center) && IsFinite(Half) && float.IsFinite(Yaw) && Half.X > 0 && Half.Y > 0 && Half.Z > 0;

    public bool Contains(Vector3 point)
    {
        if (!IsValid) return false;
        var d = point - Center;
        var cos = MathF.Cos(Yaw);
        var sin = MathF.Sin(Yaw);
        // Into the box's frame: the inverse of a turn by Yaw about +Y.
        var x = d.X * cos - d.Z * sin;
        var z = d.X * sin + d.Z * cos;
        return MathF.Abs(x) <= Half.X && MathF.Abs(d.Y) <= Half.Y && MathF.Abs(z) <= Half.Z;
    }

    public bool Contains(PresencePose pose) => Contains(new Vector3(pose.X, pose.Y, pose.Z));

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// <summary>One room of a dungeon: its bounds and its entry (the spot inside it a moved player is put at).</summary>
public sealed record RoomPlace(RoomBox Bounds, PresencePose Entry);

/// <summary>
/// A dungeon's rooms in the order the party meets them (a room's index is its place: a higher index is further on), corridors
/// included, and the dungeon's own entry. Built from the scene by the glue; <see cref="Create"/> checks it.
/// </summary>
public sealed class DungeonLayout
{
    /// <summary>The most rooms a dungeon may have: a room index travels as one byte.</summary>
    public const int MaxRooms = 255;

    private DungeonLayout(IReadOnlyList<RoomPlace> rooms, PresencePose entry)
    {
        Rooms = rooms;
        Entry = entry;
    }

    public IReadOnlyList<RoomPlace> Rooms { get; }

    /// <summary>The dungeon's entry: where a player with no party room and no floor below it is put.</summary>
    public PresencePose Entry { get; }

    /// <summary>
    /// A layout from the scene's rooms, with one problem line per fixed value: rooms past <see cref="MaxRooms"/> are dropped, a
    /// missing room or a box that isn't valid (<see cref="RoomBox.IsValid"/>) becomes a room that contains nothing, and an entry
    /// outside its room's bounds (or out of range) is put at the box's centre (keeping its yaw when in range), so a player moved
    /// to it is inside the room and not moved again.
    /// </summary>
    public static DungeonLayout Create(IReadOnlyList<RoomPlace?>? rooms, PresencePose entry, out List<string> problems)
    {
        problems = [];
        if (!entry.IsInRange)
        {
            problems.Add($"the dungeon's entry {entry} is out of range; using the origin");
            entry = new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None);
        }
        var source = rooms ?? [];
        if (rooms is null) problems.Add("no room list; the dungeon has no rooms");
        if (source.Count > MaxRooms) problems.Add($"{source.Count} rooms is over the {MaxRooms} a dungeon may have; the rest are dropped");
        var placed = new List<RoomPlace>(Math.Min(source.Count, MaxRooms));
        for (var i = 0; i < Math.Min(source.Count, MaxRooms); i++)
        {
            var room = source[i];
            if (room is null)
            {
                problems.Add($"room {i} is missing; it contains nothing");
                placed.Add(new RoomPlace(default, entry));
                continue;
            }
            if (!room.Bounds.IsValid)
            {
                problems.Add($"room {i} bounds {room.Bounds} are not a finite box with sizes above 0; it contains nothing");
                placed.Add(room with { Bounds = default });
                continue;
            }
            if (!room.Entry.IsInRange || !room.Bounds.Contains(room.Entry))
            {
                var c = room.Bounds.Center;
                var yaw = room.Entry.IsInRange ? room.Entry.Yaw : 0f;
                var fixedEntry = new PresencePose(c.X, c.Y, c.Z, yaw, PoseState.Idle, PoseFlags.None);
                if (!fixedEntry.IsInRange)
                {
                    problems.Add($"room {i} centre {c} is out of range; it contains nothing");
                    placed.Add(new RoomPlace(default, entry));
                    continue;
                }
                problems.Add($"room {i} entry {room.Entry} is not inside its bounds; using the bounds' centre");
                placed.Add(room with { Entry = fixedEntry });
                continue;
            }
            placed.Add(room);
        }
        return new DungeonLayout(placed, entry);
    }
}
