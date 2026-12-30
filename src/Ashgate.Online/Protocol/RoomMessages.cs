using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;

namespace Ashgate.Online.Protocol;

/// <summary>The rooms' and enemies' wire values: limits shared by their messages, and the channel enemy snapshots travel on.</summary>
public static class RoomWire
{
    /// <summary>Unreliable ordered, apart from the presence (1, 2) and chat (3) channels: a newer snapshot replaces an older one.</summary>
    public const int SnapshotChannel = 4;

    /// <summary>An enemy kind or attack id (data ids such as "grunt" or "slam").</summary>
    public const int MaxIdBytes = 32;

    /// <summary>A room's enemy ids start at 1 (<see cref="RoomFlow"/>) and travel as two bytes.</summary>
    public const int MaxEnemyId = ushort.MaxValue;

    /// <summary>A room index travels as one byte.</summary>
    public const int MaxRoom = byte.MaxValue - 1;

    /// <summary>X, Y, Z and yaw, as a <see cref="PresencePose"/> carries them.</summary>
    public const int SpotBytes = 4 * 4;

    internal static bool IdsInRange(long tick, int room, int enemyId) =>
        tick >= 0 && room is >= 0 and <= MaxRoom && enemyId is >= 1 and <= MaxEnemyId;

    internal static bool SpotInRange(float x, float y, float z, float yaw) =>
        Math.Abs(x) <= PresencePose.MaxCoordinate && Math.Abs(y) <= PresencePose.MaxCoordinate && Math.Abs(z) <= PresencePose.MaxCoordinate
        && Math.Abs(yaw) <= PresencePose.MaxYaw;

    internal static void Ids(PacketWriter w, long tick, int room, int enemyId)
    {
        w.I64(tick);
        w.U8((byte)Math.Clamp(room, 0, MaxRoom));
        w.U16((ushort)Math.Clamp(enemyId, 0, MaxEnemyId));
    }

    internal static bool Ids(PacketReader r, out long tick, out int room, out int enemyId)
    {
        room = enemyId = 0;
        if (!r.I64(out tick) || !r.U8(out var rawRoom) || !r.U16(out var rawEnemy)) return false;
        room = rawRoom;
        enemyId = rawEnemy;
        return IdsInRange(tick, room, enemyId) || r.Fail(RefusalReason.OutOfRange);
    }

    internal static void Spot(PacketWriter w, float x, float y, float z, float yaw)
    {
        w.F32(x);
        w.F32(y);
        w.F32(z);
        w.F32(yaw);
    }

    internal static bool Spot(PacketReader r, out float x, out float y, out float z, out float yaw)
    {
        y = z = yaw = 0;
        return r.F32(out x) && r.F32(out y) && r.F32(out z) && r.F32(out yaw);
    }

    internal static bool Defined<T>(T value) where T : struct, Enum => Enum.IsDefined(value) && Convert.ToInt64(value) is >= 0 and <= byte.MaxValue;
}

/// <summary>
/// A room's state from <see cref="ServerTick"/> on: its phase, how many waves have started, and its two gates (open or
/// closing/closed). Sent to every client in the dungeon whenever one of them changes, and once to a joining client per room.
/// </summary>
public sealed record RoomStateMessage(long ServerTick, int Room, RoomPhase Phase, int WavesStarted, bool EntryGateOpen, bool ExitGateOpen) : IMessage
{
    public const int MaxBytes = 1 + 8 + 1 + 1 + 1 + 1;

    public MessageKind Kind => MessageKind.RoomState;

