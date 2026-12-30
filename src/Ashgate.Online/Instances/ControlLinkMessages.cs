using Ashgate.BackendClient;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Instances;

/// <summary>
/// The control link's message kinds. The town is the link's server: "client to server" is dungeon to town. The game's
/// own catalog doesn't know these kinds, so a game client can never send one.
/// </summary>
public static class ControlLink
{
    public static MessageCatalog Catalog { get; } = new(
    [
        new MessageType(MessageKind.Ping, Ping.MaxBytes, MessageDirection.Both, Ping.Read),
        new MessageType(MessageKind.Pong, Pong.MaxBytes, MessageDirection.Both, Pong.Read),
        new MessageType(MessageKind.Disconnect, Disconnect.MaxBytes, MessageDirection.Both, Disconnect.Read),
        new MessageType(MessageKind.LinkHello, LinkHello.MaxBytes, MessageDirection.ClientToServer, LinkHello.Read),
        new MessageType(MessageKind.Roster, RosterMessage.MaxBytes, MessageDirection.ServerToClient, RosterMessage.Read),
        new MessageType(MessageKind.InstanceReady, InstanceReady.MaxBytes, MessageDirection.ClientToServer, InstanceReady.Read),
        new MessageType(MessageKind.TokenRequest, TokenRequest.MaxBytes, MessageDirection.ServerToClient, TokenRequest.Read),
        new MessageType(MessageKind.TokenIssued, TokenIssued.MaxBytes, MessageDirection.ClientToServer, TokenIssued.Read),
        new MessageType(MessageKind.PlayerSaved, PlayerSaved.MaxBytes, MessageDirection.ClientToServer, PlayerSaved.Read),
        new MessageType(MessageKind.PlayerLeft, PlayerLeft.MaxBytes, MessageDirection.ClientToServer, PlayerLeft.Read),
        new MessageType(MessageKind.RunEnded, RunEnded.MaxBytes, MessageDirection.ClientToServer, RunEnded.Read),
        new MessageType(MessageKind.MuteChanged, MuteChanged.MaxBytes, MessageDirection.ServerToClient, MuteChanged.Read),
        new MessageType(MessageKind.IdRange, IdRange.MaxBytes, MessageDirection.ServerToClient, IdRange.Read),
        new MessageType(MessageKind.PartyChatLine, PartyChatLine.MaxBytes, MessageDirection.Both, PartyChatLine.Read),
        new MessageType(MessageKind.DropPlayer, DropPlayer.MaxBytes, MessageDirection.ServerToClient, DropPlayer.Read),
        new MessageType(MessageKind.ShuttingDown, ShuttingDown.MaxBytes, MessageDirection.Both, ShuttingDown.Read),
        new MessageType(MessageKind.StoreCall, StoreCallMessage.MaxBytes, MessageDirection.ClientToServer, StoreCallMessage.Read),
        new MessageType(MessageKind.StoreAnswer, StoreAnswerMessage.MaxBytes, MessageDirection.ServerToClient, StoreAnswerMessage.Read),
        new MessageType(MessageKind.PartyMemberLeft, PartyMemberLeft.MaxBytes, MessageDirection.ServerToClient, PartyMemberLeft.Read),
        new MessageType(MessageKind.DungeonPartyCommand, DungeonPartyCommand.MaxBytes, MessageDirection.ClientToServer, DungeonPartyCommand.Read),
        new MessageType(MessageKind.DungeonSystemLine, DungeonSystemLine.MaxBytes, MessageDirection.ServerToClient, DungeonSystemLine.Read),
        new MessageType(MessageKind.IdRangeRequest, IdRangeRequest.MaxBytes, MessageDirection.ClientToServer, IdRangeRequest.Read),
        new MessageType(MessageKind.PlayerConnection, PlayerConnection.MaxBytes, MessageDirection.ClientToServer, PlayerConnection.Read),
        new MessageType(MessageKind.LinkRelink, LinkRelink.MaxBytes, MessageDirection.ClientToServer, LinkRelink.Read),
        new MessageType(MessageKind.LinkRelinked, LinkRelinked.MaxBytes, MessageDirection.ServerToClient, LinkRelinked.Read),
    ]);
}

