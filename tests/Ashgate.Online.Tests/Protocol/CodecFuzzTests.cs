using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class CodecFuzzTests
{
    private static readonly IMessage[] SeedMessages =
    [
        new Hello(OnlineProtocol.Version, "0123456789abcdef"),
        new Welcome(5, 1234),
        new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, "aaaa", "bbbb"),
        new Ping(3, 99),
        new Pong(3, 99, 120),
        new Disconnect(DisconnectReason.ServerShutdown, "bye"),
        .. RequestSamples.Ordinary,
        .. ChatSamples.Ordinary,
        .. PartySamples.Ordinary,
        .. TradeSamples.Ordinary,
        .. PresenceSamples.Ordinary,
        .. MotionSamples.Ordinary,
        .. RoomSamples.Ordinary,
        .. HitSamples.Ordinary,
        .. PlayerHitSamples.Ordinary,
        .. SkillSamples.Ordinary,
        .. LootSamples.Ordinary,
    ];

    private static readonly MessageKind[] Kinds = Enum.GetValues<MessageKind>();

    private static readonly byte[][] Seeds = SeedMessages.Select(m => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException()).ToArray();

    [Fact]
    public void Ten_thousand_random_packets_never_throw_and_are_each_decoded_or_refused()
    {
        var rng = new Random(8101);
        var decoded = 0;
        var refused = 0;
        for (var i = 0; i < 10_000; i++)
        {
            var packet = i % 2 == 0 ? RandomPacket(rng) : Mutated(rng, Seeds[rng.Next(Seeds.Length)]);
            var result = MessageCodec.Decode(packet);
            Assert.True(result.Ok != (result.Refusal is not null), $"packet {i}: both or neither set");
            if (result.Ok)
            {
                decoded++;
                // What decodes must encode again without a refusal (an unknown disconnect reason is read, never sent).
                if (result.Message is Disconnect { Reason: DisconnectReason.Unknown }) continue;
                Assert.True(MessageCodec.TryEncode(result.Message!, out _, out var r), $"packet {i}: re-encode refused {r}");
            }
            else refused++;
        }
        // Both paths must have been exercised, or the fuzz proves nothing.
        Assert.True(decoded > 100, $"decoded {decoded}");
        Assert.True(refused > 100, $"refused {refused}");
    }

    private static byte[] RandomPacket(Random rng)
    {
        var length = rng.Next(0, 300);
        var packet = new byte[length];
        rng.NextBytes(packet);
        // Mostly known kinds, so the payload readers see the random bytes too.
        if (length > 0 && rng.Next(4) != 0) packet[0] = (byte)Kinds[rng.Next(Kinds.Length)];
        return packet;
    }

    private static byte[] Mutated(Random rng, byte[] seed)
    {
        var packet = seed.ToList();
        switch (rng.Next(4))
        {
            case 0: // no change: a valid packet
                break;
            case 1:
                packet[rng.Next(packet.Count)] = (byte)rng.Next(256);
                break;
            case 2:
                packet.RemoveRange(rng.Next(packet.Count), 1);
                break;
            default:
                packet.Insert(rng.Next(packet.Count + 1), (byte)rng.Next(256));
                break;
        }
        return packet.ToArray();
    }
}
