using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>The launcher's skill data built from the attack chain tuning.</summary>
public class LauncherSkillTests
{
    [Fact]
    public void The_default_launcher_becomes_skill_data_without_problems_and_keeps_its_frames_and_hit()
    {
        var tuning = new AttackChainTuning();
        var l = tuning.Launcher;
        var data = LauncherSkill.FromTuning(tuning, out var problems);

        Assert.Empty(problems);
        Assert.Equal(LauncherSkill.Id, data.Id);
        Assert.Equal(SkillRole.BasicSet, data.Role);
        Assert.Equal(InputSequence.Parse(BufferedLaunchActions.Sequence), data.Sequence);
        Assert.Equal(SkillStart.Ground, data.StartsOn);
        Assert.Equal(0, data.MpCost);
        Assert.Equal(tuning.LauncherCooldownTicks, data.CooldownTicks);
        Assert.Equal((l.StartupTicks, l.ActiveTicks, l.RecoveryTicks), (data.Frames.StartupTicks, data.Frames.ActiveTicks, data.Frames.RecoveryTicks));
        Assert.Equal((l.ChainWindow, l.CancelWindow), (data.Frames.ChainWindow, data.Frames.CancelWindow));
        Assert.Equal(l.CancelledBy & ~AttackCancels.Skill, data.Frames.CancelledBy);
        Assert.Equal((l.LungeDistance, l.MoveSpeedFactor, l.TurnSpeedFactor), (data.Frames.LungeDistance, data.Frames.MoveSpeedFactor, data.Frames.TurnSpeedFactor));

        var hit = Assert.Single(data.Hits);
        Assert.Equal(AttackKind.Launcher, hit.Kind);
        Assert.Equal(new TickWindow(l.StartupTicks, l.StartupTicks + l.ActiveTicks - 1), hit.Window);
        Assert.Equal((l.Damage, l.HitStopTicks, l.KnockbackDistance, l.KnockbackTicks), (hit.Damage, hit.HitStopTicks, hit.KnockbackDistance, hit.KnockbackTicks));
        Assert.Equal((l.HitboxOffset, l.HitboxSize), (hit.HitboxOffset, hit.HitboxSize));
        Assert.Equal("warrior.launcher.r1.h1", data.Resolve(1).Hits[0].AttackId);
    }

    [Fact]
    public void A_launcher_on_no_cooldown_gets_its_own_length_as_the_cooldown()
    {
        var tuning = new AttackChainTuning { LauncherCooldownTicks = 0 };
        var data = LauncherSkill.FromTuning(tuning, out var problems);
        Assert.Equal(tuning.Launcher.TotalTicks, data.CooldownTicks);
        Assert.Single(problems);
    }

    [Fact]
    public void The_launchers_actions_resolve_only_the_launcher_and_have_no_skillbar()
    {
        var buffer = new InputBuffer(18);
        var actions = LauncherSkill.Actions(buffer, new AttackChainTuning(), out var problems);
        Assert.Empty(problems);
        Assert.Equal(LauncherSkill.Id, actions.LaunchSkillId);

        buffer.Add(new InputCommand(5, CommandKind.Skill, Direction.None, 1));
        actions.Now = 5;
        Assert.Equal(SkillPressOutcome.None, actions.ReadKey(false).Outcome);
        Assert.Null(actions.ReadKey(false).SkillId);

        buffer.Add(new InputCommand(6, CommandKind.AttackLeft, Direction.Back));
        actions.Now = 6;
        Assert.True(actions.TryFireSequence(false, int.MaxValue, _ => true, out var fired));
        Assert.Equal(LauncherSkill.Id, fired.SkillId);
    }
}