internal static class LinkWire
{
    public const int GuidBytes = 16;
    public const int TokenField = 2 + Secrets.TextLength;

    public static void Guid(PacketWriter w, Guid value)
    {
        Span<byte> b = stackalloc byte[GuidBytes];
        value.TryWriteBytes(b);
        foreach (var x in b) w.U8(x);
    }

    public static bool Guid(PacketReader r, out Guid value)
    {
        value = default;
        Span<byte> b = stackalloc byte[GuidBytes];
        for (var i = 0; i < GuidBytes; i++)
        {
            if (!r.U8(out var x)) return false;
            b[i] = x;
        }
        value = new Guid(b);
        return true;
    }

    public static void Token(PacketWriter w, string token) => w.Text(token, Secrets.TextLength, Secrets.TextLength);

    public static bool Token(PacketReader r, out string token) => r.Text(Secrets.TextLength, Secrets.TextLength, out token);

    public static void Bool(PacketWriter w, bool value) => w.U8(value ? (byte)1 : (byte)0);

    public static bool Bool(PacketReader r, out bool value)
    {
        value = false;
        if (!r.U8(out var raw)) return false;
        if (raw > 1) return r.Fail(RefusalReason.OutOfRange);
        value = raw == 1;
        return true;
    }

    public static void Role(PacketWriter w, AccountRole role)
    {
        if (!Enum.IsDefined(role) || (int)role > byte.MaxValue) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Clamp((int)role, 0, byte.MaxValue));
    }

    public static bool Role(PacketReader r, out AccountRole role)
    {
        role = default;
        if (!r.U8(out var raw)) return false;
        role = (AccountRole)raw;
        return Enum.IsDefined(role) || r.Fail(RefusalReason.OutOfRange);
    }

    public static bool Count(PacketReader r, int min, int max, out int count)
    {
        count = 0;
        if (!r.U8(out var raw)) return false;
        if (raw < min || raw > max) return r.Fail(RefusalReason.OutOfRange);
        count = raw;
        return true;
    }

    public static void Count(PacketWriter w, int count, int min, int max)
    {
        if (count < min || count > max) w.Fail(RefusalReason.OutOfRange);
        w.U8((byte)Math.Clamp(count, 0, byte.MaxValue));
    }
}

/// <summary>The dungeon's first message on the link: which instance it is, proved by the secret from its command line.</summary>
public sealed record LinkHello(long InstanceId, string Secret) : IMessage
{
    public const int MaxBytes = 1 + 8 + LinkWire.TokenField;

    public MessageKind Kind => MessageKind.LinkHello;

    // Secrets and tokens never reach a log through a record's printout.
    public override string ToString() => $"LinkHello {{ InstanceId = {InstanceId}, Secret = (hidden) }}";

    public void Write(PacketWriter w)
    {
        if (InstanceId < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(InstanceId);
        LinkWire.Token(w, Secret);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var id) || !LinkWire.Token(r, out var secret)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new LinkHello(id, secret);
    }
}

/// <summary>
/// A running dungeon's first message on a new link after its old one dropped (its town went away): which instance it is, proved by
/// its secret, and the roster characters it still holds. Only a town that adopted the instance from its range file takes it.
/// </summary>
public sealed record LinkRelink(long InstanceId, string Secret, IReadOnlyList<Guid> Held) : IMessage
{
    public const int MaxBytes = 1 + 8 + LinkWire.TokenField + 1 + InstanceLimits.MaxRoster * LinkWire.GuidBytes;

    public IReadOnlyList<Guid> Held { get; init; } = ValueList<Guid>.Of(Held);

    public MessageKind Kind => MessageKind.LinkRelink;

    public override string ToString() => $"LinkRelink {{ InstanceId = {InstanceId}, Secret = (hidden), Held = [{string.Join(", ", Held)}] }}";