    private bool IsInRange => ServerTick >= 0 && Room is >= 0 and <= RoomWire.MaxRoom && RoomWire.Defined(Phase) && WavesStarted is >= 0 and <= byte.MaxValue;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(ServerTick);
        w.U8((byte)Math.Clamp(Room, 0, RoomWire.MaxRoom));
        w.U8((byte)Math.Clamp((int)Phase, 0, byte.MaxValue));
        w.U8((byte)Math.Clamp(WavesStarted, 0, byte.MaxValue));
        w.U8((byte)((EntryGateOpen ? 1 : 0) | (ExitGateOpen ? 2 : 0)));
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.U8(out var room) || !r.U8(out var phase) || !r.U8(out var waves) || !r.U8(out var gates)) return null;
        if (gates > 3) { r.Fail(RefusalReason.OutOfRange); return null; }
        var message = new RoomStateMessage(tick, room, (RoomPhase)phase, waves, (gates & 1) != 0, (gates & 2) != 0);
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>Enemy <see cref="EnemyId"/> of room <see cref="Room"/> spawned on <see cref="ServerTick"/>: its kind and where, facing <see cref="Yaw"/>.</summary>
public sealed record EnemySpawnedMessage(long ServerTick, int Room, int EnemyId, string EnemyKind, float X, float Y, float Z, float Yaw) : IMessage
{
    public const int MaxBytes = 1 + 8 + 1 + 2 + 2 + RoomWire.MaxIdBytes + RoomWire.SpotBytes;

    public MessageKind Kind => MessageKind.EnemySpawned;

    public void Write(PacketWriter w)
    {
        if (!RoomWire.IdsInRange(ServerTick, Room, EnemyId) || !RoomWire.SpotInRange(X, Y, Z, Yaw)) w.Fail(RefusalReason.OutOfRange);
        RoomWire.Ids(w, ServerTick, Room, EnemyId);
        w.Text(EnemyKind, 1, RoomWire.MaxIdBytes);
        RoomWire.Spot(w, X, Y, Z, Yaw);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!RoomWire.Ids(r, out var tick, out var room, out var id) || !r.Text(1, RoomWire.MaxIdBytes, out var kind)
            || !RoomWire.Spot(r, out var x, out var y, out var z, out var yaw)) return null;
        if (!RoomWire.SpotInRange(x, y, z, yaw)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new EnemySpawnedMessage(tick, room, id, kind, x, y, z, yaw);
    }
}

/// <summary>
/// One enemy in a snapshot: its room id, where it is, its facing, its reaction state, its brain's phase and its current HP (its
/// maximum comes from its kind's data), so a client that joins or reconnects mid-room shows each enemy's HP from its first snapshot.
/// </summary>
public readonly record struct EnemyEntry(int EnemyId, float X, float Y, float Z, float Yaw, TargetState State, BrainPhase Phase, int Hp)
{
    public const int Bytes = 2 + RoomWire.SpotBytes + 1 + 1 + 4;

    internal bool IsInRange => EnemyId is >= 1 and <= RoomWire.MaxEnemyId && RoomWire.SpotInRange(X, Y, Z, Yaw)
        && RoomWire.Defined(State) && RoomWire.Defined(Phase) && Hp >= 0;
}

/// <summary>
/// Room <see cref="Room"/>'s living enemies as the server holds them at <see cref="ServerTick"/>, sent a few times a second; at
/// most <see cref="MaxEnemies"/>, each id once. Each entry is 24 bytes (the HP 4 of them), so a full snapshot is 779 bytes.
/// </summary>
public sealed record EnemySnapshotMessage(long ServerTick, int Room, ValueList<EnemyEntry> Enemies) : IMessage
{
    public const int MaxEnemies = 32;

    public const int MaxBytes = 1 + 8 + 1 + 1 + MaxEnemies * EnemyEntry.Bytes;

    public MessageKind Kind => MessageKind.EnemySnapshot;

