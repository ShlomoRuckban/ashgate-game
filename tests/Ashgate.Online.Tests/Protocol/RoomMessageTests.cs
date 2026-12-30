using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

public class RoomMessageTests
{
    private static readonly float Far = PresencePose.MaxCoordinate * 2;

    private static ValueList<T> List<T>(params T[] items) => new(items);

    public static TheoryData<IMessage> OutOfRange() =>
    [
        new RoomStateMessage(-1, 0, RoomPhase.Open, 0, true, false),
        new RoomStateMessage(0, -1, RoomPhase.Open, 0, true, false),
        new RoomStateMessage(0, RoomWire.MaxRoom + 1, RoomPhase.Open, 0, true, false),
        new RoomStateMessage(0, 0, (RoomPhase)9, 0, true, false),
        new RoomStateMessage(0, 0, RoomPhase.Sealed, -1, true, false),
        new RoomStateMessage(0, 0, RoomPhase.Sealed, 256, true, false),
        new EnemySpawnedMessage(0, 0, 0, "grunt", 0, 0, 0, 0),
        new EnemySpawnedMessage(0, 0, RoomWire.MaxEnemyId + 1, "grunt", 0, 0, 0, 0),
        new EnemySpawnedMessage(0, 0, 1, "", 0, 0, 0, 0),
        new EnemySpawnedMessage(0, 0, 1, new string('k', RoomWire.MaxIdBytes + 1), 0, 0, 0, 0),
        new EnemySpawnedMessage(0, 0, 1, "grunt", Far, 0, 0, 0),
        new EnemySpawnedMessage(0, 0, 1, "grunt", 0, 0, 0, PresencePose.MaxYaw * 2),
        new EnemySnapshotMessage(-1, 0, List(RoomSamples.Grunt)),
        new EnemySnapshotMessage(0, 0, new ValueList<EnemyEntry>(Enumerable.Range(1, EnemySnapshotMessage.MaxEnemies + 1).Select(i => RoomSamples.Grunt with { EnemyId = i }))),
        new EnemySnapshotMessage(0, 0, List(RoomSamples.Grunt, RoomSamples.Grunt)),
        new EnemySnapshotMessage(0, 0, List(RoomSamples.Grunt with { EnemyId = 0 })),
        new EnemySnapshotMessage(0, 0, List(RoomSamples.Grunt with { Z = -Far })),
        new EnemySnapshotMessage(0, 0, List(RoomSamples.Grunt with { State = (TargetState)99 })),
        new EnemySnapshotMessage(0, 0, List(RoomSamples.Grunt with { Phase = (BrainPhase)99 })),
        new EnemySnapshotMessage(0, 0, List(RoomSamples.Grunt with { Hp = -1 })),
        new TelegraphStartedMessage(0, 0, 0, 1, "slam", List(RoomSamples.Slam)),
        new TelegraphStartedMessage(1, 0, 0, 1, "slam", ValueList<TelegraphPlacement>.Empty),
        new TelegraphStartedMessage(1, 0, 0, 1, "", List(RoomSamples.Slam)),
        new TelegraphStartedMessage(1, 0, 0, 1, "slam", List(RoomSamples.Slam, RoomSamples.Slam)),
        new TelegraphStartedMessage(1, 0, 0, 1, "slam", new ValueList<TelegraphPlacement>(
            Enumerable.Range(0, TelegraphStartedMessage.MaxZones + 1).Select(i => RoomSamples.Slam with { ZoneIndex = i }))),
        new TelegraphStartedMessage(1, 0, 0, 1, "slam", List(RoomSamples.Slam with { ZoneIndex = 256 })),
        new TelegraphStartedMessage(1, 0, 0, 1, "slam", List(RoomSamples.Slam with { FloorY = Far })),
        new TelegraphEndedMessage(0, 0, false),
        new TelegraphEndedMessage(1, -1, false),
        new EnemyProjectileMessage(0, 0, 0, 1, "bolt", 0, 0, 0, 0),
        new EnemyProjectileMessage(1, 0, 0, 0, "bolt", 0, 0, 0, 0),
        new EnemyProjectileMessage(1, 0, 0, 1, "bolt", 0, Far, 0, 0),
        new EnemyDiedMessage(0, 0, 0),
        new EnemyDiedMessage(-1, 0, 1),
        new EnemyDiedMessage(0, RoomWire.MaxRoom + 1, 1),
    ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void A_room_or_enemy_message_out_of_range_is_refused(IMessage message)
    {
        Assert.False(MessageCodec.TryEncode(message, out _, out var refusal));
        Assert.Equal(RefusalReason.OutOfRange, refusal);
    }

    private static byte[] Encode(IMessage m)
    {
        Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal), $"encode refused: {refusal}");
        return packet;
    }

    [Theory]
    [InlineData(10, 9)] // the phase byte, past the last phase
    [InlineData(12, 4)] // the gate bits, past the two defined
    public void A_decoded_room_state_with_a_bad_byte_is_out_of_range(int offset, byte value)
    {
        var packet = Encode(new RoomStateMessage(5, 1, RoomPhase.Sealed, 1, false, false));
        packet[offset] = value;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_decoded_room_index_of_255_or_enemy_id_0_is_out_of_range()
    {
        var died = Encode(new EnemyDiedMessage(5, 1, 1));
        died[9] = 255;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(died).Refusal);
        died = Encode(new EnemyDiedMessage(5, 1, 1));
        died[10] = 0;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(died).Refusal);
    }

    [Fact]
    public void A_decoded_snapshot_naming_one_enemy_twice_is_out_of_range()
    {
        var packet = Encode(new EnemySnapshotMessage(5, 1, List(RoomSamples.Grunt, RoomSamples.Grunt with { EnemyId = 2 })));
        // The second entry's id (two bytes) after the header and the first entry.
        packet[1 + 8 + 1 + 1 + EnemyEntry.Bytes] = 1;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_decoded_snapshot_with_a_negative_hp_is_out_of_range_and_the_largest_hp_reads_back()
    {
        var packet = Encode(new EnemySnapshotMessage(5, 1, List(RoomSamples.Grunt)));
        // The entry's HP is its last 4 bytes, little-endian: set the sign bit.
        packet[^1] = 0x80;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
        var largest = new EnemySnapshotMessage(5, 1, List(RoomSamples.Grunt with { Hp = int.MaxValue }));
        Assert.Equal(largest, MessageCodec.Decode(Encode(largest)).Message);
    }

    [Fact]
    public void A_decoded_telegraph_end_with_a_cancel_byte_other_than_0_or_1_is_out_of_range()
    {
        var packet = Encode(new TelegraphEndedMessage(1, 5, true));
        packet[^1] = 2;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_new_kinds_take_ids_from_the_reserved_range_and_only_snapshots_are_unreliable()
    {
        MessageKind[] kinds =
        [
            MessageKind.RoomState, MessageKind.EnemySpawned, MessageKind.EnemySnapshot, MessageKind.TelegraphStarted,
            MessageKind.TelegraphEnded, MessageKind.EnemyProjectile, MessageKind.EnemyDied,
        ];
        foreach (var kind in kinds)
        {
            Assert.InRange((byte)kind, 110, 129);
            var type = MessageCatalog.Protocol.Find((byte)kind)!;
            Assert.Equal(MessageDirection.ServerToClient, type.Direction);
            Assert.Equal(kind == MessageKind.EnemySnapshot ? PacketDelivery.UnreliableOrdered : PacketDelivery.Reliable, type.Delivery);
            Assert.Equal(kind == MessageKind.EnemySnapshot ? RoomWire.SnapshotChannel : 0, type.Channel);
        }
    }
}