    public void Write(PacketWriter w)
    {
        if (InstanceId < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(InstanceId);
        LinkWire.Token(w, Secret);
        LinkWire.Count(w, Held.Count, 0, InstanceLimits.MaxRoster);
        foreach (var c in Held) LinkWire.Guid(w, c);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var id) || !LinkWire.Token(r, out var secret) || !LinkWire.Count(r, 0, InstanceLimits.MaxRoster, out var count)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        var held = new List<Guid>(count);
        for (var i = 0; i < count; i++)
        {
            if (!LinkWire.Guid(r, out var c)) return null;
            held.Add(c);
        }
        return new LinkRelink(id, secret, held);
    }
}

/// <summary>The town's answer to an accepted <see cref="LinkRelink"/>: the dungeon is linked again and may send what it kept.</summary>
public sealed record LinkRelinked(long InstanceId) : IMessage
{
    public const int MaxBytes = 1 + 8;

    public MessageKind Kind => MessageKind.LinkRelinked;

    public void Write(PacketWriter w)
    {
        if (InstanceId < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(InstanceId);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var id)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new LinkRelinked(id);
    }
}

/// <summary>The town's answer to an accepted link hello: the party and each member's role and mute.</summary>
public sealed record RosterMessage(long InstanceId, long PartyId, IReadOnlyList<RosterMember> Members) : IMessage
{
    private const int MemberBytes = LinkWire.GuidBytes + 1 + 1;
    public const int MaxBytes = 1 + 8 + 8 + 1 + InstanceLimits.MaxRoster * MemberBytes;

    public IReadOnlyList<RosterMember> Members { get; init; } = ValueList<RosterMember>.Of(Members);

    public MessageKind Kind => MessageKind.Roster;

    public void Write(PacketWriter w)
    {
        if (InstanceId < 1) w.Fail(RefusalReason.OutOfRange);
        w.I64(InstanceId);
        w.I64(PartyId);
        LinkWire.Count(w, Members.Count, 1, InstanceLimits.MaxRoster);
        foreach (var m in Members)
        {
            LinkWire.Guid(w, m.CharacterId);
            LinkWire.Role(w, m.Role);
            LinkWire.Bool(w, m.Muted);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var id) || !r.I64(out var party) || !LinkWire.Count(r, 1, InstanceLimits.MaxRoster, out var count)) return null;
        if (id < 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        var members = new List<RosterMember>(count);
        for (var i = 0; i < count; i++)
        {
            if (!LinkWire.Guid(r, out var c) || !LinkWire.Role(r, out var role) || !LinkWire.Bool(r, out var muted)) return null;
            members.Add(new RosterMember(c, role, muted));
        }
        return new RosterMessage(id, party, members);
    }
}

/// <summary>One roster character's first join token.</summary>
public sealed record JoinTokenEntry(Guid CharacterId, string Token)
{
    public override string ToString() => $"JoinTokenEntry {{ CharacterId = {CharacterId}, Token = (hidden) }}";
}

/// <summary>The dungeon is up and accepts joins: one join token per roster character, for the town to hand out.</summary>
public sealed record InstanceReady(IReadOnlyList<JoinTokenEntry> Tokens) : IMessage
{
    private const int EntryBytes = LinkWire.GuidBytes + LinkWire.TokenField;
    public const int MaxBytes = 1 + 1 + InstanceLimits.MaxRoster * EntryBytes;

    public IReadOnlyList<JoinTokenEntry> Tokens { get; init; } = ValueList<JoinTokenEntry>.Of(Tokens);

    public MessageKind Kind => MessageKind.InstanceReady;

    public override string ToString() => $"InstanceReady {{ Tokens = [{string.Join(", ", Tokens)}] }}";

