using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>
/// The hello, the version refusal and the goodbye are read by builds of other protocol versions (ADR 0005), so their
/// exact bytes, limits and enum numbers must never change. Round trips can't catch that; fixed bytes can.
/// </summary>
public class FrozenLayoutTests
{
    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    public static TheoryData<IMessage, string> FixedBytes() => new()
    {
        { new Hello(7, "ab"), "01 07 00 02 00 61 62" },
        { new HelloRefused(HandshakeRefusal.DataVersion, 1, 2, "a", "b"), "03 02 01 00 02 00 01 00 61 01 00 62" },
        { new Disconnect(DisconnectReason.ServerFull, ""), "06 03 00 00" },
        { new Disconnect(DisconnectReason.HandshakeTimeout, "x"), "06 04 01 00 78" },
    };

    [Theory]
    [MemberData(nameof(FixedBytes))]
    public void A_frozen_message_has_exactly_these_bytes_both_ways(IMessage message, string hex)
    {
        var expected = Convert.FromHexString(hex.Replace(" ", ""));
        Assert.Equal(expected, Encode(message));
        Assert.Equal(message, MessageCodec.Decode(expected).Message);
    }

    [Fact]
    public void The_frozen_limits_and_numbers_never_change()
    {
        Assert.Equal(1, (byte)MessageKind.Hello);
        Assert.Equal(3, (byte)MessageKind.HelloRefused);
        Assert.Equal(6, (byte)MessageKind.Disconnect);

        Assert.Equal(256, Hello.MaxBytes);
        Assert.Equal(64, OnlineProtocol.MaxDataVersionBytes);
        Assert.Equal(138, HelloRefused.MaxBytes);
        Assert.Equal(204, Disconnect.MaxBytes);
        Assert.Equal(200, Disconnect.MaxDetailBytes);
        Assert.Equal(Hello.MaxBytes, MessageCatalog.Protocol.Find(1)!.MaxBytes);
        Assert.Equal(HelloRefused.MaxBytes, MessageCatalog.Protocol.Find(3)!.MaxBytes);
        Assert.Equal(Disconnect.MaxBytes, MessageCatalog.Protocol.Find(6)!.MaxBytes);

        Assert.Equal(1, (byte)HandshakeRefusal.ProtocolVersion);
        Assert.Equal(2, (byte)HandshakeRefusal.DataVersion);
        Assert.Equal(2, Enum.GetValues<HandshakeRefusal>().Length);

        Assert.Equal(0, (byte)DisconnectReason.Unknown);
        Assert.Equal(1, (byte)DisconnectReason.ClientQuit);
        Assert.Equal(2, (byte)DisconnectReason.ServerShutdown);
        Assert.Equal(3, (byte)DisconnectReason.ServerFull);
        Assert.Equal(4, (byte)DisconnectReason.HandshakeTimeout);
        Assert.Equal(5, (byte)DisconnectReason.ProtocolError);
        Assert.Equal(6, (byte)DisconnectReason.ReplacedByNewerJoin);
        Assert.Equal(7, (byte)DisconnectReason.CharacterGone);
        Assert.Equal(8, (byte)DisconnectReason.ProgressNotSaved);
    }
}
