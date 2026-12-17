using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Attacks;

namespace Ashgate.Combat.Tests.Movement;

/// <summary>
/// The movement skill's run (the shield charge's second phase): held past the charge's last active tick it goes on at the
/// charge's speed with no super armor and no more MP, until the keys are released, an action starts, a hit lands, a halt or
/// the floor ends; from a skillbar key, that key or W keeps it going.
/// </summary>
public class MovementSkillRunTests
{
    private const string ChargeId = "warrior.charge";
    private const string PokeId = "warrior.poke";
    private const int Slot = 3;
    private const int PokeSlot = 4;
    private const int RecoveryTicks = 8;

    private static readonly Vector2 W = new(0, 1);

    // 5 m over ticks 0-19 is 15 m/s.
    private const float ChargeSpeed = 5f / 20f * 60f;

    /// <summary>28 ticks, 5 m along the facing over ticks 0-19 with super armor, then the run (a blast every 10 ticks); cooldown 30.</summary>
    private static SkillData Charge(bool run = true, int recovery = RecoveryTicks, bool sanitize = true)
    {
        var data = ChargeData(run, recovery);
        return sanitize ? data.Sanitized(out _) : data;
    }

    private static SkillData ChargeData(bool run, int recovery) => new SkillData
    {
        Id = ChargeId, Role = SkillRole.Movement, StartsOn = SkillStart.Ground, MpCost = 10, CooldownTicks = 30,
        Frames = new AttackData
        {
            StartupTicks = 2, ActiveTicks = 18, RecoveryTicks = recovery, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None,
            CancelledBy = AttackCancels.None, LungeDistance = 0f, MoveSpeedFactor = 0f, TurnSpeedFactor = 0f, Damage = 0,
        },
        Moves = [new SkillMove { Ticks = new(0, 19), Distance = 5f }],
        SuperArmorWindow = new(0, 19),
        KeepsSuperArmorWhenHalted = true,
        RunBlast = run ? new SkillHit { Window = new(0, 0), Damage = 2, KnockbackDistance = 2f, Mode = KnockbackMode.Aside } : null,
        RunBlastIntervalTicks = 10,
    };

    private static SkillData Poke() => new SkillData { Id = PokeId, MpCost = 5, CooldownTicks = 60, Hits = [new SkillHit()] }.Sanitized(out _);

    private sealed class Rig
    {
        public Rig(bool run = true, int recovery = RecoveryTicks, bool sanitize = true)
        {
            var charge = Charge(run, recovery, sanitize);
            var poke = Poke();
            User = new SkillUser(new MpTuning { MaxMp = 100, RegenPerSecond = 0 });
            Sim = new AttackSim(AttackSim.Chain(), skills: buffer => new BufferedSkillActions(buffer,
                new SkillInput([charge, poke], id => id == ChargeId ? charge.Resolve(1) : id == PokeId ? poke.Resolve(1) : null, new SkillInputTuning()),
                User, slot => slot switch { Slot => ChargeId, PokeSlot => PokeId, _ => null }, movementSkillId: ChargeId));
        }

        public SkillUser User { get; }

        public AttackSim Sim { get; }

        public CharacterMotor Motor => Sim.Motor;

        public Vector2 Ground => new(Motor.Velocity.X, Motor.Velocity.Z);

        public bool InCharge => Motor.State == MotorState.Attacking && Motor.Chain.Skill?.Id == ChargeId;

        /// <summary>W and Shift held from a dodge press: the charge starts on the dodge's tick 17. Returns the charge's first tick.</summary>
        public long LongDodgeCharge()
        {
            Sim.HoldDodge = true;
            Sim.Tick(W, 0f, CommandKind.Dodge);
            var dodge = Sim.Now;
            while (Sim.Now < dodge + 17) Sim.Tick(W, 0f);
            Assert.Equal([(dodge + 17, ChargeId)], Sim.SkillStarts());
            return dodge + 17;
        }

