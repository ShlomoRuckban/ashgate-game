using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Console message cases for the codec's shared round-trip and limit tests.</summary>
internal static class ConsoleSamples
{
    public static IMessage[] Ordinary =>
    [
        new ConsoleSetupMessage(ValueList<string>.Empty),
        new ConsoleSetupMessage(new ValueList<string>(["give", "help", "level"])),
        new ConsoleSendMessage(1, "give gear.sword rare"),
        new ConsoleSendMessage(uint.MaxValue, ""),
        new ConsoleResultMessage(1, true, "Gave gear.sword (rare, id 5000)."),
        new ConsoleResultMessage(2, false, "'give' needs the Dev role (yours is Player). ✓"),
    ];

    public static IMessage[] Largest =>
    [
        new ConsoleSetupMessage(new ValueList<string>(Enumerable.Range(0, ConsoleWire.MaxCommands).Select(i => new string('c', ConsoleWire.MaxNameBytes)))),
        new ConsoleSendMessage(uint.MaxValue, new string('x', ConsoleWire.MaxLineBytes)),
        new ConsoleResultMessage(uint.MaxValue, false, new string('x', ConsoleWire.MaxTextBytes)),
    ];
}

public class ConsoleMessageTests
{
    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    [Fact]
    public void A_setup_with_more_commands_than_the_limit_or_an_empty_name_is_refused()
    {
        var many = new ConsoleSetupMessage(new ValueList<string>(Enumerable.Range(0, ConsoleWire.MaxCommands + 1).Select(_ => "x")));
        Assert.False(MessageCodec.TryEncode(many, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);

        var packet = Encode(new ConsoleSetupMessage(new ValueList<string>(["a"])));
        packet[1] = ConsoleWire.MaxCommands + 1;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
        Assert.False(MessageCodec.TryEncode(new ConsoleSetupMessage(new ValueList<string>([""])), out _, out _));
    }

    [Fact]
    public void A_result_flag_other_than_0_or_1_is_out_of_range()
    {
        var packet = Encode(new ConsoleResultMessage(3, true, "ok"));
        packet[5] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_console_kinds_travel_on_channel_0_reliably_and_one_way_each()
    {
        var setup = MessageCatalog.Protocol.Find((byte)MessageKind.ConsoleSetup)!;
        var send = MessageCatalog.Protocol.Find((byte)MessageKind.ConsoleSend)!;
        var result = MessageCatalog.Protocol.Find((byte)MessageKind.ConsoleResult)!;
        Assert.All(new[] { setup, send, result }, t => Assert.True(t.ArrivedAsSent(0, PacketDelivery.Reliable)));
        Assert.False(setup.ClientMaySend);
        Assert.False(result.ClientMaySend);
        Assert.False(send.ServerMaySend);
    }

    [Fact]
    public void Fit_cuts_a_long_answer_on_a_character_boundary_to_the_limit()
    {
        Assert.Equal("short", ConsoleWire.Fit("short"));
        var exact = new string('x', ConsoleWire.MaxTextBytes);
        Assert.Same(exact, ConsoleWire.Fit(exact));
        var fitted = ConsoleWire.Fit(string.Concat(Enumerable.Repeat("é✓", ConsoleWire.MaxTextBytes)));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(fitted) <= ConsoleWire.MaxTextBytes);
        Assert.EndsWith(" ...", fitted);
        Assert.True(MessageCodec.TryEncode(new ConsoleResultMessage(1, true, fitted), out _, out _));
    }
}
