using System.Numerics;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>
/// The limits that read the dungeon's floor (<c>floorBelow</c>) and the fall under gravity: walks stay on the floor, states that
/// may leave it are grounded on it, a ramp jump's base, air on the floor, the carry held off the floor, the fall of every state off it; a
/// knockback or other state with no reaction the server holds; the dodge's hit-stop allowance; the shipped motor over a ledge;
/// and the spacing a client holds after a forced state.
/// </summary>
public class FloorLimitTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly DodgeTuning Dodge = new();
    private static readonly MovementTuning Movement = new();

    private readonly List<string> _log = [];

    private DungeonMotion Motion(Func<PresencePose, float?>? floor, Func<string, ActionTiming?>? actions = null, MovementTuning? movement = null) =>
        new(Tuning, Dodge, actions ?? (_ => null), _log.Add, movement: movement ?? Movement, floorBelow: floor);

    private static float? Flat(PresencePose _) => 0f;

    /// <summary>A ramp rising 1 m per metre along +x from x 0, flat at 0 before it.</summary>
    private static float? Ramp(PresencePose p) => Math.Max(p.X, 0f);

    private static MotionBot Walked(DungeonMotion motion, float x = 0)
    {
        var bot = new MotionBot(motion) { X = x };
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        return bot;
    }

    private static MotionResult? FirstForced(int steps, Func<int, MotionResult> step)
    {
        for (var i = 0; i < steps; i++)
            if (step(i) is { Outcome: MotionOutcome.Forced } r) return r;
        return null;
    }

    // A jump's height after `ticks` own ticks at the motor's numbers: 8.5 m/s up at gravity 28 while rising, 1.5 times that falling.
    private static float Jump(int ticks)
    {
        var v0 = MoveMath.JumpSpeed(Movement.Gravity, Movement.JumpHeight);
        var up = v0 / Movement.Gravity;
        var t = ticks / 60f;
        if (t <= up) return v0 * t - Movement.Gravity * t * t / 2;
        var fall = t - up;
        return v0 * up - Movement.Gravity * up * up / 2 - Movement.Gravity * Movement.FallGravityMultiplier * fall * fall / 2;
    }

    [Fact]
    public void A_walk_climbing_off_the_floor_breaks_the_floor_limit_and_one_up_a_ramp_is_taken()
    {
        var flat = Walked(Motion(Flat));
        var broken = FirstForced(60, _ => flat.Step(0, MotorKind.Walk, dy: 0.05f));
        Assert.Equal(MotionLimit.Floor, broken?.Broken);
        Assert.True(flat.Y > Tuning.FloorToleranceM && flat.Y < Tuning.FloorToleranceM + 0.1f, $"broken at {flat.Y:0.00} m");
        Assert.Contains(_log, l => l.Contains(": Floor (0.4"));

        // The same climb with no floor known is held only to the upward speed.
        var unknown = Walked(Motion(null));
        Assert.Null(FirstForced(60, _ => unknown.Step(0, MotorKind.Walk, dy: 0.05f)));

        var ramp = Walked(Motion(Ramp), x: -1);
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, ramp.Step(0.08f, MotorKind.Sprint, dy: ramp.X + 0.08f > 0 ? 0.08f : 0).Outcome);
    }

    [Theory]
    [InlineData(MotorKind.Attack)]
    [InlineData(MotorKind.Knockback)]
    [InlineData(MotorKind.Other)]
    [InlineData(MotorKind.ChargeRun)]
    public void A_state_that_may_leave_the_floor_climbing_off_it_is_airborne_and_held_to_the_rise(MotorKind motor)
    {
        // A light gravity, so the steady climb isn't a fall's break first.
        var light = new MovementTuning { Gravity = 1f };
        var bot = Walked(Motion(Flat, movement: light));
        var broken = FirstForced(60, _ => bot.Step(0, motor, dy: 0.05f));
        Assert.Equal(MotionLimit.Rise, broken?.Broken);

        // With no floor known it keeps the last span (the ground): only the upward speed holds it.
        var unknown = Walked(Motion(null, movement: light));
        Assert.Null(FirstForced(60, _ => unknown.Step(0, motor, dy: 0.05f)));
    }

    [Fact]
    public void An_aerial_attack_landing_into_a_ground_chain_up_a_ramp_is_grounded_on_the_ramp()
    {
        // A jump from the foot of the ramp, then attack reports: down onto the ramp and 2 m up it.
        MotionResult? Run(DungeonMotion motion)
        {
            var bot = Walked(motion, x: -0.5f);
            for (var t = 1; t <= 10; t++) if (bot.Step(0.05f, MotorKind.Air, dy: Jump(t) - Jump(t - 1)) is { Outcome: MotionOutcome.Forced } r) return r;
            var y = bot.Y;
            for (var i = 0; i < 60; i++)
            {
                var next = Math.Max(y - 0.1f, Ramp(MotionBot.Pose(bot.X + 0.05f))!.Value);
                if (bot.Step(0.05f, MotorKind.Attack, dy: next - bot.Y) is { Outcome: MotionOutcome.Forced } r) return r;
                y = next;
            }
            Assert.True(bot.Y > 2f, $"climbed to {bot.Y:0.00} m");
            return null;
        }
        Assert.Null(Run(Motion(Ramp)));
        // Without the floor the attack keeps the jump's airborne span, and the climb counts against the jump's rise.
        Assert.Equal(MotionLimit.Rise, Run(Motion(null))?.Broken);
    }

    [Fact]
    public void A_ramp_jump_reported_sparsely_counts_the_ground_climbed_inside_the_take_off_report()
    {
        // Walking up the ramp at 6 m/s (0.1 m up per tick); one report covers 5 ground ticks and the first 2 of the jump, then the jump
        // goes on to its top, 1.29 m above the take-off, 0.5 m above the last ground report.
        MotionResult? Run(DungeonMotion motion)
        {
            var bot = Walked(motion, x: -0.2f);
            bot.Step(0.1f, MotorKind.Walk);
            bot.Step(0.1f, MotorKind.Walk);
            var takeOff = bot.Y + 0.5f;
            var first = bot.Step(0.7f, MotorKind.Air, ticks: 7, dy: takeOff + Jump(2) - bot.Y);
            if (first.Outcome == MotionOutcome.Forced) return first;
            for (var t = 3; t <= 18; t++)
                if (bot.Step(0.05f, MotorKind.Air, dy: takeOff + Jump(t) - bot.Y) is { Outcome: MotionOutcome.Forced } r) return r;
            return null;
        }
        Assert.Null(Run(Motion(Ramp)));
        Assert.Equal(MotionLimit.Rise, Run(Motion(null))?.Broken);
    }

    [Fact]
    public void An_air_span_must_fall_under_gravity_a_hover_breaks_the_fall_limit_and_a_jump_is_taken()
    {
        var hover = Walked(Motion(Flat));
        for (var i = 0; i < 5; i++) Assert.Equal(MotionOutcome.Taken, hover.Step(0, MotorKind.Air, dy: 0.1f).Outcome);
        var broken = FirstForced(90, _ => hover.Step(0.05f, MotorKind.Air));
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
        Assert.Contains(_log, l => l.Contains(": Fall (0.30 m above its fall span's first report, allowed "));

        // A full jump and its landing, on the motor's numbers, with no floor known too (the fall needs none).
        foreach (var floor in new Func<PresencePose, float?>?[] { Flat, null })
        {
            var jumper = Walked(Motion(floor));
            for (var t = 1; Jump(t) > 0; t++) Assert.Equal(MotionOutcome.Taken, jumper.Step(0.1f, MotorKind.Air, dy: Jump(t) - Jump(t - 1)).Outcome);
            Assert.Equal(MotionOutcome.Taken, jumper.Step(0.1f, MotorKind.Walk, dy: -jumper.Y).Outcome);
        }
    }

    [Fact]
    public void A_dodges_speed_carried_by_a_tiny_steady_drop_ends_at_the_fall_limit_before_the_longest_carry()
    {
        // No floor known: the carry compares heights, so only the fall under gravity ends a 1 mm per tick drop.
        var bot = Walked(Motion(null));
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, presses: [CommandKind.Dodge]).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.3f, MotorKind.Dodge, start: StartKind.Dodge).Outcome);
        var ticks = 0;
        var broken = FirstForced(Tuning.MaxAirCarryTicks, _ =>
        {
            ticks++;
            return bot.Step(0.3f, MotorKind.Air, dy: -0.001f);
        });
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
        Assert.True(ticks < Tuning.MaxAirCarryTicks, $"held the dodge's speed for {ticks} ticks");
    }

    // A jump over the flat floor to its top on the motor's numbers, at 5.4 m/s.
    private static MotionBot AtTheTop(DungeonMotion motion)
    {
        var bot = Walked(motion);
        for (var t = 1; Jump(t) >= Jump(t - 1); t++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.09f, MotorKind.Air, dy: Jump(t) - Jump(t - 1)).Outcome);
        Assert.True(bot.Y > 1.2f, $"topped at {bot.Y:0.00} m");
        return bot;
    }

    [Theory]
    [InlineData(MotorKind.Attack)]
    [InlineData(MotorKind.Knockback)]
    [InlineData(MotorKind.Other)]
    [InlineData(MotorKind.ChargeRun)]
    public void A_state_off_the_floor_with_nothing_letting_it_hang_must_fall_under_gravity(MotorKind motor)
    {
        var bot = AtTheTop(Motion(Flat));
        var ticks = 0;
        var broken = FirstForced(600, _ =>
        {
            ticks++;
            return bot.Step(0.09f, motor);
        });
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
        Assert.True(ticks <= 60, $"hovered {ticks} ticks");
    }

    [Fact]
    public void An_air_span_broken_up_by_attack_reports_still_falls_under_gravity()
    {
        var bot = AtTheTop(Motion(Flat));
        var ticks = 0;
        var broken = FirstForced(600, i =>
        {
            ticks++;
            return bot.Step(0.09f, i % 4 == 3 ? MotorKind.Attack : MotorKind.Air);
        });
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
        Assert.True(ticks <= 60, $"hovered {ticks} ticks");
    }

    // "air", an attack of the aerial chain lasting 40 ticks and falling slowed through them (at most 1.5 m/s), and "a", a ground
    // attack lasting 30, both spaced 20 ticks.
    private static ActionTiming? Aerials(string id) => id switch
    {
        "air" => new ActionTiming(20, 40, 0, Motors: ActionMotors.Aerial, Fall: new AirFall(0, 0, 0, 40, 0.25f, 1.5f)),
        "a" => new ActionTiming(20, 30, 0),
        _ => null,
    };

    [Fact]
    public void Ground_attack_starts_chained_in_the_air_fall_under_gravity()
    {
        var bot = Walked(Motion(Flat, Aerials));
        for (var t = 0; t < 10; t++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Air, dy: 0.1f).Outcome);
        var ticks = 0;
        var broken = FirstForced(1200, i =>
        {
            ticks++;
            return i % 20 == 0 ? bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a") : bot.Step(0, MotorKind.Attack);
        });
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
        Assert.True(ticks <= 60, $"hovered {ticks} ticks");
    }

    [Fact]
    public void Only_as_many_aerial_starts_as_one_jump_has_may_slow_the_fall()
    {
        // Falling at the slowed fall's cap off a ledge (the floor far down past x 0.5), an aerial start every 20 ticks.
        var bot = AtTheTop(Motion(p => p.X < 0.5f ? 0f : -50f, Aerials));
        var ticks = 0;
        var broken = FirstForced(1200, i =>
        {
            ticks++;
            return i % 20 == 0 ? bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "air", dy: -0.025f)
                : bot.Step(0, MotorKind.Attack, dy: -0.025f);
        });
        Assert.Equal(MotionLimit.Fall, broken?.Broken);
        // The last slowing start's 40 ticks and the fall slack's, then a few ticks of the usual fall.
        var slowed = (Tuning.AirHangStarts - 1) * 20 + 40 + Tuning.FallSlackTicks;
        Assert.True(ticks > slowed && ticks <= slowed + 30, $"fell slowly {ticks} ticks");
    }

    // Floor 0 before x 1, a block's top at 3 m from x 1, another's at 6 m from x 3.
    private static float? Blocks(PresencePose p) => p.X >= 3 ? 6f : p.X >= 1 ? 3f : 0f;

    [Theory]
    [InlineData(MotorKind.Walk)]
    [InlineData(MotorKind.Sprint)]
    [InlineData(MotorKind.Air)]
    public void One_report_after_a_gap_cant_climb_onto_a_block_the_floor_query_sees(MotorKind motor)
    {
        var bot = Walked(Motion(Blocks), x: 0.5f);
        var climb = bot.Step(1f, motor, ticks: 20, dy: 3f);
        Assert.Equal(MotionLimit.Climb, climb.Broken);
        Assert.Contains(_log, l => l.Contains(": Climb (3.00 m above the last ground report, allowed "));

        // A landing there from a jump's span is held to the jump's rise.
        var jumper = Walked(Motion(Blocks), x: 0.5f);
        Assert.Equal(MotionOutcome.Taken, jumper.Step(0.2f, MotorKind.Air, ticks: 8, dy: 1f).Outcome);
        Assert.Equal(MotionLimit.Climb, jumper.Step(0.5f, motor, ticks: 15, dy: 2f).Broken);
    }

    [Fact]
    public void An_aerial_attack_falls_slowly_and_a_reaction_the_server_holds_may_hang()
    {
        // An aerial attack lasting 40 ticks: it falls slowly from the top, then as usual.
        var bot = AtTheTop(Motion(Flat, Aerials));
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "air").Outcome);
        for (var i = 0; i < 39; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, dy: -0.025f).Outcome);
        for (var t = 1; bot.Y > 0; t++)
        {
            var drop = Math.Min(Movement.Gravity * Movement.FallGravityMultiplier * t / 60f, Movement.MaxFallSpeed) / 60f;
            Assert.Equal(MotionOutcome.Taken, bot.Step(0.05f, MotorKind.Air, dy: -Math.Min(drop, bot.Y)).Outcome);
        }

        // A knockdown the server holds keeps its pose off the floor through its ticks.
        var motion = Motion(Flat);
        var knocked = AtTheTop(motion);
        motion.Hitstun(knocked.Id, new ReactionState(ReactionKind.Knockdown, knocked.Own + 1, 0, 1, 0, 1.5f, 12, 60), knocked.Server);
        for (var i = 0; i < 50; i++) Assert.Equal(MotionOutcome.Taken, knocked.Step(0, MotorKind.Other).Outcome);
    }

    [Fact]
    public void Air_on_the_floor_past_its_few_ticks_loses_the_air_cap()
    {
        // 10 m/s: over the walk cap with its slack (7.5), under the air cap's (15).
        var step = 10f / 60f;
        var bot = Walked(Motion(Flat));
        for (var i = 0; i < Tuning.AirOnFloorTicks; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(step, MotorKind.Air, dy: i == 0 ? 0.05f : 0).Outcome);
        // Its speed then falls at the ground's rate down to the walk cap, as any speed outside an action does.
        Assert.Equal(MotionLimit.Speed, FirstForced(15, _ => bot.Step(step, MotorKind.Air))?.Broken);

        // With no floor known, nothing tells the floor from the air.
        var unknown = Walked(Motion(null));
        for (var i = 0; i <= Tuning.AirOnFloorTicks; i++) Assert.Equal(MotionOutcome.Taken, unknown.Step(step, MotorKind.Air, dy: i == 0 ? 0.05f : 0).Outcome);
    }

    [Fact]
    public void A_dodges_speed_carried_into_air_on_the_floor_ends_after_its_few_ticks_and_one_a_hair_off_the_take_off_keeps_it_without_the_floor()
    {
        MotionBot Dodged(DungeonMotion motion)
        {
            var bot = Walked(motion);
            Assert.Equal(MotionOutcome.Taken, bot.Step(0, presses: [CommandKind.Dodge]).Outcome);
            for (var i = 0; i < 3; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.3f, MotorKind.Dodge, start: i == 0 ? StartKind.Dodge : null).Outcome);
            return bot;
        }
        var floor = Dodged(Motion(Flat));
        for (var i = 0; i < Tuning.AirOnFloorTicks; i++) Assert.Equal(MotionOutcome.Taken, floor.Step(0.3f, MotorKind.Air, dy: i == 0 ? 0.001f : 0).Outcome);
        Assert.Equal(MotionLimit.Speed, FirstForced(15, _ => floor.Step(0.3f, MotorKind.Air))?.Broken);

        var unknown = Dodged(Motion(null));
        for (var i = 0; i < 30; i++) Assert.Equal(MotionOutcome.Taken, unknown.Step(0.3f, MotorKind.Air, dy: i == 0 ? 0.001f : 0).Outcome);
    }

    [Fact]
    public void An_other_state_with_no_reaction_the_server_holds_gets_the_walk_cap()
    {
        var step = Tuning.OtherSpeedCap / 60f;
        var bot = Walked(Motion(Flat));
        Assert.Equal(MotionLimit.Speed, FirstForced(10, _ => bot.Step(step, MotorKind.Other))?.Broken);

        // A knockdown the server holds: its push (1.5 m) moves at the other state's cap.
        var motion = Motion(Flat);
        var knocked = Walked(motion);
        motion.Hitstun(knocked.Id, new ReactionState(ReactionKind.Knockdown, knocked.Own + 1, 0, 1, 0, 1.5f, 12, 60), knocked.Server);
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, knocked.Step(step, MotorKind.Other).Outcome);
    }

    // An attack "a" committed for 22 ticks.
    private static ActionTiming? Committing(string id) => id == "a" ? new ActionTiming(31, 31, 0, CommitTicks: 22) : null;

    [Theory]
    [InlineData(MotorKind.Knockback)]
    [InlineData(MotorKind.Other)]
    public void A_knockback_or_other_state_with_no_reaction_the_server_holds_breaks_an_attacks_commitment(MotorKind shown)
    {
        var bot = Walked(Motion(Flat, Committing));
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack).Outcome);
        Assert.Equal(MotionLimit.Committed, bot.Step(0.05f, shown).Broken);

        // A reaction the server holds ends the attack: the same state is taken.
        var motion = Motion(Flat, Committing);
        var hit = Walked(motion);
        Assert.Equal(MotionOutcome.Taken, hit.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a").Outcome);
        motion.Hitstun(hit.Id, new ReactionState(ReactionKind.Flinch, hit.Own + 1, 0, 1, 0, 1.2f, 8, 30), hit.Server);
        Assert.Equal(MotionOutcome.Taken, hit.Step(0.05f, shown).Outcome);
    }

    [Fact]
    public void A_dodge_held_by_the_hit_stop_it_deals_may_outlast_its_data_by_the_hit_stop_allowance()
    {
        var bot = Walked(Motion(Flat));
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, presses: [CommandKind.Dodge]).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, MotorKind.Dodge, start: StartKind.Dodge).Outcome);
        var last = Dodge.TotalTicks + Tuning.DodgeSlackTicks + Tuning.DodgeHitStopTicks;
        for (var t = 1; t < last; t++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.01f, MotorKind.Dodge).Outcome);
        Assert.Equal(MotionLimit.DodgeLength, bot.Step(0.01f, MotorKind.Dodge).Broken);
    }

    /// <summary>
    /// The shipped motor on a floor at y 0 that ends at z = -1, over a lower floor 3 m down, its pose and motor state reported every
    /// tick as <c>TownPresenceClient</c> does, with the floor query the server would answer (the capsule's rim, 0.4 m, over the edge).
    /// </summary>
    private sealed class LedgeRun : IMotorActions
    {
        private const float Dt = 1f / 60f;
        public const float LowerFloorY = -3f;
        public const float EdgeZ = -1f;
        private const float Rim = 0.4f;
        private readonly Queue<InputCommand> _dodges = new();
        private readonly List<ReportedInput> _frames = [];
        private readonly List<ReportedStart> _starts = [];
        private Vector3 _position;
        private bool _onFloor = true;
        private bool _jump;
        private uint _sequence;
        private long _tick = 1000;

        public CharacterMotor Motor { get; } = new(new MovementTuning(), 0f, new DodgeTuning());
        public float PeakHorizontalSpeed { get; private set; }
        public bool Landed { get; private set; }
        public long LandedTick { get; private set; } = -1;
        public long Tick => _tick;
        public PresencePose Pose => new(_position.X, _position.Y, _position.Z, 0, PoseState.Moving, PoseFlags.None);

        public static float? Floor(PresencePose p) => p.Z + Rim >= EdgeZ && p.Y >= -0.5f ? 0f : LowerFloorY;

        public bool TryTakeDodge(out InputCommand press) => _dodges.TryDequeue(out press);

        public bool TryTakeJump()
        {
            var jump = _jump;
            _jump = false;
            return jump;
        }

        public void Dodge() => _dodges.Enqueue(new InputCommand(_tick + 1, CommandKind.Dodge, Direction.None, 0, 0));

        public void Jump() => _jump = true;

        /// <summary>One tick: the motor's step, the body's move, and the report the client would send.</summary>
        public PlayerReportMessage Step(Vector2 move, bool jumpHeld = false)
        {
            _tick++;
            var pressed = _dodges.Count > 0;
            var events = Motor.Step(new MotorInput(move, 0f, jumpHeld), _onFloor, this, Dt);
            var wasAbove = _position.Y >= 0f;
            _position += Motor.Velocity * Dt;
            if (!wasAbove && _position.Z > EdgeZ - 0.01f)
            {
                _position.Z = EdgeZ - 0.01f;
                if (Motor.Velocity.Z > 0) Motor.SyncVelocity(Motor.Velocity with { Z = 0 });
            }
            var floor = wasAbove && _position.Z >= EdgeZ ? 0f : LowerFloorY;
            if (_position.Y <= floor && Motor.Velocity.Y <= 0)
            {
                if (floor == LowerFloorY && !Landed) LandedTick = _tick;
                Landed |= floor == LowerFloorY;
                _position.Y = floor;
                _onFloor = true;
                Motor.SyncVelocity(Motor.Velocity with { Y = 0 });
            }
            else _onFloor = false;
            PeakHorizontalSpeed = Math.Max(PeakHorizontalSpeed, new Vector2(Motor.Velocity.X, Motor.Velocity.Z).Length());
            var presses = pressed ? new[] { new ReportedPress(CommandKind.Dodge, Direction.None, 0) } : [];
            _frames.Add(new ReportedInput(_tick, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>(presses)));
            if (_frames.Count > 4) _frames.RemoveAt(0);
            if ((events & MotorEvents.DodgeStarted) != 0) _starts.Add(new ReportedStart(_tick, StartKind.Dodge, ""));
            _starts.RemoveAll(s => s.OwnTick < _frames[0].Tick);
            var kind = ReportKinds.KindOf(Motor.State, false, Motor.IsRunning, Motor.IsHovering);
            return new PlayerReportMessage(++_sequence, _tick, _tick - 6, 0, Pose, kind, MotionFlags.None,
                new ValueList<ReportedInput>(_frames.ToArray()), new ValueList<ReportedStart>(_starts.ToArray()));
        }
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0f, 1f)]
    [InlineData(1f, 0f)]
    public void The_motor_dodging_off_a_ledge_landing_and_jumping_on_the_next_tick_breaks_nothing(float moveX, float moveY)
    {
        var run = new LedgeRun();
        var motion = Motion(LedgeRun.Floor);
        motion.Join(1, run.Pose, run.Tick);
        var move = new Vector2(moveX, moveY);
        MotionResult? broken = null;
        void Send(PlayerReportMessage report)
        {
            var r = motion.Report(1, report, report.OwnTick);
            if (r.Outcome != MotionOutcome.Taken) broken ??= r;
        }
        for (var i = 0; i < 30; i++) Send(run.Step(default));
        run.Dodge();
        var jumped = false;
        for (var i = 0; i < 180; i++)
        {
            if (run.Landed && !jumped && run.Tick == run.LandedTick)
            {
                run.Jump();
                jumped = true;
            }
            Send(run.Step(i < 2 ? new Vector2(0, 1) : move, jumpHeld: jumped));
        }
        Assert.True(run.Landed && jumped, "the run landed on the lower floor and jumped the tick after");
        Assert.True(run.PeakHorizontalSpeed > Tuning.AirSpeedCap * Tuning.SpeedSlack, $"the dodge carried {run.PeakHorizontalSpeed:0.0} m/s");
        Assert.True(broken is null, $"{broken?.Outcome} {broken?.Broken}: {string.Join(" / ", _log)}");
    }

    [Fact]
    public void The_motor_jumping_on_the_floor_walking_and_sprinting_breaks_nothing()
    {
        foreach (var holstered in new[] { false, true })
        {
            var run = new LedgeRun();
            var motion = Motion(LedgeRun.Floor);
            motion.Join(1, run.Pose, run.Tick);
            MotionResult? broken = null;
            // Along +x on the upper floor: walk, jump, land, jump again.
            for (var i = 0; i < 200; i++)
            {
                if (i is 30 or 80 or 81 or 140) run.Jump();
                var r = motion.Report(1, run.Step(new Vector2(1, 0), jumpHeld: i % 50 < 20), run.Tick);
                if (r.Outcome != MotionOutcome.Taken) broken ??= r;
            }
            Assert.True(broken is null, $"{broken?.Outcome} {broken?.Broken}: {string.Join(" / ", _log)}");
        }
    }

    [Fact]
    public void After_a_forced_state_a_client_holds_its_starts_for_the_spacing_left_of_its_newest_ones()
    {
        var builder = new ReportBuilder(Tuning, 0);
        var frame = new ReportedInput(0, 0, 0, 0, HeldButtons.None, 0, new ValueList<ReportedPress>([]));
        var pose = MotionBot.Pose(0);
        PlayerReportMessage Next(long local, params (StartKind, string)[] started) =>
            builder.Next(local, false, null, 6, pose, MotorKind.Walk, MotionFlags.None, frame, started);
        ActionTiming? Actions(string id) => id == "l1" ? new ActionTiming(12, 30, 1f) : null;

        Assert.Equal(default, builder.CarriedHold(Dodge, Actions));
        var first = Next(100, (StartKind.Dodge, ""));
        var own = first.OwnTick;
        Next(101);
        Next(102, (StartKind.Attack, "l1"));
        Next(103);
        // From own tick own + 3: the dodge's spacing (its length less the slack) and the attack's (12 less the slack) are what is left.
        var hold = builder.CarriedHold(Dodge, Actions);
        Assert.Equal(Dodge.TotalTicks - Tuning.DodgeSlackTicks - 3, hold.DodgeTicks);
        Assert.Equal(12 - Tuning.AttackSlackTicks - 1, hold.ActionTicks);
        Assert.True(builder.Next(104, false, null, 6, pose, MotorKind.Walk, MotionFlags.None, frame, []).OwnTick == own + 4);

        // Long after, nothing holds; an id the lookup doesn't know holds the fewest spacing ticks.
        for (var t = 105; t < 200; t++) Next(t);
        Assert.Equal(default, builder.CarriedHold(Dodge, Actions));
        Next(200, (StartKind.Skill, "unknown"));
        Assert.Equal(Tuning.MinAttackSpacingTicks - Tuning.AttackSlackTicks, builder.CarriedHold(Dodge, Actions).ActionTicks);
    }
}
