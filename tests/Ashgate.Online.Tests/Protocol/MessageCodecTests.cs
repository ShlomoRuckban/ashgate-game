using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class MessageCodecTests
{
    private static readonly string Hash64 = new('a', OnlineProtocol.MaxDataVersionBytes);

    private static readonly IMessage[] Messages =
    [
        new Hello(OnlineProtocol.Version, "3f2a"),
        new Hello(OnlineProtocol.Version, Hash64),
        new Welcome(2, 0),
        new Welcome(int.MaxValue, long.MaxValue),
        new HelloRefused(HandshakeRefusal.ProtocolVersion, 1, 2, "abc", "abc"),
        new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, Hash64, ""),
        new Ping(0, 0),
        new Ping(uint.MaxValue, 123456789),
        new Pong(7, 100, 160),
        new Disconnect(DisconnectReason.ClientQuit, ""),
        new Disconnect(DisconnectReason.ProtocolError, "héllo ✓"),
        .. RequestSamples.Ordinary,
        .. JoinSamples.Ordinary,
        .. ChatSamples.Ordinary,
        .. PartySamples.Ordinary,
        .. TradeSamples.Ordinary,
        .. PresenceSamples.Ordinary,
        .. ConsoleSamples.Ordinary,
        .. MotionSamples.Ordinary,
        .. RoomSamples.Ordinary,
        .. HitSamples.Ordinary,
        .. PlayerHitSamples.Ordinary,
        .. SkillSamples.Ordinary,
        .. LootSamples.Ordinary,
    ];

    public static TheoryData<IMessage> EveryMessage() => new(Messages);

    /// <summary>
    /// Each kind's largest message, which must fill its limit exactly (a looser limit would let garbage through).
    /// Hello is the exception: its limit leaves room for later versions' fields (its own test below).
    /// </summary>
    public static TheoryData<IMessage> LargestOfEachKind() =>
    [
        new Welcome(int.MaxValue, long.MaxValue),
        new HelloRefused(HandshakeRefusal.DataVersion, 1, 2, Hash64, Hash64),
        new Ping(uint.MaxValue, long.MaxValue),
        new Pong(uint.MaxValue, long.MaxValue, long.MaxValue),
        new Disconnect(DisconnectReason.ServerShutdown, new string('x', Disconnect.MaxDetailBytes)),
        .. RequestSamples.Largest,
        .. JoinSamples.Largest,
        .. ChatSamples.Largest,
        .. PartySamples.Largest,
        .. TradeSamples.Largest,
        .. PresenceSamples.Largest,
        .. ConsoleSamples.Largest,
        .. MotionSamples.Largest,
        .. RoomSamples.Largest,
        .. HitSamples.Largest,
        .. PlayerHitSamples.Largest,
        .. SkillSamples.Largest,
        .. LootSamples.Largest,
    ];

    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    [Theory]
    [MemberData(nameof(EveryMessage))]
    public void Every_message_round_trips(IMessage message)
    {
        var packet = Encode(message);
        Assert.Equal((byte)message.Kind, packet[0]);
        var decoded = MessageCodec.Decode(packet);
        Assert.Null(decoded.Refusal);
        Assert.Equal(message, decoded.Message);
    }

    [Fact]
    public void Every_kind_of_the_protocol_has_a_round_trip_case()
    {
        // The control link's own kinds (40 to 69) are only in its catalog, with their own cases.
        var protocolKinds = Enum.GetValues<MessageKind>().Where(k => (byte)k is < 40 or > 69).ToHashSet();
        var covered = Messages.Select(m => m.Kind).ToHashSet();
        Assert.Equal(protocolKinds, covered);
        Assert.Equal(protocolKinds, MessageCatalog.Protocol.Types.Select(t => t.Kind).ToHashSet());
    }

    [Theory]
    [MemberData(nameof(LargestOfEachKind))]
    public void The_largest_message_of_a_kind_fills_its_limit_and_one_byte_more_is_too_large(IMessage message)
    {
        var packet = Encode(message);
        var limit = MessageCatalog.Protocol.Find((byte)message.Kind)!.MaxBytes;
        Assert.Equal(limit, packet.Length);
        Assert.True(MessageCodec.Decode(packet).Ok);

        var over = packet.Append((byte)0).ToArray();
        Assert.Equal(RefusalReason.TooLarge, MessageCodec.Decode(over).Refusal);
    }

    [Theory]
    [MemberData(nameof(EveryMessage))]
    public void A_packet_cut_short_is_truncated(IMessage message)
    {
        var packet = Encode(message);
        for (var length = 1; length < packet.Length; length++)
            Assert.Equal(RefusalReason.Truncated, MessageCodec.Decode(packet.AsMemory(0, length)).Refusal);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)19)]
    [InlineData((byte)255)]
    public void An_unknown_kind_is_refused(byte kind) =>
        Assert.Equal(RefusalReason.UnknownKind, MessageCodec.Decode(new byte[] { kind, 1, 2, 3 }).Refusal);

    [Fact]
    public void An_empty_packet_is_refused() => Assert.Equal(RefusalReason.Empty, MessageCodec.Decode(ReadOnlyMemory<byte>.Empty).Refusal);

    [Fact]
    public void An_undefined_enum_value_is_out_of_range()
    {
        var packet = Encode(new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, "a", "b"));
        packet[1] = 99;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Theory]
    [InlineData((byte)0)]
    [InlineData((byte)99)]
    public void A_disconnect_reason_this_build_does_not_know_reads_as_a_generic_disconnect(byte raw)
    {
        var packet = Encode(new Disconnect(DisconnectReason.ServerShutdown, "bye"));
        packet[1] = raw;
        Assert.Equal(new Disconnect(DisconnectReason.Unknown, "bye"), MessageCodec.Decode(packet).Message);
        Assert.False(MessageCodec.TryEncode(new Disconnect(DisconnectReason.Unknown, ""), out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    [Fact]
    public void A_peer_id_below_one_or_a_negative_tick_is_out_of_range()
    {
        var packet = Encode(new Welcome(2, 5));
        packet[1] = 0;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);

        var ping = Encode(new Ping(1, 5));
        ping[^1] = 0x80; // sign bit of the little-endian tick
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(ping).Refusal);
    }

    [Fact]
    public void A_text_length_over_its_limit_or_an_empty_data_version_is_out_of_range()
    {
        // Hello with a data version length of 65 (the limit is 64), padded so only the length is wrong.
        var tooLong = new byte[] { (byte)MessageKind.Hello, 1, 0, 65, 0 }.Concat(new byte[64]).ToArray();
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(tooLong).Refusal);

        var empty = new byte[] { (byte)MessageKind.Hello, 1, 0, 0, 0 };
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(empty).Refusal);
    }

    [Fact]
    public void Invalid_utf8_is_refused()
    {
        var packet = new byte[] { (byte)MessageKind.Disconnect, (byte)DisconnectReason.ClientQuit, 2, 0, 0xC3, 0x28 };
        Assert.Equal(RefusalReason.BadText, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void Bytes_after_the_message_are_refused()
    {
        // A kind with room under its limit, so the extra byte isn't refused as too large first.
        var packet = Encode(new Disconnect(DisconnectReason.ClientQuit, "x")).Append((byte)0).ToArray();
        Assert.Equal(RefusalReason.TrailingBytes, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_hello_of_another_protocol_version_decodes_even_with_more_fields()
    {
        var packet = Encode(new Hello(OnlineProtocol.Version + 1, "abc")).Concat(new byte[] { 9, 9, 9 }).ToArray();
        var decoded = MessageCodec.Decode(packet);
        Assert.Equal(new Hello(OnlineProtocol.Version + 1, "abc"), decoded.Message);

        var sameVersion = Encode(new Hello(OnlineProtocol.Version, "abc")).Concat(new byte[] { 9 }).ToArray();
        Assert.Equal(RefusalReason.TrailingBytes, MessageCodec.Decode(sameVersion).Refusal);
    }

    [Fact]
    public void A_later_hello_with_a_full_data_version_and_extra_fields_up_to_the_limit_decodes()
    {
        var head = Encode(new Hello(OnlineProtocol.Version + 1, Hash64));
        var full = head.Concat(new byte[Hello.MaxBytes - head.Length]).ToArray();
        Assert.Equal(Hello.MaxBytes, full.Length);
        Assert.Equal(new Hello(OnlineProtocol.Version + 1, Hash64), MessageCodec.Decode(full).Message);

        Assert.Equal(RefusalReason.TooLarge, MessageCodec.Decode(full.Append((byte)0).ToArray()).Refusal);
    }

    private enum WideKind
    {
        Big = 300,
    }

    [Fact]
    public void An_enum_not_backed_by_a_byte_fails_the_writer_and_reader_without_throwing()
    {
        var w = new PacketWriter();
        w.Enum8(WideKind.Big);
        Assert.Equal(RefusalReason.OutOfRange, w.Refusal);

        var r = new PacketReader(new byte[] { 1 });
        Assert.False(r.Enum8<WideKind>(out _));
        Assert.Equal(RefusalReason.OutOfRange, r.Refusal);
    }

    [Fact]
    public void Encoding_refuses_what_the_format_cannot_carry_without_throwing()
    {
        Assert.False(MessageCodec.TryEncode(new Disconnect(DisconnectReason.ClientQuit, new string('x', 201)), out _, out var r1));
        Assert.Equal(RefusalReason.OutOfRange, r1);
        Assert.False(MessageCodec.TryEncode(new Disconnect(DisconnectReason.ClientQuit, "\uD800"), out _, out var r2));
        Assert.Equal(RefusalReason.BadText, r2);
        Assert.False(MessageCodec.TryEncode(new Disconnect((DisconnectReason)99, ""), out _, out var r3));
        Assert.Equal(RefusalReason.OutOfRange, r3);
        Assert.False(MessageCodec.TryEncode(new Hello(1, ""), out _, out var r4));
        Assert.Equal(RefusalReason.OutOfRange, r4);
        Assert.False(MessageCodec.TryEncode(new Welcome(0, 0), out _, out var r5));
        Assert.Equal(RefusalReason.OutOfRange, r5);
        Assert.False(MessageCodec.TryEncode(new Ping(1, 1), out _, out var r6, new MessageCatalog([])));
        Assert.Equal(RefusalReason.UnknownKind, r6);
    }

    [Fact]
    public void A_catalog_refuses_a_duplicate_id_or_a_limit_over_the_packet_cap()
    {
        var hello = MessageCatalog.Protocol.Find((byte)MessageKind.Hello)!;
        Assert.Throws<ArgumentException>(() => new MessageCatalog([hello, hello]));
        Assert.Throws<ArgumentException>(() => new MessageCatalog([hello with { MaxBytes = MessageCatalog.MaxPacketBytes + 1 }]));
    }

    [Fact]
    public void A_join_never_prints_its_session_token()
    {
        var join = new JoinTownMessage("session-token-SECRET", JoinSamples.Character);
        var text = join.ToString();
        Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
        Assert.Contains(JoinSamples.Character.ToString(), text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_join_result_names_a_player_and_character_exactly_when_it_joined()
    {
        foreach (var bad in new[]
        {
            new JoinResultMessage(JoinRefusal.None, 0, JoinSamples.Character, "Ember"),
            new JoinResultMessage(JoinRefusal.None, 1, Guid.Empty, "Ember"),
            new JoinResultMessage(JoinRefusal.None, 1, JoinSamples.Character, ""),
            new JoinResultMessage(JoinRefusal.BadSession, 1, Guid.Empty, ""),
            new JoinResultMessage(JoinRefusal.BadSession, 0, JoinSamples.Character, ""),
            new JoinResultMessage(JoinRefusal.BadSession, 0, Guid.Empty, "Ember"),
        })
        {
            Assert.False(MessageCodec.TryEncode(bad, out _, out var refusal), bad.ToString());
            Assert.Equal(RefusalReason.OutOfRange, refusal);
        }

        var packet = Encode(new JoinResultMessage(JoinRefusal.None, 5, JoinSamples.Character, "Ember"));
        packet[2] = 0; // the player id's low byte: 5 becomes 0
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
        Assert.False(MessageCodec.TryEncode(new JoinTownMessage("t", Guid.Empty), out _, out _));
        Assert.False(MessageCodec.TryEncode(new JoinTownMessage("", JoinSamples.Character), out _, out _));
    }
}
