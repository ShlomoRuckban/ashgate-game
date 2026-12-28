using Ashgate.Online.Parties;

namespace Ashgate.Online.Protocol;

/// <summary>What a client asks of the party registry. <c>/invite</c>, <c>/leave</c> and <c>/remove</c> in chat map to these too.</summary>
public enum PartyCommand : byte
{
    Invite = 1,
    Accept = 2,
    Decline = 3,
    Leave = 4,
    Remove = 5,
    Ready = 6,
    NotNow = 7,
}

public static class PartyWire
{
    /// <summary>A character name's UTF-8 bytes on the wire (as in chat).</summary>
    public const int MaxNameBytes = ChatWire.MaxNameBytes;

    /// <summary>The highest max HP a member entry carries: the life tuning's cap plus its cap on the bonuses.</summary>
    public const int MaxHp = 2 * Combat.Players.PlayerLifeTuning.MaxMaxHp;

    public static bool NeedsTarget(PartyCommand command) => command != PartyCommand.Leave;

    /// <summary>A level within the level curve, a max HP of at least 1 and HP from 0 to it.</summary>
    public static bool ValidVitals(int level, int hp, int maxHp) =>
        level >= 1 && level <= Combat.Progress.LevelTuning.LevelCap && maxHp >= 1 && maxHp <= MaxHp && hp >= 0 && hp <= maxHp;
}

/// <summary>
/// A party command; <paramref name="Target"/> is the invited, inviting or removed player, or for ready and "not now" the start id
/// the answer is for (from the ready check's notice); at least 1, and 0 for leave. The server answers with a <see cref="PartyCommandResultMessage"/> of the same sequence.
/// </summary>
public sealed record PartyCommandMessage(uint Sequence, PartyCommand Command, long Target) : IMessage
{
    public const int MaxBytes = 1 + 4 + 1 + 8;

    public MessageKind Kind => MessageKind.PartyCommand;

    private static bool Valid(PartyCommand command, long target) => PartyWire.NeedsTarget(command) ? target >= 1 : target == 0;

    public void Write(PacketWriter w)
    {
        if (!Valid(Command, Target)) w.Fail(RefusalReason.OutOfRange);
        w.U32(Sequence);
        w.Enum8(Command);
        w.I64(Target);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var sequence) || !r.Enum8<PartyCommand>(out var command) || !r.I64(out var target)) return null;
        if (!Valid(command, target)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PartyCommandMessage(sequence, command, target);
    }
}

/// <summary>The server's answer to one party command: done, or why not.</summary>
public sealed record PartyCommandResultMessage(uint Sequence, PartyCommand Command, PartyRefusal Refusal) : IMessage
{
    public const int MaxBytes = 1 + 4 + 1 + 1;

    public MessageKind Kind => MessageKind.PartyCommandResult;

    public void Write(PacketWriter w)
    {
        w.U32(Sequence);
        w.Enum8(Command);
        w.Enum8(Refusal);
    }

    public static IMessage? Read(PacketReader r) =>
        r.U32(out var sequence) && r.Enum8<PartyCommand>(out var command) && r.Enum8<PartyRefusal>(out var refusal)
            ? new PartyCommandResultMessage(sequence, command, refusal)
            : null;
}

/// <summary>The prompt to accept or decline an invite, open until the server tick <paramref name="ExpiresTick"/>.</summary>
public sealed record PartyInviteMessage(long Inviter, string InviterName, long ExpiresTick) : IMessage
{
    public const int MaxBytes = 1 + 8 + 2 + PartyWire.MaxNameBytes + 8;

    public MessageKind Kind => MessageKind.PartyInvite;

