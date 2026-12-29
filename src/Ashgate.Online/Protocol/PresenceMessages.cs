using Ashgate.Combat.Input;

namespace Ashgate.Online.Protocol;

/// <summary>The channels the presence kinds travel on (unreliable ordered, so a lost pose is never resent).</summary>
public static class PresenceChannels
{
    public const int Reports = 1;
    public const int Snapshots = 2;
}

/// <summary>The motor's state as far as a player's look shows it. Values never change meaning; later versions may add some.</summary>
public enum PoseState : byte
{
    /// <summary>On the ground, not moving.</summary>
    Idle = 1,

    /// <summary>On the ground, moving (running, or sprinting while holstered).</summary>
    Moving = 2,

    /// <summary>In the air (a jump or a fall).</summary>
    Airborne = 3,

    /// <summary>The short recovery after a hard landing.</summary>
    Landing = 4,

    Dodging = 5,

    /// <summary>Any other motor state (attacking, guarding, a reaction); none of them happens in town.</summary>
    Other = 6,
}

[Flags]
public enum PoseFlags : byte
{
    None = 0,

    /// <summary>Weapons stowed: moving is the holstered sprint.</summary>
    Holstered = 1 << 0,
}

/// <summary>Where a player is and what its look shows: position in metres, facing yaw in radians, the state and flags.</summary>
public readonly record struct PresencePose(float X, float Y, float Z, float Yaw, PoseState State, PoseFlags Flags)
{
    public const int Bytes = 4 * 4 + 1 + 1;

    /// <summary>No coordinate is further from the origin than this (a town is far smaller); more is out of range.</summary>
    public const float MaxCoordinate = 100_000f;

    /// <summary>A facing further than this from 0 is out of range (a client sends its yaw wrapped near ±π).</summary>
    public const float MaxYaw = 64f;

    public bool IsInRange => Math.Abs(X) <= MaxCoordinate && Math.Abs(Y) <= MaxCoordinate && Math.Abs(Z) <= MaxCoordinate
        && Math.Abs(Yaw) <= MaxYaw && Enum.IsDefined(State) && (Flags & ~PoseFlags.Holstered) == 0;

    internal void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.F32(X);
        w.F32(Y);
        w.F32(Z);
        w.F32(Yaw);
        w.U8((byte)State);
        w.U8((byte)Flags);
    }

    internal static bool Read(PacketReader r, out PresencePose pose)
    {
        pose = default;
        if (!r.F32(out var x) || !r.F32(out var y) || !r.F32(out var z) || !r.F32(out var yaw) || !r.U8(out var state) || !r.U8(out var flags)) return false;
        pose = new PresencePose(x, y, z, yaw, (PoseState)state, (PoseFlags)flags);
        return pose.IsInRange || r.Fail(RefusalReason.OutOfRange);
    }
}

/// <summary>One press of a reported input frame: the command, the direction held and the skillbar slot (1 to 9 for a skill key, else 0).</summary>
public readonly record struct ReportedPress(CommandKind Kind, Direction Direction, int Slot)
{
    public const int Bytes = 3;
}

/// <summary>
/// The input frame behind a pose report, as the client's gameplay read it: the tick, the camera-relative move (length at
/// most 1), the camera yaw, the held buttons and skillbar keys, and the presses of that tick.
/// </summary>
public sealed record ReportedInput(long Tick, float MoveX, float MoveY, float CameraYaw, HeldButtons Held, int HeldSkillSlots, ValueList<ReportedPress> Presses)
{
    /// <summary>A tick has at most one press per kind and skillbar key (<see cref="CommandTranslator"/>), well under this.</summary>
    public const int MaxPresses = 16;

    public const int MaxBytes = 8 + 4 + 4 + 4 + 2 + 2 + 1 + MaxPresses * ReportedPress.Bytes;

    private const HeldButtons KnownHeld = (HeldButtons)((1 << 8) - 1);
    private const int KnownSkillSlots = ((1 << (CommandTranslator.SkillSlots + 1)) - 1) & ~1;

    /// <summary>The player did something this frame: a move, a held button or skillbar key, or a press (turning the camera alone doesn't count).</summary>
    public bool Active => MoveX != 0 || MoveY != 0 || Held != HeldButtons.None || HeldSkillSlots != 0 || Presses.Count > 0;

    /// <summary>The frame's parts a report carries.</summary>
    public static ReportedInput From(InputFrame frame)
    {
        var presses = frame.Presses.Take(MaxPresses).Select(p => new ReportedPress(p.Kind, p.Direction, p.Slot));
        return new ReportedInput(Math.Max(frame.Tick, 0), frame.Move.X, frame.Move.Y, frame.CameraYaw, frame.Held, frame.HeldSkillSlots, new ValueList<ReportedPress>(presses));
    }

    /// <summary>The frame again, its presses stamped with its tick and camera yaw.</summary>
    public InputFrame ToFrame() => new(Tick, new System.Numerics.Vector2(MoveX, MoveY), Directions.FromMove(new System.Numerics.Vector2(MoveX, MoveY)), Held,
        [.. Presses.Select(p => new InputCommand(Tick, p.Kind, p.Direction, p.Slot, CameraYaw))], CameraYaw, HeldSkillSlots);

    private bool IsInRange => Tick >= 0 && MoveX * MoveX + MoveY * MoveY <= 1.0001f && Math.Abs(CameraYaw) <= PresencePose.MaxYaw
        && (Held & ~KnownHeld) == 0 && (HeldSkillSlots & ~KnownSkillSlots) == 0 && Presses.Count <= MaxPresses
        && Presses.All(p => Enum.IsDefined(p.Kind) && Enum.IsDefined(p.Direction) && p.Slot is >= 0 and <= CommandTranslator.SkillSlots);

