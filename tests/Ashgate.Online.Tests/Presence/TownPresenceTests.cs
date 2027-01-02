using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Tests.Protocol;

namespace Ashgate.Online.Tests.Presence;

public class PresenceRulesTests
{
    private static readonly PresenceTuning Tuning = new();

    private static PresencePose At(float x, float y = 0, float z = 0, PoseState state = PoseState.Moving) => new(x, y, z, 0, state, PoseFlags.None);

    [Theory]
    [InlineData(MotorState.Grounded, 0f, PoseState.Idle)]
    [InlineData(MotorState.Grounded, 6f, PoseState.Moving)]
    [InlineData(MotorState.Airborne, 0f, PoseState.Airborne)]
    [InlineData(MotorState.Landing, 3f, PoseState.Landing)]
    [InlineData(MotorState.Dodging, 20f, PoseState.Dodging)]
    [InlineData(MotorState.Attacking, 0f, PoseState.Other)]
    [InlineData(MotorState.Guarding, 0f, PoseState.Other)]
    public void A_motor_state_shows_as_its_pose_state(MotorState motor, float speed, PoseState expected) =>
        Assert.Equal(expected, PresenceRules.StateOf(motor, speed));

    [Fact]
    public void The_default_caps_cover_the_fastest_moves_the_shipped_motor_makes()
    {
        var move = new MovementTuning();
        var dodge = new DodgeTuning();
        Assert.True(Tuning.GroundSpeedCap >= move.SprintSpeed && Tuning.GroundSpeedCap >= move.RunSpeed);
        // A plain air move carries at most the sprint; a dodge off a ledge carries the dodge's speed, held to the dodge cap
        // (TownPresenceTests.A_motor_dodging_off_a_ledge_reports_through_the_fall_and_the_landing_with_no_clamp).
        Assert.True(Tuning.AirSpeedCap >= move.SprintSpeed);
        Assert.True(Tuning.DodgeSpeedCap >= dodge.Distance / dodge.InvulnerableTicks * PresenceRules.TicksPerSecond);
        Assert.True(Tuning.VerticalSpeedCap >= move.MaxFallSpeed && Tuning.VerticalSpeedCap >= MoveMath.JumpSpeed(move.Gravity, move.JumpHeight));
    }

    [Fact]
    public void A_sprint_tick_at_the_cap_passes_and_a_teleport_is_cut_back_along_its_direction()
    {
        var step = Tuning.GroundSpeedCap / PresenceRules.TicksPerSecond;
        Assert.False(PresenceRules.Check(At(0), At(step), 1, Tuning, Tuning.SlackDistance).Clamped);

        var cut = PresenceRules.Check(At(0), new PresencePose(30, 0, 40, 1.5f, PoseState.Moving, PoseFlags.Holstered), 1, Tuning, Tuning.SlackDistance);
        Assert.True(cut.Clamped);
        var allowed = Tuning.GroundSpeedCap * Tuning.SpeedSlack / PresenceRules.TicksPerSecond + Tuning.SlackDistance;
        Assert.Equal(allowed, MathF.Sqrt(cut.Pose.X * cut.Pose.X + cut.Pose.Z * cut.Pose.Z), 4);
        Assert.Equal(0.6f, cut.Pose.X / allowed, 3);
        Assert.Equal(1.5f, cut.Pose.Yaw);
        Assert.Equal(PoseFlags.Holstered, cut.Pose.Flags);
        Assert.Equal(50f * PresenceRules.TicksPerSecond, cut.Speed, 1);
    }

    [Fact]
    public void A_dodge_is_held_to_the_dodge_cap_and_the_tick_it_ends_to_the_larger_cap()
    {
        var dodgeStep = Tuning.DodgeSpeedCap / PresenceRules.TicksPerSecond;
        Assert.False(PresenceRules.Check(At(0, state: PoseState.Dodging), At(dodgeStep, state: PoseState.Dodging), 1, Tuning, Tuning.SlackDistance).Clamped);
        Assert.True(PresenceRules.Check(At(0, state: PoseState.Moving), At(dodgeStep * 1.5f, state: PoseState.Moving), 1, Tuning, Tuning.SlackDistance).Clamped);
        Assert.False(PresenceRules.Check(At(0, state: PoseState.Dodging), At(dodgeStep, state: PoseState.Idle), 1, Tuning, Tuning.SlackDistance).Clamped);
    }

