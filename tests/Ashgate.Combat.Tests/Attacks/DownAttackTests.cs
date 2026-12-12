using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Attacks;

/// <summary>The F down attack in the motor (priority, cancels, holster) and which target states it can hit.</summary>
public class DownAttackTests
{
    private static readonly Vector2 Back = new(0, -1);

    private static AttackData Down(int startup = 4, int active = 3, int recovery = 12) => AttackSim.Attack("DownAttack") with
    {
        StartupTicks = startup, ActiveTicks = active, RecoveryTicks = recovery,
        ChainWindow = TickWindow.None, CancelledBy = AttackCancels.Dodge, CancelWindow = new TickWindow(startup + active, startup + active + recovery - 1),
    };

    private static AttackChainTuning Tuning(AttackCancels basicCancels = AttackCancels.Dodge | AttackCancels.Launcher | AttackCancels.DownAttack, AttackData? down = null)
    {
        var c = AttackSim.Chain();
        AttackData With(AttackData a) => a with { CancelledBy = basicCancels };
        return c with
        {
            Left = c.Left.Select(With).ToArray(),
            Right = c.Right.Select(With).ToArray(),
            Launcher = AttackSim.Attack("Launcher"),
            LauncherCooldownTicks = 60,
            DownAttack = down ?? Down(),
        };
    }

    private static AttackSim Sim(AttackChainTuning? tuning = null) => new(tuning ?? Tuning(), launcher: true, downAttack: true);

    [Fact]
    public void F_while_free_starts_the_down_attack()
    {
        var sim = Sim();
        var events = sim.Tick(CommandKind.DownAttack);
        Assert.True(events.HasFlag(MotorEvents.DownAttackStarted));
        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.False(events.HasFlag(MotorEvents.LauncherStarted));
        Assert.Equal(MotorState.Attacking, sim.Motor.State);
        Assert.True(sim.Motor.Chain.IsDownAttack);
        Assert.False(sim.Motor.Chain.IsLauncher);
        Assert.Null(sim.Motor.Chain.Step);
        Assert.Same(sim.Chains.DownAttack, sim.Motor.Chain.Attack);
        Assert.Equal(0, sim.Motor.LauncherCooldownLeft);
    }

    [Fact]
    public void The_down_attack_has_no_cooldown()
    {
        var sim = Sim();
        sim.Tick(CommandKind.DownAttack);
        var first = sim.Now;
        sim.IdleUntil(first + sim.Chains.DownAttack.TotalTicks - 1);
        sim.Tick(CommandKind.DownAttack);
        Assert.Equal([first, first + sim.Chains.DownAttack.TotalTicks], sim.DownAttacks());
    }

    [Fact]
    public void Without_down_attack_actions_F_does_nothing()
    {
        var sim = new AttackSim(Tuning());
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(sim.Now + 20);
        Assert.Empty(sim.DownAttacks());
        Assert.DoesNotContain(sim.Log, r => r.State == MotorState.Attacking);
    }

