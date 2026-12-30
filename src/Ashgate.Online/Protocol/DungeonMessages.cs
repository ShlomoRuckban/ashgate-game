using System.Text;
using Ashgate.Online.Instances;

namespace Ashgate.Online.Protocol;

/// <summary>
/// The town hands a player its dungeon: connect to <see cref="Address"/> (empty: the town's own address) on <see cref="Port"/>
/// and join with <see cref="Token"/>. Sent only after the player's character was saved and let go by the town. The token
/// works once, for this character, until it runs out, so <see cref="ToString"/> hides it.
/// </summary>
public sealed record DungeonHandoffMessage(string Address, int Port, string Token) : IMessage
{
    /// <summary>A host name's longest form.</summary>
    public const int MaxAddressBytes = 253;

    public const int MaxBytes = 1 + 2 + MaxAddressBytes + 2 + LinkWire.TokenField;

    public MessageKind Kind => MessageKind.DungeonHandoff;

    public void Write(PacketWriter w)
    {
        if (Port is < 1 or > 65535) w.Fail(RefusalReason.OutOfRange);
        w.Text(Address, 0, MaxAddressBytes);
        w.U16((ushort)Math.Clamp(Port, 0, 65535));
        LinkWire.Token(w, Token);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Text(0, MaxAddressBytes, out var address) || !r.U16(out var port) || !LinkWire.Token(r, out var token)) return null;
        if (port < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new DungeonHandoffMessage(address, port, token);
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Address = {Address}, Port = {Port}, Token = (hidden)");
        return true;
    }
}

/// <summary>
/// The client asks a dungeon to let it in as <see cref="CharacterId"/> with the token the town handed it. The dungeon
/// answers with a <see cref="JoinResultMessage"/> and, when joined, the player's item and skill state, as the town does.
/// </summary>
public sealed record JoinDungeonMessage(Guid CharacterId, string Token) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + LinkWire.TokenField;

    public MessageKind Kind => MessageKind.JoinDungeon;

    public void Write(PacketWriter w)
    {
        if (CharacterId == Guid.Empty) w.Fail(RefusalReason.OutOfRange);
        LinkWire.Guid(w, CharacterId);
        LinkWire.Token(w, Token);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!LinkWire.Guid(r, out var id) || !LinkWire.Token(r, out var token)) return null;
        if (id == Guid.Empty) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new JoinDungeonMessage(id, token);
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"CharacterId = {CharacterId}, Token = (hidden)");
        return true;
    }
}

/// <summary>
/// The player's "Leave run" (plan assumption 18): the dungeon saves it and sends it back to town with a
/// <see cref="DisconnectReason.ReturnedToTown"/> goodbye; the party carries on without it.
/// </summary>
public sealed record LeaveRunMessage : IMessage
{
    public const int MaxBytes = 1;

    public MessageKind Kind => MessageKind.LeaveRun;

    public void Write(PacketWriter w)
    {
    }

    public static IMessage? Read(PacketReader r) => new LeaveRunMessage();
}

/// <summary>
/// Where a dungeon puts a player that joined (plan assumption 5), sent right after the join result and before its item and skill
/// state, so the client has it before it enters the scene. A first join starts at the dungeon's entry; a reconnect or a relogin
/// takeover at the pose the dungeon held (the entry when that pose has no floor below it), <see cref="Dead"/> when the dungeon
/// holds the player dead, with <see cref="RevivesLeft"/> (null: the dungeon doesn't count them).
/// </summary>
public sealed record StartPoseMessage(PresencePose Pose, bool Dead, int? RevivesLeft) : IMessage
{
    /// <summary>The most revives a start pose carries; the byte above it means "not counted".</summary>
    public const int MaxRevives = 254;

    private const byte NotCounted = 255;

    public const int MaxBytes = 1 + PresencePose.Bytes + 1 + 1;

    public MessageKind Kind => MessageKind.StartPose;

    public void Write(PacketWriter w)
    {
        if (RevivesLeft is < 0 or > MaxRevives) w.Fail(RefusalReason.OutOfRange);
        Pose.Write(w);
        w.U8(Dead ? (byte)1 : (byte)0);
        w.U8(RevivesLeft is { } left ? (byte)Math.Clamp(left, 0, MaxRevives) : NotCounted);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!PresencePose.Read(r, out var pose) || !r.U8(out var dead) || !r.U8(out var revives)) return null;
        if (dead > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new StartPoseMessage(pose, dead == 1, revives == NotCounted ? null : revives);
    }
}