    [Fact]
    public void Height_is_held_to_the_vertical_cap_on_its_own()
    {
        var fall = Tuning.VerticalSpeedCap / PresenceRules.TicksPerSecond;
        Assert.False(PresenceRules.Check(At(0, 5), At(0, 5 - fall, state: PoseState.Airborne), 1, Tuning, Tuning.SlackDistance).Clamped);
        var cut = PresenceRules.Check(At(0, 0), At(0, 10, state: PoseState.Airborne), 1, Tuning, Tuning.SlackDistance);
        Assert.True(cut.Clamped && cut.Vertical);
        Assert.Equal(Tuning.VerticalSpeedCap * Tuning.SpeedSlack / PresenceRules.TicksPerSecond + Tuning.SlackDistance, cut.Pose.Y, 4);
    }

    [Fact]
    public void More_ticks_allow_more_distance()
    {
        var tenTicks = Tuning.GroundSpeedCap * 10 / PresenceRules.TicksPerSecond;
        Assert.False(PresenceRules.Check(At(0), At(tenTicks), 10, Tuning, Tuning.SlackDistance).Clamped);
        Assert.True(PresenceRules.Check(At(0), At(tenTicks), 5, Tuning, Tuning.SlackDistance).Clamped);
    }

    [Fact]
    public void Bad_tuning_values_fall_back_with_a_line_each()
    {
        var bad = new PresenceTuning { SnapshotIntervalTicks = 0, ViewRange = float.NaN, SpeedSlack = 0.5f, MaxShownPlayers = 1000, GroundSpeedCap = -1 };
        var fixedUp = bad.Sanitized(out var problems);
        var d = new PresenceTuning();
        Assert.Equal(d.SnapshotIntervalTicks, fixedUp.SnapshotIntervalTicks);
        Assert.Equal(d.ViewRange, fixedUp.ViewRange);
        Assert.Equal(d.SpeedSlack, fixedUp.SpeedSlack);
        Assert.Equal(d.MaxShownPlayers, fixedUp.MaxShownPlayers);
        Assert.Equal(d.GroundSpeedCap, fixedUp.GroundSpeedCap);
        Assert.Equal(5, problems.Count);
        d.Sanitized(out var none);
        Assert.Empty(none);
    }
}

public class TownPresenceTests
{
    private static readonly PresencePose Spawn = new(0, 0, 8, MathF.PI, PoseState.Idle, PoseFlags.None);
    private static readonly PresenceTuning Tuning = new();
    private readonly List<string> _lines = [];

    private TownPresence Town(PresenceTuning? tuning = null) => new(tuning ?? new PresenceTuning(), Spawn, _lines.Add);

    private static PoseReportMessage Report(uint seq, float x, float z, PoseState state = PoseState.Moving) =>
        new(seq, new PresencePose(x, 0, z, 0, state, PoseFlags.None), PresenceSamples.Input(seq));

    private static IEnumerable<IMessage> To(IEnumerable<PresenceSend> sends, int peer) => sends.Where(s => s.PeerId == peer).Select(s => s.Message);