        /// <summary>Ticks with <paramref name="move"/> held until the charge's tick <paramref name="chargeTick"/> (from <paramref name="start"/>).</summary>
        public void Until(long start, int chargeTick, Vector2 move)
        {
            while (Sim.Now < start + chargeTick) Sim.Tick(move, 0f);
        }
    }

    private static void AssertRunning(Rig r)
    {
        Assert.True(r.Motor.IsRunning, $"running on {r.Sim.Now}: state {r.Motor.State}, tick {r.Motor.Chain.Tick}");
        Assert.False(r.Motor.HasSuperArmor);
        Assert.Equal(ChargeSpeed, r.Ground.Length(), 3);
        Assert.True(Vector2.Dot(Vector2.Normalize(r.Ground), MoveMath.ToWorld(W, 0f)) > 0.9999f, $"{r.Ground} goes forward");
    }

    /// <summary>After the run's last tick: <see cref="RecoveryTicks"/> ticks standing still in the skill's recovery, then free.</summary>
    private static void AssertWholeRecovery(Rig r, Vector2 move)
    {
        for (var i = 0; i < RecoveryTicks; i++)
        {
            Assert.True(r.InCharge && !r.Motor.IsRunning, $"recovery tick {i}: state {r.Motor.State}, running {r.Motor.IsRunning}");
            Assert.Equal(AttackPhase.Recovery, r.Motor.Chain.Phase);
            Assert.Equal(Vector2.Zero, r.Ground);
            r.Sim.Tick(move, 0f);
        }
        Assert.False(r.InCharge);
    }

    [Fact]
    public void Held_W_and_Shift_past_the_charge_keep_it_running_at_the_charge_speed_with_no_super_armor_and_no_more_mp()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        var mp = r.User.Mp.Current;
        Assert.Equal(90, mp);
        r.Until(start, 19, W);
        Assert.True(r.Motor.HasSuperArmor);
        Assert.False(r.Motor.IsRunning);

