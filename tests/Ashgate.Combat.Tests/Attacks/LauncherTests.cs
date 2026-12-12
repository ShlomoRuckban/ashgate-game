using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;

namespace Ashgate.Combat.Tests.Attacks;

/// <summary>The S+LMB launcher in the motor: sequence, facing, cooldown, cancels and priority.</summary>
public class LauncherTests
{
    private static readonly Vector2 Back = new(0, -1);
    private const int Cooldown = 60;

    private static AttackChainTuning Tuning(AttackCancels basicCancels = AttackCancels.Dodge | AttackCancels.Launcher, AttackData? launcher = null)
    {
        var c = AttackSim.Chain();
        AttackData With(AttackData a) => a with { CancelledBy = basicCancels };
        return c with
        {
            Left = c.Left.Select(With).ToArray(),
            Right = c.Right.Select(With).ToArray(),
            Launcher = launcher ?? AttackSim.Attack("Launcher"),
            LauncherCooldownTicks = Cooldown,
        };
    }

    private static AttackSim Sim(AttackChainTuning? tuning = null) => new(tuning ?? Tuning(), launcher: true);

    [Fact]
    public void S_LMB_while_free_starts_the_launcher_and_its_cooldown()
    {
        var sim = Sim();
        var events = sim.Tick(Back, 0f, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.LauncherStarted));
        Assert.True(events.HasFlag(MotorEvents.AttackStarted));
        Assert.True(sim.Motor.Chain.IsLauncher);
        Assert.Null(sim.Motor.Chain.Step);
        Assert.Equal(Cooldown, sim.Motor.LauncherCooldownLeft);
        Assert.False(sim.HasWaitingClick);
    }

    [Fact]
    public void Plain_LMB_is_a_basic_attack()
    {
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        Assert.Empty(sim.Launches());
        Assert.Equal(new ChainStep(AttackButton.Left, 1), sim.Motor.Chain.Step);
    }

    [Fact]
    public void Without_launch_actions_S_LMB_is_a_basic_attack()
    {
        var sim = new AttackSim(Tuning());
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        Assert.Empty(sim.Launches());
        Assert.Equal(new ChainStep(AttackButton.Left, 1), sim.Motor.Chain.Step);
    }

    [Fact]
    public void The_launcher_faces_the_cameras_forward_after_S_turned_the_body()
    {
        var sim = Sim();
        const float camera = 0.5f;
        for (var i = 0; i < 3; i++) sim.Tick(Back, camera);
        Assert.True(MathF.Abs(MoveMath.WrapAngle(sim.Motor.Yaw - camera)) > 0.5f, "S should have turned the body first");
        sim.Tick(Back, camera, CommandKind.AttackLeft);
        Assert.True(sim.Motor.Chain.IsLauncher);
        Assert.Equal(MoveMath.WrapAngle(camera), sim.Motor.Yaw, 4);
    }

    [Fact]
    public void On_cooldown_S_LMB_falls_back_to_a_basic_attack_and_the_launcher_is_ready_after_the_cooldown()
    {
        var sim = Sim();
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var launched = sim.Now;
        sim.IdleUntil(launched + Cooldown - 2);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        Assert.Equal([launched], sim.Launches());
        Assert.Equal(new ChainStep(AttackButton.Left, 1), sim.Motor.Chain.Step);
        Assert.Equal(1, sim.Motor.LauncherCooldownLeft);
    }

    [Fact]
    public void The_launcher_is_ready_exactly_its_cooldown_after_it_started()
    {
        var sim = Sim();
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var launched = sim.Now;
        sim.IdleUntil(launched + Cooldown - 1);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        Assert.Equal(launched + Cooldown, sim.Now);
        Assert.Equal([launched, launched + Cooldown], sim.Launches());
    }

    [Fact]
    public void A_press_that_fell_back_to_a_basic_attack_does_not_launch_once_the_cooldown_ends()
    {
        var sim = Sim();
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var launched = sim.Now;
        sim.IdleUntil(launched + Cooldown - 3);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        sim.IdleUntil(launched + Cooldown + 10);
        Assert.Equal([launched], sim.Launches());
    }

    [Fact]
    public void S_LMB_in_L1_startup_waits_and_cancels_L1_on_the_cancel_windows_first_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 1);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        sim.IdleUntil(l1 + 12);
        Assert.Equal([l1 + 7], sim.Launches());
        Assert.Single(sim.Starts());
    }

    [Fact]
    public void S_LMB_inside_the_cancel_window_cancels_L1_on_that_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 9);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        Assert.Equal([l1 + 10], sim.Launches());
    }

    [Fact]
    public void An_attack_the_launcher_may_not_cancel_takes_S_LMB_as_its_next_chain_step()
    {
        var sim = Sim(Tuning(AttackCancels.Dodge));
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 1);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        sim.IdleUntil(l1 + 12);
        Assert.Empty(sim.Launches());
        Assert.Equal([(l1, new ChainStep(AttackButton.Left, 1)), (l1 + 7, new ChainStep(AttackButton.Left, 2))], sim.Starts());
    }

    [Fact]
    public void S_LMB_while_holstered_draws_and_fires_the_launcher_on_the_same_tick()
    {
        var sim = Sim();
        sim.Tick(CommandKind.Holster);
        for (var i = 0; i < 30; i++) sim.Tick(Back, 0f);
        Assert.True(sim.Motor.Holstered);

        var events = sim.Tick(Back, 0f, CommandKind.AttackLeft);

        Assert.True(events.HasFlag(MotorEvents.LauncherStarted));
        Assert.True(sim.Motor.Chain.IsLauncher);
        Assert.Equal(0, sim.Motor.Chain.Tick);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void Holster_and_S_LMB_on_the_same_tick_launch_and_stay_drawn()
    {
        // Shorter than the holster buffer, so a waiting H would still be live when it ends.
        var shortLauncher = AttackSim.Attack("Launcher") with
        {
            StartupTicks = 1, ActiveTicks = 1, RecoveryTicks = 1, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None,
        };
        var sim = Sim(Tuning(launcher: shortLauncher));
        Assert.True(shortLauncher.TotalTicks < sim.Motor.Tuning.JumpBufferTicks);
        var events = sim.Tick(Back, 0f, CommandKind.Holster, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.LauncherStarted));
        sim.IdleUntil(sim.Now + 60);
        Assert.Equal(MotorState.Grounded, sim.Motor.State);
        Assert.False(sim.Motor.Holstered);
    }

    [Fact]
    public void A_dodge_and_S_LMB_on_the_same_tick_dodge_and_the_launcher_does_not_fire_after()
    {
        var sim = Sim();
        var events = sim.Tick(Back, 0f, CommandKind.Dodge, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.DodgeStarted));
        sim.IdleUntil(sim.Now + 40);
        Assert.Empty(sim.Launches());
        Assert.Empty(sim.Starts());
        Assert.Equal(0, sim.Motor.LauncherCooldownLeft);
    }

    [Fact]
    public void A_jump_and_S_LMB_on_the_same_tick_jump_and_the_click_stays_waiting()
    {
        var sim = Sim();
        var events = sim.Tick(Back, 0f, CommandKind.Jump, CommandKind.AttackLeft);
        Assert.True(events.HasFlag(MotorEvents.Jumped));
        Assert.Empty(sim.Launches());
        Assert.True(sim.HasWaitingClick);
    }

    [Fact]
    public void A_buffered_dodge_survives_the_launchers_sequence_and_cancels_the_launcher()
    {
        // L1 lets only the launcher cancel it, so the dodge pressed in its startup waits through the launcher's start.
        var launcher = AttackSim.Attack("Launcher") with
        {
            StartupTicks = 1, ActiveTicks = 1, RecoveryTicks = 10,
            ChainWindow = new TickWindow(2, 11), CancelWindow = new TickWindow(2, 11), CancelledBy = AttackCancels.Dodge,
        };
        var sim = Sim(Tuning(AttackCancels.Launcher, launcher));
        sim.Tick(CommandKind.AttackLeft);
        var l1 = sim.Now;
        sim.IdleUntil(l1 + 2);
        sim.Tick(CommandKind.Dodge);
        sim.IdleUntil(l1 + 4);
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        sim.IdleUntil(l1 + 12);
        Assert.Equal([l1 + 7], sim.Launches());
        var dodge = sim.Log.Single(r => r.Events.HasFlag(MotorEvents.DodgeStarted));
        Assert.Equal(l1 + 9, dodge.Tick);
    }

    [Fact]
    public void A_click_in_the_launchers_chain_window_starts_step_1()
    {
        var sim = Sim();
        sim.Tick(Back, 0f, CommandKind.AttackLeft);
        var launched = sim.Now;
        sim.IdleUntil(launched + 7);
        sim.Tick(CommandKind.AttackRight);
        Assert.Equal([(launched + 8, new ChainStep(AttackButton.Right, 1))], sim.Starts());
    }

    [Fact]
    public void Sanitizing_fixes_a_bad_launcher_and_cooldown()
    {
        var bad = new AttackChainTuning { Launcher = null!, LauncherCooldownTicks = -5 }.Sanitized(out var problems);
        Assert.Equal(new AttackChainTuning().Launcher, bad.Launcher);
        Assert.Equal(new AttackChainTuning().LauncherCooldownTicks, bad.LauncherCooldownTicks);
        Assert.Equal(2, problems.Count);
        var zeroActive = new AttackChainTuning { Launcher = new AttackData { Id = "Launcher", ActiveTicks = 0 } }.Sanitized(out var p2);
        Assert.Equal(new AttackData().ActiveTicks, zeroActive.Launcher.ActiveTicks);
        Assert.Contains(p2, line => line.StartsWith("launcher:"));
    }

    [Fact]
    public void Launch_reach_flags_ground_attacks_whose_hitbox_tops_are_below_the_launch_height()
    {
        var left = new AttackChainTuning().Left;
        Assert.Empty(LaunchReach.Problems(1.4f, left));
        Assert.Equal(left.Count, LaunchReach.Problems(1.55f, left).Count);
    }
}
