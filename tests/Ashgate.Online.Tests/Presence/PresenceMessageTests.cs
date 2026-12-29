using System.Buffers.Binary;
using Ashgate.Combat.Input;
using Ashgate.Online.Protocol;
using Ashgate.Online.Tests.Protocol;

namespace Ashgate.Online.Tests.Presence;

/// <summary>The presence kinds refuse what they can't carry, both when written and when read from an untrusted packet.</summary>
public class PresenceMessageTests
{
    private static byte[] Encode(IMessage m) => MessageCodec.TryEncode(m, out var p, out var r) ? p : throw new InvalidOperationException($"{r}");

    private static RefusalReason? EncodeRefusal(IMessage m) => MessageCodec.TryEncode(m, out _, out var r) ? null : r;

    private static PoseReportMessage Report(PresencePose pose) => new(5, pose, PresenceSamples.Input(3));

    // Byte offsets in a pose report: kind 1, sequence 4, then the pose's x, y, z, yaw, state and flags.
    private const int PoseAt = 1 + 4;

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(PresencePose.MaxCoordinate * 2)]
    public void A_coordinate_that_is_not_finite_or_too_far_is_out_of_range(float x)
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(Report(PresenceSamples.Walking with { X = x })));
        var packet = Encode(Report(PresenceSamples.Walking));
        BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(PoseAt), x);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void An_undefined_state_or_an_unknown_flag_is_out_of_range()
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(Report(PresenceSamples.Walking with { State = 0 })));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(Report(PresenceSamples.Walking with { Flags = (PoseFlags)2 })));
        var packet = Encode(Report(PresenceSamples.Walking));
        packet[PoseAt + 16] = 99;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
        packet = Encode(Report(PresenceSamples.Walking));
        packet[PoseAt + 17] = 0x80;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_report_numbered_0_is_out_of_range()
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PoseReportMessage(0, PresenceSamples.Walking, PresenceSamples.Input(1))));
        var packet = Encode(Report(PresenceSamples.Walking));
        packet.AsSpan(1, 4).Clear();
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_move_longer_than_1_a_press_of_no_kind_or_a_slot_past_9_is_out_of_range()
    {
        var input = PresenceSamples.Input(1);
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PoseReportMessage(1, PresenceSamples.Walking, input with { MoveX = 1f, MoveY = 1f })));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PoseReportMessage(1, PresenceSamples.Walking,
            PresenceSamples.Input(1, new ReportedPress((CommandKind)40, Direction.None, 0)))));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PoseReportMessage(1, PresenceSamples.Walking,
            PresenceSamples.Input(1, new ReportedPress(CommandKind.Skill, Direction.None, 10)))));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PoseReportMessage(1, PresenceSamples.Walking, input with { Tick = -1 })));

        var packet = Encode(new PoseReportMessage(1, PresenceSamples.Walking, PresenceSamples.Input(1, new ReportedPress(CommandKind.Jump, Direction.None, 0))));
        packet[^2] = 9; // the press's direction
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void More_presses_than_the_cap_are_out_of_range_when_read()
    {
        var packet = Encode(new PoseReportMessage(1, PresenceSamples.Walking, PresenceSamples.Input(1)));
        packet[^1] = ReportedInput.MaxPresses + 1; // the press count, with no presses after it
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void The_reported_input_is_the_frame_again()
    {
        var frame = new InputFrame(42, new System.Numerics.Vector2(0f, 1f), Direction.Forward, HeldButtons.Dodge,
            [new InputCommand(42, CommandKind.Dodge, Direction.Forward, 0, 0.25f)], 0.25f, RawInput.SkillBit(3));
        var back = ReportedInput.From(frame).ToFrame();
        Assert.Equal(frame.Tick, back.Tick);
        Assert.Equal(frame.Move, back.Move);
        Assert.Equal(frame.Direction, back.Direction);
        Assert.Equal(frame.Held, back.Held);
        Assert.Equal(frame.HeldSkillSlots, back.HeldSkillSlots);
        Assert.Equal(frame.CameraYaw, back.CameraYaw);
        Assert.Equal(frame.Presses, back.Presses);
    }

    [Fact]
    public void A_snapshot_naming_a_player_twice_or_a_player_below_1_is_out_of_range()
    {
        var twice = new TownSnapshotMessage(1, new ValueList<SnapshotEntry>([new SnapshotEntry(3, PresenceSamples.Walking), new SnapshotEntry(3, PresenceSamples.Sprinting)]));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(twice));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new TownSnapshotMessage(1, new ValueList<SnapshotEntry>([new SnapshotEntry(0, PresenceSamples.Walking)]))));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new TownSnapshotMessage(-1, ValueList<SnapshotEntry>.Empty)));

        var packet = Encode(new TownSnapshotMessage(1, new ValueList<SnapshotEntry>([new SnapshotEntry(3, PresenceSamples.Walking), new SnapshotEntry(4, PresenceSamples.Sprinting)])));
        // The second entry's id (after kind, tick, count and the first entry) set to the first's.
        BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(1 + 8 + 1 + SnapshotEntry.Bytes), 3);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_snapshot_of_more_players_than_its_cap_is_refused()
    {
        var many = new TownSnapshotMessage(1, new ValueList<SnapshotEntry>(Enumerable.Range(1, TownSnapshotMessage.MaxPlayers + 1).Select(i => new SnapshotEntry(i, PresenceSamples.Walking))));
        Assert.NotNull(EncodeRefusal(many));
        var packet = Encode(new TownSnapshotMessage(1, ValueList<SnapshotEntry>.Empty));
        packet[^1] = TownSnapshotMessage.MaxPlayers + 1;
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(packet).Refusal);
    }

    [Fact]
    public void A_shown_player_needs_an_id_and_a_name()
    {
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PlayerShownMessage(0, "Bram")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PlayerShownMessage(2, "")));
        Assert.Equal(RefusalReason.OutOfRange, EncodeRefusal(new PlayerHiddenMessage(0)));
    }

    [Fact]
    public void Only_the_client_sends_reports_and_only_the_server_the_rest()
    {
        Assert.Equal(MessageDirection.ClientToServer, MessageCatalog.Protocol.Find((byte)MessageKind.PoseReport)!.Direction);
        foreach (var kind in new[] { MessageKind.TownSnapshot, MessageKind.PlayerShown, MessageKind.PlayerHidden })
            Assert.Equal(MessageDirection.ServerToClient, MessageCatalog.Protocol.Find((byte)kind)!.Direction);
    }

    [Fact]
    public void A_full_snapshot_fits_one_unfragmented_packet()
    {
        // ENet's default MTU is 1400 bytes, its headers a few dozen.
        Assert.True(TownSnapshotMessage.MaxBytes <= 1200, $"{TownSnapshotMessage.MaxBytes}");
    }

    [Fact]
    public void A_frame_counts_as_input_for_a_move_a_held_button_or_key_or_a_press_and_not_for_the_camera_alone()
    {
        var still = new ReportedInput(4, 0, 0, 1.5f, HeldButtons.None, 0, ValueList<ReportedPress>.Empty);

        Assert.False(still.Active);
        Assert.True((still with { MoveY = 0.5f }).Active);
        Assert.True((still with { MoveX = -1 }).Active);
        Assert.True((still with { Held = HeldButtons.AttackLeft }).Active);
        Assert.True((still with { HeldSkillSlots = 1 << 3 }).Active);
        Assert.True((still with { Presses = new ValueList<ReportedPress>([new ReportedPress(CommandKind.Jump, Direction.None, 0)]) }).Active);
    }
}