    internal void Write(PacketWriter w)
    {
        if (!IsInRange) w.Fail(RefusalReason.OutOfRange);
        w.I64(Tick);
        w.F32(MoveX);
        w.F32(MoveY);
        w.F32(CameraYaw);
        w.U16((ushort)((int)Held & 0xFFFF));
        w.U16((ushort)(HeldSkillSlots & 0xFFFF));
        w.U8((byte)Math.Min(Presses.Count, MaxPresses));
        foreach (var p in Presses.Take(MaxPresses))
        {
            w.U8((byte)p.Kind);
            w.U8((byte)p.Direction);
            w.U8((byte)p.Slot);
        }
    }

    internal static ReportedInput? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.F32(out var x) || !r.F32(out var y) || !r.F32(out var cameraYaw) || !r.U16(out var held)
            || !r.U16(out var slots) || !r.U8(out var count)) return null;
        if (count > MaxPresses) { r.Fail(RefusalReason.OutOfRange); return null; }
        var presses = new ReportedPress[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.U8(out var kind) || !r.U8(out var direction) || !r.U8(out var slot)) return null;
            presses[i] = new ReportedPress((CommandKind)kind, (Direction)direction, slot);
        }
        var input = new ReportedInput(tick, x, y, cameraYaw, (HeldButtons)held, slots, new ValueList<ReportedPress>(presses));
        if (!input.IsInRange) { r.Fail(RefusalReason.OutOfRange); return null; }
        return input;
    }
}

/// <summary>
/// A client's report of its own player, sent every gameplay tick in town: the pose its motor produced and the input frame
/// behind it, numbered by <see cref="Sequence"/> (from 1, one more each report). The server checks the pose against its
/// speed caps and keeps its own copy; a report not newer than the last one taken is ignored.
/// </summary>
public sealed record PoseReportMessage(uint Sequence, PresencePose Pose, ReportedInput Input) : IMessage
{
    public const int MaxBytes = 1 + 4 + PresencePose.Bytes + ReportedInput.MaxBytes;

    public MessageKind Kind => MessageKind.PoseReport;

    public void Write(PacketWriter w)
    {
        if (Sequence == 0) w.Fail(RefusalReason.OutOfRange);
        w.U32(Sequence);
        Pose.Write(w);
        Input.Write(w);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var sequence) || !PresencePose.Read(r, out var pose) || ReportedInput.Read(r) is not { } input) return null;
        if (sequence == 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PoseReportMessage(sequence, pose, input);
    }
}

/// <summary>One other player in a snapshot: the server's player id and its pose as the server holds it.</summary>
public readonly record struct SnapshotEntry(long PlayerId, PresencePose Pose)
{
    public const int Bytes = 8 + PresencePose.Bytes;
}

/// <summary>
/// The server's view of the other players near this client at <see cref="ServerTick"/>, sent a few times a second. It
/// names only players this client was told of with <see cref="PlayerShownMessage"/>; at most <see cref="MaxPlayers"/>,
/// each once, so it fits one ENet packet unfragmented.
/// </summary>
public sealed record TownSnapshotMessage(long ServerTick, ValueList<SnapshotEntry> Players) : IMessage
{
    public const int MaxPlayers = 40;

    public const int MaxBytes = 1 + 8 + 1 + MaxPlayers * SnapshotEntry.Bytes;

    public MessageKind Kind => MessageKind.TownSnapshot;

    public void Write(PacketWriter w)
    {
        if (ServerTick < 0 || Players.Count > MaxPlayers || !Distinct(Players)) w.Fail(RefusalReason.OutOfRange);
        w.I64(ServerTick);
        w.U8((byte)Math.Min(Players.Count, MaxPlayers));
        foreach (var p in Players.Take(MaxPlayers))
        {
            w.I64(p.PlayerId);
            p.Pose.Write(w);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var tick) || !r.U8(out var count)) return null;
        if (tick < 0 || count > MaxPlayers) { r.Fail(RefusalReason.OutOfRange); return null; }
        var players = new SnapshotEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.I64(out var id) || !PresencePose.Read(r, out var pose)) return null;
            players[i] = new SnapshotEntry(id, pose);
        }
        if (!Distinct(players)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new TownSnapshotMessage(tick, new ValueList<SnapshotEntry>(players));
    }

    // Every id a real player id (1 or more), and none twice.
    private static bool Distinct(IReadOnlyList<SnapshotEntry> players)
    {
        var seen = new HashSet<long>();
        foreach (var p in players)
            if (p.PlayerId < 1 || !seen.Add(p.PlayerId)) return false;
        return true;
    }
}

/// <summary>Another player is now near this client: its player id and character name. Snapshots name it from now on.</summary>
public sealed record PlayerShownMessage(long PlayerId, string Name) : IMessage
{
    public const int MaxBytes = 1 + 8 + 2 + ChatWire.MaxNameBytes;

    public MessageKind Kind => MessageKind.PlayerShown;

    public void Write(PacketWriter w)
    {
        if (PlayerId < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(PlayerId);
        w.Text(Name, 1, ChatWire.MaxNameBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var id) || !r.Text(1, ChatWire.MaxNameBytes, out var name)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PlayerShownMessage(id, name);
    }
}

/// <summary>A player shown before is gone from this client's view: it left the town or walked out of range.</summary>
public sealed record PlayerHiddenMessage(long PlayerId) : IMessage
{
    public const int MaxBytes = 1 + 8;

    public MessageKind Kind => MessageKind.PlayerHidden;

    public void Write(PacketWriter w)
    {
        if (PlayerId < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(PlayerId);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var id)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PlayerHiddenMessage(id);
    }
}