    [Fact]
    public void A_joined_player_starts_at_the_spawn_and_its_walk_is_kept()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        Assert.Equal(Spawn, town.PoseOf(1));
        Assert.Equal(ReportOutcome.Taken, town.Report(1, Report(1, 0, 8.1f), 1));
        Assert.Equal(ReportOutcome.Taken, town.Report(1, Report(2, 0, 8.2f), 2));
        Assert.Equal(8.2f, town.PoseOf(1)!.Value.Z);
        Assert.Equal(2, town.InputOf(1)!.Tick);
        Assert.Equal(0, town.Clamps);
    }

    [Fact]
    public void A_join_given_a_start_begins_there_a_new_one_and_a_takeover_alike_and_reports_are_judged_from_it()
    {
        var start = new PresencePose(3, 0, 2, 1.2f, PoseState.Idle, PoseFlags.None);
        var town = Town();
        town.Join(1, 11, "Ann", 0, start);
        Assert.Equal(start, town.PoseOf(1));

        town.Report(1, Report(1, 3, 2.1f), 1);
        var other = start with { X = -4 };
        town.Join(1, 12, "Ann", 2, other);
        Assert.Equal(other, town.PoseOf(1));
        Assert.Equal(0u, town.LastSequenceOf(1));
        // A step from the new start is taken; the old one would be a jump of 7 m.
        Assert.Equal(ReportOutcome.Taken, town.Report(1, Report(1, -4, 2.1f), 3));
        town.Join(1, 13, "Ann", 4);
        Assert.Equal(Spawn, town.PoseOf(1));
    }

    [Fact]
    public void A_report_from_no_player_or_an_older_one_is_not_taken()
    {
        var town = Town();
        Assert.Equal(ReportOutcome.NotInTown, town.Report(5, Report(1, 0, 8), 1));
        town.Join(1, 11, "Ann", 0);
        town.Report(1, Report(3, 0, 8.1f), 1);
        Assert.Equal(ReportOutcome.Stale, town.Report(1, Report(3, 0, 8.3f), 2));
        Assert.Equal(ReportOutcome.Stale, town.Report(1, Report(2, 0, 8.3f), 2));
        Assert.Equal(8.1f, town.PoseOf(1)!.Value.Z);
        Assert.Equal(2, town.StaleReports);
    }

    [Fact]
    public void A_teleport_is_clamped_and_the_clamps_are_logged_once_per_interval_with_their_count()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Report(1, Report(1, 0, 8), 1);
        for (uint i = 2; i <= 31; i++) Assert.Equal(ReportOutcome.Clamped, town.Report(1, Report(i, 100, 8), 1 + i));
        Assert.Equal(30, town.Clamps);
        Assert.Equal(30, town.ClampsOf(1));
        Assert.Single(_lines);
        Assert.Contains(TownPresence.ClampLine, _lines[0]);
        Assert.True(town.PoseOf(1)!.Value.X < 10, $"{town.PoseOf(1)}");

        Assert.Equal(ReportOutcome.Clamped, town.Report(1, Report(40, 500, 8), 1 + 31 + 60));
        Assert.Equal(2, _lines.Count);
        Assert.Contains("clamped 30 reports since the last line, 31 in all", _lines[1]);
    }

    [Fact]
    public void Skipped_sequence_numbers_buy_no_more_distance_than_the_server_time_allows()
    {
        var t = new PresenceTuning();
        var town = Town(t);
        town.Join(1, 11, "Ann", 0);
        town.Report(1, Report(1, 0, 8), 10);
        // 30 numbers skipped, but only one server tick passed: the allowance is 1 + the jitter ticks.
        var far = t.GroundSpeedCap * t.MaxGapTicks / PresenceRules.TicksPerSecond;
        Assert.Equal(ReportOutcome.Clamped, town.Report(1, Report(31, far, 8), 11));
        // With the time passed too, it is taken.
        var town2 = Town(t);
        town2.Join(1, 11, "Ann", 0);
        town2.Report(1, Report(1, 0, 8), 10);
        Assert.Equal(ReportOutcome.Taken, town2.Report(1, Report(31, far, 8), 40));
    }

    [Fact]
    public void A_client_stepping_faster_than_the_server_gets_no_more_distance_than_the_servers_ticks()
    {
        var t = new PresenceTuning();
        var town = Town(t);
        town.Join(1, 11, "Ann", 0);
        town.Report(1, Report(1, 0, 8), 10);
        // Ten reports a server tick, each a legal one-tick step at the ground cap: 60 steps claimed in 6 server ticks.
        var step = t.GroundSpeedCap / PresenceRules.TicksPerSecond;
        uint seq = 1;
        for (var tick = 11; tick <= 16; tick++)
            for (var i = 0; i < 10; i++)
            {
                seq++;
                town.Report(1, Report(seq, step * (seq - 1), 8), tick);
            }
        var budget = 6 * t.BudgetRefillRate + t.ArrivalJitterTicks;
        var most = budget * t.GroundSpeedCap * t.SpeedSlack / PresenceRules.TicksPerSecond + t.SlackDistance * (1 + 6f / PresenceRules.TicksPerSecond) + 0.001f;
        Assert.True(town.PoseOf(1)!.Value.X <= most, $"{town.PoseOf(1)} past {most}");
        Assert.True(town.Clamps > 0);

        // At the server's pace the same steps are all taken.
        var paced = Town(t);
        paced.Join(1, 11, "Ann", 0);
        paced.Report(1, Report(1, 0, 8), 10);
        for (uint i = 2; i <= 61; i++) Assert.Equal(ReportOutcome.Taken, paced.Report(1, Report(i, step * (i - 1), 8), 9 + i));
    }

    [Fact]
    public void The_slack_distance_adds_little_however_many_reports_claim_it()
    {
        var t = new PresenceTuning();
        var town = Town(t);
        town.Join(1, 11, "Ann", 0);
        // Ten seconds one report a tick, each 0.30 m on: 18 m/s, over the 12 m/s ground cap times the 1.25 slack.
        for (uint i = 1; i <= 600; i++) town.Report(1, Report(i, 0.30f * i, 8), i);
        var x = town.PoseOf(1)!.Value.X;
        var most = t.GroundSpeedCap * t.SpeedSlack * t.BudgetRefillRate * 10;
        Assert.True(town.Clamps > 0);
        Assert.True(x <= most, $"{x} m, over {most} m");
    }

    [Fact]
    public void An_honest_sprint_recovers_from_a_server_stall_and_from_reports_arriving_a_tick_early()
    {
        var t = new PresenceTuning();
        var town = Town(t);
        town.Join(1, 11, "Ann", 0);
        var step = t.GroundSpeedCap / PresenceRules.TicksPerSecond;
        uint seq = 0;
        long tick = 10;
        void Send(long at) => town.Report(1, Report(++seq, step * seq, 8), at);
        // Ten seconds one report a tick.
        for (var i = 0; i < 600; i++) Send(++tick);
        Assert.Equal(0, town.Clamps);
        // A 300 ms server stall: 18 reports all handled on the tick after it.
        tick++;
        for (var i = 0; i < 18; i++) Send(tick);
        // Then one a tick again, every 60th arriving on the same tick as the one before (a client clock running fast).
        for (var i = 1; i <= 1200; i++)
        {
            if (i % 60 != 0) tick++;
            Send(tick);
        }
        Assert.Equal(0, town.Clamps);
    }

    [Fact]
    public void A_newer_join_starts_the_player_at_the_spawn_with_its_numbers_reset()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Join(2, 21, "Bram", 0);
        town.Report(1, Report(50, 0, 8.1f), 1);
        Assert.Single(To(town.Update(3), 11).OfType<PlayerShownMessage>());
        town.Join(1, 12, "Ann", 5);
        Assert.Equal(Spawn, town.PoseOf(1));
        Assert.Equal(ReportOutcome.Taken, town.Report(1, Report(1, 0, 8.05f), 6));
        // The new connection hasn't been shown anyone yet; the old one is sent nothing more.
        var sends = town.Update(6);
        Assert.Equal([new PlayerShownMessage(2, "Bram")], To(sends, 12).OfType<PlayerShownMessage>());
        Assert.Empty(To(sends, 11));
    }

    [Fact]
    public void Each_player_is_shown_the_others_then_sent_their_poses_and_told_when_one_leaves()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Join(2, 12, "Bram", 0);
        town.Report(1, Report(1, 0, 8), 1);
        town.Report(2, Report(1, 1, 8), 1);
        var first = town.Update(3);
        Assert.Equal([new PlayerShownMessage(2, "Bram")], To(first, 11).OfType<PlayerShownMessage>());
        var snapshot = To(first, 11).OfType<TownSnapshotMessage>().Single();
        Assert.Equal(3, snapshot.ServerTick);
        Assert.Equal(new SnapshotEntry(2, town.PoseOf(2)!.Value), Assert.Single(snapshot.Players));
        Assert.Equal([new PlayerShownMessage(1, "Ann")], To(first, 12).OfType<PlayerShownMessage>());
        // Shown and hidden come before the snapshot.
        Assert.IsType<PlayerShownMessage>(To(first, 11).First());

        Assert.Empty(town.Update(4));
        var second = town.Update(6);
        Assert.Empty(second.Select(s => s.Message).OfType<PlayerShownMessage>());
        Assert.Equal(4, town.SnapshotsSent);

        town.Leave(2);
        var third = town.Update(9);
        Assert.Equal([new PlayerHiddenMessage(2)], To(third, 11));
        Assert.Empty(To(third, 12));
    }

    [Fact]
    public void A_player_out_of_range_is_hidden_and_shown_again_once_back_within_it()
    {
        var t = new PresenceTuning { ViewRange = 10, ViewRangeSlack = 2, MaxGapTicks = 600, ArrivalJitterTicks = 600, GroundSpeedCap = 1000 };
        var town = Town(t);
        town.Join(1, 11, "Ann", 0);
        town.Join(2, 12, "Bram", 0);
        town.Report(1, Report(1, 0, 8), 1);
        town.Update(3);
        // 11 m away: past the range but inside the slack, so still shown.
        town.Report(2, Report(1, 11, 8), 4);
        Assert.Empty(To(town.Update(6), 11).OfType<PlayerHiddenMessage>());
        town.Report(2, Report(2, 13, 8), 7);
        Assert.Equal([new PlayerHiddenMessage(2)], To(town.Update(9), 11).OfType<PlayerHiddenMessage>());
        Assert.Empty(To(town.Update(12), 11));
        town.Report(2, Report(3, 9, 8), 13);
        Assert.Equal([new PlayerShownMessage(2, "Bram")], To(town.Update(15), 11).OfType<PlayerShownMessage>());
    }

    [Fact]
    public void A_snapshot_shows_at_most_the_nearest_players_its_cap_allows()
    {
        var t = new PresenceTuning { MaxShownPlayers = 3, MaxGapTicks = 600, GroundSpeedCap = 1000 };
        var town = Town(t);
        for (var id = 1; id <= 6; id++) town.Join(id, 10 + id, $"P{id}", 0);
        for (var id = 1; id <= 6; id++) town.Report(id, Report(1, id - 1, 8), 1);
        var shown = To(town.Update(3), 11).OfType<TownSnapshotMessage>().Single().Players.Select(p => p.PlayerId);
        Assert.Equal([2, 3, 4], shown);
    }

    [Fact]
    public void A_player_is_sent_no_one_until_its_first_report_says_its_client_is_in_town()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Join(2, 12, "Bram", 0);
        town.Report(1, Report(1, 0, 8), 1);
        var before = town.Update(3);
        Assert.Empty(To(before, 12));
        Assert.Equal([new PlayerShownMessage(2, "Bram")], To(before, 11).OfType<PlayerShownMessage>());
        town.Report(2, Report(1, 0, 8.1f), 4);
        Assert.Equal([new PlayerShownMessage(1, "Ann")], To(town.Update(6), 12).OfType<PlayerShownMessage>());
    }

    [Fact]
    public void A_player_alone_is_sent_nothing()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        Assert.Empty(town.Update(3));
    }

    [Fact]
    public void A_player_who_joins_again_within_one_snapshot_interval_is_hidden_and_shown_afresh_to_the_others()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Join(2, 12, "Bram", 0);
        town.Report(1, Report(1, 0, 8), 1);
        town.Report(2, Report(1, 2, 8), 1);
        Assert.Equal([new PlayerShownMessage(2, "Bram")], To(town.Update(3), 11).OfType<PlayerShownMessage>());
        town.Report(2, Report(2, 2.1f, 8), 4);
        // Bram's connection is taken over before the next snapshot: his new client starts at the spawn.
        town.Join(2, 13, "Bram", 5);
        var sends = To(town.Update(6), 11).ToList();
        Assert.Equal([new PlayerHiddenMessage(2), new PlayerShownMessage(2, "Bram")], sends.Where(m => m is PlayerHiddenMessage or PlayerShownMessage));
        // Hidden before shown, both before the snapshot, which has his pose at the spawn.
        Assert.IsType<PlayerHiddenMessage>(sends[0]);
        Assert.Equal(Spawn, Assert.Single(sends.OfType<TownSnapshotMessage>().Single().Players).Pose);
        // Once only.
        Assert.DoesNotContain(To(town.Update(9), 11), m => m is PlayerHiddenMessage or PlayerShownMessage);
    }

    [Fact]
    public void A_player_who_joins_again_and_leaves_before_the_next_snapshot_is_only_hidden()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Join(2, 12, "Bram", 0);
        town.Report(1, Report(1, 0, 8), 1);
        town.Report(2, Report(1, 2, 8), 1);
        town.Update(3);
        town.Join(2, 13, "Bram", 4);
        town.Leave(2);
        Assert.Equal([new PlayerHiddenMessage(2)], To(town.Update(6), 11));
    }

    /// <summary>
    /// The shipped motor (and its dodge) on a floor at y 0 that ends at z = -1, over a lower floor 3 m down: the client's body as a
    /// stand-in for the engine's physics move, its pose reported to the presence every tick as <c>TownPresenceClient</c> does.
    /// </summary>
    private sealed class LedgeRun : IMotorActions
    {
        private const float Dt = 1f / PresenceRules.TicksPerSecond;
        private const float LowerFloorY = -3f;
        private const float EdgeZ = -1f;
        private readonly Queue<InputCommand> _dodges = new();
        private System.Numerics.Vector3 _position;
        private bool _onFloor;
        private uint _sequence;

        public CharacterMotor Motor { get; } = new(new MovementTuning(), 0f, new DodgeTuning());
        public float PeakHorizontalSpeed { get; private set; }
        public bool Landed { get; private set; }
        public int AirTicks { get; private set; }

        public bool TryTakeDodge(out InputCommand press) => _dodges.TryDequeue(out press);

        public bool TryTakeJump() => false;

        /// <summary>A dodge press with no direction of its own: the dodge goes where the move held on the next step points.</summary>
        public void Dodge() => _dodges.Enqueue(new InputCommand(0, CommandKind.Dodge, Direction.None, 0, 0));

        public PresencePose Step(System.Numerics.Vector2 move, bool holstered = false)
        {
            Motor.Step(new MotorInput(move, 0f, false), _onFloor, this, Dt);
            var wasAbove = _position.Y >= 0f;
            _position += Motor.Velocity * Dt;
            // Below the upper floor, its edge is a wall.
            if (!wasAbove && _position.Z > EdgeZ - 0.01f)
            {
                _position.Z = EdgeZ - 0.01f;
                if (Motor.Velocity.Z > 0) Motor.SyncVelocity(Motor.Velocity with { Z = 0 });
            }
            var floor = wasAbove && _position.Z >= EdgeZ ? 0f : LowerFloorY;
            if (_position.Y <= floor && Motor.Velocity.Y <= 0)
            {
                Landed |= floor == LowerFloorY;
                _position.Y = floor;
                _onFloor = true;
                Motor.SyncVelocity(Motor.Velocity with { Y = 0 });
            }
            else _onFloor = false;
            if (!_onFloor) AirTicks++;
            var speed = new System.Numerics.Vector2(Motor.Velocity.X, Motor.Velocity.Z).Length();
            PeakHorizontalSpeed = Math.Max(PeakHorizontalSpeed, speed);
            return new PresencePose(_position.X, _position.Y, _position.Z, Motor.Yaw, PresenceRules.StateOf(Motor.State, speed), PresenceRules.FlagsOf(holstered));
        }

        public PoseReportMessage Report(PresencePose pose) => new(++_sequence, pose, PresenceSamples.Input(_sequence));
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0f, -1f)]
    [InlineData(1f, 0f)]
    [InlineData(0f, 1f)]
    public void A_motor_dodging_off_a_ledge_reports_through_the_fall_and_the_landing_with_no_clamp(float moveX, float moveY)
    {
        var run = new LedgeRun();
        var move = new System.Numerics.Vector2(moveX, moveY);
        var town = new TownPresence(new PresenceTuning(), run.Step(default), _lines.Add);
        town.Join(1, 11, "Ann", 0);
        long tick = 0;
        for (var i = 0; i < 10; i++) Assert.NotEqual(ReportOutcome.Clamped, town.Report(1, run.Report(run.Step(default)), ++tick));
        // Forward (-z) toward the edge 1 m away, then the dodge carries it over and down.
        run.Dodge();
        for (var i = 0; i < 180; i++) town.Report(1, run.Report(run.Step(i < 2 ? new System.Numerics.Vector2(0, 1) : move)), ++tick);
        Assert.True(run.Landed, "the run reached the lower floor");
        Assert.True(run.AirTicks > 10, $"in the air for {run.AirTicks} ticks");
        Assert.True(run.PeakHorizontalSpeed > Tuning.AirSpeedCap * Tuning.SpeedSlack,
            $"the dodge carried {run.PeakHorizontalSpeed:0.0} m/s, more than the plain air cap allows");
        Assert.True(town.Clamps == 0, $"{town.Clamps} clamps: {string.Join(" / ", _lines)}");
    }

    [Fact]
    public void Running_off_the_ledge_without_a_dodge_is_still_held_to_the_air_cap()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        town.Report(1, Report(1, 0, 8, PoseState.Moving), 1);
        var step = Tuning.DodgeSpeedCap / PresenceRules.TicksPerSecond;
        Assert.Equal(ReportOutcome.Clamped, town.Report(1, Report(2, 0, 8 - step, PoseState.Airborne), 2));
    }

    [Fact]
    public void A_dodge_carried_into_the_air_lasts_only_the_landing_carry_ticks_counting_the_landing()
    {
        var t = new PresenceTuning { LandingCarryTicks = 4 };
        var town = Town(t);
        town.Join(1, 11, "Ann", 0);
        var step = t.DodgeSpeedCap / PresenceRules.TicksPerSecond;
        var z = 8f;
        uint seq = 0;
        long tick = 0;
        ReportOutcome Move(PoseState state)
        {
            z -= step;
            return town.Report(1, Report(++seq, 0, z, state), ++tick);
        }
        Assert.Equal(ReportOutcome.Taken, Move(PoseState.Dodging));
        Assert.Equal(ReportOutcome.Taken, Move(PoseState.Dodging));
        Assert.Equal(ReportOutcome.Taken, Move(PoseState.Airborne));
        Assert.Equal(ReportOutcome.Taken, Move(PoseState.Airborne));
        // 4 ticks counting the landing's own (the landing and the 3 after it) keep the dodge's cap, then the ground cap holds again.
        for (var i = 0; i < 4; i++) Assert.Equal(ReportOutcome.Taken, Move(PoseState.Moving));
        Assert.Equal(ReportOutcome.Clamped, Move(PoseState.Moving));
    }

    [Fact]
    public void A_dodge_on_the_ground_carries_nothing_past_its_end()
    {
        var town = Town();
        town.Join(1, 11, "Ann", 0);
        var step = Tuning.DodgeSpeedCap / PresenceRules.TicksPerSecond;
        town.Report(1, Report(1, 0, 8 - step, PoseState.Dodging), 1);
        town.Report(1, Report(2, 0, 8 - 2 * step, PoseState.Idle), 2);
        Assert.Equal(ReportOutcome.Clamped, town.Report(1, Report(3, 0, 8 - 3 * step, PoseState.Moving), 3));
    }
}

