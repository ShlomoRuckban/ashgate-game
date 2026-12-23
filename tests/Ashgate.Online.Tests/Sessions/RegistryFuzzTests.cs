using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

public class RegistryFuzzTests
{
    private const string ServerData = "data-server";
    private const int MaxPeers = 4;

    private static byte[] Bytes(IMessage m) => MessageCodec.TryEncode(m, out var p, out _) ? p : throw new InvalidOperationException();

    private static readonly byte[][] Valid =
    [
        Bytes(new Hello(OnlineProtocol.Version, ServerData)),
        Bytes(new Hello(OnlineProtocol.Version, "other-data")),
        Bytes(new Hello(OnlineProtocol.Version + 1, ServerData)),
        Bytes(new Ping(1, 5)),
        Bytes(new Pong(1, 5, 9)),
        Bytes(new Welcome(2, 0)),
        Bytes(new HelloRefused(HandshakeRefusal.DataVersion, 1, 1, "a", "b")),
        .. Enum.GetValues<DisconnectReason>().Where(r => r != DisconnectReason.Unknown).Select(r => Bytes(new Disconnect(r, "x"))),
    ];

    [Fact]
    public void Ten_thousand_random_steps_keep_the_registry_consistent()
    {
        var rng = new Random(8102);
        var reg = new PeerRegistry(new OnlineLimits { MaxPeers = MaxPeers, HandshakeTimeoutTicks = 40, LeavingTimeoutTicks = 20 }, ServerData, new RefusedPacketLog(_ => { }));
        long tick = 0;
        int joins = 0, delivered = 0, forceClosed = 0;

        for (var step = 0; step < 10_000; step++)
        {
            tick += rng.Next(0, 4);
            // Mostly a few ids, so steps keep hitting registered peers; sometimes any id 0..40.
            var id = rng.Next(4) == 0 ? rng.Next(0, 41) : rng.Next(0, 7);
            var before = reg.StateOf(id);
            switch (rng.Next(10))
            {
                case 0:
                case 1:
                    reg.Connect(id, tick);
                    break;
                case 2:
                    foreach (var e in reg.Expire(tick))
                    {
                        if (!e.ForceClose) continue;
                        forceClosed++;
                        Assert.Null(reg.StateOf(e.PeerId));
                    }
                    break;
                case 3:
                    reg.Remove(id);
                    Assert.Null(reg.StateOf(id));
                    break;
                default:
                    var outcome = reg.Receive(id, Packet(rng), tick);
                    if (outcome.Message is not null)
                    {
                        Assert.True(before == PeerState.Joined, $"step {step}: message {outcome.Message} from a peer that was {before?.ToString() ?? "unknown"}");
                        delivered++;
                    }
                    if (before == PeerState.Leaving) Assert.Equal(PeerOutcome.None, outcome);
                    if (outcome.Reply is Welcome) joins++;
                    break;
            }
            Assert.True(reg.Count <= MaxPeers, $"step {step}: {reg.Count} peers");
        }
        // Every path above must have been reached, or the fuzz proves little.
        Assert.True(joins > 100 && delivered > 10 && forceClosed > 20, $"joins {joins}, delivered {delivered}, force-closed {forceClosed}");
    }

    private static byte[] Packet(Random rng)
    {
        // A third of the time the matching hello, so peers join often enough to exercise the joined paths.
        var seed = rng.Next(3) == 0 ? Valid[0] : Valid[rng.Next(Valid.Length)];
        switch (rng.Next(6))
        {
            case 0: // random bytes
                var random = new byte[rng.Next(0, 40)];
                rng.NextBytes(random);
                return random;
            case 1: // one byte changed
                var changed = (byte[])seed.Clone();
                changed[rng.Next(changed.Length)] = (byte)rng.Next(256);
                return changed;
            default: // valid
                return seed;
        }
    }
}
