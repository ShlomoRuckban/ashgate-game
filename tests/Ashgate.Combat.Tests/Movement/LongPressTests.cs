using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Movement;

/// <summary>Long presses in the motor: start, then cancel L1 into the side swing and a forward dodge into the movement skill.</summary>
public class LongPressTests
{
    private const string SideSwingId = "warrior.side_swing";
    private const string ChargeId = "warrior.charge";
    private const string ShortId = "warrior.short";

    private static readonly Vector2 A = new(-1, 0);
    private static readonly Vector2 D = new(1, 0);
    private static readonly Vector2 W = new(0, 1);
    private static readonly Vector2 S = new(0, -1);
    private static readonly ChainStep L1 = new(AttackButton.Left, 1);

    private static SkillData Sanitize(SkillData data) => data.Sanitized(out _);

    private static SkillData SideSwing => Sanitize(Plain(SideSwingId, 6, 4, 20, 240, 15, Hit(6, 9, 20)) with
    {
        Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("A+L"), LongPress = true,
    });

    private static SkillData Charge => Sanitize(Plain(ChargeId, 2, 12, 10, 300, 20, Hit(2, 13, 8)));

    /// <summary>A key-fired skill with no chain window: free 8 ticks after it starts.</summary>
    private static SkillData Short => Sanitize(Plain(ShortId, 2, 2, 4, 600, 5, Hit(2, 3, 5)));

    private sealed class Rig
    {
        public Rig(int maxMp = 100, bool learnSwing = true, bool learnCharge = true, SkillInputTuning? tuning = null)
        {
            IReadOnlyList<SkillData> data = [S0(Rise), SideSwing, Charge, Short];
            foreach (var d in data) Resolved[d.Id] = d.Resolve(1);
            Learned.UnionWith(data.Select(d => d.Id));
            if (!learnSwing) Learned.Remove(SideSwingId);
            if (!learnCharge) Learned.Remove(ChargeId);
            User = new SkillUser(new MpTuning { MaxMp = maxMp, RegenPerSecond = 0 });
            var c = AttackSim.Chain();
            static AttackData With(AttackData a) => a with { CancelledBy = AttackCancels.Dodge | AttackCancels.Skill | AttackCancels.Guard };
            var chains = c with { Left = c.Left.Select(With).ToArray(), Right = c.Right.Select(With).ToArray() };
            Sim = new AttackSim(chains, skills: buffer => new BufferedSkillActions(buffer,
                new SkillInput(data, id => Learned.Contains(id) && Resolved.TryGetValue(id, out var s) ? s : null, tuning ?? new SkillInputTuning()),
                User, slot => Slots.GetValueOrDefault(slot), movementSkillId: ChargeId));
        }

        private static SkillData S0(SkillData data) => data.Sanitized(out _);

        public Dictionary<string, ResolvedSkill> Resolved { get; } = [];

        public HashSet<string> Learned { get; } = [];

        public Dictionary<int, string> Slots { get; } = new() { [1] = ShortId, [2] = SideSwingId, [3] = ChargeId };

        public SkillUser User { get; }

        public AttackSim Sim { get; }

        public CharacterMotor Motor => Sim.Motor;

        /// <summary>LMB clicked with <paramref name="move"/> held and kept held; returns the click's tick.</summary>
        public long HoldClick(Vector2 move, CommandKind button = CommandKind.AttackLeft)
        {
            Sim.HoldAttack = true;
            Sim.Tick(move, 0f, button);
            return Sim.Now;
        }

        /// <summary>Shift pressed with <paramref name="move"/> held and kept held; returns the press's tick.</summary>
        public long HoldDodge(Vector2 move)
        {
            Sim.HoldDodge = true;
            Sim.Tick(move, 0f, CommandKind.Dodge);
            return Sim.Now;
        }