public class SnapshotTimelineTests
{
    [Fact]
    public void At_the_servers_pace_the_render_tick_runs_the_delay_behind_the_newest_snapshot()
    {
        var timeline = new SnapshotTimeline(6);
        Assert.True(timeline.Arrive(300));
        Assert.Equal(294, timeline.RenderTick);
        for (var tick = 301; tick <= 330; tick++)
        {
            timeline.Advance();
            if (tick % 3 == 0) timeline.Arrive(tick);
            Assert.Equal(tick - 6, timeline.RenderTick);
        }
    }

    [Fact]
    public void Lost_and_jittered_snapshots_bend_the_pace_instead_of_holding_the_picture()
    {
        var timeline = new SnapshotTimeline(6);
        var random = new Random(7);
        // Snapshots every 3 server ticks, 10 ticks on the way with ±1 tick of jitter, one in five lost.
        var arrivals = new List<(long At, long Tick)>();
        for (long tick = 300, n = 0; tick < 3300; tick += 3, n++)
            if (n % 5 != 4) arrivals.Add((tick + 10 + random.Next(-1, 2), tick));
        arrivals.Sort((a, b) => a.At != b.At ? a.At.CompareTo(b.At) : a.Tick.CompareTo(b.Tick));
        var next = 0;
        var unchanged = 0;
        var longest = 0;
        var stood = 0;
        double? last = null;
        for (long now = 310; now < 3300; now++)
        {
            while (next < arrivals.Count && arrivals[next].At <= now) timeline.Arrive(arrivals[next++].Tick);
            timeline.Advance();
            if (last is { } before)
            {
                Assert.True(timeline.RenderTick >= before, $"went back at {now}");
                unchanged = timeline.RenderTick == before ? unchanged + 1 : 0;
                if (unchanged > 0) stood++;
                longest = Math.Max(longest, unchanged);
            }
            last = timeline.RenderTick;
        }
        // A timeline that holds at the newest snapshot and again below it stood still 319 of these 2990 ticks, 2 in a row.
        Assert.True(longest <= 1 && stood <= 60, $"the render tick stood still {longest} client ticks in a row, {stood} in all");
        Assert.InRange(timeline.NewestTick!.Value - timeline.RenderTick, 0, 12);
    }

