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
/// A player's life on a start pose, counted the way the solo run counts it (<c>RunTracker</c>): a death with a revive left uses
/// that revive up, which is then on offer, and a death with none left puts the player out.
/// </summary>
public enum StartLife : byte
{
    /// <summary>Alive. Its revives left are all still to use.</summary>
    Living = 0,

    /// <summary>Died with a revive left: that revive is on offer, and its revives left count the ones after it (0: the last is on offer).</summary>
    Dead = 1,

    /// <summary>Died with no revive left: no revive is on offer and it stays down for the rest of the run. Its revives left are 0 or not counted.</summary>
    Out = 2,
}

/// <summary>
/// Where a dungeon puts a player that joined (plan assumption 5), sent right after the join result and before its item and skill
/// state, so the client has it before it enters the scene. A first join starts at the dungeon's entry; a reconnect or a relogin
/// takeover at the pose the dungeon held (for a living player, the entry when that pose has no floor below it; a dead or out
/// player stays at its body's pose), with the <see cref="Life"/> the dungeon holds and its <see cref="RevivesLeft"/> as
/// <see cref="StartLife"/> counts them (null: the dungeon doesn't count them). Out with revives left above 0 is refused.
/// <see cref="ForcedId"/> is the latest forced state sent to the player in this run (0 for none, plan M8.6b): the pose here stands for
/// it, so the client names it in its reports from the start.
/// </summary>
public sealed record StartPoseMessage(PresencePose Pose, StartLife Life, int? RevivesLeft, uint ForcedId = 0) : IMessage
{
    /// <summary>The most revives a start pose carries; the byte above it means "not counted".</summary>
    public const int MaxRevives = 254;

    internal const byte NotCounted = 255;

    public const int MaxBytes = 1 + PresencePose.Bytes + 1 + 1 + 4;

    public MessageKind Kind => MessageKind.StartPose;

    /// <summary>Lying down at its pose: dead with a revive on offer, or out.</summary>
    public bool Down => Life != StartLife.Living;

    /// <summary>The life is a known value and the count fits it (<see cref="StartLife"/>).</summary>
    public static bool Fits(StartLife life, int? revivesLeft) =>
        Enum.IsDefined(life) && revivesLeft is null or (>= 0 and <= MaxRevives) && !(life == StartLife.Out && revivesLeft > 0);

    public void Write(PacketWriter w)
    {
        if (!Fits(Life, RevivesLeft)) w.Fail(RefusalReason.OutOfRange);
        Pose.Write(w);
        w.U8((byte)Life);
        w.U8(RevivesLeft is { } left ? (byte)Math.Clamp(left, 0, MaxRevives) : NotCounted);
        w.U32(ForcedId);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!PresencePose.Read(r, out var pose) || !r.U8(out var life) || !r.U8(out var revives) || !r.U32(out var forcedId)) return null;
        int? left = revives == NotCounted ? null : revives;
        if (!Fits((StartLife)life, left)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new StartPoseMessage(pose, (StartLife)life, left, forcedId);
    }
}
