using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>
/// The fall span's edges: a landing the server didn't see (its reports lost) before the next jump, and aerial starts that fall as
/// their data says (the aerial chain slowed, the slam's hang and drop) instead of hanging for their whole length. Each is checked
/// against the shipped motor and against a modified client's reports.
/// </summary>
public class FallSpanEdgeTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly DodgeTuning Dodge = new();
    private static readonly MovementTuning Movement = new();
    private static readonly AttackChainTuning Chain = new();
    private static readonly Dictionary<string, ActionTiming> Actions =
        ActionTimings.Build([.. Chain.Left, .. Chain.Right, Chain.DownAttack], Chain.Slam, [], Movement, aerial: Chain.Air, chain: Chain);

    private readonly List<string> _log = [];

    private DungeonMotion Motion() =>
        new(Tuning, Dodge, id => Actions.TryGetValue(id, out var t) ? t : null, _log.Add, movement: Movement, floorBelow: _ => 0f);

    /// <summary>The shipped motor on a flat floor at height 0, with the client's reports as it would send them.</summary>
    private sealed class AirRun : IMotorActions, IAttackActions, ILaunchActions
    {
        private const float Dt = 1f / 60f;
        private readonly List<ReportedInput> _frames = [];
        private readonly List<ReportedStart> _starts = [];
        private InputCommand? _click;
        private bool _slam;
        private bool _jump;
        private bool _onFloor = true;
        private uint _sequence;
        private Vector3 _position;

        public CharacterMotor Motor { get; } = new(new MovementTuning(), 0f, new DodgeTuning(), new AttackChainTuning());
        public long Tick { get; private set; } = 1000;
        public float Y => _position.Y;
        public float PeakY { get; private set; }
        public bool OnFloor => _onFloor;
        public List<string> Started { get; } = [];
        public PresencePose Pose => new(_position.X, _position.Y, _position.Z, 0, PoseState.Moving, PoseFlags.None);

        public bool TryTakeDodge(out InputCommand press)
        {
            press = default;
            return false;
        }

        public bool TryTakeJump()
        {
            var jump = _jump;
            _jump = false;
            return jump;
        }

        public bool TryPeekAttack(out InputCommand press)
        {
            press = _click ?? default;
            return _click is not null;
        }

        public void DropAttacks() => _click = null;

        public void ExpireAttacks() { }

        public bool TryTakeLaunch(int maxAge, out InputCommand press)
        {
            press = new InputCommand(Tick, CommandKind.AttackLeft, Direction.None, 0, 0);
            var slam = _slam;
            _slam = false;
            return slam;
        }

        public void Jump() => _jump = true;

        public void Click() => _click = new InputCommand(Tick + 1, CommandKind.AttackLeft, Direction.None, 0, 0);

        public void Slam() => _slam = true;

        /// <summary>One tick: the motor's step, the body's move on the flat floor, and the report the client would send.</summary>
        public PlayerReportMessage Step(Vector2 move, bool jumpHeld = true)
        {
            Tick++;
            var events = Motor.Step(new MotorInput(move, 0f, jumpHeld, FloorDistance: Math.Max(_position.Y, 0f)), _onFloor, this, Dt, this, this);
            _position += Motor.Velocity * Dt;
            if (_position.Y <= 0f && Motor.Velocity.Y <= 0)
            {
                _position.Y = 0f;
                _onFloor = true;
                Motor.SyncVelocity(Motor.Velocity with { Y = 0 });
            }
            else _onFloor = false;
            PeakY = Math.Max(PeakY, _position.Y);
            _frames.Add(new ReportedInput(Tick, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>([])));
            if (_frames.Count > 4) _frames.RemoveAt(0);
            if ((events & MotorEvents.AttackStarted) != 0 && Motor.Chain.Attack is { } attack)
            {
                _starts.Add(new ReportedStart(Tick, StartKind.Attack, attack.Id));
                Started.Add(attack.Id);
            }
            _starts.RemoveAll(s => s.OwnTick < _frames[0].Tick);
            var kind = ReportKinds.KindOf(Motor.State, false, Motor.IsRunning, Motor.IsHovering);
            return new PlayerReportMessage(++_sequence, Tick, Tick - 6, 0, Pose, kind, MotionFlags.None,
                new ValueList<ReportedInput>(_frames.ToArray()), new ValueList<ReportedStart>(_starts.ToArray()));
        }
    }

    private sealed class Harness
    {
        private readonly DungeonMotion _motion;

        public Harness(DungeonMotion motion, AirRun run)
        {
            _motion = motion;
            Run = run;
            motion.Join(1, run.Pose, run.Tick);
        }

        public AirRun Run { get; }
        public MotionResult? Broken { get; private set; }
        public int Taken { get; private set; }
        public List<string> Sent { get; } = [];

        public void Send(PlayerReportMessage report)
        {
            if (Broken is null)
            {
                Sent.Add(FormattableString.Invariant($"{report.OwnTick}:{report.Pose.Y:0.000}:{report.Motor}:{string.Join("+", report.Starts.Select(s => s.OwnTick + s.ActionId))}"));
                if (Sent.Count > 40) Sent.RemoveAt(0);
            }
            var r = _motion.Report(1, report, report.OwnTick);
            if (r.Outcome == MotionOutcome.Taken) Taken++;
            else Broken ??= r;
        }
    }

    private string Why(MotionResult? broken) => $"{broken?.Outcome} {broken?.Broken}: {string.Join(" / ", _log)}";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_motor_bunny_hopping_with_its_landing_reports_lost_breaks_nothing(int lost)
    {
        // bunny_hop_lost_landing_report: each landing's last `lost` reports (the landing tick's and the ones before it) never arrive;
        // the next jump's first report is the one after them, covering their ticks.
        var h = new Harness(Motion(), new AirRun());
        for (var i = 0; i < 30; i++) h.Send(h.Run.Step(default));
        var held = new List<PlayerReportMessage>();
        var hops = 0;
        var wasOnFloor = true;
        for (var i = 0; i < 600; i++)
        {
            if (h.Run.OnFloor) h.Run.Jump();
            var report = h.Run.Step(new Vector2(0, 1));
            if (h.Run.OnFloor && !wasOnFloor) hops++;
            wasOnFloor = h.Run.OnFloor;
            held.Add(report);
            // A report is sent once we know it isn't one of the `lost` ending at a landing tick.
            if (h.Run.OnFloor)
            {
                held.RemoveRange(Math.Max(held.Count - lost, 0), Math.Min(lost, held.Count));
                foreach (var r in held) h.Send(r);
                held.Clear();
            }
            else if (held.Count > lost)
            {
                h.Send(held[0]);
                held.RemoveAt(0);
            }
        }
        Assert.True(hops >= 10, $"{hops} hops");
        Assert.True(h.Broken is null, Why(h.Broken));
    }

    [Fact]
    public void The_motor_bunny_hopping_through_its_aerial_chain_with_a_landing_report_lost_breaks_nothing()
    {
        var h = new Harness(Motion(), new AirRun());
        for (var i = 0; i < 30; i++) h.Send(h.Run.Step(default));
        PlayerReportMessage? held = null;
        var airTicks = 0;
        for (var i = 0; i < 900; i++)
        {
            if (h.Run.OnFloor) h.Run.Jump();
            airTicks = h.Run.OnFloor ? 0 : airTicks + 1;
            if (airTicks is 3 or 14) h.Run.Click();
            var report = h.Run.Step(new Vector2(0, 1));
            // The landing tick's report is lost; the next one covers it.
            if (held is { } r && !h.Run.OnFloor) h.Send(r);
            held = h.Run.OnFloor ? null : report;
        }
        Assert.True(h.Run.Started.Count(id => id == "A2") >= 5, string.Join(",", h.Run.Started));
        Assert.True(h.Broken is null, Why(h.Broken) + " | " + string.Join(" ", h.Sent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_motor_through_its_aerial_chain_and_the_slam_from_the_top_of_a_jump_breaks_nothing(bool slam)
    {
        var h = new Harness(Motion(), new AirRun());
        for (var i = 0; i < 30; i++) h.Send(h.Run.Step(default));
        h.Run.Jump();
        var air = 0;
        for (var i = 0; i < 300; i++)
        {
            if (!h.Run.OnFloor) air++;
            // A1 near the top (it falls slowly from there), A2 in its chain window, the slam in A2's cancel window.
            if (air is 16 or 30) h.Run.Click();
            if (slam && air == 42) h.Run.Slam();
            h.Send(h.Run.Step(default));
        }
        var expected = slam ? new[] { "A1", "A2", "Slam" } : ["A1", "A2"];
        Assert.Equal(expected, h.Run.Started);
        Assert.True(h.Run.OnFloor);
        Assert.True(h.Broken is null, Why(h.Broken));
    }

    [Fact]
    public void The_motor_slamming_from_high_above_the_floor_breaks_nothing()
    {
        // A fall from 8 m: the slam's drop runs its whole active ticks in the air, then its recovery falls as usual.
        var run = new AirRun();
        var motion = new DungeonMotion(Tuning, Dodge, id => Actions.TryGetValue(id, out var t) ? t : null, _log.Add, movement: Movement,
            floorBelow: p => p.Y > 30f ? 30f : 0f);
        var h = new Harness(motion, run);
        for (var i = 0; i < 10; i++) h.Send(run.Step(default));
        run.Jump();
        for (var i = 0; i < 20; i++) h.Send(run.Step(default));
        run.Slam();
        for (var i = 0; i < 200; i++) h.Send(run.Step(default));
        Assert.Contains("Slam", run.Started);
        Assert.True(h.Broken is null, Why(h.Broken));
    }

    private static MotionBot AtTheTop(DungeonMotion motion)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 30; i++) bot.Step(0);
        var v0 = MoveMath.JumpSpeed(Movement.Gravity, Movement.JumpHeight);
        float Jump(int t) => v0 * t / 60f - Movement.Gravity * (t / 60f) * (t / 60f) / 2;
        for (var t = 1; t <= 18; t++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Air, dy: Jump(t) - Jump(t - 1)).Outcome);
        return bot;
    }

    private static int TicksToFall(MotionBot bot, Func<int, MotionResult> step)
    {
        for (var i = 0; i < 300; i++)
            if (step(i).Outcome == MotionOutcome.Forced) return i + 1;
        return int.MaxValue;
    }

    [Fact]
    public void An_aerial_chain_held_at_the_top_of_a_jump_breaks_the_fall_limit_within_its_slowed_fall()
    {
        // A1 at the top, then same-height reports: its slowed fall, then the usual one after its length (it hung 229 ticks before).
        var bot = AtTheTop(Motion());
        var ticks = TicksToFall(bot, i => i == 0 ? bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "A1") : bot.Step(0, MotorKind.Attack));
        Assert.True(ticks <= 40, $"hovered {ticks} ticks");
        Assert.Contains(_log, l => l.Contains(": Fall ("));

        // The designer's probe: A1, A2 and the slam, each in the last one's window, every report at the same height.
        var probe = AtTheTop(Motion());
        var chained = TicksToFall(probe, i => i switch
        {
            0 => probe.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "A1"),
            12 => probe.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "A2"),
            24 => probe.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "Slam"),
            _ => probe.Step(0, MotorKind.Attack),
        });
        Assert.True(chained <= 40, $"hovered {chained} ticks");
    }

    [Fact]
    public void A_slam_held_at_the_top_of_a_jump_breaks_the_fall_limit_soon_after_its_startup()
    {
        var bot = AtTheTop(Motion());
        var ticks = TicksToFall(bot, i => i == 0 ? bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "Slam") : bot.Step(0, MotorKind.Attack));
        Assert.True(ticks > Chain.Slam.StartupTicks && ticks <= Chain.Slam.StartupTicks + 10, $"hovered {ticks} ticks");
    }

    [Fact]
    public void A_slam_dropping_at_its_fall_speed_is_taken()
    {
        var bot = AtTheTop(Motion());
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "Slam").Outcome);
        for (var i = 1; i < Chain.Slam.StartupTicks; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack).Outcome);
        while (bot.Y > 0.3f) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, dy: -Chain.SlamFallSpeed / 60f).Outcome);
    }

    [Fact]
    public void A_refused_aerial_start_doesnt_use_up_a_slot_of_the_span()
    {
        // A strong gravity, so a fall the aerial start doesn't slow leaves the slowed reports behind within a few ticks.
        var motion = new DungeonMotion(Tuning, Dodge, id => Actions.TryGetValue(id, out var t) ? t : null, _log.Add,
            movement: new MovementTuning { Gravity = 200f }, floorBelow: p => p.Y >= 0f ? 0f : -50f);
        var bot = new MotionBot(motion);
        bot.Join();
        // Off a ledge: the floor below is far down from the first air report on.
        for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Air, dy: -0.01f).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "A1", dy: -0.01f).Outcome);
        var forced = bot.Step(5f, MotorKind.Attack);
        Assert.Equal(MotionLimit.Speed, forced.Broken);
        bot.Apply(forced.Forced!);
        // Inside the carried spacing a start is refused, not judged: it never ran, so it doesn't count against the span's starts. Then
        // A1, A2 and another A1: the third taken start still slows the fall after A2's has ended.
        for (var i = 1; i <= 58; i++)
        {
            string? id = i switch { 1 or 8 or 38 => "A1", 16 => "A2", _ => null };
            var r = id is null ? bot.Step(0, MotorKind.Attack, dy: -0.025f) : bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: id, dy: -0.025f);
            Assert.True(r.Outcome == MotionOutcome.Taken, $"{i}: {Why(r)}");
            if (i == 1) Assert.Single(r.RefusedStarts);
            else if (id is not null) Assert.Single(r.Starts);
        }
    }

    [Fact]
    public void A_hover_low_above_the_floor_in_sparse_reports_isnt_taken_for_lost_landings()
    {
        // 0.3 m up in 3-tick reports: no fall from the report before reaches the floor inside 3 ticks, so no landing is found.
        var bot = new MotionBot(Motion());
        bot.Join();
        for (var i = 0; i < 30; i++) bot.Step(0);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Air, ticks: 3, dy: 0.3f).Outcome);
        MotionResult? broken = null;
        for (var i = 0; i < 100 && broken is null; i++)
            if (bot.Step(0, MotorKind.Air, ticks: 3) is { Outcome: MotionOutcome.Forced } r) broken = r;
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
    }

    [Fact]
    public void A_jump_after_a_landing_the_server_didnt_see_needs_the_fall_before_it_to_reach_the_floor()
    {
        // A jump, the reports from its last fall tick to 8 ticks into the next jump lost, then one 11-tick report: taken.
        MotionResult Probe(Func<PresencePose, float?> floor)
        {
            var bot = new MotionBot(new DungeonMotion(Tuning, Dodge, _ => null, _log.Add, movement: Movement, floorBelow: floor));
            bot.Join();
            for (var i = 0; i < 30; i++) bot.Step(0);
            var v0 = MoveMath.JumpSpeed(Movement.Gravity, Movement.JumpHeight);
            var fall = Movement.Gravity * Movement.FallGravityMultiplier;
            float Jump(int t)
            {
                var up = v0 / Movement.Gravity;
                var s = t / 60f;
                return s <= up ? v0 * s - Movement.Gravity * s * s / 2 : v0 * up - Movement.Gravity * up * up / 2 - fall * (s - up) * (s - up) / 2;
            }
            var t = 1;
            for (; Jump(t + 2) > 0; t++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.02f, MotorKind.Air, dy: Jump(t) - bot.Y).Outcome);
            // Lost: ticks t and t + 1 (down to the floor), the new jump's take-off on t + 2 and its next 7 ticks; the report on t + 10 is
            // 8 ticks into it, higher than the old span allows by then.
            return bot.Step(0.02f, MotorKind.Air, ticks: 11, dy: v0 * 8 / 60f - Movement.Gravity * 64 / 7200f - bot.Y);
        }
        var taken = Probe(_ => 0f);
        Assert.True(taken.Outcome == MotionOutcome.Taken, Why(taken));
        // The same reports over a floor 5 m down from x 0.5 on: no fall reaches it inside the gap, so no landing is found.
        var broken = Probe(p => p.X < 0.5f ? 0f : -5f);
        Assert.True(broken.Broken == MotionLimit.Fall, Why(broken));
    }

    [Fact]
    public void The_envelope_with_no_aerial_is_the_jump_under_gravity_from_the_upward_speed_cap()
    {
        var envelope = new FallEnvelope(Movement.Gravity, Movement.MaxFallSpeed, Tuning.UpwardSpeedCap, Tuning.FallSlackTicks);
        var span = envelope.Start(0, 0f);
        float Expected(int ticks)
        {
            var v0 = Tuning.UpwardSpeedCap;
            var rounding = v0 * Math.Min(ticks, Tuning.FallSlackTicks) / 60f;
            var t = Math.Max(ticks - Tuning.FallSlackTicks, 0) / 60f;
            var free = (v0 + Movement.MaxFallSpeed) / Movement.Gravity;
            return t <= free ? rounding + v0 * t - Movement.Gravity * t * t / 2
                : rounding + v0 * free - Movement.Gravity * free * free / 2 - Movement.MaxFallSpeed * (t - free);
        }
        foreach (var ticks in new[] { 0, 1, 3, 10, 22, 40, 100, 200 })
            Assert.Equal(Expected(ticks), envelope.At(span, ticks, 0).Y, 3);
        // A slowed fall from the apex falls at most its cap; a drop falls at its speed.
        var slowed = envelope.Rebase(span, 30, new AirFall(0, 0, 0, 60, 0.25f, 1.5f), 0);
        Assert.True(envelope.At(slowed, 30, 0).Y - envelope.At(slowed, 90, 0).Y <= 1.5f + 0.01f);
        var slam = envelope.Rebase(span, 30, new AirFall(4, 60, 18f, 0, 1f, 0f), 0);
        var top = envelope.At(slam, 30, 0).Y;
        Assert.Equal(top, envelope.At(slam, 30 + 4 + Tuning.FallSlackTicks, 0).Y, 3);
        Assert.Equal(top - 18f * 10 / 60f, envelope.At(slam, 30 + 4 + Tuning.FallSlackTicks + 10, 0).Y, 3);
    }
}