        /// <summary>Ticks with <paramref name="move"/> held (buttons as they are) until <see cref="AttackSim.Now"/> is <paramref name="tick"/>.</summary>
        public void HoldUntil(long tick, Vector2 move)
        {
            while (Sim.Now < tick) Sim.Tick(move, 0f);
        }
    }

    // The side swing

    [Theory]
    [InlineData(-1f, Direction.Left)]
    [InlineData(1f, Direction.Right)]
    public void LMB_held_18_ticks_with_a_side_cancels_L1_into_the_side_swing_on_exactly_that_tick(float x, Direction side)
    {
        var r = new Rig();
        var move = new Vector2(x, 0);
        var l1 = r.HoldClick(move);
        Assert.Equal([(l1, L1)], r.Sim.Starts());
        r.HoldUntil(l1 + 16, move);
        Assert.Empty(r.Sim.SkillStarts());

        var e = r.Sim.Tick(move, 0f);

        Assert.Equal([(l1 + 17, SideSwingId)], r.Sim.SkillStarts());
        Assert.True(e.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(0, r.Motor.Chain.Tick);
        Assert.Null(r.Motor.Chain.Step);
        Assert.Equal(side, r.Motor.SkillSide);
        Assert.Equal(85, r.User.Mp.Current);
        Assert.Equal(240, r.User.Cooldowns.TicksLeft(SideSwingId));
    }

    [Fact]
    public void LMB_held_17_ticks_with_A_is_a_plain_L1()
    {
        var r = new Rig();
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 16, A);
        r.Sim.HoldAttack = false;
        r.HoldUntil(l1 + 40, A);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.Equal([(l1, L1)], r.Sim.Starts());
        Assert.True(r.Sim.At(l1 + 19).Events.HasFlag(MotorEvents.AttackEnded));
        Assert.Equal(0, r.User.Cooldowns.TicksLeft(SideSwingId));
    }

    [Fact]
    public void LMB_held_with_no_direction_is_a_plain_L1_and_the_chain_goes_on_as_today()
    {
        var r = new Rig();
        var l1 = r.HoldClick(Vector2.Zero);
        r.HoldUntil(l1 + 30, Vector2.Zero);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.Equal([(l1, L1)], r.Sim.Starts());

        // A fresh click chains as before.
        r.Sim.HoldAttack = false;
        var next = r.HoldClick(Vector2.Zero);
        r.Sim.HoldAttack = false;
        r.Sim.IdleUntil(next + 8);
        r.Sim.Tick(CommandKind.AttackLeft);
        Assert.Equal([(l1, L1), (next, L1), (next + 9, new ChainStep(AttackButton.Left, 2))], r.Sim.Starts());
    }

    [Fact]
    public void A_pressed_only_after_the_click_is_a_plain_L1()
    {
        var r = new Rig();
        var l1 = r.HoldClick(Vector2.Zero);
        r.HoldUntil(l1 + 30, A);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void LMB_released_before_the_threshold_is_a_plain_L1_even_when_pressed_again()
    {
        var r = new Rig();
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 9, A);
        r.Sim.HoldAttack = false;
        r.Sim.Tick(A, 0f);
        r.Sim.HoldAttack = true;
        r.HoldUntil(l1 + 30, A);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    public void The_side_must_still_be_held_at_the_threshold(float xAtThreshold)
    {
        var r = new Rig();
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 16, A);
        r.Sim.Tick(new Vector2(xAtThreshold, 0), 0f);
        r.HoldUntil(l1 + 30, A);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void The_threshold_counts_from_L1s_first_tick_not_from_the_click()
    {
        // The click waits behind a key-fired skill with no chain window, which ends 8 ticks after it starts.
        var r = new Rig();
        Assert.True(r.Sim.Key(1).HasFlag(MotorEvents.SkillStarted));
        var skill = r.Sim.Now;
        r.Sim.Tick();
        r.HoldClick(A);
        var click = r.Sim.Now;
        r.HoldUntil(skill + 40, A);

        var l1 = r.Sim.Starts().Single().Tick;
        Assert.Equal(skill + 8, l1);
        Assert.Equal([(skill, ShortId), (l1 + 17, SideSwingId)], r.Sim.SkillStarts());
        Assert.NotEqual(click + 17, l1 + 17);
    }

    [Fact]
    public void The_side_swing_uses_up_its_waiting_key_so_no_fallback_click_follows()
    {
        // The swing's key pressed on the threshold tick would meet the swing's new cooldown and fall back to a click.
        var r = new Rig();
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 16, A);
        r.Sim.Key(2, A);
        Assert.Equal([(l1 + 17, SideSwingId)], r.Sim.SkillStarts());

        r.Sim.HoldAttack = false;
        r.Sim.Tick();
        Assert.False(r.Sim.HasWaitingClick);
        r.Sim.IdleUntil(l1 + 70);
        Assert.Equal([(l1, L1)], r.Sim.Starts());
    }

