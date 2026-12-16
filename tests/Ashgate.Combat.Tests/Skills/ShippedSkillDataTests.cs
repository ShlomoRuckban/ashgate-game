using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Skills;

/// <summary>
/// The shipped skill data (<c>config/skills/*.tres</c> and the skill tuning files) loads clean and passes the feel
/// checks with the shipped attacks, dodge, MP and thresholds. The scenario <c>skill_data_loaded</c> checks the game's own loading.
/// </summary>
public class ShippedSkillDataTests(ITestOutputHelper output)
{
    [Fact]
    public void Every_shipped_skill_file_sanitizes_without_problems()
    {
        var skills = ShippedSkills.Load(out var problems);
        foreach (var line in problems) output.WriteLine(line);
        Assert.Empty(problems);
        Assert.Contains(skills, s => s.Id == "warrior.launcher");
        Assert.Equal(skills.Count, skills.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void The_shipped_tuning_files_sanitize_without_problems()
    {
        ShippedSkills.Limits().Sanitized(out var limits);
        ShippedSkills.Mp().Sanitized(out var mp);
        ShippedSkills.Feel().Sanitized(out var feel);
        var input = ShippedSkills.Input().Checked(ShippedSkills.Attacks().Left[0], ShippedSkills.Dodge(), out var inputProblems);
        Assert.Empty(limits.Concat(mp).Concat(feel).Concat(inputProblems));
        Assert.Equal(ShippedSkills.Input().LongPressTicks, input.LongPressTicks);
    }

    [Fact]
    public void The_launcher_file_keeps_the_frames_and_hit_it_had_as_a_basic_attack()
    {
        var launcher = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.launcher");
        var old = TestLauncher.DefaultFrames;

        Assert.Equal(SkillRole.BasicSet, launcher.Role);
        Assert.Equal(InputSequence.Parse(BufferedLaunchActions.Sequence), launcher.Sequence);
        Assert.Equal(SkillStart.Ground, launcher.StartsOn);
        Assert.Equal((old.StartupTicks, old.ActiveTicks, old.RecoveryTicks), (launcher.Frames.StartupTicks, launcher.Frames.ActiveTicks, launcher.Frames.RecoveryTicks));
        Assert.Equal((old.ChainWindow, old.CancelWindow, old.CancelledBy), (launcher.Frames.ChainWindow, launcher.Frames.CancelWindow, launcher.Frames.CancelledBy));
        Assert.Equal(old.LungeDistance, launcher.Frames.LungeDistance);
        // L1 and R1 still follow it in its chain window, as they did when it was a basic attack.
        Assert.Equal(SkillAttackCancels.Left | SkillAttackCancels.Right, launcher.CancelledByAttacks);
        Assert.False(launcher.HoversInAir);

        var hit = Assert.Single(launcher.Hits);
        Assert.Equal(AttackKind.Launcher, hit.Kind);
        Assert.Equal(new TickWindow(8, 11), hit.Window);
        Assert.Equal((old.Damage, old.HitStopTicks, old.KnockbackDistance, old.KnockbackTicks), (hit.Damage, hit.HitStopTicks, hit.KnockbackDistance, hit.KnockbackTicks));
        Assert.Equal((old.HitboxOffset, old.HitboxSize), (hit.HitboxOffset, hit.HitboxSize));
        Assert.Equal("warrior.launcher.h1", launcher.Resolve(1).Hits[0].AttackId);
        // Rank 1 keeps the numbers it shipped with before ranks had base data.
        Assert.Equal((14, 25, 150), (launcher.Resolve(1).Hits[0].Hit.Damage, launcher.Resolve(1).MpCost, launcher.Resolve(1).CooldownTicks));
    }

    [Fact]
    public void Every_shipped_skill_hit_has_one_attack_id_at_every_rank_and_pick()
    {
        foreach (var skill in ShippedSkills.Load(out _))
        {
            var defined = skill.HitDefinitions().Select(h => h.AttackId).ToList();
            Assert.Equal(defined.Count, defined.Distinct().Count());
            Assert.All(skill.AllVariants().SelectMany(v => v.Hits), h => Assert.Contains(h.AttackId, defined));
            Assert.All(defined, id => Assert.Matches(@"^[a-z0-9_.]+\.h\d+$", id));
        }
    }

    [Fact]
    public void Every_shipped_rank_above_1_changes_a_number_never_lowers_damage_or_raises_mp_or_cooldown()
    {
        foreach (var skill in ShippedSkills.Load(out _))
            for (var rank = 2; rank <= skill.MaxRank; rank++)
            {
                var below = skill.Resolve(rank - 1);
                var at = skill.Resolve(rank);
                var damage = string.Join(",", at.Hits.Select(h => h.Hit.Damage));
                Assert.True(at.MpCost != below.MpCost || at.CooldownTicks != below.CooldownTicks || damage != string.Join(",", below.Hits.Select(h => h.Hit.Damage)),
                    $"{skill.Id} rank {rank} changes nothing");
                Assert.True(at.MpCost <= below.MpCost, $"{skill.Id} rank {rank} MP {below.MpCost} -> {at.MpCost}");
                Assert.True(at.CooldownTicks <= below.CooldownTicks, $"{skill.Id} rank {rank} cooldown {below.CooldownTicks} -> {at.CooldownTicks}");
                // A rank's hits start with the rank below's, in the same order.
                for (var i = 0; i < below.Hits.Count; i++)
                    Assert.True(at.Hits[i].Hit.Damage >= below.Hits[i].Hit.Damage,
                        $"{skill.Id} rank {rank} hit {i + 1} damage {below.Hits[i].Hit.Damage} -> {at.Hits[i].Hit.Damage}");
            }
    }

    [Fact]
    public void The_shipped_skills_pass_the_feel_checks()
    {
        var skills = ShippedSkills.Load(out _);
        var problems = SkillFeel.Problems(skills, ShippedSkills.Attacks(), ShippedSkills.Mp(), ShippedSkills.Feel(), ShippedSkills.Dodge());
        foreach (var line in problems) output.WriteLine(line);
        Assert.Empty(problems);
    }

    [Fact]
    public void The_shipped_skills_fit_a_tree_and_input_without_problems()
    {
        var skills = ShippedSkills.Load(out _);
        var tree = new SkillTree(ShippedSkills.Tree(), skills);
        var input = new SkillInput(skills, id => tree.TryResolve(id, out var s) ? s : null, ShippedSkills.Input());
        Assert.Empty(tree.Problems);
        Assert.Empty(input.Problems);
        Assert.True(tree.IsLearned("warrior.launcher"));
        Assert.Empty(new MpPool(ShippedSkills.Mp()).Problems);
    }
}
