namespace Ashgate.Online.Protocol;

/// <summary>The protocol version. Bump it whenever any message's layout or meaning changes.</summary>
public static class OnlineProtocol
{
    public const ushort Version = 34;

    /// <summary>A data version is a hash in text form (hex SHA-256 is 64 characters).</summary>
    public const int MaxDataVersionBytes = 64;
}

/// <summary>
/// The client's first message. Its two fields (and the data version's byte limit) keep this layout in every protocol
/// version, so a server can always read them and refuse a client of another version with both values.
/// </summary>
public sealed record Hello(ushort ProtocolVersion, string DataVersion) : IMessage
{
    /// <summary>Frozen too, with room for fields a later version appends after this version's two.</summary>
    public const int MaxBytes = 256;

    public MessageKind Kind => MessageKind.Hello;

    public void Write(PacketWriter w)
    {
        w.U16(ProtocolVersion);
        w.Text(DataVersion, 1, OnlineProtocol.MaxDataVersionBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U16(out var protocol) || !r.Text(1, OnlineProtocol.MaxDataVersionBytes, out var data)) return null;
        // Another version may append fields after the frozen two; they are ignored, and the handshake refuses it.
        if (protocol != OnlineProtocol.Version) r.SkipRest();
        return new Hello(protocol, data);
    }
}

/// <summary>The server's answer to an accepted hello.</summary>
public sealed record Welcome(int PeerId, long ServerTick) : IMessage
{
    public const int MaxBytes = 1 + 4 + 8;

    public MessageKind Kind => MessageKind.Welcome;

    public void Write(PacketWriter w)
    {
        if (PeerId < 1 || ServerTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.I32(PeerId);
        w.I64(ServerTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I32(out var peer) || !r.I64(out var tick)) return null;
        if (peer < 1 || tick < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new Welcome(peer, tick);
    }
}

/// <summary>Frozen with <see cref="HelloRefused"/>'s layout (a client of another version must read every value).</summary>
public enum HandshakeRefusal : byte
{
    ProtocolVersion = 1,
    DataVersion = 2,
}

/// <summary>
/// The server's answer to a hello it refuses, naming both sides' versions so the client can show them. Its layout
/// is frozen like <see cref="Hello"/>'s, so a client of any version can read it.
/// </summary>
public sealed record HelloRefused(
    HandshakeRefusal Reason,
    ushort ServerProtocolVersion,
    ushort ClientProtocolVersion,
    string ServerDataVersion,
    string ClientDataVersion) : IMessage
{
    public const int MaxBytes = 1 + 1 + 2 + 2 + 2 * (2 + OnlineProtocol.MaxDataVersionBytes);

    public MessageKind Kind => MessageKind.HelloRefused;

    public void Write(PacketWriter w)
    {
        w.Enum8(Reason);
        w.U16(ServerProtocolVersion);
        w.U16(ClientProtocolVersion);
        w.Text(ServerDataVersion, 0, OnlineProtocol.MaxDataVersionBytes);
        w.Text(ClientDataVersion, 0, OnlineProtocol.MaxDataVersionBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<HandshakeRefusal>(out var reason) || !r.U16(out var server) || !r.U16(out var client)
            || !r.Text(0, OnlineProtocol.MaxDataVersionBytes, out var serverData)
            || !r.Text(0, OnlineProtocol.MaxDataVersionBytes, out var clientData)) return null;
        return new HelloRefused(reason, server, client, serverData, clientData);
    }
}

/// <summary>Either side asks for a <see cref="Pong"/> to measure the round trip.</summary>
public sealed record Ping(uint Sequence, long SentTick) : IMessage
{
    public const int MaxBytes = 1 + 4 + 8;

    public MessageKind Kind => MessageKind.Ping;

    public void Write(PacketWriter w)
    {
        if (SentTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.U32(Sequence);
        w.I64(SentTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var seq) || !r.I64(out var sent)) return null;
        if (sent < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new Ping(seq, sent);
    }
}

/// <summary>The answer to a <see cref="Ping"/>: its sequence and sent tick echoed, plus the answering side's tick.</summary>
public sealed record Pong(uint Sequence, long PingSentTick, long ReplyTick) : IMessage
{
    public const int MaxBytes = 1 + 4 + 8 + 8;

    public MessageKind Kind => MessageKind.Pong;

    public void Write(PacketWriter w)
    {
        if (PingSentTick < 0 || ReplyTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.U32(Sequence);
        w.I64(PingSentTick);
        w.I64(ReplyTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var seq) || !r.I64(out var sent) || !r.I64(out var reply)) return null;
        if (sent < 0 || reply < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new Pong(seq, sent, reply);
    }
}

/// <summary>Frozen with <see cref="Disconnect"/>'s layout: these values never change meaning. Later versions may add values.</summary>
public enum DisconnectReason : byte
{
    /// <summary>A reason value this build doesn't know (sent by another version): a generic disconnect. Never sent.</summary>
    Unknown = 0,
    /// <summary>The client is quitting (a clean goodbye).</summary>
    ClientQuit = 1,
    ServerShutdown = 2,
    /// <summary>The server already holds its peer limit.</summary>
    ServerFull = 3,
    /// <summary>No hello within the handshake timeout.</summary>
    HandshakeTimeout = 4,
    /// <summary>The connection ends because of what the peer sent (no rule closes a connection for this yet).</summary>
    ProtocolError = 5,
    /// <summary>A newer join for the same account took over: one character online per account.</summary>
    ReplacedByNewerJoin = 6,
    /// <summary>The player's character was deleted while it was online.</summary>
    CharacterGone = 7,
    /// <summary>The character's writes stopped (refused, or another writer), so nothing the player did would be stored.</summary>
    ProgressNotSaved = 8,
    /// <summary>The backend refuses the character's data for good (a value or rule it never accepts), so no save of it can go through.</summary>
    SaveRefused = 9,
    /// <summary>The dungeon saved the player and sent it back to the town (join the town again).</summary>
    ReturnedToTown = 10,
    /// <summary>The dungeon couldn't be started or stopped before the player got there; the character is the town's again once it let go.</summary>
    DungeonFailed = 11,
    /// <summary>The town handed the player to a dungeon, but this connection stayed in town; the character is the dungeon's until it lets go.</summary>
    HandoffNotFollowed = 12,
    /// <summary>A Moderator removed the player from the game (M8.8b's kick; a dungeon player is saved first).</summary>
    Kicked = 13,
}

/// <summary>
/// Sent just before a side closes the connection, saying why. Sent before the versions are known (server full,
/// handshake timeout), so its layout and limit are frozen in every protocol version, like <see cref="Hello"/>'s.
/// </summary>
public sealed record Disconnect(DisconnectReason Reason, string Detail) : IMessage
{
    public const int MaxDetailBytes = 200;
    public const int MaxBytes = 1 + 1 + 2 + MaxDetailBytes;

    public MessageKind Kind => MessageKind.Disconnect;

    public void Write(PacketWriter w)
    {
        if (Reason == DisconnectReason.Unknown) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Reason);
        w.Text(Detail, 0, MaxDetailBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U8(out var raw) || !r.Text(0, MaxDetailBytes, out var detail)) return null;
        var reason = (DisconnectReason)raw;
        return new Disconnect(Enum.IsDefined(reason) ? reason : DisconnectReason.Unknown, detail);
    }
}