    public void Write(PacketWriter w)
    {
        LinkWire.Count(w, Tokens.Count, 1, InstanceLimits.MaxRoster);
        foreach (var t in Tokens)
        {
            LinkWire.Guid(w, t.CharacterId);
            LinkWire.Token(w, t.Token);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!LinkWire.Count(r, 1, InstanceLimits.MaxRoster, out var count)) return null;
        var tokens = new List<JoinTokenEntry>(count);
        for (var i = 0; i < count; i++)
        {
            if (!LinkWire.Guid(r, out var c) || !LinkWire.Token(r, out var token)) return null;
            tokens.Add(new JoinTokenEntry(c, token));
        }
        return new InstanceReady(tokens);
    }
}

/// <summary>The town asks for a fresh join token for a roster character (a reconnect).</summary>
public sealed record TokenRequest(Guid CharacterId) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes;

    public MessageKind Kind => MessageKind.TokenRequest;

    public void Write(PacketWriter w) => LinkWire.Guid(w, CharacterId);

    public static IMessage? Read(PacketReader r) => LinkWire.Guid(r, out var c) ? new TokenRequest(c) : null;
}

/// <summary>The answer to a <see cref="TokenRequest"/>: the fresh token (the older one no longer works), or null when the character isn't on the roster.</summary>
public sealed record TokenIssued(Guid CharacterId, string? Token) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 1 + LinkWire.TokenField;

    public MessageKind Kind => MessageKind.TokenIssued;

    public override string ToString() => $"TokenIssued {{ CharacterId = {CharacterId}, Token = {(Token is null ? "none" : "(hidden)")} }}";

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, CharacterId);
        LinkWire.Bool(w, Token is not null);
        if (Token is not null) LinkWire.Token(w, Token);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!LinkWire.Guid(r, out var c) || !LinkWire.Bool(r, out var has)) return null;
        if (!has) return new TokenIssued(c, null);
        return LinkWire.Token(r, out var token) ? new TokenIssued(c, token) : null;
    }
}

/// <summary>The dungeon's last write for a character settled and it let the character go; the town may load it again.</summary>
public sealed record PlayerSaved(Guid CharacterId) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes;

    public MessageKind Kind => MessageKind.PlayerSaved;

    public void Write(PacketWriter w) => LinkWire.Guid(w, CharacterId);

    public static IMessage? Read(PacketReader r) => LinkWire.Guid(r, out var c) ? new PlayerSaved(c) : null;
}

/// <summary>Frozen: these values never change meaning. Later versions may add values.</summary>
public enum LeaveReason : byte
{
    /// <summary>Return after the clear.</summary>
    Returned = 1,
    /// <summary>The Leave run action, or the party's leave or remove during the run.</summary>
    LeftRun = 2,
    /// <summary>Dropped and not back within the reconnect window.</summary>
    WindowEnded = 3,
    /// <summary>The town asked for it (<see cref="DropPlayer"/>).</summary>
    DroppedByTown = 4,
    /// <summary>The dungeon is closing (the end timeout, or the town stopping).</summary>
    DungeonClosing = 5,
}

/// <summary>A player left the dungeon; its save follows (<see cref="PlayerSaved"/>), and only that releases it.</summary>
public sealed record PlayerLeft(Guid CharacterId, LeaveReason Reason) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 1;

    public MessageKind Kind => MessageKind.PlayerLeft;

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, CharacterId);
        w.Enum8(Reason);
    }

    public static IMessage? Read(PacketReader r) =>
        LinkWire.Guid(r, out var c) && r.Enum8<LeaveReason>(out var reason) ? new PlayerLeft(c, reason) : null;
}

/// <summary>
/// A player's connection to the dungeon ended (<see cref="Connected"/> false: it is dropped and held for its reconnect window) or a
/// fresh join took it back within the window (true). Its party marks it; a window that ends comes as <see cref="PlayerLeft"/>.
/// </summary>
public sealed record PlayerConnection(Guid CharacterId, bool Connected) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 1;

    public MessageKind Kind => MessageKind.PlayerConnection;

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, CharacterId);
        LinkWire.Bool(w, Connected);
    }

    public static IMessage? Read(PacketReader r) =>
        LinkWire.Guid(r, out var c) && LinkWire.Bool(r, out var connected) ? new PlayerConnection(c, connected) : null;
}

