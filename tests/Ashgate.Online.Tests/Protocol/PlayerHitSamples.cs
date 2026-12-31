using Ashgate.Combat.Damage;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Enemy-hit-on-player and life messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class PlayerHitSamples
{
    public static readonly ReactionState Flinch = new(ReactionKind.Flinch, 995, 6, 0.6f, -0.8f, 1.5f, 12, 30);

    public static readonly ReactionState Longest = new(ReactionKind.Knockdown, long.MaxValue, HitReaction.MaxHitStopTicks, 1f, 0f,
        HitReaction.MaxKnockbackDistance, HitReaction.MaxKnockbackTicks, ReactionState.MaxTicks);

    public static PlayerHitEntry Hit(long player = 3, ReactionState? reaction = null) =>
        new(player, 0, 1, "skeleton.slash", 990, 995, 18, HitOutcome.Hit, AttackKind.Basic, 6, PlayerHitFlags.None, 82, reaction);

    private static readonly string LongestId = new('a', ItemWire.MaxIdBytes);

    public static IMessage[] Ordinary =>
    [
        new PlayerHitsMessage(1000, new ValueList<PlayerHitEntry>([Hit(reaction: Flinch), Hit(4) with { Outcome = HitOutcome.Invulnerable, Damage = 0 }])),
        new PlayerHitsMessage(0, new ValueList<PlayerHitEntry>([Hit() with { Flags = PlayerHitFlags.SuperArmored | PlayerHitFlags.Fatal, HpLeft = 0 }])),
        new PlayerVitalsMessage(new ValueList<PlayerVitals>([new PlayerVitals(3, 82, 100, StartLife.Living, 2), new PlayerVitals(4, 0, 100, StartLife.Dead, 0)])),
        new PlayerVitalsMessage(new ValueList<PlayerVitals>([new PlayerVitals(5, 0, 120, StartLife.Out, null)])),
        new ReviveRequestMessage(0),
        new ReviveRequestMessage(4321),
        new ReviveRefusedMessage(ReviveRefusal.NotDead),
        new ReviveRefusedMessage(ReviveRefusal.NotInRun),
        new ForcedStateMessage(7, 1000, 995, PresenceSamples.Walking, Flinch),
    ];

    public static IMessage[] Largest =>
    [
        new PlayerHitsMessage(long.MaxValue, new ValueList<PlayerHitEntry>(Enumerable.Range(1, PlayerHitsMessage.MaxHits).Select(i =>
            new PlayerHitEntry(long.MaxValue, RoomWire.MaxRoom, RoomWire.MaxEnemyId, LongestId, long.MaxValue, long.MaxValue, int.MaxValue,
                HitOutcome.GuardBroken, AttackKind.DownAttack, HitReaction.MaxHitStopTicks, PlayerHitFlags.SuperArmored | PlayerHitFlags.Fatal, int.MaxValue, Longest)))),
        new PlayerVitalsMessage(new ValueList<PlayerVitals>(Enumerable.Range(1, PlayerVitalsMessage.MaxPlayers).Select(i =>
            new PlayerVitals(long.MaxValue - i, int.MaxValue, int.MaxValue, StartLife.Living, StartPoseMessage.MaxRevives)))),
        new ReviveRequestMessage(long.MaxValue),
        new ReviveRefusedMessage(ReviveRefusal.RunOver),
    ];
}
