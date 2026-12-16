using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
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
    public void The_basic_set_ships_its_three_skills_learned_from_level_1()
    {
        var skills = ShippedSkills.Load(out _);
        var tree = new SkillTree(ShippedSkills.Tree(), skills);
        string[] basic = ["warrior.launcher", "warrior.shield_blast", "warrior.side_swing"];
        Assert.Equal(basic.Order(), skills.Where(s => s.Role == SkillRole.BasicSet).Select(s => s.Id).Order());
        foreach (var id in basic)
        {
            Assert.Equal(1, tree.Find(id)?.Rank);
            Assert.Equal(1, tree.Data.Entries.Single(e => e.SkillId == id).RequiredLevel);
        }

        var blast = skills.Single(s => s.Id == "warrior.shield_blast");
        Assert.Equal(InputSequence.Parse("S+R"), blast.Sequence);
        Assert.False(blast.LongPress);
        Assert.True(blast.Slottable);

        var swing = skills.Single(s => s.Id == "warrior.side_swing");
        Assert.Equal(InputSequence.Parse("A+L"), swing.Sequence);
        Assert.True(swing.LongPress);
        Assert.False(swing.Slottable);
    }

    [Fact]
    public void The_shield_blast_steps_back_with_a_short_guard_then_blasts_forward_still_guarding()
    {
        var blast = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.shield_blast");
        var guardPerfect = Tres.Int(Tres.Read(Path.Combine(ShippedSkills.ConfigDir, "guard.tres")).Main, "PerfectGuardTicks", new GuardTuning().PerfectGuardTicks);
        var hit = Assert.Single(blast.Hits);

        // Back first (below 0), then forward, never both at once; no lunge of its own.
        Assert.Equal(2, blast.Moves.Count);
        Assert.True(blast.Moves[0].Distance < 0f && blast.Moves[1].Distance > 0f);
        Assert.True(blast.Moves[0].Ticks.End < blast.Moves[1].Ticks.Start);
        Assert.Equal(0f, blast.Frames.LungeDistance);
        Assert.Equal(0f, blast.Frames.TurnSpeedFactor);
        // The guard covers the back step and the blast's hit, and no longer: short (at most 24 ticks, a working assumption).
        Assert.Equal(0, blast.GuardWindow.Start);
        Assert.Equal(hit.Window.End, blast.GuardWindow.End);
        Assert.InRange(blast.GuardWindow.End - blast.GuardWindow.Start + 1, 1, 24);
        // A perfect guard harder to time than the Guard's, from the start; no dodge or guard cancel before it ends.
        Assert.InRange(blast.PerfectGuardTicks, 1, guardPerfect - 1);
        Assert.True(blast.Frames.CancelWindow.Start >= blast.PerfectGuardTicks);
        Assert.True(blast.SuperArmorWindow.IsEmpty && blast.InvulnerableWindow.IsEmpty);
        // It punishes the grunt's swing: on its first hit tick the box's front reaches past the grunt's attack range, measured
        // from where the skill started (the back step and the dash so far included).
        var gruntRange = Tres.Float(Tres.Read(Path.Combine(ShippedSkills.ConfigDir, "enemies", "grunt.tres")).Sections["Resource_swing"], "Range", 0f);
        Assert.True(gruntRange > 0f, "config/enemies/grunt.tres should give its swing's range");
        var moved = blast.Moves.Sum(m => m.PerTick * Enumerable.Range(m.Ticks.Start, m.Ticks.End - m.Ticks.Start + 1).Count(t => t <= hit.Window.Start));
        var front = moved - hit.HitboxOffset.Z + hit.HitboxSize.Z / 2f;
        output.WriteLine($"moved {moved:0.00} m by tick {hit.Window.Start}; box front {front:0.00} m from the start; grunt range {gruntRange}");
        Assert.True(front >= gruntRange + 0.5f, $"the blast's box reaches {front:0.00} m from its start, under the grunt's {gruntRange} m range plus 0.5 m");
    }

    [Fact]
    public void The_launcher_cooldown_falls_with_rank_and_rank_1_keeps_its_numbers()
    {
        var launcher = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.launcher");
        Assert.Equal([150, 149, 148, 147, 147], Enumerable.Range(1, 5).Select(r => launcher.Resolve(r).CooldownTicks));
        Assert.Equal([25, 24, 23, 22, 21], Enumerable.Range(1, 5).Select(r => launcher.Resolve(r).MpCost));
        Assert.All(Enumerable.Range(1, 5), r => Assert.Equal(14, launcher.Resolve(r).Hits[0].Hit.Damage));
    }

    /// <summary>
    /// A launch must be able to land before the launcher is ready again (#52, M5.1d correction: a 130-135 tick cooldown relaunched
    /// before landing, an endless juggle). For every rank and pick: the next use's earliest launch comes after the latest launch's
    /// worst-case airtime on the shipped targets (all use the default <see cref="TargetTuning"/>), a pull-in's drive included.
    /// </summary>
    [Fact]
    public void The_launcher_is_never_ready_to_relaunch_before_its_launch_can_land()
    {
        var launcher = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.launcher");
        var target = new TargetTuning();
        foreach (var variant in launcher.AllVariants())
        {
            var launches = variant.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher).Select(h => h.Hit).ToList();
            Assert.NotEmpty(launches);
            var earliest = launches.Min(h => h.Window.Start);
            var landedBy = launches.Max(h => h.Window.End + (h.Mode == KnockbackMode.PullIn ? h.KnockbackTicks + 1 : 0)
                + JuggleMath.AirtimeBoundTicks(target, heightFactor: h.LaunchHeightFactor));
            output.WriteLine($"cooldown {variant.CooldownTicks}: next launch on tick {variant.CooldownTicks + earliest}, landed by {landedBy}");
            Assert.True(variant.CooldownTicks + earliest > landedBy,
                $"{variant.Id}: cooldown {variant.CooldownTicks} relaunches on tick {variant.CooldownTicks + earliest}, before the launch lands on {landedBy}");
        }
    }

    /// <summary>
    /// Protected windows (guard, super armor, invulnerable) run on the skill's own ticks, so the user's own hit-stop stretches
    /// them in real time: each shipped skill's protected run plus the hit-stop of every hit live inside it stays inside the
    /// cap, at every rank and pick. Super armor keeps a resistance well under 100% (at most 50, a working assumption).
    /// </summary>
    [Fact]
    public void Every_shipped_protected_run_stays_under_the_cap_in_world_ticks_and_super_armor_well_under_100()
    {
        var cap = ShippedSkills.Feel().MaxProtectedTicks;
        foreach (var skill in ShippedSkills.Load(out _))
        {
            var windows = new[] { skill.GuardWindow, skill.SuperArmorWindow, skill.InvulnerableWindow }.Where(w => !w.IsEmpty).ToList();
            if (!skill.SuperArmorWindow.IsEmpty) Assert.InRange(skill.SuperArmorResistance, 0, 50);
            if (windows.Count == 0) continue;
            // From the first protected tick to the last, gaps counted too: never shorter than the real run.
            var span = new TickWindow(windows.Min(w => w.Start), windows.Max(w => w.End));
            foreach (var use in skill.AllVariants())
            {
                var stretch = use.Hits.Where(h => h.Hit.Window.Start <= span.End && h.Hit.Window.End >= span.Start).Sum(h => h.Hit.HitStopTicks);
                var world = span.End - span.Start + 1 + stretch;
                output.WriteLine($"{use.Name}: protected ticks {span.Start}-{span.End} + {stretch} hit-stop = {world} world ticks");
                Assert.True(world <= cap, $"{use.Name}: {world} world ticks protected, over the cap of {cap}");
            }
        }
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