    [Fact]
    public void A_render_tick_far_behind_after_a_hitch_jumps_to_the_delay()
    {
        var timeline = new SnapshotTimeline(6);
        timeline.Arrive(300);
        timeline.Advance();
        timeline.Arrive(400);
        timeline.Advance();
        Assert.Equal(395, timeline.RenderTick);
    }

    [Fact]
    public void Below_its_floor_the_render_tick_jumps_to_its_aim_after_a_client_hitch_instead_of_easing_back()
    {
        // The floor a dungeon client gives: the newest snapshot plus a 6-tick round trip, less the view-lag cap of 17, plus 1.
        foreach (var floored in new[] { false, true })
        {
            var timeline = new SnapshotTimeline(6);
            timeline.Arrive(300);
            for (var tick = 301; tick <= 330; tick++)
            {
                timeline.Advance(floored ? timeline.NewestTick + 6 - 17 + 1 : null);
                if (tick % 3 == 0) timeline.Arrive(tick);
                // At the server's pace the floor never moves it.
                Assert.Equal(tick - 6, timeline.RenderTick);
            }
            // The client's frame stalls for 8 ticks, then reads the snapshots that came meanwhile.
            timeline.Arrive(339);
            timeline.Advance(floored ? 339 + 6 - 17 + 1 : null);
            if (floored) Assert.Equal(334, timeline.RenderTick);
            else Assert.InRange(timeline.RenderTick, 325, 326);
        }
    }

