using Ashgate.BackendClient;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Instances;

public class ControlLinkCodecTests
{
    private static readonly string Token = new('a', Secrets.TextLength);
    private static readonly Guid C = new("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");

    private static RosterMember[] FullRoster() =>
        [.. Enumerable.Range(0, InstanceLimits.MaxRoster).Select(i => new RosterMember(Guid.NewGuid(), (AccountRole)(i % 4), i % 2 == 0))];

    internal static readonly IMessage[] Messages =
    [
        new LinkHello(1, Token),
        new RosterMessage(3, 9, [new RosterMember(C, AccountRole.Moderator, true)]),
        new InstanceReady([new JoinTokenEntry(C, Token)]),
        new TokenRequest(C),
        new TokenIssued(C, Token),
        new TokenIssued(C, null),
        new PlayerSaved(C),
        new PlayerLeft(C, LeaveReason.WindowEnded),
        new RunEnded(RunOutcome.Cleared),
        new MuteChanged(C, false),
        new IdRange(1, 100_000),
        new IdRange(long.MaxValue, 1),
        new PartyChatLine(C, "Rook", "héllo ✓"),
        new DropPlayer(C, DropReason.SameAccountJoin),
        new ShuttingDown(ShutdownReason.TownStopping),
        new StoreCallMessage(7, 0, 1, StoreCall.SetItems, C, "{\"inventory\":[]}"),
        new StoreCallMessage(8, 2, 3, StoreCall.NextItemId, Guid.Empty, ""),
        new StoreAnswerMessage(7, 0, 1, BackendFailure.None, 200, "{\"version\":2}"),
        new StoreAnswerMessage(9, 1, 2, BackendFailure.Conflict, 409, "héllo ✓"),
        new PartyMemberLeft(C),
        new DropPlayer(C, DropReason.PartyLeft),
        new DungeonPartyCommand(C, PartyCommand.Leave, ""),
        new DungeonPartyCommand(C, PartyCommand.Remove, "Bram ✓"),
        new DungeonSystemLine(C, "You left the party."),
        new IdRangeRequest(0),
        new IdRangeRequest(9_000),
        new PlayerConnection(C, false),
        new PlayerConnection(C, true),
        new LinkRelink(2, Token, [C]),
        new LinkRelink(3, Token, []),
        new LinkRelinked(2),
    ];

    public static TheoryData<IMessage> EveryMessage() => new(Messages);