    public void Write(PacketWriter w)
    {
        if (Inviter < 1 || ExpiresTick < 0) w.Fail(RefusalReason.OutOfRange);
        w.I64(Inviter);
        w.Text(InviterName, 1, PartyWire.MaxNameBytes);
        w.I64(ExpiresTick);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var inviter) || !r.Text(1, PartyWire.MaxNameBytes, out var name) || !r.I64(out var expires)) return null;
        if (inviter < 1 || expires < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PartyInviteMessage(inviter, name, expires);
    }
}

/// <summary>One member as a client sees it: who, where, and the level and HP the party frame shows.</summary>
public sealed record PartyMemberEntry(long Player, string Name, MemberPlace Place, bool Dropped, bool Ready, int Level = 1, int Hp = 1, int MaxHp = 1);

/// <summary>
/// The player's party as it is now: <paramref name="PartyId"/> 0 with leader 0 and no members for none, otherwise 2 to
/// <see cref="PartyLimits.MaxMaxMembers"/> members in join order, <paramref name="Leader"/> one of them. <paramref name="StartId"/>
/// is the running ready check or start (what a Ready answer names), 0 when the phase is open.
/// </summary>
public sealed record PartyStateMessage(long PartyId, long Leader, PartyPhase Phase, long StartId, IReadOnlyList<PartyMemberEntry> Members) : IMessage
{
    private const int MemberBytes = 8 + 2 + PartyWire.MaxNameBytes + 1 + 1 + 1 + 1 + 4 + 4;

    public const int MaxBytes = 1 + 8 + 8 + 1 + 8 + 1 + PartyLimits.MaxMaxMembers * MemberBytes;

    public IReadOnlyList<PartyMemberEntry> Members { get; init; } = ValueList<PartyMemberEntry>.Of(Members);

    public MessageKind Kind => MessageKind.PartyState;

    private static bool ValidShape(long partyId, long leader, PartyPhase phase, long startId, int count) =>
        (phase == PartyPhase.Open ? startId == 0 : startId > 0)
        && (partyId == 0
            ? leader == 0 && count == 0 && phase == PartyPhase.Open
            : partyId > 0 && leader > 0 && count >= 2 && count <= PartyLimits.MaxMaxMembers);

    public void Write(PacketWriter w)
    {
        if (!ValidShape(PartyId, Leader, Phase, StartId, Members.Count) || Members.Any(m => m.Player < 1 || !PartyWire.ValidVitals(m.Level, m.Hp, m.MaxHp))
            || (PartyId != 0 && !Members.Any(m => m.Player == Leader))) w.Fail(RefusalReason.OutOfRange);
        w.I64(PartyId);
        w.I64(Leader);
        w.Enum8(Phase);
        w.I64(StartId);
        ItemWire.Count(w, Members.Count, PartyLimits.MaxMaxMembers);
        foreach (var m in Members.Take(PartyLimits.MaxMaxMembers))
        {
            w.I64(m.Player);
            w.Text(m.Name, 1, PartyWire.MaxNameBytes);
            w.Enum8(m.Place);
            w.U8(m.Dropped ? (byte)1 : (byte)0);
            w.U8(m.Ready ? (byte)1 : (byte)0);
            w.U8((byte)Math.Clamp(m.Level, 0, byte.MaxValue));
            w.I32(m.Hp);
            w.I32(m.MaxHp);
        }
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var partyId) || !r.I64(out var leader) || !r.Enum8<PartyPhase>(out var phase) || !r.I64(out var startId)
            || !ItemWire.Count(r, PartyLimits.MaxMaxMembers, out var count)) return null;
        if (!ValidShape(partyId, leader, phase, startId, count)) { r.Fail(RefusalReason.OutOfRange); return null; }
        var members = new PartyMemberEntry[count];
        for (var i = 0; i < count; i++)
        {
            if (!r.I64(out var player) || !r.Text(1, PartyWire.MaxNameBytes, out var name) || !r.Enum8<MemberPlace>(out var place)
                || !r.U8(out var dropped) || !r.U8(out var ready) || !r.U8(out var level) || !r.I32(out var hp) || !r.I32(out var maxHp)) return null;
            if (player < 1 || dropped > 1 || ready > 1 || !PartyWire.ValidVitals(level, hp, maxHp)) { r.Fail(RefusalReason.OutOfRange); return null; }
            members[i] = new PartyMemberEntry(player, name, place, dropped == 1, ready == 1, level, hp, maxHp);
        }
        if (partyId != 0 && !Array.Exists(members, m => m.Player == leader)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PartyStateMessage(partyId, leader, phase, startId, new ValueList<PartyMemberEntry>(members));
    }
}

