using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Players;

namespace Ashgate.Combat.Skills;

/// <summary>
/// The launcher as skill data, built from today's <see cref="AttackChainTuning"/> (<see cref="AttackChainTuning.Launcher"/>
/// and <see cref="AttackChainTuning.LauncherCooldownTicks"/>), so the motor runs it on the skill path while the game
/// still loads it from the attack data. A stand-in until the launcher has a skill file of its own.
/// </summary>
public static class LauncherSkill
{
    /// <summary>The launch skill's id; its hits get the attack ids <c>warrior.launcher.r1.h1</c> and on.</summary>
    public const string Id = "warrior.launcher";

    /// <summary>
    /// The launcher's skill data: the basic-set <c>S+LMB</c> sequence on the ground, no MP cost, the tuning's cooldown,
    /// the launcher's frame data (startup, active, recovery, chain and cancel windows, dodge and guard cancels, lunge,
    /// move and turn factors), and one launcher hit live on its active ticks with its damage, hitbox and reaction.
    /// Sanitized; the fixes are in <paramref name="problems"/>.
    /// </summary>
    public static SkillData FromTuning(AttackChainTuning tuning, out List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        var launcher = tuning.Launcher ?? new AttackChainTuning().Launcher;
        var data = new SkillData
        {
            Id = Id,
            Role = SkillRole.BasicSet,
            Sequence = InputSequence.Parse(BufferedLaunchActions.Sequence),
            StartsOn = SkillStart.Ground,
            MpCost = 0,
            CooldownTicks = tuning.LauncherCooldownTicks,
            Frames = launcher with { CancelledBy = launcher.CancelledBy & ~AttackCancels.Skill },
            Hits =
            [
                new SkillHit
                {
                    Window = new TickWindow(launcher.StartupTicks, launcher.StartupTicks + launcher.ActiveTicks - 1),
                    Damage = launcher.Damage,
                    HitboxOffset = launcher.HitboxOffset,
                    HitboxSize = launcher.HitboxSize,
                    Kind = AttackKind.Launcher,
                    HitStopTicks = launcher.HitStopTicks,
                    KnockbackDistance = launcher.KnockbackDistance,
                    KnockbackTicks = launcher.KnockbackTicks,
                },
            ],
            MaxRank = 1,
        };
        return data.Sanitized(out problems);
    }

    /// <summary>
    /// Skill actions for a player whose only skill is the launcher, always learned at rank 1, with no skillbar
    /// (every key press is an empty slot) and no Wrath. The data and input fixes are in <paramref name="problems"/>.
    /// </summary>
    public static BufferedSkillActions Actions(InputBuffer buffer, AttackChainTuning tuning, out List<string> problems, SkillInputTuning? input = null,
        MpTuning? mp = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var data = FromTuning(tuning, out problems);
        var resolved = data.Resolve(1);
        var skillInput = new SkillInput([data], id => id == Id ? resolved : null, input ?? new SkillInputTuning());
        problems.AddRange(skillInput.Problems);
        return new BufferedSkillActions(buffer, skillInput, new SkillUser(mp ?? new MpTuning()), launchSkillId: Id);
    }
}