    private bool IsInRange => ServerTick >= 0 && Room is >= 0 and <= RoomWire.MaxRoom && Enemies.Count <= MaxEnemies
        && Enemies.All(e => e.IsInRange) && Enemies.Select(e => e.EnemyId).Distinct().Count() == Enemies.Count;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(ServerTick);
        w.U8((byte)Math.Clamp(Room, 0, RoomWire.MaxRoom));
        w.U8((byte)Math.Min(Enemies.Count, MaxEnemies));
        foreach (var e in Enemies.Take(MaxEnemies))
        {
            w.U16((ushort)Math.Clamp(e.EnemyId, 0, RoomWire.MaxEnemyId));
            RoomWire.Spot(w, e.X, e.Y, e.Z, e.Yaw);
            w.U8((byte)Math.Clamp((int)e.State, 0, byte.MaxValue));
            w.U8((byte)Math.Clamp((int)e.Phase, 0, byte.MaxValue));
            w.I32(e.Hp);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.U8(out var room) || !r.U8(out var count)) return null;
        if (count > MaxEnemies) { r.Fail(RefusalReason.OutOfRange); return null; }
        var enemies = new EnemyEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.U16(out var id) || !RoomWire.Spot(r, out var x, out var y, out var z, out var yaw) || !r.U8(out var state) || !r.U8(out var phase)
                || !r.I32(out var hp)) return null;
            enemies[i] = new EnemyEntry(id, x, y, z, yaw, (TargetState)state, (BrainPhase)phase, hp);
        }
        var message = new EnemySnapshotMessage(tick, room, new ValueList<EnemyEntry>(enemies));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>
/// One placed zone of a telegraph: the attack's zone <see cref="ZoneIndex"/> (its shape comes from the enemy's data), its origin
/// on the ground, its facing and its floor's height (as <see cref="Ashgate.Combat.Telegraphs.PlacedZone"/>).
/// </summary>
public readonly record struct TelegraphPlacement(int ZoneIndex, float OriginX, float OriginZ, float Yaw, float FloorY)
{
    public const int Bytes = 1 + 4 * 4;

    internal bool IsInRange => ZoneIndex is >= 0 and <= byte.MaxValue && RoomWire.SpotInRange(OriginX, FloorY, OriginZ, Yaw);
}

/// <summary>
/// Enemy <see cref="EnemyId"/> of room <see cref="Room"/> started attack <see cref="AttackId"/> on <see cref="ServerTick"/> (its
/// windup's first tick): its zones show where they were placed, and its timing comes from the attack's data.
/// <see cref="TelegraphId"/> (from 1, unique in the run) names it in <see cref="TelegraphEndedMessage"/>.
/// </summary>
public sealed record TelegraphStartedMessage(uint TelegraphId, long ServerTick, int Room, int EnemyId, string AttackId, ValueList<TelegraphPlacement> Zones)
    : IMessage
{
    /// <summary>Above the most zones any enemy attack's data has (3, the bosses').</summary>
    public const int MaxZones = 8;

    public const int MaxBytes = 1 + 4 + 8 + 1 + 2 + 2 + RoomWire.MaxIdBytes + 1 + MaxZones * TelegraphPlacement.Bytes;

    public MessageKind Kind => MessageKind.TelegraphStarted;

    private bool IsInRange => TelegraphId >= 1 && RoomWire.IdsInRange(ServerTick, Room, EnemyId) && Zones.Count is >= 1 and <= MaxZones
        && Zones.All(z => z.IsInRange) && Zones.Select(z => z.ZoneIndex).Distinct().Count() == Zones.Count;

    public void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.U32(TelegraphId);
        RoomWire.Ids(w, ServerTick, Room, EnemyId);
        w.Text(AttackId, 1, RoomWire.MaxIdBytes);
        w.U8((byte)Math.Min(Zones.Count, MaxZones));
        foreach (var z in Zones.Take(MaxZones))
        {
            w.U8((byte)Math.Clamp(z.ZoneIndex, 0, byte.MaxValue));
            w.F32(z.OriginX);
            w.F32(z.OriginZ);
            w.F32(z.Yaw);
            w.F32(z.FloorY);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var telegraph) || !RoomWire.Ids(r, out var tick, out var room, out var enemy) || !r.Text(1, RoomWire.MaxIdBytes, out var attack)
            || !r.U8(out var count)) return null;
        if (count is < 1 or > MaxZones) { r.Fail(RefusalReason.OutOfRange); return null; }
        var zones = new TelegraphPlacement[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.U8(out var index) || !r.F32(out var x) || !r.F32(out var z) || !r.F32(out var yaw) || !r.F32(out var floor)) return null;
            zones[i] = new TelegraphPlacement(index, x, z, yaw, floor);
        }
        var message = new TelegraphStartedMessage(telegraph, tick, room, enemy, attack, new ValueList<TelegraphPlacement>(zones));
        if (!message.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return message;
    }
}

