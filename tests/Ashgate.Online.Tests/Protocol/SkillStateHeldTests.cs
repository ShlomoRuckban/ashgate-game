using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>
/// The skill state message's held points (M8.2e2b2): a packet whose held part names one skill twice, holds less than 1 point
/// for a skill, or holds a negative sum for the rest is refused as out of range, never thrown on. Each packet is a valid one
/// with its tail changed (the held part is last: per skill its id and an int32 share, then the int32 rest, little-endian).
/// </summary>
public class SkillStateHeldTests
{
    private static byte[] Encode(SkillStateMessage message)
    {
        Assert.True(MessageCodec.TryEncode(message, out var packet, out var refusal), $"encode refused: {refusal}");
        Assert.Equal(message, MessageCodec.Decode(packet).Message);
        return packet;
    }

    private static SkillStateMessage State(IReadOnlyList<HeldPoints> held, int other) =>
        new(1, 5, 0, 0, null, [], new string?[9], held, other);

    [Fact]
    public void A_skill_held_twice_is_out_of_range()
    {
        var packet = Encode(State([new HeldPoints("a", 3), new HeldPoints("b", 3)], 0));
        // The second id's one byte sits before its share and the rest.
        Assert.Equal((byte)'b', packet[^9]);
        packet[^9] = (byte)'a';
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_held_share_below_1_is_out_of_range(int share)
    {
        var packet = Encode(State([new HeldPoints("a", 3)], 0));
        BitConverter.GetBytes(share).CopyTo(packet, packet.Length - 8);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_negative_rest_is_out_of_range()
    {
        var packet = Encode(State([], 5));
        BitConverter.GetBytes(-1).CopyTo(packet, packet.Length - 4);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_writer_refuses_the_same_shapes()
    {
        Assert.False(MessageCodec.TryEncode(State([new HeldPoints("a", 1), new HeldPoints("a", 2)], 0), out _, out var twice));
        Assert.False(MessageCodec.TryEncode(State([new HeldPoints("a", 0)], 0), out _, out var zero));
        Assert.False(MessageCodec.TryEncode(State([], -1), out _, out var negative));
        Assert.Equal(new RefusalReason?[] { RefusalReason.OutOfRange, RefusalReason.OutOfRange, RefusalReason.OutOfRange }, new[] { twice, zero, negative });
    }
}