    [Fact]
    public void An_L1_out_of_a_skills_chain_window_qualifies()
    {
        var r = new Rig();
        r.Sim.Tick(S, 0f, CommandKind.AttackLeft);
        var rise = r.Sim.Now;
        Assert.Equal([(rise, "warrior.rise")], r.Sim.SkillStarts());
        r.Sim.IdleUntil(rise + 15);
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 20, A);

        Assert.Equal([(l1, L1)], r.Sim.Starts());
        Assert.Equal([(rise, "warrior.rise"), (l1 + 17, SideSwingId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void An_L2_held_past_the_threshold_is_no_side_swing()
    {
        var r = new Rig();
        r.Sim.Tick(CommandKind.AttackLeft);
        var l1 = r.Sim.Now;
        r.Sim.IdleUntil(l1 + 7);
        var l2 = r.HoldClick(A);
        r.HoldUntil(l2 + 30, A);

        Assert.Equal([(l1, L1), (l2, new ChainStep(AttackButton.Left, 2))], r.Sim.Starts());
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void A_second_click_starting_L2_ends_the_long_press_even_if_LMB_never_reads_released()
    {
        // Released and pressed again between two ticks: LMB reads held on every tick.
        var r = new Rig();
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 7, A);
        r.Sim.Tick(A, 0f, CommandKind.AttackLeft);
        r.HoldUntil(l1 + 30, A);

        Assert.Equal([(l1, L1), (l1 + 8, new ChainStep(AttackButton.Left, 2))], r.Sim.Starts());
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void An_RMB_step_held_past_the_threshold_is_no_side_swing()
    {
        var r = new Rig();
        var r1 = r.HoldClick(A, CommandKind.AttackRight);
        r.HoldUntil(r1 + 30, A);

        Assert.Equal([(r1, new ChainStep(AttackButton.Right, 1))], r.Sim.Starts());
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void An_aerial_attack_held_past_the_threshold_is_no_side_swing()
    {
        var r = new Rig();
        r.Sim.HoldJump = true;
        r.Sim.Tick(CommandKind.Jump);
        r.Sim.Tick();
        var air = r.HoldClick(A);
        r.HoldUntil(air + 30, A);

        Assert.Equal([(air, 1)], r.Sim.AirStarts());
        Assert.Empty(r.Sim.SkillStarts());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_held_press_on_cooldown_or_short_of_mp_does_not_cancel_or_fall_back(bool shortMp)
    {
        var r = new Rig(maxMp: shortMp ? 10 : 100);
        if (!shortMp) r.User.Cooldowns.Start(SideSwingId, 600);
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 40, A);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.Equal([(l1, L1)], r.Sim.Starts());
        Assert.True(r.Sim.At(l1 + 19).Events.HasFlag(MotorEvents.AttackEnded));
    }

    [Fact]
    public void Unlearned_a_long_press_is_a_plain_L1()
    {
        var r = new Rig(learnSwing: false);
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 40, A);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.Equal([(l1, L1)], r.Sim.Starts());
    }

    [Fact]
    public void A_dodge_on_the_threshold_tick_wins_and_ends_the_long_press()
    {
        var r = new Rig();
        var l1 = r.HoldClick(A);
        r.HoldUntil(l1 + 16, A);
        r.Sim.Tick(A, 0f, CommandKind.Dodge);
        r.HoldUntil(l1 + 50, A);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.True(r.Sim.At(l1 + 17).Events.HasFlag(MotorEvents.DodgeStarted));
    }

    [Fact]
    public void A_12_tick_threshold_from_the_tuning_moves_the_cancel_earlier()
    {
        var r = new Rig(tuning: new SkillInputTuning { LongPressTicks = 12 });
        var l1 = r.HoldClick(D);
        r.HoldUntil(l1 + 18, D);

        Assert.Equal([(l1 + 11, SideSwingId)], r.Sim.SkillStarts());
    }

    // The movement skill on a long forward dodge

    [Fact]
    public void Shift_and_W_held_past_the_threshold_cancel_the_dodge_into_the_movement_skill_on_that_tick()
    {
        var r = new Rig();
        var dodge = r.HoldDodge(W);
        Assert.True(r.Sim.At(dodge).Events.HasFlag(MotorEvents.DodgeStarted));
        r.HoldUntil(dodge + 16, W);
        Assert.Empty(r.Sim.SkillStarts());

        var e = r.Sim.Tick(W, 0f);

        Assert.Equal([(dodge + 17, ChargeId)], r.Sim.SkillStarts());
        Assert.True(e.HasFlag(MotorEvents.DodgeEnded));
        Assert.Equal(MotorState.Attacking, r.Motor.State);
        Assert.Equal(-1, r.Motor.DodgeTick);
        Assert.Equal(MoveMath.YawOf(r.Motor.DodgeDirection), r.Motor.Yaw, 4);
        Assert.Equal(Direction.None, r.Motor.SkillSide);
        Assert.Equal(80, r.User.Mp.Current);
    }

    [Fact]
    public void The_charge_uses_up_its_waiting_key_so_no_fallback_click_follows()
    {
        // A charge key pressed mid-dodge waits; once the long press starts the charge it would fall back on the cooldown.
        var r = new Rig();
        var dodge = r.HoldDodge(W);
        r.HoldUntil(dodge + 8, W);
        r.Sim.Key(3, W);
        r.HoldUntil(dodge + 17, W);
        Assert.Equal([(dodge + 17, ChargeId)], r.Sim.SkillStarts());

        r.Sim.HoldDodge = false;
        r.Sim.Tick();
        Assert.False(r.Sim.HasWaitingClick);
        r.Sim.IdleUntil(dodge + 70);
        Assert.Empty(r.Sim.Starts());
        Assert.Single(r.Sim.SkillStarts());
    }

    [Fact]
    public void W_following_Shift_inside_the_direction_lenience_counts_from_the_dodges_first_tick()
    {
        var r = new Rig();
        var dodge = r.HoldDodge(Vector2.Zero);
        r.Sim.Tick(Vector2.Zero, 0f);
        r.HoldUntil(dodge + 16, W);
        Assert.False(r.Motor.DodgeIsBackstep);
        r.Sim.Tick(W, 0f);

        Assert.Equal([(dodge + 17, ChargeId)], r.Sim.SkillStarts());
    }

    [Fact]
    public void W_after_the_direction_lenience_is_a_backstep_and_no_charge()
    {
        var r = new Rig();
        var dodge = r.HoldDodge(Vector2.Zero);
        r.HoldUntil(dodge + r.Motor.Dodge.DirectionLenienceTicks, Vector2.Zero);
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void Shift_and_W_held_shorter_than_the_threshold_or_released_is_a_normal_dodge()
    {
        var r = new Rig();
        var dodge = r.HoldDodge(W);
        r.HoldUntil(dodge + 16, W);
        r.Sim.HoldDodge = false;
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.True(r.Sim.At(dodge + r.Motor.Dodge.TotalTicks).Events.HasFlag(MotorEvents.DodgeEnded));
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0f, -1f)]
    [InlineData(1f, 0f)]
    public void The_charge_needs_W_still_held_at_the_threshold(float x, float y)
    {
        var r = new Rig();
        var dodge = r.HoldDodge(W);
        r.HoldUntil(dodge + 16, W);
        r.Sim.Tick(new Vector2(x, y), 0f);
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Theory]
    [InlineData(0f, -1f)]
    [InlineData(1f, 0f)]
    public void A_side_or_back_dodge_held_long_is_no_charge(float x, float y)
    {
        var r = new Rig();
        var move = new Vector2(x, y);
        var dodge = r.HoldDodge(move);
        r.HoldUntil(dodge + 16, move);
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
    }

    [Fact]
    public void A_W_D_diagonal_counts_as_W()
    {
        var r = new Rig();
        var diagonal = Vector2.Normalize(new Vector2(1, 1));
        var dodge = r.HoldDodge(diagonal);
        r.HoldUntil(dodge + 17, diagonal);

        Assert.Equal([(dodge + 17, ChargeId)], r.Sim.SkillStarts());
        // Along the diagonal dodge, not the camera's forward an attack would face.
        Assert.Equal(MoveMath.YawOf(r.Motor.DodgeDirection), r.Motor.Yaw, 4);
        Assert.NotEqual(0f, r.Motor.Yaw, 2);
    }

    [Fact]
    public void In_the_air_a_long_dodge_never_charges()
    {
        // The dodge carries the body off the floor's edge before the threshold.
        var r = new Rig();
        r.Sim.FloorEndsAtZ = -1.5f;
        var dodge = r.HoldDodge(W);
        r.HoldUntil(dodge + 16, W);
        Assert.Equal(MotorState.Dodging, r.Motor.State);
        Assert.True(r.Sim.Position.Y < 0f);
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.True(r.Sim.At(dodge + r.Motor.Dodge.TotalTicks).Events.HasFlag(MotorEvents.DodgeEnded));
    }

    [Fact]
    public void Unlearned_a_long_forward_dodge_runs_its_full_length()
    {
        var r = new Rig(learnCharge: false);
        var dodge = r.HoldDodge(W);
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
        var ended = r.Sim.Log.Where(l => l.Events.HasFlag(MotorEvents.DodgeEnded)).Select(l => l.Tick);
        Assert.Equal([dodge + r.Motor.Dodge.TotalTicks], ended);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_long_forward_dodge_on_cooldown_or_short_of_mp_runs_its_full_length(bool shortMp)
    {
        var r = new Rig(maxMp: shortMp ? 15 : 100);
        if (!shortMp) r.User.Cooldowns.Start(ChargeId, 600);
        var dodge = r.HoldDodge(W);
        r.HoldUntil(dodge + 30, W);

        Assert.Empty(r.Sim.SkillStarts());
        Assert.True(r.Sim.At(dodge + r.Motor.Dodge.TotalTicks).Events.HasFlag(MotorEvents.DodgeEnded));
    }

    [Fact]
    public void Without_a_movement_skill_a_long_forward_dodge_is_a_dodge()
    {
        var sim = new AttackSim(AttackSim.Chain(), skills: buffer => new BufferedSkillActions(buffer,
            new SkillInput([Charge], id => Charge.Resolve(1), new SkillInputTuning()), new SkillUser(new MpTuning())));
        sim.HoldDodge = true;
        sim.Tick(W, 0f, CommandKind.Dodge);
        var dodge = sim.Now;
        while (sim.Now < dodge + 30) sim.Tick(W, 0f);

        Assert.Empty(sim.SkillStarts());
    }
}
