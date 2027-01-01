using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class MotionMessageTests
{
    private static PlayerReportMessage Report(long ownTick, ReportedInput[] frames, ReportedStart[]? starts = null, uint sequence = 1,
        MotionFlags flags = MotionFlags.None, long appliedTick = 0) =>
        new(sequence, ownTick, ownTick, 0, PresenceSamples.Walking, MotorKind.Walk, flags, new ValueList<ReportedInput>(frames),
            new ValueList<ReportedStart>(starts ?? []), appliedTick);

    public static TheoryData<IMessage> OutOfRange() =>
    [
        Report(10, []),
        Report(10, [.. Enumerable.Range(1, PlayerReportMessage.MaxFrames + 1).Select(i => MotionSamples.Frame(i))]),
        Report(10, [MotionSamples.Frame(11)]),
        Report(10, [MotionSamples.Frame(9), MotionSamples.Frame(9)]),
        Report(10, [MotionSamples.Frame(9), MotionSamples.Frame(8)]),
        Report(10, [MotionSamples.Frame(10)], [new ReportedStart(11, StartKind.Dodge, "")]),
        Report(10, [MotionSamples.Frame(10)], [new ReportedStart(9, StartKind.Dodge, ""), new ReportedStart(8, StartKind.Attack, "a")]),
        Report(10, [MotionSamples.Frame(10)], [new ReportedStart(9, StartKind.Dodge, "id")]),
        Report(10, [MotionSamples.Frame(10)], [new ReportedStart(9, StartKind.Attack, "")]),
        Report(10, [MotionSamples.Frame(10)], sequence: 0),
        Report(10, [MotionSamples.Frame(10)], flags: (MotionFlags)2),
        Report(10, [MotionSamples.Frame(10)], appliedTick: 11),
        Report(10, [MotionSamples.Frame(10)], appliedTick: -1),
        new ForcedStateMessage(0, 10, 5, PresenceSamples.Walking),
        new ForcedStateMessage(1, 10, 11, PresenceSamples.Walking),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_report_or_forced_state_out_of_range_is_refused_both_ways(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    [Fact]
    public void A_decoded_report_with_frames_out_of_order_is_out_of_range()
    {
        // Encode an ordered report, then swap the two frames' tick bytes so the decoder sees them out of order.
        Assert.True(MessageCodec.TryEncode(Report(10, [MotionSamples.Frame(8), MotionSamples.Frame(9)]), out var packet, out _));
        var first = 1 + 4 + 8 + 8 + 4 + PresencePose.Bytes + 2 + 1;
        var frameBytes = MotionSamples.Frame(8).Presses.Count * ReportedPress.Bytes + 8 + 4 + 4 + 4 + 2 + 2 + 1;
        packet[first] = 9;
        packet[first + frameBytes] = 8;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_new_kinds_take_ids_from_the_reserved_range_and_travel_as_planned()
    {
        foreach (var kind in new[] { MessageKind.PlayerReport, MessageKind.ForcedState })
            Assert.InRange((byte)kind, 100, 109);
        var report = MessageCatalog.Protocol.Find((byte)MessageKind.PlayerReport)!;
        Assert.Equal(PacketDelivery.UnreliableOrdered, report.Delivery);
        Assert.Equal(MessageDirection.ClientToServer, report.Direction);
        var forced = MessageCatalog.Protocol.Find((byte)MessageKind.ForcedState)!;
        Assert.Equal(PacketDelivery.Reliable, forced.Delivery);
        Assert.Equal(MessageDirection.ServerToClient, forced.Direction);
    }
}