    public static TheoryData<IMessage> LargestOfEachKind() =>
    [
        new LinkHello(long.MaxValue, Token),
        new RosterMessage(long.MaxValue, long.MinValue, FullRoster()),
        new InstanceReady([.. Enumerable.Range(0, InstanceLimits.MaxRoster).Select(_ => new JoinTokenEntry(Guid.NewGuid(), Token))]),
        new TokenRequest(C),
        new TokenIssued(C, Token),
        new PlayerSaved(C),
        new PlayerLeft(C, LeaveReason.DungeonClosing),
        new RunEnded(RunOutcome.Failed),
        new MuteChanged(C, true),
        new IdRange(1, long.MaxValue),
        new PartyChatLine(C, new string('n', PartyChatLine.MaxNameBytes), new string('t', PartyChatLine.MaxTextBytes)),
        new DropPlayer(C, DropReason.Kicked),
        new ShuttingDown(ShutdownReason.RunOver),
        new StoreCallMessage(uint.MaxValue, 254, 255, StoreCall.SetSkills, C, new string('b', StoreLinkParts.MaxPartBytes)),
        new StoreAnswerMessage(uint.MaxValue, 254, 255, BackendFailure.Unreachable, 999, new string('b', StoreLinkParts.MaxPartBytes)),
        new PartyMemberLeft(C),
        new DungeonPartyCommand(C, PartyCommand.Remove, new string('n', PartyWire.MaxNameBytes)),
        new DungeonSystemLine(C, new string('t', DungeonSystemLine.MaxTextBytes)),
        new IdRangeRequest(long.MaxValue),
        new PlayerConnection(C, true),
        new LinkRelink(long.MaxValue, Token, [.. Enumerable.Range(0, InstanceLimits.MaxRoster).Select(_ => Guid.NewGuid())]),
        new LinkRelinked(long.MaxValue),
    ];

    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal, ControlLink.Catalog), $"encode refused: {refusal}");
        return packet;
    }

    [Theory]
    [MemberData(nameof(EveryMessage))]
    public void Every_control_message_round_trips(IMessage message)
    {
        var decoded = MessageCodec.Decode(Encode(message), ControlLink.Catalog);
        Assert.Null(decoded.Refusal);
        Assert.Equal(message, decoded.Message);
    }

    [Fact]
    public void Control_kinds_use_ids_40_to_69_and_each_has_a_round_trip_case()
    {
        var control = ControlLink.Catalog.Types.Select(t => t.Kind).Where(k => (byte)k >= 40).ToHashSet();
        Assert.All(control, k => Assert.InRange((byte)k, 40, 69));
        Assert.Equal(control, Messages.Select(m => m.Kind).ToHashSet());
        Assert.Equal(Enum.GetValues<MessageKind>().Where(k => (byte)k is >= 40 and <= 69).ToHashSet(), control);
    }

    [Fact]
    public void The_longest_line_the_chat_rules_can_allow_fits_a_party_line_crossing_the_link()
    {
        var longest = string.Concat(Enumerable.Repeat("\U0001F600", global::Ashgate.Online.Chat.ChatLimits.MaxMaxMessageChars));
        var decoded = MessageCodec.Decode(Encode(new PartyChatLine(C, "Rook", longest)), ControlLink.Catalog);
        Assert.Equal(new PartyChatLine(C, "Rook", longest), decoded.Message);
    }

    [Theory]
    [MemberData(nameof(EveryMessage))]
    public void A_game_client_can_never_send_a_control_message(IMessage message)
    {
        Assert.Equal(RefusalReason.UnknownKind, MessageCodec.Decode(Encode(message)).Refusal);
        Assert.Null(MessageCatalog.Protocol.Find((byte)message.Kind));
    }

    [Theory]
    [MemberData(nameof(LargestOfEachKind))]
    public void The_largest_control_message_fills_its_limit_and_one_byte_more_is_too_large(IMessage message)
    {
        var packet = Encode(message);
        Assert.Equal(ControlLink.Catalog.Find((byte)message.Kind)!.MaxBytes, packet.Length);
        Assert.True(MessageCodec.Decode(packet, ControlLink.Catalog).Ok);
        Assert.Equal(RefusalReason.TooLarge, MessageCodec.Decode(packet.Append((byte)0).ToArray(), ControlLink.Catalog).Refusal);
    }

    [Theory]
    [MemberData(nameof(EveryMessage))]
    public void A_control_packet_cut_short_is_refused(IMessage message)
    {
        var packet = Encode(message);
        Assert.Equal(RefusalReason.Truncated, MessageCodec.Decode(packet[..^1], ControlLink.Catalog).Refusal);
    }

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new LinkHello(0, Token),
        new LinkHello(1, "short"),
        new RosterMessage(1, 1, []),
        new RosterMessage(1, 1, FullRoster().Append(new RosterMember(C, AccountRole.Player, false)).ToArray()),
        new RosterMessage(1, 1, [new RosterMember(C, (AccountRole)9, false)]),
        new InstanceReady([]),
        new TokenIssued(C, "abc"),
        new IdRange(0, 1),
        new IdRange(1, 0),
        new IdRange(long.MaxValue, 2),
        new IdRangeRequest(-1),
        new PartyChatLine(C, "", "x"),
        new PartyChatLine(C, "n", ""),
        new PartyChatLine(C, "n", new string('t', PartyChatLine.MaxTextBytes + 1)),
        new PlayerLeft(C, (LeaveReason)0),
        new RunEnded((RunOutcome)3),
        new DropPlayer(C, (DropReason)0),
        new DungeonPartyCommand(C, PartyCommand.Leave, "Rook"),
        new DungeonPartyCommand(C, PartyCommand.Remove, ""),
        new DungeonPartyCommand(C, PartyCommand.Invite, "Rook"),
        new DungeonPartyCommand(C, PartyCommand.Remove, new string('n', PartyWire.MaxNameBytes + 1)),
        new DungeonSystemLine(C, ""),
        new DungeonSystemLine(C, new string('t', DungeonSystemLine.MaxTextBytes + 1)),
        new ShuttingDown((ShutdownReason)9),
        new StoreCallMessage(1, 1, 1, StoreCall.GetItems, C, ""),
        new StoreCallMessage(1, 0, 0, StoreCall.GetItems, C, ""),
        new StoreCallMessage(1, 0, 256, StoreCall.GetItems, C, ""),
        new StoreCallMessage(1, 0, 1, (StoreCall)99, C, ""),
        new StoreCallMessage(1, 0, 1, StoreCall.SetItems, C, new string('b', StoreLinkParts.MaxPartBytes + 1)),
        new StoreAnswerMessage(1, 0, 1, (BackendFailure)99, 0, ""),
        new StoreAnswerMessage(1, 0, 1, BackendFailure.None, 1000, ""),
        new StoreAnswerMessage(1, -1, 1, BackendFailure.None, 200, ""),
        new LinkRelink(0, Token, []),
        new LinkRelink(1, "short", []),
        new LinkRelink(1, Token, [.. Enumerable.Range(0, InstanceLimits.MaxRoster + 1).Select(_ => Guid.NewGuid())]),
        new LinkRelinked(0),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_value_out_of_range_is_refused_when_sent(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal, ControlLink.Catalog));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    [Fact]
    public void A_party_command_from_the_dungeon_that_names_nobody_for_a_removal_or_someone_for_a_leave_is_refused_when_read()
    {
        var packet = Encode(new DungeonPartyCommand(C, PartyCommand.Remove, "Rook"));
        // The command follows the kind and the character id.
        packet[1 + 16] = (byte)PartyCommand.Leave;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet, ControlLink.Catalog).Refusal);
        packet[1 + 16] = (byte)PartyCommand.Accept;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet, ControlLink.Catalog).Refusal);
    }

    [Fact]
    public void Printing_a_message_never_shows_a_secret_or_token()
    {
        var secret = Secrets.New(new SeededSecrets());
        object[] holders =
        [
            new LinkHello(4, secret),
            new LinkRelink(4, secret, [C]),
            new JoinTokenEntry(C, secret),
            new InstanceReady([new JoinTokenEntry(C, secret)]),
            new TokenIssued(C, secret),
        ];
        foreach (var h in holders)
        {
            var text = h.ToString()!;
            Assert.DoesNotContain(secret, text);
            Assert.Contains("(hidden)", text);
        }
        Assert.Contains(C.ToString(), new InstanceReady([new JoinTokenEntry(C, secret)]).ToString());
        var instance = InstanceWorld.Manager().Start(1);
        Assert.DoesNotContain(instance.Secret, instance.ToString());
    }

    [Fact]
    public void Out_of_range_values_on_the_wire_are_refused_when_read()
    {
        var bool2 = Encode(new MuteChanged(C, true));
        bool2[^1] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(bool2, ControlLink.Catalog).Refusal);

        var role = Encode(new RosterMessage(1, 1, [new RosterMember(C, AccountRole.Admin, false)]));
        role[^2] = 200;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(role, ControlLink.Catalog).Refusal);

        var id = Encode(new IdRange(5, 5));
        Array.Clear(id, 1, 8);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(id, ControlLink.Catalog).Refusal);
    }

    [Fact]
    public void Ten_thousand_random_control_packets_never_throw_and_are_each_decoded_or_refused()
    {
        var seeds = Messages.Select(Encode).ToArray();
        var kinds = ControlLink.Catalog.Types.Select(t => (byte)t.Kind).ToArray();
        var rng = new Random(8502);
        var decoded = 0;
        var refused = 0;
        for (var i = 0; i < 10_000; i++)
        {
            byte[] packet;
            if (i % 2 == 0)
            {
                packet = new byte[rng.Next(0, 400)];
                rng.NextBytes(packet);
                if (packet.Length > 0 && rng.Next(4) != 0) packet[0] = kinds[rng.Next(kinds.Length)];
            }
            else
            {
                packet = (byte[])seeds[rng.Next(seeds.Length)].Clone();
                if (packet.Length > 1 && rng.Next(3) != 0) packet[rng.Next(1, packet.Length)] = (byte)rng.Next(256);
                if (rng.Next(4) == 0) packet = packet[..rng.Next(packet.Length + 1)];
            }
            var result = MessageCodec.Decode(packet, ControlLink.Catalog);
            Assert.True(result.Ok != (result.Refusal is not null), $"packet {i}: both or neither set");
            if (!result.Ok) { refused++; continue; }
            decoded++;
            if (result.Message is Disconnect { Reason: DisconnectReason.Unknown }) continue;
            Assert.True(MessageCodec.TryEncode(result.Message!, out _, out var r, ControlLink.Catalog), $"packet {i}: re-encode refused {r}");
        }
        Assert.True(decoded > 100, $"decoded {decoded}");
        Assert.True(refused > 100, $"refused {refused}");
    }
}
