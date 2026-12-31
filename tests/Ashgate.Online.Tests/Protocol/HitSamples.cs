using Ashgate.Combat.Damage;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Hit messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class HitSamples
{
    public static ClaimTarget Target(int enemyId, int room = 0) => new(room, enemyId, TargetPosture.Upright);

    public static HitEventEntry Event(long attacker = 3, int enemyId = 1, string attackId = "warrior.l1") =>
        new(attacker, 990, 0, 0, enemyId, attackId, 995, 24, HitOutcome.Hit, AttackKind.Basic, 6, HitEventFlags.StopsAttacker);

    public static IMessage[] Ordinary =>
    [
        new HitClaimMessage(990, 0, "warrior.l1", 996, 990, new ValueList<ClaimTarget>([Target(1)])),
        new HitClaimMessage(0, HitWire.MaxHits - 1, "warrior.shield_charge.h2", 0, 0,
            new ValueList<ClaimTarget>([Target(1, 3), new ClaimTarget(3, 2, TargetPosture.Downed)])),
        new ActivationClosedMessage(990, 0, 1010),
        new ActivationClosedMessage(0, 5, 0),
        new HitEventsMessage(1000, new ValueList<HitEventEntry>([Event(), Event(4, 2) with { Outcome = HitOutcome.Invulnerable, Damage = 0, Flags = HitEventFlags.None }])),
        new HitEventsMessage(0, new ValueList<HitEventEntry>([Event() with { AttackKind = AttackKind.Slam, Flags = HitEventFlags.SuperArmored | HitEventFlags.TargetHadNoHp }])),
        new ClaimsRefusedMessage(new ValueList<RefusedClaim>([new RefusedClaim(990, 0, 0, 1, ClaimVerdict.OutOfReach)])),
        new ClaimsRefusedMessage(new ValueList<RefusedClaim>([new RefusedClaim(0, 1, 2, 3, ClaimVerdict.UnknownActivation), new RefusedClaim(5, 0, 0, 9, ClaimVerdict.PassedOver)])),
    ];

    private static readonly string LongestId = new('a', ItemWire.MaxIdBytes);

    public static IMessage[] Largest =>
    [
        new HitClaimMessage(long.MaxValue, HitWire.MaxHits - 1, LongestId, long.MaxValue, long.MaxValue,
            new ValueList<ClaimTarget>(Enumerable.Range(1, HitClaimMessage.MaxTargets).Select(i => Target(i, RoomWire.MaxRoom)))),
        new ActivationClosedMessage(long.MaxValue, HitWire.MaxHits - 1, long.MaxValue),
        new HitEventsMessage(long.MaxValue, new ValueList<HitEventEntry>(Enumerable.Range(1, HitEventsMessage.MaxEvents).Select(i =>
            new HitEventEntry(long.MaxValue, long.MaxValue, HitWire.MaxHits - 1, RoomWire.MaxRoom, RoomWire.MaxEnemyId, LongestId, long.MaxValue, int.MaxValue,
                HitOutcome.GuardBroken, AttackKind.DownAttack, HitReaction.MaxHitStopTicks, HitEventFlags.StopsAttacker | HitEventFlags.SuperArmored)))),
        new ClaimsRefusedMessage(new ValueList<RefusedClaim>(Enumerable.Range(1, ClaimsRefusedMessage.MaxClaims).Select(i =>
            new RefusedClaim(long.MaxValue, HitWire.MaxHits - 1, RoomWire.MaxRoom, RoomWire.MaxEnemyId, ClaimVerdict.TooMany)))),
    ];
}