/// <summary>
/// Telegraph <see cref="TelegraphId"/> ended on <see cref="ServerTick"/>: <see cref="Cancelled"/> when its zones stopped before their
/// time (its enemy was interrupted, died or was put back), else its last active tick passed.
/// </summary>
public sealed record TelegraphEndedMessage(uint TelegraphId, long ServerTick, bool Cancelled) : IMessage
{
    public const int MaxBytes = 1 + 4 + 8 + 1;

    public MessageKind Kind => MessageKind.TelegraphEnded;

    public void Write(PacketWriter w)
    {
        if (TelegraphId < 1 || ServerTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.U32(TelegraphId);
        w.I64(ServerTick);
        w.U8(Cancelled ? (byte)1 : (byte)0);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var telegraph) || !r.I64(out var tick) || !r.U8(out var cancelled)) return null;
        if (telegraph < 1 || tick < 0 || cancelled > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TelegraphEndedMessage(telegraph, tick, cancelled == 1);
    }
}

/// <summary>
/// Enemy <see cref="EnemyId"/> of room <see cref="Room"/> fired attack <see cref="AttackId"/>'s shot on <see cref="ServerTick"/> from
/// (<see cref="X"/>, <see cref="Y"/>, <see cref="Z"/>) along <see cref="Yaw"/>; its speed and range come from the attack's data.
/// <see cref="ProjectileId"/> is from 1, unique in the run.
/// </summary>
public sealed record EnemyProjectileMessage(uint ProjectileId, long ServerTick, int Room, int EnemyId, string AttackId, float X, float Y, float Z, float Yaw)
    : IMessage
{
    public const int MaxBytes = 1 + 4 + 8 + 1 + 2 + 2 + RoomWire.MaxIdBytes + RoomWire.SpotBytes;

    public MessageKind Kind => MessageKind.EnemyProjectile;

    public void Write(PacketWriter w)
    {
        if (ProjectileId < 1 || !RoomWire.IdsInRange(ServerTick, Room, EnemyId) || !RoomWire.SpotInRange(X, Y, Z, Yaw)) w.Fail(RefusalReason.OutOfRange);
        w.U32(ProjectileId);
        RoomWire.Ids(w, ServerTick, Room, EnemyId);
        w.Text(AttackId, 1, RoomWire.MaxIdBytes);
        RoomWire.Spot(w, X, Y, Z, Yaw);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var projectile) || !RoomWire.Ids(r, out var tick, out var room, out var enemy) || !r.Text(1, RoomWire.MaxIdBytes, out var attack)
            || !RoomWire.Spot(r, out var x, out var y, out var z, out var yaw)) return null;
        if (projectile < 1 || !RoomWire.SpotInRange(x, y, z, yaw)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new EnemyProjectileMessage(projectile, tick, room, enemy, attack, x, y, z, yaw);
    }
}

/// <summary>Enemy <see cref="EnemyId"/> of room <see cref="Room"/> died on <see cref="ServerTick"/> (named by room and id, since enemy ids are unique only within their room); sent once.</summary>
public sealed record EnemyDiedMessage(long ServerTick, int Room, int EnemyId) : IMessage
{
    public const int MaxBytes = 1 + 8 + 1 + 2;

    public MessageKind Kind => MessageKind.EnemyDied;

    public void Write(PacketWriter w)
    {
        if (!RoomWire.IdsInRange(ServerTick, Room, EnemyId)) w.Fail(RefusalReason.OutOfRange);
        RoomWire.Ids(w, ServerTick, Room, EnemyId);
    }

    public static IMessage? Read(PacketReader r) =>
        RoomWire.Ids(r, out var tick, out var room, out var id) ? new EnemyDiedMessage(tick, room, id) : null;
}