    [Fact]
    public void A_dungeon_scenes_new_timeline_starts_the_delay_behind_its_first_snapshot_where_the_towns_would_hold_it()
    {
        // The town's ticks ran far ahead of a dungeon process started later; each scene builds its own timeline.
        var town = new SnapshotTimeline(6);
        town.Arrive(90_000);
        var dungeon = new SnapshotTimeline(6);
        Assert.True(dungeon.Arrive(120));
        Assert.Equal(114, dungeon.RenderTick);
        for (var tick = 121; tick <= 150; tick++)
        {
            dungeon.Advance();
            if (tick % 3 == 0) dungeon.Arrive(tick);
            Assert.Equal(tick - 6, dungeon.RenderTick);
        }
        // Kept across the hop, the town's timeline would take none of the dungeon's snapshots.
        Assert.False(town.Arrive(123));
    }

    [Fact]
    public void A_lag_under_the_jump_is_caught_up_at_a_tenth_of_a_tick_per_tick()
    {
        var timeline = new SnapshotTimeline(6);
        timeline.Arrive(300);
        // No snapshot for 26 server ticks: the render tick holds at the newest, 20 ticks behind its aim (the jump is at 28).
        for (var tick = 301; tick <= 326; tick++) timeline.Advance();
        Assert.Equal(300, timeline.RenderTick);
        var caughtUp = 0;
        for (var tick = 327; tick <= 900 && caughtUp == 0; tick++)
        {
            timeline.Advance();
            timeline.Arrive(tick);
            if (tick - 6 - timeline.RenderTick < 0.5) caughtUp = tick - 326;
        }
        // 208 ticks, about 3.5 s at 60 ticks a second, with the others shown up to 20 ticks (333 ms) later than the delay.
        Assert.Equal(208, caughtUp);
    }