    [Fact]
    public void F_in_L1_startup_waits_and_cancels_L1_on_the_cancel_windows_first_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 1);
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(l1 + 12);
        Assert.Equal([l1 + 7], sim.DownAttacks());
        Assert.True(sim.Motor.Chain.IsDownAttack);
    }

    [Fact]
    public void An_attack_the_down_attack_may_not_cancel_runs_out_first()
    {
        var sim = Sim(Tuning(AttackCancels.Dodge | AttackCancels.Launcher));
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 11);
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(l1 + 25);
        // L1 runs ticks 0-18; the press (7 ticks old) starts the down attack on the first free tick.
        Assert.Equal([l1 + 19], sim.DownAttacks());
    }

    [Fact]
    public void F_does_not_cancel_the_launcher_or_itself()
    {
        var sim = Sim();
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var launched = sim.Now;
        // Pressed inside each attack's cancel window (ticks 7-18) and too old once it runs out on tick 19.
        sim.IdleUntil(launched + 7);
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(launched + 30);
        Assert.Empty(sim.DownAttacks());

        sim.Tick(CommandKind.DownAttack);
        var down = sim.Now;
        sim.IdleUntil(down + 7);
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(down + 30);
        Assert.Equal([down], sim.DownAttacks());
    }

    [Fact]
    public void A_press_older_than_the_attack_buffer_when_the_character_is_free_is_dropped()
    {
        var sim = Sim(Tuning(AttackCancels.Dodge));
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 8);
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(l1 + 40);
        Assert.Empty(sim.DownAttacks());
    }

    [Fact]
    public void F_while_holstered_draws_and_down_attacks_on_the_same_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Holster);
        for (var i = 0; i < 30; i++) sim.Tick(Back, 0f);
        Assert.True(sim.Motor.Holstered);

        var events = sim.Tick(Back, 0f, CommandKind.DownAttack);

        Assert.True(events.HasFlag(MotorEvents.DownAttackStarted));
        Assert.True(sim.Motor.Chain.IsDownAttack);
        Assert.Equal(0, sim.Motor.Chain.Tick);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void Holster_and_F_on_the_same_tick_down_attack_and_stay_drawn()
    {
        // Shorter than the holster buffer, so a waiting H would still be live when it ends.
        var sim = Sim(Tuning(down: Down(1, 1, 1)));
        Assert.True(sim.Chains.DownAttack.TotalTicks < sim.Motor.Tuning.JumpBufferTicks);
        var events = sim.Tick(CommandKind.Holster, CommandKind.DownAttack);
        Assert.True(events.HasFlag(MotorEvents.DownAttackStarted));
        sim.IdleUntil(sim.Now + 30);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void A_dodge_wins_over_F_on_the_same_tick()
    {
        var sim = Sim();
        var events = sim.Tick(CommandKind.Dodge, CommandKind.DownAttack);
        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        Assert.False(events.HasFlag(MotorEvents.DownAttackStarted));
    }

    [Fact]
    public void An_F_pressed_with_a_dodge_does_not_fire_after_it()
    {
        // Shorter than the attack buffer, so only the drop keeps the press from firing after it.
        var dodge = new DodgeTuning { StartupTicks = 1, InvulnerableTicks = 1, RecoveryTicks = 1, BufferTicks = 9 };
        var sim = new AttackSim(Tuning(), dodge, launcher: true, downAttack: true);
        sim.Tick(CommandKind.Dodge, CommandKind.DownAttack);
        sim.IdleUntil(sim.Now + 20);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.Empty(sim.DownAttacks());
    }

    [Fact]
    public void The_down_attack_waits_out_the_guard_release_lock()
    {
        var guard = new GuardTuning();
        var sim = new AttackSim(Tuning(), guard: guard, launcher: true, downAttack: true);
        sim.GuardHeld = true;
        sim.Tick(CommandKind.Guard);
        sim.GuardHeld = false;
        sim.Tick();
        Assert.False(sim.Motor.CanDownAttack);
        for (var tick = 1; tick <= guard.GuardReleaseTicks; tick++)
            Assert.Equal(tick == guard.GuardReleaseTicks, sim.Tick(CommandKind.DownAttack).HasFlag(MotorEvents.DownAttackStarted));
    }

    [Fact]
    public void Q_beats_F_and_an_F_pressed_while_guarding_never_fires_after_the_release()
    {
        // No release lock, so only dropping the press while guarding keeps it from firing on the release.
        var sim = new AttackSim(Tuning(), guard: new GuardTuning { GuardReleaseTicks = 0 }, launcher: true, downAttack: true);
        sim.GuardHeld = true;
        var events = sim.Tick(CommandKind.Guard, CommandKind.DownAttack);
        Assert.True(events.HasFlag(MotorEvents.GuardStarted));
        Assert.False(events.HasFlag(MotorEvents.DownAttackStarted));
        sim.Tick(CommandKind.DownAttack);
        sim.GuardHeld = false;
        sim.IdleUntil(sim.Now + 20);
        Assert.Empty(sim.DownAttacks());
    }

    [Fact]
    public void Q_does_not_cancel_the_down_attack()
    {
        var sim = new AttackSim(Tuning(), guard: new GuardTuning(), launcher: true, downAttack: true);
        sim.Tick(CommandKind.DownAttack);
        var down = sim.Now;
        sim.GuardHeld = true;
        sim.IdleUntil(down + sim.Chains.DownAttack.TotalTicks - 1);
        Assert.True(sim.Motor.Chain.IsDownAttack);
        Assert.DoesNotContain(sim.Log, r => r.Events.HasFlag(MotorEvents.GuardStarted));
        Assert.True(sim.Tick().HasFlag(MotorEvents.GuardStarted));
    }

    [Fact]
    public void A_jump_wins_over_F_on_the_same_tick_and_F_does_nothing_in_the_air()
    {
        var sim = Sim();
        var events = sim.Tick(CommandKind.Jump, CommandKind.DownAttack);
        Assert.True(events.HasFlag(MotorEvents.Jumped));
        for (var i = 0; i < 8; i++) sim.Tick(CommandKind.DownAttack);
        Assert.Equal(MotorState.Airborne, sim.Motor.State);
        Assert.Empty(sim.DownAttacks());
    }

    [Fact]
    public void The_launcher_wins_over_F_on_the_same_tick()
    {
        var sim = Sim();
        // The order CommandTranslator emits presses landing on the same tick in.
        var events = sim.Tick(Back, 0f, CommandKind.DownAttack, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.LauncherStarted));
        Assert.False(events.HasFlag(MotorEvents.DownAttackStarted));
    }

    [Fact]
    public void F_wins_over_a_click_on_the_same_tick()
    {
        var sim = Sim();
        var events = sim.Tick(CommandKind.DownAttack, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.DownAttackStarted));
        Assert.True(sim.Motor.Chain.IsDownAttack);
        sim.IdleUntil(sim.Now + 30);
        Assert.Empty(sim.Starts());
    }

    [Fact]
    public void With_a_direction_held_the_down_attack_faces_the_cameras_forward()
    {
        var sim = Sim();
        const float camera = 0.5f;
        for (var i = 0; i < 3; i++) sim.Tick(Back, camera);
        Assert.True(MathF.Abs(MoveMath.WrapAngle(sim.Motor.Yaw - camera)) > 0.5f, "S should have turned the body first");
        sim.Tick(Back, camera, CommandKind.DownAttack);
        Assert.Equal(MoveMath.WrapAngle(camera), sim.Motor.Yaw, 4);
    }

    [Fact]
    public void Dropping_uses_up_every_waiting_F_press()
    {
        var buffer = new InputBuffer(60);
        var actions = new BufferedDownAttackActions(buffer, 9) { Now = 10 };
        buffer.Add(new InputCommand(9, CommandKind.DownAttack, Direction.None, 0, 0f));
        buffer.Add(new InputCommand(10, CommandKind.DownAttack, Direction.None, 0, 0f));
        actions.DropDownAttacks();
        Assert.False(actions.TryTakeDownAttack(out _));
    }

    [Fact]
    public void Sanitizing_fixes_a_missing_or_bad_down_attack()
    {
        var missing = new AttackChainTuning { DownAttack = null! }.Sanitized(out var problems);
        Assert.Equal(new AttackChainTuning().DownAttack, missing.DownAttack);
        Assert.Single(problems);
        var zeroActive = new AttackChainTuning { DownAttack = new AttackData { Id = "DownAttack", ActiveTicks = 0 } }.Sanitized(out var p2);
        Assert.Equal(new AttackData().ActiveTicks, zeroActive.DownAttack.ActiveTicks);
        Assert.Contains(p2, line => line.StartsWith("down attack:"));
    }

    [Fact]
    public void Sanitizing_keeps_the_down_attack_from_cancelling_into_itself()
    {
        var data = new AttackChainTuning().DownAttack with { CancelledBy = AttackCancels.Dodge | AttackCancels.DownAttack };
        var tuning = new AttackChainTuning { DownAttack = data }.Sanitized(out var problems);
        Assert.Equal(AttackCancels.Dodge, tuning.DownAttack.CancelledBy);
        Assert.Contains(problems, line => line.StartsWith("down attack:") && line.Contains(nameof(AttackCancels.DownAttack)));
    }

    [Fact]
    public void S_LMB_then_F_during_L1_startup_starts_the_down_attack_and_the_launcher_does_not_fire()
    {
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        sim.Tick();
        sim.Tick(CommandKind.DownAttack);
        sim.IdleUntil(l1 + 40);
        // The newer F press ends the input chain, so the S+LMB sequence no longer matches when L1's cancel window opens.
        Assert.Equal([l1 + 7], sim.DownAttacks());
        Assert.Empty(sim.Launches());
        Assert.Equal(0, sim.Motor.LauncherCooldownLeft);
    }

    [Fact]
    public void The_default_down_attack_is_low_and_does_not_knock_back()
    {
        var down = new AttackChainTuning().DownAttack;
        Assert.Equal(0f, down.KnockbackDistance);
        Assert.Equal(AttackCancels.Dodge, down.CancelledBy);
        Assert.True(down.HitboxOffset.Y + down.HitboxSize.Y / 2 < new AttackChainTuning().Left[0].HitboxOffset.Y);
        down.Sanitized(out var problems);
        Assert.Empty(problems);
    }

    /// <summary>A target on a flat floor at y = 0, driven into each state the down attack must check.</summary>
    private static TargetStateMachine TargetIn(TargetState wanted)
    {
        var m = new TargetStateMachine(new TargetTuning { DownedTicks = 20, GetUpTicks = 20, GetUpInvulnerableTicks = 30 });
        var y = 0f;
        void Tick()
        {
            m.Step();
            var v = m.Velocity;
            y += v.Y * TargetStateMachine.DefaultTickSeconds;
            var onFloor = y <= 0f && v.Y <= 0f;
            if (onFloor) y = 0f;
            m.SyncAfterMove(onFloor ? v with { Y = 0f } : v, onFloor, y);
        }
        Tick();
        if (wanted != TargetState.Standing) m.TakeHit(HitOutcome.Hit, AttackKind.Launcher);
        for (var i = 0; i < 600 && m.State != wanted; i++) Tick();
        Assert.Equal(wanted, m.State);
        return m;
    }

    [Theory]
    [InlineData(TargetState.Standing, false)]
    [InlineData(TargetState.Airborne, false)]
    [InlineData(TargetState.Downed, true)]
    [InlineData(TargetState.GettingUp, false)]
    public void F_hits_a_downed_target_and_not_a_standing_airborne_or_getting_up_one(TargetState state, bool hits)
    {
        var target = TargetIn(state);
        var world = new Dictionary<ulong, TargetSnapshot> { [100] = new(target.IsInvulnerable, false, Team.Enemies, target.Posture) };
        var resolver = new HitResolver(id => world.TryGetValue(id, out var s) ? s : null);
        var down = new AttackChainTuning().DownAttack;
        resolver.RegisterAttack(new AttackSpec("warrior.down", down.Damage, Reaction: down.Reaction, Kind: AttackKind.DownAttack));
        resolver.BeginActivation(1, "warrior.down", 1, Team.Players);
        resolver.Submit(new HitClaim(1, 100, "warrior.down", 1, 5, world[100]));
        var events = resolver.Resolve();
        if (hits)
        {
            Assert.Equal(HitOutcome.Hit, Assert.Single(events).Outcome);
        }
        else
        {
            Assert.Empty(events);
            Assert.Equal(ClaimProblemKind.PassedOver, Assert.Single(resolver.Problems).Kind);
        }
    }
}
