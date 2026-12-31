using Ashgate.Combat.Damage;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class HitMessageTests
{
    private static HitClaimMessage Claim(long start = 10, int hit = 0, string attack = "a", long own = 12, long view = 8, params ClaimTarget[] targets) =>
        new(start, hit, attack, own, view, new ValueList<ClaimTarget>(targets.Length == 0 ? [HitSamples.Target(1)] : targets));

    private static HitEventsMessage Events(HitEventEntry entry) => new(5, new ValueList<HitEventEntry>([entry]));

    private static ClaimsRefusedMessage Refused(RefusedClaim claim) => new(new ValueList<RefusedClaim>([claim]));

    public static TheoryData<IMessage> OutOfRange() =>
    [
        Claim(start: -1, own: 0),
        Claim(hit: -1),
        Claim(hit: HitWire.MaxHits),
        Claim(attack: ""),
        Claim(own: 9),
        Claim(view: -1),
        new HitClaimMessage(10, 0, "a", 12, 8, ValueList<ClaimTarget>.Empty),
        Claim(targets: [.. Enumerable.Range(1, HitClaimMessage.MaxTargets + 1).Select(i => HitSamples.Target(i))]),
        Claim(targets: [HitSamples.Target(1), HitSamples.Target(1)]),
        Claim(targets: [HitSamples.Target(0)]),
        Claim(targets: [HitSamples.Target(1, RoomWire.MaxRoom + 1)]),
        Claim(targets: [new ClaimTarget(0, 1, (TargetPosture)99)]),
        new ActivationClosedMessage(-1, 0, 0),
        new ActivationClosedMessage(10, HitWire.MaxHits, 10),
        new ActivationClosedMessage(10, 0, 9),
        new HitEventsMessage(-1, new ValueList<HitEventEntry>([HitSamples.Event()])),
        new HitEventsMessage(5, ValueList<HitEventEntry>.Empty),
        new HitEventsMessage(5, new ValueList<HitEventEntry>(Enumerable.Range(0, HitEventsMessage.MaxEvents + 1).Select(_ => HitSamples.Event()))),
        Events(HitSamples.Event(attacker: 0)),
        Events(HitSamples.Event(enemyId: 0)),
        Events(HitSamples.Event(attackId: "")),
        Events(HitSamples.Event() with { Damage = -1 }),
        Events(HitSamples.Event() with { Tick = -1 }),
        Events(HitSamples.Event() with { Outcome = (HitOutcome)99 }),
        Events(HitSamples.Event() with { AttackKind = (AttackKind)99 }),
        Events(HitSamples.Event() with { HitStopTicks = HitReaction.MaxHitStopTicks + 1 }),
        Events(HitSamples.Event() with { Flags = (HitEventFlags)8 }),
        new ClaimsRefusedMessage(ValueList<RefusedClaim>.Empty),
        Refused(new RefusedClaim(-1, 0, 0, 1, ClaimVerdict.Closed)),
        Refused(new RefusedClaim(1, 0, 0, 0, ClaimVerdict.Closed)),
        Refused(new RefusedClaim(1, 0, 0, 1, (ClaimVerdict)0)),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_hit_message_out_of_range_is_refused_when_encoded(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    [Fact]
    public void A_decoded_claim_whose_hit_precedes_its_start_is_out_of_range()
    {
        Assert.True(MessageCodec.TryEncode(Claim(start: 10, own: 12), out var packet, out _));
        // The own tick's low byte sits after the kind, the start tick, the hit index and the attack id's length and byte.
        packet[1 + 8 + 1 + 2 + 1] = 9;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_decoded_claim_with_an_undefined_posture_or_event_with_an_undefined_outcome_is_out_of_range()
    {
        Assert.True(MessageCodec.TryEncode(Claim(), out var claim, out _));
        claim[^1] = 99;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(claim).Refusal);

        Assert.True(MessageCodec.TryEncode(Events(HitSamples.Event()), out var events, out _));
        // The outcome is the fourth byte from the end: outcome, kind, hit-stop, flags.
        events[^4] = 99;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(events).Refusal);
    }

    [Fact]
    public void The_new_kinds_take_ids_from_the_reserved_range_and_share_the_hit_channel_reliably()
    {
        var kinds = new[] { MessageKind.HitClaim, MessageKind.ActivationClosed, MessageKind.HitEvents, MessageKind.ClaimsRefused };
        foreach (var kind in kinds)
        {
            Assert.InRange((byte)kind, 130, 139);
            var type = MessageCatalog.Protocol.Find((byte)kind)!;
            Assert.Equal(PacketDelivery.Reliable, type.Delivery);
            Assert.Equal(HitWire.Channel, type.Channel);
        }
        Assert.Equal(MessageDirection.ClientToServer, MessageCatalog.Protocol.Find((byte)MessageKind.HitClaim)!.Direction);
        Assert.Equal(MessageDirection.ClientToServer, MessageCatalog.Protocol.Find((byte)MessageKind.ActivationClosed)!.Direction);
        Assert.Equal(MessageDirection.ServerToClient, MessageCatalog.Protocol.Find((byte)MessageKind.HitEvents)!.Direction);
        Assert.Equal(MessageDirection.ServerToClient, MessageCatalog.Protocol.Find((byte)MessageKind.ClaimsRefused)!.Direction);
    }
}