    [Fact]
    public void A_client_faster_than_the_server_holds_at_the_newest_snapshot_and_never_goes_back()
    {
        var timeline = new SnapshotTimeline(6);
        timeline.Arrive(300);
        for (var i = 0; i < 50; i++) timeline.Advance();
        Assert.Equal(300, timeline.RenderTick);
        Assert.False(timeline.Arrive(299));
        Assert.Equal(1, timeline.Stale);
        timeline.Arrive(303);
        Assert.Equal(300, timeline.RenderTick);
        for (var i = 0; i < 10; i++) timeline.Advance();
        Assert.Equal(303, timeline.RenderTick);
    }

    [Fact]
    public void A_track_interpolates_the_position_and_the_facing_the_short_way_and_keeps_the_earlier_state()
    {
        var track = new RemoteTrack();
        Assert.Null(track.Sample(10));
        track.Add(10, new PresencePose(0, 0, 0, 3.0f, PoseState.Moving, PoseFlags.None));
        track.Add(13, new PresencePose(3, 1.5f, -3, -3.0f, PoseState.Dodging, PoseFlags.Holstered));
        var mid = track.Sample(11.5)!.Value;
        Assert.Equal(1.5f, mid.X, 4);
        Assert.Equal(0.75f, mid.Y, 4);
        Assert.Equal(-1.5f, mid.Z, 4);
        Assert.Equal(PoseState.Moving, mid.State);
        // From 3.0 to -3.0 the short way passes through ±π, not through 0.
        Assert.True(MathF.Abs(mid.Yaw) > 3.0f, $"{mid.Yaw}");
        Assert.Equal(0f, track.Sample(9)!.Value.X);
        Assert.Equal(PoseState.Dodging, track.Sample(13)!.Value.State);
        Assert.Equal(3f, track.Sample(20)!.Value.X);
        Assert.Equal(1, track.Count);
    }