        for (var i = 0; i < 120; i++)
        {
            r.Sim.Tick(W, 0f);
            AssertRunning(r);
            Assert.Equal(i, r.Motor.RunTick);
            // The chain holds on the first recovery tick, past the hit's and the super armor's windows.
            Assert.Equal(20, r.Motor.Chain.Tick);
        }
        Assert.Equal(mp, r.User.Mp.Current);
        Assert.Single(r.Sim.SkillStarts());
    }

    /// <summary>After a run as long as the recovery (here 10 ticks), letting go of Shift or W frees the Warrior on that tick, at run speed at most.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Releasing_Shift_or_W_after_the_run_lasted_the_recovery_frees_at_once(bool releaseShift)
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);
        AssertRunning(r);

        if (releaseShift) r.Sim.HoldDodge = false;
        var events = r.Sim.Tick(releaseShift ? W : Vector2.Zero, 0f);

        Assert.True(events.HasFlag(MotorEvents.AttackEnded), $"{events}");
        Assert.False(r.InCharge);
        Assert.True(r.Ground.Length() <= r.Motor.Tuning.RunSpeed + 1e-3f, $"{r.Ground.Length()} m/s");
    }

    /// <summary>
    /// Released on the charge's tick 21, 23 or 26 (after 1, 3 or 6 run ticks): the Warrior stands in the recovery and is free on
    /// the charge's tick 28, where the recovery would have ended without the run.
    /// </summary>
    [Theory]
    [InlineData(21)]
    [InlineData(23)]
    [InlineData(26)]
    public void Releasing_early_leaves_only_the_recovery_the_run_had_not_covered(int releaseOnChargeTick)
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, releaseOnChargeTick - 1, W);
        r.Sim.HoldDodge = false;
        while (r.Sim.Now < start + 27)
        {
            r.Sim.Tick(W, 0f);
            Assert.True(r.InCharge && !r.Motor.IsRunning, $"in the recovery on the charge's tick {r.Sim.Now - start}");
            Assert.Equal(Vector2.Zero, r.Ground);
        }
        r.Sim.Tick(W, 0f);
        Assert.False(r.InCharge);
    }

    /// <summary>Shift let go on the run's tick 12, a click 4 ticks later starts L1 on its tick: the Warrior is free.</summary>
    [Fact]
    public void A_click_after_a_late_release_starts_L1_at_once()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 31, W);
        r.Sim.HoldDodge = false;
        r.Sim.Tick(W, 0f);
        Assert.False(r.InCharge);
        for (var i = 0; i < 3; i++) r.Sim.Tick(W, 0f);

        var events = r.Sim.Tick(W, 0f, CommandKind.AttackLeft);

        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
    }

    /// <summary>A ledge halt ends the run like a release: after a run as long as the recovery, free on the next tick (a jump goes).</summary>
    [Fact]
    public void A_ledge_halt_after_the_run_lasted_the_recovery_frees_on_the_next_tick()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);
        r.Motor.HaltAtLedge();
        Assert.Equal(Vector2.Zero, r.Ground);
        Assert.True(r.InCharge && !r.Motor.IsRunning);

        var events = r.Sim.Tick(W, 0f, CommandKind.Jump);

        Assert.True(events.HasFlag(MotorEvents.Jumped), $"{events}");
        Assert.False(r.InCharge);
    }

    /// <summary>A ledge halt on the run's tick 2 stands until the charge's tick 28, as a release there would.</summary>
    [Fact]
    public void An_early_ledge_halt_leaves_only_the_recovery_the_run_had_not_covered()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 22, W);
        AssertRunning(r);
        r.Motor.HaltAtLedge();
        while (r.Sim.Now < start + 27)
        {
            r.Sim.Tick(W, 0f);
            Assert.True(r.InCharge, $"in the recovery on the charge's tick {r.Sim.Now - start}");
            Assert.Equal(Vector2.Zero, r.Ground);
        }
        r.Sim.Tick(W, 0f);
        Assert.False(r.InCharge);
    }

    [Fact]
    public void Released_before_the_charge_ends_there_is_no_run_and_the_charge_runs_its_28_ticks()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 10, W);
        r.Sim.HoldDodge = false;
        while (r.Sim.Now < start + 27)
        {
            r.Sim.Tick(W, 0f);
            Assert.False(r.Motor.IsRunning);
        }
        Assert.True(r.InCharge);
        r.Sim.Tick(W, 0f);
        Assert.False(r.InCharge);
    }

    [Fact]
    public void A_skill_without_a_run_blast_never_runs()
    {
        var r = new Rig(run: false);
        var start = r.LongDodgeCharge();
        while (r.Sim.Now < start + 27)
        {
            r.Sim.Tick(W, 0f);
            Assert.False(r.Motor.IsRunning);
        }
        r.Sim.Tick(W, 0f);
        Assert.False(r.InCharge);
    }

    [Fact]
    public void From_a_key_the_key_or_W_keeps_the_run_going_and_releasing_both_ends_it()
    {
        var r = new Rig();
        r.Sim.HoldSlots = RawInput.SkillBit(Slot);
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        var start = r.Sim.Now;
        r.Until(start, 25, Vector2.Zero);
        AssertRunning(r);

        // The key let go with W held: still running.
        r.Sim.HoldSlots = 0;
        for (var i = 0; i < 30; i++)
        {
            r.Sim.Tick(W, 0f);
            AssertRunning(r);
        }

        var events = r.Sim.Tick(Vector2.Zero, 0f);
        Assert.True(events.HasFlag(MotorEvents.AttackEnded), $"{events}");
        Assert.False(r.InCharge);
    }

    [Fact]
    public void From_a_key_tapped_with_nothing_held_there_is_no_run()
    {
        var r = new Rig();
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        var start = r.Sim.Now;
        while (r.Sim.Now < start + 27)
        {
            r.Sim.Tick(Vector2.Zero, 0f);
            Assert.False(r.Motor.IsRunning);
        }
        r.Sim.Tick(Vector2.Zero, 0f);
        Assert.False(r.InCharge);
    }

    [Fact]
    public void A_click_in_the_run_starts_L1_at_once_carrying_run_speed()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        var events = r.Sim.Tick(W, 0f, CommandKind.AttackLeft);

        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
        Assert.False(r.Motor.IsRunning);
        // Like an attack out of a run: at most run-speed momentum, braking.
        Assert.InRange(r.Ground.Length(), 0.1f, r.Motor.Tuning.RunSpeed);
    }

    [Fact]
    public void Another_skill_key_in_the_run_starts_that_skill_at_once()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        r.Sim.Key(PokeSlot, W);

        Assert.Equal(PokeId, r.Sim.SkillStarts()[^1].Skill);
        Assert.Equal(r.Sim.Now, r.Sim.SkillStarts()[^1].Tick);
        Assert.False(r.Motor.IsRunning);
    }

    [Fact]
    public void A_jump_in_the_run_goes_up_at_once()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        var events = r.Sim.Tick(W, 0f, CommandKind.Jump);

        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.True(events.HasFlag(MotorEvents.AttackEnded));
        Assert.Equal(MotorState.Airborne, r.Motor.State);
        Assert.True(r.Motor.Velocity.Y > 0f);
        Assert.False(r.Motor.Chain.IsAttacking);
    }

    // Letting W go after take-off keeps the most speed (air deceleration is gentler than air control toward run speed).
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_jump_out_of_the_run_goes_no_further_than_a_holstered_sprint_jump(bool holdW)
    {
        float JumpDistance(AttackSim sim)
        {
            var from = sim.Position;
            sim.Tick(W, 0f, CommandKind.Jump);
            for (var i = 0; i < 300 && sim.Motor.State == MotorState.Airborne; i++) sim.Tick(holdW ? W : default, 0f);
            Assert.NotEqual(MotorState.Airborne, sim.Motor.State);
            return new Vector2(sim.Position.X - from.X, sim.Position.Z - from.Z).Length();
        }

        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);
        Assert.True(r.Motor.IsRunning);
        var fromRun = JumpDistance(r.Sim);

        var sprint = new AttackSim(AttackSim.Chain());
        sprint.Tick(CommandKind.Holster);
        Assert.True(sprint.Motor.Holstered);
        for (var i = 0; i < 120; i++) sprint.Tick(W, 0f);
        var fromSprint = JumpDistance(sprint);

        Assert.True(fromRun <= fromSprint + 0.01f, $"run jump {fromRun:0.00} m, sprint jump {fromSprint:0.00} m");
    }

    [Fact]
    public void The_guard_in_the_run_goes_up_at_once()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        r.Sim.GuardHeld = true;
        var events = r.Sim.Tick(W, 0f, CommandKind.Guard);

        Assert.True(events.HasFlag(MotorEvents.GuardStarted));
        Assert.True(events.HasFlag(MotorEvents.AttackEnded));
        Assert.True(r.Motor.IsGuarding);
        Assert.True(r.Ground.Length() <= r.Motor.Tuning.RunSpeed + 1e-3f, $"{r.Ground.Length()} m/s");

        // A tapped Q hands back no more than that either.
        r.Sim.GuardHeld = false;
        r.Sim.Tick(W, 0f);
        Assert.False(r.Motor.IsGuarding);
        Assert.True(r.Ground.Length() <= r.Motor.Tuning.RunSpeed + 1e-3f, $"{r.Ground.Length()} m/s after the guard");
    }

    [Fact]
    public void A_dodge_in_a_key_fired_run_starts_at_once()
    {
        var r = new Rig();
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        var start = r.Sim.Now;
        r.Until(start, 30, W);
        AssertRunning(r);

        var events = r.Sim.Tick(W, 0f, CommandKind.Dodge);

        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        Assert.True(events.HasFlag(MotorEvents.AttackEnded));
        Assert.Equal(MotorState.Dodging, r.Motor.State);
        // Its startup brakes from at most run speed, as the guard and an attack out of the run.
        Assert.True(r.Ground.Length() <= r.Motor.Tuning.RunSpeed + 1e-3f, $"{r.Ground.Length()} m/s");
    }

    [Fact]
    public void A_landed_hit_in_the_run_ends_it_with_its_reaction()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        var reaction = r.Motor.TakeHit(HitOutcome.Hit, new Vector2(1, 0), new HitReaction(0, 0.5f, 8), 1f / 60f);

        Assert.Equal(MotorEvents.Flinched | MotorEvents.AttackEnded, reaction);
        Assert.Equal(MotorState.Flinching, r.Motor.State);
        Assert.False(r.Motor.IsRunning);
        r.Sim.Tick(W, 0f);
        // The knockback pushes the body sideways (+X), not along the run.
        Assert.True(r.Motor.Velocity.X > 1f && MathF.Abs(r.Motor.Velocity.Z) < 1e-4f, $"{r.Motor.Velocity}");
    }

    [Fact]
    public void A_halt_in_the_run_ends_it_into_the_whole_recovery_with_no_super_armor()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        r.Motor.HaltSkillMoves();

        Assert.False(r.Motor.IsRunning);
        Assert.Equal(Vector2.Zero, r.Ground);
        Assert.False(r.Motor.HasSuperArmor);
        r.Sim.Tick(W, 0f);
        AssertWholeRecovery(r, W);
    }

    [Fact]
    public void Six_run_ticks_in_a_row_against_a_wall_under_half_the_run_speed_end_it_into_the_whole_recovery()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);
        const float step = 5f / 20f;

        // A good tick between stalls starts the count again.
        for (var i = 0; i < 5; i++)
        {
            r.Sim.Tick(W, 0f);
            r.Motor.TrackRunProgress(step * 0.49f, true);
        }
        r.Sim.Tick(W, 0f);
        r.Motor.TrackRunProgress(step * 0.5f, true);
        for (var i = 0; i < 5; i++)
        {
            r.Sim.Tick(W, 0f);
            r.Motor.TrackRunProgress(0f, true);
        }
        AssertRunning(r);

        r.Sim.Tick(W, 0f);
        r.Motor.TrackRunProgress(0f, true);

        Assert.False(r.Motor.IsRunning);
        Assert.True(r.InCharge);
        Assert.Equal(Vector2.Zero, r.Ground);
        r.Sim.Tick(W, 0f);
        AssertWholeRecovery(r, W);
    }

    [Fact]
    public void A_run_skill_with_no_recovery_ends_instead_of_running()
    {
        // Unsanitized: the sanitizer drops the blast of such a skill, so the motor must cope on its own.
        var r = new Rig(recovery: 0, sanitize: false);
        var start = r.LongDodgeCharge();
        r.Until(start, 25, W);

        Assert.False(r.InCharge);
        Assert.False(r.Motor.IsRunning);
        Assert.Equal(MotorState.Grounded, r.Motor.State);
    }

    [Fact]
    public void Slow_ticks_without_a_block_never_stall_the_run()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);

        for (var i = 0; i < 30; i++)
        {
            r.Sim.Tick(W, 0f);
            r.Motor.TrackRunProgress(0f, false);
        }

        AssertRunning(r);
    }

    /// <summary>The blast (window 0-0, every 10 ticks) starts and is live on run ticks 0, 10 and 20 only, and never outside the run.</summary>
    [Fact]
    public void The_run_blast_is_live_and_starts_on_its_window_every_interval()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 19, W);
        Assert.False(r.Motor.IsRunBlastLive);
        Assert.False(r.Motor.RunBlastStartsNow);

        var starts = new List<int>();
        for (var i = 0; i < 30; i++)
        {
            r.Sim.Tick(W, 0f);
            Assert.True(r.Motor.IsRunning);
            Assert.Equal(r.Motor.RunBlastStartsNow, r.Motor.IsRunBlastLive);
            if (r.Motor.RunBlastStartsNow) starts.Add(r.Motor.RunTick);
        }
        Assert.Equal([0, 10, 20], starts);

        r.Sim.HoldDodge = false;
        r.Sim.Tick(W, 0f);
        Assert.False(r.Motor.IsRunBlastLive);
    }

    [Fact]
    public void A_skill_without_a_blast_has_no_live_blast()
    {
        var r = new Rig(run: false);
        Assert.False(r.Motor.IsRunBlastLive);
        Assert.False(r.Motor.RunBlastStartsNow);
    }

    /// <summary>Letting go of the keys and clicking on the same tick starts L1 on that tick, as a click with the keys held does.</summary>
    [Fact]
    public void Releasing_shift_and_clicking_on_the_same_tick_starts_L1_at_once()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);
        AssertRunning(r);

        r.Sim.HoldDodge = false;
        var events = r.Sim.Tick(W, 0f, CommandKind.AttackLeft);

        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.Equal(new ChainStep(AttackButton.Left, 1), r.Motor.Chain.Step);
        Assert.False(r.InCharge);
    }

    /// <summary>
    /// Holding past the charge never skips its recovery: a click, a jump, another skill's key or the guard made on the run's tick 2
    /// waits and starts on its tick 8 (the charge's tick 28), where the recovery would have ended without the run.
    /// </summary>
    [Theory]
    [InlineData(CommandKind.AttackLeft)]
    [InlineData(CommandKind.Jump)]
    [InlineData(CommandKind.Skill)]
    [InlineData(CommandKind.Guard)]
    public void An_exit_pressed_before_the_run_lasted_the_recovery_starts_where_the_recovery_would_have_ended(CommandKind press)
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 21, W);
        Assert.Equal(1, r.Motor.RunTick);

        if (press == CommandKind.Skill) r.Sim.Key(PokeSlot, W);
        else
        {
            r.Sim.GuardHeld = press == CommandKind.Guard;
            r.Sim.Tick(W, 0f, press);
        }
        while (r.Sim.Now < start + 28)
        {
            Assert.True(r.Motor.IsRunning, $"still running on {r.Sim.Now}");
            r.Sim.Tick(W, 0f);
        }

        var at = r.Sim.At(start + 28);
        Assert.False(at.State == MotorState.Attacking && at.Skill == ChargeId, $"the exit started on the charge's tick 28: {at}");
    }

    /// <summary>The same in a key-fired run, for a dodge (Shift is no run key there).</summary>
    [Fact]
    public void A_dodge_pressed_before_the_run_lasted_the_recovery_starts_where_the_recovery_would_have_ended()
    {
        var r = new Rig();
        r.Sim.Key(Slot, Vector2.Zero, 0f);
        var start = r.Sim.Now;
        r.Until(start, 22, W);
        AssertRunning(r);

        r.Sim.Tick(W, 0f, CommandKind.Dodge);
        while (r.Sim.Now < start + 27)
        {
            Assert.True(r.Motor.IsRunning, $"still running on {r.Sim.Now}");
            r.Sim.Tick(W, 0f);
        }
        var events = r.Sim.Tick(W, 0f);

        Assert.True(events.HasFlag(MotorEvents.DodgeStarted), $"dodge on the charge's tick 28: {events}");
    }

    [Fact]
    public void Running_off_the_floor_ends_the_run()
    {
        var r = new Rig();
        var start = r.LongDodgeCharge();
        r.Until(start, 30, W);
        AssertRunning(r);
        // The floor ends just ahead (the run goes -Z).
        r.Sim.FloorEndsAtZ = r.Sim.Position.Z - 0.1f;

        r.Sim.Tick(W, 0f);
        r.Sim.Tick(W, 0f);

        Assert.False(r.Motor.IsRunning);
    }
}