/// <summary>Frozen: these values never change meaning.</summary>
public enum RunOutcome : byte
{
    Cleared = 1,
    Failed = 2,
}

public sealed record RunEnded(RunOutcome Outcome) : IMessage
{
    public const int MaxBytes = 1 + 1;

    public MessageKind Kind => MessageKind.RunEnded;

    public void Write(PacketWriter w) => w.Enum8(Outcome);

    public static IMessage? Read(PacketReader r) => r.Enum8<RunOutcome>(out var o) ? new RunEnded(o) : null;
}

/// <summary>A roster member was muted or unmuted after the start.</summary>
public sealed record MuteChanged(Guid CharacterId, bool Muted) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 1;

    public MessageKind Kind => MessageKind.MuteChanged;

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, CharacterId);
        LinkWire.Bool(w, Muted);
    }

    public static IMessage? Read(PacketReader r) =>
        LinkWire.Guid(r, out var c) && LinkWire.Bool(r, out var muted) ? new MuteChanged(c, muted) : null;
}

/// <summary>
/// The dungeon is running low on item ids (<see cref="Remaining"/> left in its ranges) and asks the town for its next range
/// (<see cref="IdRange"/>), before the current one runs out.
/// </summary>
public sealed record IdRangeRequest(long Remaining) : IMessage
{
    public const int MaxBytes = 1 + 8;

    public MessageKind Kind => MessageKind.IdRangeRequest;

    public void Write(PacketWriter w)
    {
        if (Remaining < 0) w.Fail(RefusalReason.OutOfRange);
        w.I64(Remaining);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var remaining)) return null;
        if (remaining < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new IdRangeRequest(remaining);
    }
}

/// <summary>Item ids <see cref="First"/> to <see cref="First"/> + <see cref="Count"/> − 1 are the dungeon's to issue.</summary>
public sealed record IdRange(long First, long Count) : IMessage
{
    public const int MaxBytes = 1 + 8 + 8;

    public MessageKind Kind => MessageKind.IdRange;

    public void Write(PacketWriter w)
    {
        if (!Valid(First, Count)) w.Fail(RefusalReason.OutOfRange);
        w.I64(First);
        w.I64(Count);
    }

    private static bool Valid(long first, long count) => first >= 1 && count >= 1 && count <= long.MaxValue - first + 1;

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var first) || !r.I64(out var count)) return null;
        if (!Valid(first, count)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new IdRange(first, count);
    }
}

/// <summary>A party line crossing between the dungeon and the town (members on both sides).</summary>
public sealed record PartyChatLine(Guid SenderCharacterId, string SenderName, string Text) : IMessage
{
    public const int MaxNameBytes = 128;
    /// <summary>The players' own chat text limit, so any line the chat rules let through fits; the rules hold the real limit.</summary>
    public const int MaxTextBytes = ChatWire.MaxTextBytes;
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 2 + MaxNameBytes + 2 + MaxTextBytes;

    public MessageKind Kind => MessageKind.PartyChatLine;

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, SenderCharacterId);
        w.Text(SenderName, 1, MaxNameBytes);
        w.Text(Text, 1, MaxTextBytes);
    }

    public static IMessage? Read(PacketReader r) =>
        LinkWire.Guid(r, out var c) && r.Text(1, MaxNameBytes, out var name) && r.Text(1, MaxTextBytes, out var text)
            ? new PartyChatLine(c, name, text)
            : null;
}

/// <summary>Frozen: these values never change meaning. Later versions may add values.</summary>
public enum DropReason : byte
{
    /// <summary>The account joined with another character.</summary>
    SameAccountJoin = 1,
    /// <summary>A Moderator kick.</summary>
    Kicked = 2,
    /// <summary>The party's <c>/leave</c> or <c>/remove</c> during the run: the player goes back to town as a Leave run.</summary>
    PartyLeft = 3,
}

