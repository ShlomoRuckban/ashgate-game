using Ashgate.Combat.Damage;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class PlayerHitMessageTests
{
    private static PlayerHitsMessage Hits(PlayerHitEntry entry) => new(5, new ValueList<PlayerHitEntry>([entry]));

    private static PlayerVitalsMessage Vitals(params PlayerVitals[] players) => new(new ValueList<PlayerVitals>(players));

    private static PlayerHitEntry WithReaction(ReactionState reaction) => PlayerHitSamples.Hit(reaction: reaction);

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new PlayerHitsMessage(-1, new ValueList<PlayerHitEntry>([PlayerHitSamples.Hit()])),
        new PlayerHitsMessage(5, ValueList<PlayerHitEntry>.Empty),
        new PlayerHitsMessage(5, new ValueList<PlayerHitEntry>(Enumerable.Range(0, PlayerHitsMessage.MaxHits + 1).Select(_ => PlayerHitSamples.Hit()))),
        Hits(PlayerHitSamples.Hit(player: 0)),
        Hits(PlayerHitSamples.Hit() with { EnemyId = 0 }),
        Hits(PlayerHitSamples.Hit() with { AttackId = "" }),
        Hits(PlayerHitSamples.Hit() with { ImpactTick = -1 }),
        Hits(PlayerHitSamples.Hit() with { OwnTick = -1 }),
        Hits(PlayerHitSamples.Hit() with { Damage = -1 }),
        Hits(PlayerHitSamples.Hit() with { HpLeft = -1 }),
        Hits(PlayerHitSamples.Hit() with { Outcome = (HitOutcome)99 }),
        Hits(PlayerHitSamples.Hit() with { AttackKind = (AttackKind)99 }),
        Hits(PlayerHitSamples.Hit() with { HitStopTicks = HitReaction.MaxHitStopTicks + 1 }),
        Hits(PlayerHitSamples.Hit() with { Flags = (PlayerHitFlags)4 }),
        Hits(WithReaction(PlayerHitSamples.Flinch with { Kind = (ReactionKind)0 })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { FromTick = -1 })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { PushX = 1f, PushZ = 1f })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { PushX = float.NaN })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { Distance = HitReaction.MaxKnockbackDistance + 1 })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { KnockbackTicks = HitReaction.MaxKnockbackTicks + 1 })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { Ticks = 0 })),
        Hits(WithReaction(PlayerHitSamples.Flinch with { Ticks = ReactionState.MaxTicks + 1 })),
        new ForcedStateMessage(1, 10, 5, PresenceSamples.Walking, PlayerHitSamples.Flinch with { HitStopTicks = -1 }),
        new PlayerVitalsMessage(ValueList<PlayerVitals>.Empty),
        new PlayerVitalsMessage(new ValueList<PlayerVitals>(Enumerable.Range(1, PlayerVitalsMessage.MaxPlayers + 1).Select(i => new PlayerVitals(i, 1, 1, StartLife.Living, null)))),
        Vitals(new PlayerVitals(3, 1, 1, StartLife.Living, null), new PlayerVitals(3, 1, 1, StartLife.Living, null)),
        Vitals(new PlayerVitals(0, 1, 1, StartLife.Living, null)),
        Vitals(new PlayerVitals(3, 1, 0, StartLife.Living, null)),
        Vitals(new PlayerVitals(3, 2, 1, StartLife.Living, null)),
        Vitals(new PlayerVitals(3, 0, 1, StartLife.Living, null)),
        Vitals(new PlayerVitals(3, 1, 1, StartLife.Dead, 0)),
        Vitals(new PlayerVitals(3, 0, 1, StartLife.Out, 1)),
        Vitals(new PlayerVitals(3, 0, 1, (StartLife)9, null)),
        new ReviveRequestMessage(-1),
        new ReviveRefusedMessage((ReviveRefusal)0),
        new ReviveRefusedMessage((ReviveRefusal)99),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_player_hit_message_out_of_range_is_refused_when_encoded(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    [Fact]
    public void A_decoded_vitals_entry_whose_life_disagrees_with_its_hp_is_out_of_range()
    {
        var packet = Encode(Vitals(new PlayerVitals(3, 5, 10, StartLife.Living, 1)));
        const int lifeAt = 1 + 1 + 8 + 4 + 4;
        Assert.Equal((byte)StartLife.Living, packet[lifeAt]);
        packet[lifeAt] = (byte)StartLife.Dead;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_forced_state_whose_reaction_marker_is_neither_0_nor_1_is_out_of_range()
    {
        var packet = Encode(new ForcedStateMessage(1, 10, 5, PresenceSamples.Walking));
        Assert.Equal(0, packet[^1]);
        Assert.True(MessageCodec.Decode(packet).Ok);
        packet[^1] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_reaction_round_trips_and_spreads_its_knockback_over_the_ticks_after_its_hit_stop()
    {
        var message = new ForcedStateMessage(1, 1000, 995, PresenceSamples.Walking, PlayerHitSamples.Flinch);
        var decoded = Assert.IsType<ForcedStateMessage>(MessageCodec.Decode(Encode(message)).Message);
        Assert.Equal(PlayerHitSamples.Flinch, decoded.Reaction);

        var r = PlayerHitSamples.Flinch;
        Assert.Equal(0f, r.DistanceAt(r.FromTick + r.HitStopTicks - 1));
        Assert.Equal(r.Distance / r.KnockbackTicks, r.DistanceAt(r.FromTick + r.HitStopTicks), 4);
        Assert.Equal(r.Distance, r.DistanceAt(r.FromTick + r.HitStopTicks + r.KnockbackTicks - 1), 4);
        Assert.Equal(r.Distance, r.DistanceAt(r.EndTick + 100), 4);
    }
}