    [Fact]
    public void A_track_holds_a_bounded_number_of_samples_and_ignores_an_older_one()
    {
        var track = new RemoteTrack();
        for (var i = 0; i < 100; i++) track.Add(i, new PresencePose(i, 0, 0, 0, PoseState.Idle, PoseFlags.None));
        Assert.Equal(RemoteTrack.MaxSamples, track.Count);
        track.Add(50, new PresencePose(-1, 0, 0, 0, PoseState.Idle, PoseFlags.None));
        Assert.Equal(RemoteTrack.MaxSamples, track.Count);
        Assert.Equal(99f, track.Sample(1000)!.Value.X);
    }
}

public class TownPresenceTakenTests
{
    private static readonly PresencePose Spawn = new(0, 0, 0, 0, PoseState.Idle, PoseFlags.None);

    [Fact]
    public void A_pose_taken_elsewhere_is_held_and_counts_as_heard_so_its_client_is_sent_the_others()
    {
        var presence = new TownPresence(new PresenceTuning(), Spawn, _ => { });
        presence.Join(1, 11, "Ana", 0);
        presence.Join(2, 22, "Bo", 0);
        // Neither has reported: no one listens yet.
        Assert.Empty(presence.Update(10));
        var moved = Spawn with { X = 3, State = PoseState.Moving };
        Assert.True(presence.Taken(1, moved, 5, 12));
        Assert.Equal(moved, presence.PoseOf(1));
        Assert.Equal(5u, presence.LastSequenceOf(1));
        var sends = presence.Update(20);
        // Ana is shown Bo; Bo hasn't been heard, so he is sent nothing.
        Assert.All(sends, s => Assert.Equal(11, s.PeerId));
        Assert.Contains(sends, s => s.Message is TownSnapshotMessage);
        Assert.False(presence.Taken(3, moved, 1, 20));
    }
}