/// <summary>The town asks the dungeon to save and let go of a player.</summary>
public sealed record DropPlayer(Guid CharacterId, DropReason Reason) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 1;

    public MessageKind Kind => MessageKind.DropPlayer;

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, CharacterId);
        w.Enum8(Reason);
    }

    public static IMessage? Read(PacketReader r) =>
        LinkWire.Guid(r, out var c) && r.Enum8<DropReason>(out var reason) ? new DropPlayer(c, reason) : null;
}

/// <summary>Frozen: these values never change meaning. Later versions may add values.</summary>
public enum ShutdownReason : byte
{
    /// <summary>The dungeon's last player left, or the end timeout ran out.</summary>
    RunOver = 1,
    /// <summary>The town is stopping: the dungeon saves everyone and exits.</summary>
    TownStopping = 2,
}

/// <summary>Either side is going away: the dungeon is exiting (its link closing is then no failure), or the town asks it to.</summary>
public sealed record ShuttingDown(ShutdownReason Reason) : IMessage
{
    public const int MaxBytes = 1 + 1;

    public MessageKind Kind => MessageKind.ShuttingDown;

    public void Write(PacketWriter w) => w.Enum8(Reason);

    public static IMessage? Read(PacketReader r) => r.Enum8<ShutdownReason>(out var reason) ? new ShuttingDown(reason) : null;
}

/// <summary>A roster member is out of the run's party (left, removed, or its party ended): the dungeon stops routing party lines to and from it.</summary>
public sealed record PartyMemberLeft(Guid CharacterId) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes;

    public MessageKind Kind => MessageKind.PartyMemberLeft;

    public void Write(PacketWriter w) => LinkWire.Guid(w, CharacterId);

    public static IMessage? Read(PacketReader r) => LinkWire.Guid(r, out var c) ? new PartyMemberLeft(c) : null;
}

/// <summary>
/// A party command a roster player typed in the dungeon (<c>/leave</c>, or the leader's <c>/remove</c> with the name typed): the
/// town runs it against the party; the answer comes back as a <see cref="DungeonSystemLine"/>.
/// </summary>
public sealed record DungeonPartyCommand(Guid CharacterId, PartyCommand Command, string TargetName) : IMessage
{
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 1 + 2 + PartyWire.MaxNameBytes;

    public MessageKind Kind => MessageKind.DungeonPartyCommand;

    public void Write(PacketWriter w)
    {
        if (!Valid(Command, TargetName)) w.Fail(RefusalReason.OutOfRange);
        LinkWire.Guid(w, CharacterId);
        w.Enum8(Command);
        w.Text(TargetName, 0, PartyWire.MaxNameBytes);
    }

    // A leave names nobody; a removal names its target.
    private static bool Valid(PartyCommand command, string target) =>
        command == PartyCommand.Leave && target.Length == 0 || command == PartyCommand.Remove && target.Length > 0;

    public static IMessage? Read(PacketReader r)
    {
        if (!LinkWire.Guid(r, out var c) || !r.Enum8<PartyCommand>(out var command) || !r.Text(0, PartyWire.MaxNameBytes, out var target)) return null;
        if (!Valid(command, target)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new DungeonPartyCommand(c, command, target);
    }
}

/// <summary>A system line the town has for a roster player in the dungeon (the answer to its <see cref="DungeonPartyCommand"/>).</summary>
public sealed record DungeonSystemLine(Guid CharacterId, string Text) : IMessage
{
    public const int MaxTextBytes = ChatWire.MaxTextBytes;
    public const int MaxBytes = 1 + LinkWire.GuidBytes + 2 + MaxTextBytes;

    public MessageKind Kind => MessageKind.DungeonSystemLine;

    public void Write(PacketWriter w)
    {
        LinkWire.Guid(w, CharacterId);
        w.Text(Text, 1, MaxTextBytes);
    }

    public static IMessage? Read(PacketReader r) =>
        LinkWire.Guid(r, out var c) && r.Text(1, MaxTextBytes, out var text) ? new DungeonSystemLine(c, text) : null;
}
