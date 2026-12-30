using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Room and enemy messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class RoomSamples
{
    public static readonly EnemyEntry Grunt = new(1, 2.5f, 0f, 14f, -1.2f, TargetState.Standing, BrainPhase.Chase, 100);

    public static readonly TelegraphPlacement Slam = new(0, 1f, 12f, 0.5f, 0f);

    private static readonly string LongId = new('k', RoomWire.MaxIdBytes);

    public static IMessage[] Ordinary =>
    [
        new RoomStateMessage(0, 0, RoomPhase.Open, 0, true, false),
        new RoomStateMessage(900, 3, RoomPhase.Sealed, 2, false, false),
        new RoomStateMessage(1200, 3, RoomPhase.Cleared, 3, true, true),
        new EnemySpawnedMessage(901, 3, 1, "grunt", 2.5f, 0f, 14f, 3.1f),
        new EnemySnapshotMessage(0, 0, ValueList<EnemyEntry>.Empty),
        new EnemySnapshotMessage(960, 3, new ValueList<EnemyEntry>([Grunt, new EnemyEntry(2, -4f, 0.5f, 18f, 0f, TargetState.Airborne, BrainPhase.Interrupted, 0)])),
        new TelegraphStartedMessage(1, 970, 3, 2, "slam", new ValueList<TelegraphPlacement>([Slam])),
        new TelegraphStartedMessage(7, 980, 4, 9, "sweep", new ValueList<TelegraphPlacement>([Slam, new TelegraphPlacement(2, -3f, 20f, -0.4f, 1.5f)])),
        new TelegraphEndedMessage(1, 1000, false),
        new TelegraphEndedMessage(uint.MaxValue, 1001, true),
        new EnemyProjectileMessage(1, 990, 3, 4, "bolt", 0f, 1.2f, 16f, 1.57f),
        new EnemyDiedMessage(1100, 3, 2),
    ];

    public static IMessage[] Largest =>
    [
        new RoomStateMessage(long.MaxValue, RoomWire.MaxRoom, RoomPhase.Cleared, byte.MaxValue, true, true),
        new EnemySpawnedMessage(long.MaxValue, RoomWire.MaxRoom, RoomWire.MaxEnemyId, LongId, 1f, 2f, 3f, 4f),
        new EnemySnapshotMessage(long.MaxValue, RoomWire.MaxRoom, new ValueList<EnemyEntry>(
            Enumerable.Range(1, EnemySnapshotMessage.MaxEnemies).Select(i => Grunt with { EnemyId = i }))),
        new TelegraphStartedMessage(uint.MaxValue, long.MaxValue, RoomWire.MaxRoom, RoomWire.MaxEnemyId, LongId, new ValueList<TelegraphPlacement>(
            Enumerable.Range(0, TelegraphStartedMessage.MaxZones).Select(i => Slam with { ZoneIndex = i }))),
        new TelegraphEndedMessage(uint.MaxValue, long.MaxValue, true),
        new EnemyProjectileMessage(uint.MaxValue, long.MaxValue, RoomWire.MaxRoom, RoomWire.MaxEnemyId, LongId, 1f, 2f, 3f, 4f),
        new EnemyDiedMessage(long.MaxValue, RoomWire.MaxRoom, RoomWire.MaxEnemyId),
    ];
}