/// <summary>
/// A party event a client is told about (a member joined or left, the lead passed, an invite was declined, a start was cancelled
/// and by whom). <paramref name="Other"/> is 0 with an empty name when the event has no second player; <paramref name="Player"/> is
/// 0 with an empty name only for a start the server cancelled (<see cref="PartyRegistry.IsServerReason"/>). <paramref name="StartId"/>
/// names the ready check or start for its events (the client answers a ready check with it), otherwise 0.
/// </summary>
public sealed record PartyNoticeMessage(PartyEventKind Event, PartyReason Reason, long Player, string PlayerName, long Other, string OtherName, long StartId = 0) : IMessage
{
    public const int MaxBytes = 1 + 1 + 1 + 2 * (8 + 2 + PartyWire.MaxNameBytes) + 8;

    public MessageKind Kind => MessageKind.PartyNotice;

    private static bool ByServer(PartyEventKind kind, PartyReason reason) => kind == PartyEventKind.StartCancelled && PartyRegistry.IsServerReason(reason);

    private static bool Valid(PartyEventKind kind, PartyReason reason, long player, string playerName, long other, string otherName) =>
        (player >= 1 ? playerName.Length > 0 : player == 0 && playerName.Length == 0 && ByServer(kind, reason))
        && (other >= 1 ? otherName.Length > 0 : other == 0 && otherName.Length == 0);

    public void Write(PacketWriter w)
    {
        if (!Valid(Event, Reason, Player, PlayerName, Other, OtherName) || StartId < 0) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Event);
        w.Enum8(Reason);
        w.I64(Player);
        w.Text(PlayerName, 0, PartyWire.MaxNameBytes);
        w.I64(Other);
        w.Text(OtherName, 0, PartyWire.MaxNameBytes);
        w.I64(StartId);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<PartyEventKind>(out var kind) || !r.Enum8<PartyReason>(out var reason) || !r.I64(out var player)
            || !r.Text(0, PartyWire.MaxNameBytes, out var name) || !r.I64(out var other)
            || !r.Text(0, PartyWire.MaxNameBytes, out var otherName) || !r.I64(out var startId)) return null;
        if (!Valid(kind, reason, player, name, other, otherName) || startId < 0) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PartyNoticeMessage(kind, reason, player, name, other, otherName, startId);
    }
}

/// <summary>
/// Everyone in start <paramref name="StartId"/> is ready: the launch comes <paramref name="Ticks"/> server ticks after this was sent
/// (1 to <see cref="PartyLimits.MaxStartCountdownTicks"/>), unless the start is cancelled first.
/// </summary>
public sealed record PartyCountdownMessage(long StartId, int Ticks) : IMessage
{
    public const int MaxBytes = 1 + 8 + 4;

    public MessageKind Kind => MessageKind.PartyCountdown;

    private static bool Valid(long startId, int ticks) => startId >= 1 && ticks >= 1 && ticks <= PartyLimits.MaxStartCountdownTicks;

    public void Write(PacketWriter w)
    {
        if (!Valid(StartId, Ticks)) w.Fail(RefusalReason.OutOfRange);
        w.I64(StartId);
        w.I32(Ticks);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.I64(out var startId) || !r.I32(out var ticks)) return null;
        if (!Valid(startId, ticks)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new PartyCountdownMessage(startId, ticks);
    }
}
