using Ashgate.Combat.Progress;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class PartyMessageTests
{
    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    private static RefusalReason? EncodeRefusal(IMessage m) => MessageCodec.TryEncode(m, out _, out var refusal) ? null : refusal;

    [Fact]
    public void Party_kinds_use_ids_30_to_39_and_only_the_command_comes_from_clients()
    {
        var party = MessageCatalog.Protocol.Types.Where(t => (byte)t.Kind is >= 30 and <= 39).ToList();
        Assert.Equal(
            [MessageKind.PartyCommand, MessageKind.PartyCommandResult, MessageKind.PartyInvite, MessageKind.PartyState, MessageKind.PartyNotice,
             MessageKind.PartyCountdown],
            party.Select(t => t.Kind).Order());
        Assert.Equal([MessageKind.PartyCommand], party.Where(t => t.ClientMaySend).Select(t => t.Kind));
    }

    [Theory]
    [InlineData(PartyCommand.Invite, 0)]
    [InlineData(PartyCommand.Accept, -1)]
    [InlineData(PartyCommand.Remove, 0)]
    [InlineData(PartyCommand.Leave, 5)]
    [InlineData(PartyCommand.Ready, 0)]
    [InlineData(PartyCommand.NotNow, -1)]
    public void A_command_with_a_missing_or_unexpected_target_is_out_of_range_both_ways(PartyCommand command, long target)
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyCommandMessage(1, command, target)));

        var valid = PartyWire.NeedsTarget(command) ? 9 : 0;
        var packet = Encode(new PartyCommandMessage(1, command, valid));
        BitConverter.GetBytes(target).CopyTo(packet, 6);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void An_unknown_command_is_out_of_range()
    {
        var packet = Encode(new PartyCommandMessage(1, PartyCommand.Leave, 0));
        packet[5] = 99;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_state_with_one_member_too_many_or_members_without_a_party_is_refused()
    {
        var over = Enumerable.Range(1, PartyLimits.MaxMaxMembers + 1).Select(i => new PartyMemberEntry(i, "a", MemberPlace.Town, false, false)).ToList();
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(1, 1, PartyPhase.Open, 0, over)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, over.Take(2).ToList())));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(1, 1, PartyPhase.Open, 0, over.Take(1).ToList())));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(0, 0, PartyPhase.ReadyCheck, 1, [])));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(0, 3, PartyPhase.Open, 0, [])));

        // A count byte past the limit on the wire (party id and leader set, so only the count is wrong).
        var packet = Encode(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []));
        packet[1] = 1;
        packet[9] = 1;
        packet[^1] = PartyLimits.MaxMaxMembers + 1;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_state_flag_other_than_0_or_1_is_out_of_range()
    {
        var packet = Encode(new PartyStateMessage(2, 3, PartyPhase.Open, 0,
            [new PartyMemberEntry(3, "a", MemberPlace.Town, false, false), new PartyMemberEntry(4, "b", MemberPlace.Town, false, false)]));
        // The last member's ready flag, before its level (1 byte), HP and max HP (4 bytes each).
        packet[^10] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void Member_vitals_out_of_range_are_refused_both_ways()
    {
        static PartyStateMessage With(int level, int hp, int maxHp) => new(2, 3, PartyPhase.Open, 0,
            [new PartyMemberEntry(3, "a", MemberPlace.Town, false, false, level, hp, maxHp), new PartyMemberEntry(4, "b", MemberPlace.Town, false, false)]);

        Assert.Null(EncodeRefusal(With(LevelTuning.LevelCap, PartyWire.MaxHp, PartyWire.MaxHp)));
        Assert.Null(EncodeRefusal(With(1, 0, 1)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(With(0, 1, 1)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(With(LevelTuning.LevelCap + 1, 1, 1)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(With(1, 2, 1)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(With(1, -1, 1)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(With(1, 0, 0)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(With(1, 1, PartyWire.MaxHp + 1)));

        var decoded = MessageCodec.Decode(Encode(With(5, 120, 240)));
        Assert.Equal(With(5, 120, 240), decoded.Message);

        // The first member's HP (after its level byte) set above its max on the wire.
        var packet = Encode(With(5, 120, 240));
        var first = 1 + 8 + 8 + 1 + 8 + 1 + 8 + 2 + 1 + 1 + 1 + 1 + 1;
        Assert.Equal(5, packet[first - 1]);
        packet[first] = 0xF1;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_leader_must_be_one_of_the_members_both_ways()
    {
        PartyMemberEntry[] two = [new(3, "a", MemberPlace.Town, false, false), new(4, "b", MemberPlace.Town, false, false)];
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(2, 5, PartyPhase.Open, 0, two)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(2, 0, PartyPhase.Open, 0, two)));

        var packet = Encode(new PartyStateMessage(2, 4, PartyPhase.Open, 0, two));
        packet[9] = 5;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_start_id_is_set_exactly_when_a_check_or_start_runs_both_ways()
    {
        PartyMemberEntry[] two = [new(3, "a", MemberPlace.Town, false, false), new(4, "b", MemberPlace.Town, false, false)];
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(2, 3, PartyPhase.ReadyCheck, 0, two)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(2, 3, PartyPhase.Starting, -1, two)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyStateMessage(2, 3, PartyPhase.Open, 7, two)));
        Assert.Null(EncodeRefusal(new PartyStateMessage(2, 3, PartyPhase.Starting, 7, two)));

        // Open with a start id on the wire: the 8 start id bytes follow the phase byte at 17.
        var packet = Encode(new PartyStateMessage(2, 3, PartyPhase.Open, 0, two));
        packet[18] = 7;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Theory]
    [InlineData(0, 300)]
    [InlineData(-1, 300)]
    [InlineData(4, 0)]
    [InlineData(4, -5)]
    [InlineData(4, PartyLimits.MaxStartCountdownTicks + 1)]
    public void A_countdown_without_a_start_or_with_a_length_out_of_range_is_refused_both_ways(long startId, int ticks)
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyCountdownMessage(startId, ticks)));

        // Kind byte, then the start id (8 bytes), then the ticks (4 bytes).
        var packet = Encode(new PartyCountdownMessage(4, 300));
        BitConverter.GetBytes(startId).CopyTo(packet, 1);
        BitConverter.GetBytes(ticks).CopyTo(packet, 9);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Theory]
    [InlineData(PartyReason.SavesNotSettled)]
    [InlineData(PartyReason.DungeonUnavailable)]
    [InlineData(PartyReason.DungeonsFull)]
    public void A_start_the_server_cancelled_for_its_own_reasons_names_no_player(PartyReason reason)
    {
        Assert.Null(EncodeRefusal(new PartyNoticeMessage(PartyEventKind.StartCancelled, reason, 0, "", 0, "", 3)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.Left, reason, 0, "", 0, "")));
    }

    [Fact]
    public void Only_a_start_the_server_cancelled_may_name_no_player()
    {
        Assert.Null(EncodeRefusal(new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.StartFailed, 0, "", 0, "")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.NotNow, 0, "", 0, "")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.Left, PartyReason.StartFailed, 0, "", 0, "")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.StartFailed, 0, "x", 0, "")));

        // The reason byte changed on the wire from StartFailed to NotNow.
        var packet = Encode(new PartyNoticeMessage(PartyEventKind.StartCancelled, PartyReason.StartFailed, 0, "", 0, ""));
        packet[2] = (byte)PartyReason.NotNow;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void Names_must_be_present_and_within_the_limit()
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyInviteMessage(3, "", 10)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyInviteMessage(3, new string('x', PartyWire.MaxNameBytes + 1), 10)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyInviteMessage(0, "a", 10)));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Left, 3, "a", 0, "b")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Left, 3, "a", 4, "")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.Left, PartyReason.Left, 0, "a", 0, "")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PartyNoticeMessage(PartyEventKind.ReadyCheckOpened, PartyReason.None, 3, "a", 0, "", -1)));
    }
}
