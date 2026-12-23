using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>
/// A launch skill built from basic attack frames, for motor tests: the basic-set <c>S+LMB</c> sequence on the ground,
/// no MP cost, the given cooldown, the frames without the <see cref="AttackCancels.Skill"/> flag, and one launcher hit
/// live on the active ticks with the frames' damage, hitbox and reaction; L1 and R1 may cancel it in its chain window, as
/// in the shipped file. The game loads its launcher from
/// <c>config/skills/warrior_launcher.tres</c> instead.
/// </summary>
internal static class TestLauncher
{
    public const string Id = "warrior.launcher";

    /// <summary>The frames the launcher had as a basic attack (the shipped file's numbers).</summary>
    public static readonly AttackData DefaultFrames = new()
    {
        Id = "Launcher", StartupTicks = 8, ActiveTicks = 4, RecoveryTicks = 22, ChainWindow = new(14, 33),
        CancelledBy = AttackCancels.Dodge, CancelWindow = new(14, 33), Damage = 14,
        HitboxOffset = new System.Numerics.Vector3(0f, 1.1f, -0.825f), HitboxSize = new System.Numerics.Vector3(1.6f, 1.4f, 1.05f), LungeDistance = 0.2f,
        HitStopTicks = 6,
    };

    public static SkillData Data(AttackData? frames = null, int cooldownTicks = 120, int mpCost = 0, int maxRank = 1)
    {
        var launcher = frames ?? DefaultFrames;
        return new SkillData
        {
            Id = Id,
            Role = SkillRole.BasicSet,
            Sequence = InputSequence.Parse(BufferedLaunchActions.Sequence),
            StartsOn = SkillStart.Ground,
            MpCost = mpCost,
            CooldownTicks = cooldownTicks,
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
            CancelledByAttacks = SkillAttackCancels.Known,
            MaxRank = maxRank,
        };
    }

    /// <summary>
    /// Skill actions whose only skill is <paramref name="data"/>'s launcher, learned at rank 1 (or as <paramref name="resolved"/>,
    /// which must be a variant of it), with no skillbar and no Wrath.
    /// </summary>
    public static BufferedSkillActions Actions(InputBuffer buffer, SkillData data, out List<string> problems, SkillInputTuning? input = null, MpTuning? mp = null,
        ResolvedSkill? resolved = null)
    {
        var sanitized = data.Sanitized(out problems);
        resolved ??= sanitized.Resolve(1);
        var skillInput = new SkillInput([sanitized], id => id == sanitized.Id ? resolved : null, input ?? new SkillInputTuning());
        problems.AddRange(skillInput.Problems);
        return new BufferedSkillActions(buffer, skillInput, new SkillUser(mp ?? new MpTuning()), launchSkillId: sanitized.Id);
    }
}
