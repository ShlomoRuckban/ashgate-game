using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

internal static class PartySamples
{
    private static readonly string LongName = new('n', PartyWire.MaxNameBytes);

    public static IMessage[] Ordinary =>
    [
        new PartyCommandMessage(0, PartyCommand.Invite, 7),
        new PartyCommandMessage(1, PartyCommand.Accept, 3),
        new PartyCommandMessage(2, PartyCommand.Decline, 3),
        new PartyCommandMessage(3, PartyCommand.Leave, 0),
        new PartyCommandMessage(4, PartyCommand.Remove, long.MaxValue),
        new PartyCommandMessage(5, PartyCommand.Ready, 4),
        new PartyCommandMessage(6, PartyCommand.NotNow, 4),
        new PartyCommandResultMessage(0, PartyCommand.Invite, PartyRefusal.None),
        new PartyCommandResultMessage(9, PartyCommand.Invite, PartyRefusal.TargetInParty),
        new PartyCommandResultMessage(10, PartyCommand.Ready, PartyRefusal.AlreadyReady),
        new PartyInviteMessage(3, "Rook", 3600),
        new PartyInviteMessage(4, "Ünä ✓", 0),
        new PartyStateMessage(0, 0, PartyPhase.Open, 0, []),
        new PartyStateMessage(5, 3, PartyPhase.ReadyCheck, 9,
            [new PartyMemberEntry(3, "Rook", MemberPlace.Town, false, true), new PartyMemberEntry(7, "Vale", MemberPlace.Town, false, false)]),
        new PartyStateMessage(6, 8, PartyPhase.Open, 0,
            [new PartyMemberEntry(3, "Rook", MemberPlace.Dungeon, true, false, 7, 0, 260), new PartyMemberEntry(7, "Vale", MemberPlace.Town, false, false, 20, 390, 390),
             new PartyMemberEntry(8, "Ash", MemberPlace.Dungeon, false, false, 2, 105, 210)]),
        new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Removed, 7, "Vale", 0, ""),
        new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.NotNow, 7, "Vale", 3, "Rook"),
        new PartyNoticeMessage(PartyEventKind.InviteDeclined, PartyReason.None, 9, "Ash", 3, "Rook"),
        new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.StartFailed, 0, "", 0, "", 4),
        new PartyNoticeMessage(PartyEventKind.ReadyCheckOpened, PartyReason.None, 3, "Rook", 0, "", 5),
        new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.SavesNotSettled, 0, "", 0, "", 6),
        new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.DungeonUnavailable, 0, "", 0, "", 7),
        new PartyCountdownMessage(1, 1),
        new PartyCountdownMessage(9, 300),
    ];

    public static IMessage[] Largest =>
    [
        new PartyCommandMessage(uint.MaxValue, PartyCommand.Remove, long.MaxValue),
        new PartyCommandResultMessage(uint.MaxValue, PartyCommand.NotNow, PartyRefusal.AlreadyReady),
        new PartyInviteMessage(long.MaxValue, LongName, long.MaxValue),
        new PartyStateMessage(long.MaxValue, PartyLimits.MaxMaxMembers, PartyPhase.Starting, long.MaxValue,
            [.. Enumerable.Range(1, PartyLimits.MaxMaxMembers).Select(i => new PartyMemberEntry(i, LongName, MemberPlace.Dungeon, true, true,
                Combat.Progress.LevelTuning.LevelCap, PartyWire.MaxHp, PartyWire.MaxHp))]),
        new PartyNoticeMessage(PartyEventKind.ReturnedToTown, PartyReason.JoinedParty, long.MaxValue, LongName, long.MaxValue, LongName, long.MaxValue),
        new PartyCountdownMessage(long.MaxValue, PartyLimits.MaxStartCountdownTicks),
    ];
}
