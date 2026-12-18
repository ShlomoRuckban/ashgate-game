using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Progress;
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
        foreach (var skill in ShippedSkills.Load(out _).Where(s => !s.IsPassive))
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
    public void Every_shipped_passive_rank_raises_an_effect_and_lowers_none()
    {
        var passives = ShippedSkills.Load(out _).Where(s => s.IsPassive).ToList();
        Assert.NotEmpty(passives);
        foreach (var skill in passives)
        {
            Assert.False(skill.PassiveAt(1).IsNone, $"{skill.Id} rank 1 does nothing");
            for (var rank = 2; rank <= skill.MaxRank; rank++)
            {
                var below = skill.PassiveAt(rank - 1);
                var at = skill.PassiveAt(rank);
                int[] Values(PassiveEffects p) => [p.MaxHp, p.MaxMp, p.DamagePercent, p.DamageResistancePercent, p.WrathRollMinAdd, p.WrathRollMaxAdd, p.PerfectGuardTicks];
                Assert.True(at != below, $"{skill.Id} rank {rank} changes nothing");
                Assert.All(Values(at).Zip(Values(below)), v => Assert.True(v.First >= v.Second, $"{skill.Id} rank {rank} lowers an effect: {at} after {below}"));
            }
        }
    }

    [Fact]
    public void The_warrior_ships_a_stat_passive_and_one_of_both_kinds_in_the_base_section()
    {
        var skills = ShippedSkills.Load(out _);
        var tree = new SkillTree(ShippedSkills.Tree(), skills);
        var toughness = skills.Single(s => s.Id == "warrior.toughness");
        var resolve = skills.Single(s => s.Id == "warrior.steady_resolve");
        Assert.All([toughness, resolve], s =>
        {
            Assert.Equal((SkillRole.Passive, SkillSection.Base, false), (s.Role, s.Section, s.Slottable));
            Assert.Contains(tree.Data.Entries, e => e.SkillId == s.Id);
            Assert.False(tree.IsLearned(s.Id));
        });
        // Stats only: max HP per rank.
        Assert.Equal([10, 20, 30, 40, 50], Enumerable.Range(1, 5).Select(r => toughness.PassiveAt(r).MaxHp));
        Assert.Equal(PassiveEffects.None, toughness.PassiveAt(5) with { MaxHp = 0 });
        // Both kinds: a little damage resistance (a stat) and a wider perfect-guard Wrath roll (a rule).
        Assert.Equal([2, 4, 6, 8, 10], Enumerable.Range(1, 5).Select(r => resolve.PassiveAt(r).DamageResistancePercent));
        Assert.Equal([50, 100, 150, 200, 250], Enumerable.Range(1, 5).Select(r => resolve.PassiveAt(r).WrathRollMaxAdd));
        // The Wrath half has nothing to read it before the branch (level 10), so the passive waits for it.
        int Level(string id) => tree.Data.Entries.Single(e => e.SkillId == id).RequiredLevel;
        Assert.Equal((2, ShippedSkills.Tree().AdvancedLevel), (Level(toughness.Id), Level(resolve.Id)));
    }

    // Estimates, unmeasured: all of a class's passives at max rank add at most this much damage and resistance, so passives
    // stay a small edge next to skill choice and gear.
    private const int MaxSummedPassiveDamagePercent = 20;
    private const int MaxSummedPassiveResistancePercent = 25;

    [Fact]
    public void Every_classes_passives_at_max_rank_stay_inside_the_summed_damage_and_resistance_caps()
    {
        var byClass = ShippedSkills.Load(out _).Where(s => s.IsPassive).GroupBy(s => s.ClassId).ToList();
        Assert.NotEmpty(byClass);
        foreach (var skills in byClass)
        {
            var sum = PassiveEffects.AtMaxRank(skills);
            output.WriteLine($"{skills.Key}: damage +{sum.DamagePercent}%, resistance {sum.DamageResistancePercent}%");
            Assert.True(sum.DamagePercent <= MaxSummedPassiveDamagePercent,
                $"{skills.Key}'s passives add {sum.DamagePercent}% damage at max rank, over {MaxSummedPassiveDamagePercent}%");
            Assert.True(sum.DamageResistancePercent <= MaxSummedPassiveResistancePercent,
                $"{skills.Key}'s passives add {sum.DamageResistancePercent}% resistance at max rank, over {MaxSummedPassiveResistancePercent}%");
        }
    }

    [Fact]
    public void Every_shipped_resistance_rank_saves_its_share_over_100_hits_of_every_shipped_enemy_hit()
    {
        var damages = EnemyHitDamages();
        var resistances = ShippedSkills.Load(out _).Where(s => s.IsPassive)
            .SelectMany(s => Enumerable.Range(1, s.MaxRank).Select(r => s.PassiveAt(r).DamageResistancePercent))
            .Where(r => r > 0).Distinct().Order().ToList();
        Assert.NotEmpty(resistances);
        foreach (var resistance in resistances)
        foreach (var damage in damages)
        {
            var carry = 0;
            var lost = 0;
            for (var i = 0; i < 100; i++) lost += DamageBonus.Resisted(damage, resistance, 0, carry, out carry);
            var expected = 100m * damage * (100 - resistance) / 100m;
            Assert.True(Math.Abs(lost - expected) <= 1, $"{resistance}% on {damage}-damage hits: 100 hits took {lost}, expected {expected} within 1");
        }
    }

    /// <summary>Every distinct damage a shipped enemy attack deals (<c>config/enemies/*.tres</c>).</summary>
    private static List<int> EnemyHitDamages()
    {
        var damages = Directory.GetFiles(Path.Combine(ShippedSkills.ConfigDir, "enemies"), "*.tres")
            .SelectMany(f => Tres.Read(f).Sections.Values)
            .Select(f => Tres.Int(f, "Damage", 0)).Where(d => d > 0).Distinct().Order().ToList();
        Assert.Contains(12, damages); // the grunt's swing: the read finds the enemy hits
        return damages;
    }

    [Fact]
    public void More_resistance_under_super_armor_never_takes_more_over_100_hits_of_any_shipped_enemy_hit()
    {
        // A player in a skill's super armor (30%, the default) with lasting resistance r and r + 2, through the resolver.
        int Lost(int damage, int resistance)
        {
            var target = new TargetSnapshot(false, false, Team.Players, HpLeft: 1_000_000, SuperArmor: 30, DamageResistance: resistance);
            var resolver = new HitResolver(_ => target);
            resolver.RegisterAttack(new AttackSpec("enemy", damage));
            var lost = 0;
            for (var i = 0; i < 100; i++)
            {
                Assert.True(resolver.BeginActivation(1, "enemy", i, Team.Enemies));
                resolver.Submit(new HitClaim(1, 100, "enemy", i, i, target));
                var hit = Assert.Single(resolver.Resolve());
                lost += hit.Damage;
                if (hit.DamageCarry is { } carry) target = target with { DamageCarry = carry };
            }
            return lost;
        }

        foreach (var damage in EnemyHitDamages())
        for (var r = 0; r <= 24; r++)
        {
            var at = Lost(damage, r);
            var more = Lost(damage, r + 2);
            Assert.True(more <= at, $"{damage}-damage hits under 30% super armor: {r + 2}% resistance took {more} over 100 hits, {r}% took {at}");
        }
    }

    [Fact]
    public void The_shipped_skills_pass_the_feel_checks()
    {
        var skills = ShippedSkills.Load(out _);
        var problems = new List<string>();
        // Level 1 without passives is held to the band; the level cap with every passive at max rank only to the cap's bound.
        foreach (var (level, feelPool) in new[] { (1, FeelPool.Start), (LevelTuning.LevelCap, FeelPool.Cap) })
        {
            var mp = ShippedSkills.Mp();
            mp = mp with { MaxMp = mp.MaxMp + ShippedSkills.Levels().MaxMpBonusAt(level) };
            problems.AddRange(SkillFeel.Problems(skills, ShippedSkills.Attacks(), mp, ShippedSkills.Feel(), ShippedSkills.Dodge(), feelPool, ShippedSkills.Input().LongPressTicks)
                .Select(p => $"level {level}: {p}"));
            // Logged per skill set, as the feel checks judge them.
            foreach (var set in ShippedSkills.BranchSets(skills))
            {
                var name = set.Any(s => s.Section == SkillSection.BranchA) ? "base + branch A" : set.Any(s => s.Section == SkillSection.BranchB) ? "base + branch B" : "base";
                var pool = mp.MaxMp + (feelPool == FeelPool.Cap ? PassiveEffects.AtMaxRank(set).MaxMp : 0);
                foreach (var r in SkillFeel.RotationDrains(set, pool, mp.RegenPerSecond, ShippedSkills.Feel()))
                    output.WriteLine($"level {level} {name} rotation at {r.Name}: {r.Skills} skills, opening burst {r.BurstMp} MP of {pool}, sustained drain "
                        + $"{r.DrainPerSecond:F1} MP/s - regen {mp.RegenPerSecond} = net {r.NetPerSecond:F1} MP/s, a full pool lasts {r.FullPoolSeconds:F1} s after the burst");
            }
        }
        foreach (var line in problems) output.WriteLine(line);
        Assert.Empty(problems);
    }

    /// <summary>
    /// The longest protected chain of the shipped skills and dodge: a charge halted on its last move tick keeps its super armor
    /// to tick 27 (28 ticks), then a buffered S+RMB's guard window (22) follows; the dodge only joins on its long-press tick.
    /// A long press of 16 would join the charge to the dodge's invulnerability (12 + 28 + 22 = 62), over the cap.
    /// </summary>
    [Fact]
    public void The_shipped_protected_chain_counts_the_halted_charge_and_the_real_long_press_tick()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        var run = SkillFeel.LongestProtected(skills, feel.MaxProtectedTicks * 2, ShippedSkills.Dodge(), feel.MaxSearchStates, longPressTicks: ShippedSkills.Input().LongPressTicks);
        output.WriteLine($"shipped: {run}");
        Assert.True(run.Ticks >= 50, $"{run}");
        Assert.True(run.Ticks <= feel.MaxProtectedTicks, $"{run}");

        var early = SkillFeel.LongestProtected(skills, feel.MaxProtectedTicks * 2, ShippedSkills.Dodge(), feel.MaxSearchStates, longPressTicks: 16);
        output.WriteLine($"long press 16: {early}");
        Assert.True(early.Ticks > feel.MaxProtectedTicks, $"{early}");
        Assert.Contains(SkillFeel.Problems(skills, ShippedSkills.Attacks(), ShippedSkills.Mp(), feel, ShippedSkills.Dodge(), longPressTicks: 16),
            line => line.StartsWith("chaining the skills and the dodge gives"));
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
        Assert.Equal([150, 144, 138, 132, 126], Enumerable.Range(1, 5).Select(r => launcher.Resolve(r).CooldownTicks));
        Assert.Equal([25, 24, 23, 22, 21], Enumerable.Range(1, 5).Select(r => launcher.Resolve(r).MpCost));
        Assert.All(Enumerable.Range(1, 5), r => Assert.Equal(14, launcher.Resolve(r).Hits[0].Hit.Damage));
    }

    /// <summary>
    /// Protected windows (guard, super armor, invulnerable) run on the skill's own ticks, so the user's own hit-stop stretches
    /// them in real time: each shipped skill's protected run plus the hit-stop of every hit live inside it stays inside the
    /// cap, at every rank and pick. Ultimates are left out of the cap (a full Wrath gauge gates them). Super armor keeps a
    /// resistance well under 100% (at most 50, a working assumption).
    /// </summary>
    [Fact]
    public void Every_shipped_protected_run_stays_under_the_cap_in_world_ticks_and_super_armor_well_under_100()
    {
        var cap = ShippedSkills.Feel().MaxProtectedTicks;
        foreach (var skill in ShippedSkills.Load(out _))
        {
            var windows = new[] { skill.GuardWindow, skill.ProtectedSuperArmorWindow, skill.InvulnerableWindow }.Where(w => !w.IsEmpty).ToList();
            if (!skill.SuperArmorWindow.IsEmpty) Assert.InRange(skill.SuperArmorResistance, 0, 50);
            if (windows.Count == 0 || skill.Role == SkillRole.Ultimate) continue;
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

    private static readonly string[] SequenceLess = ["warrior.lunge", "warrior.whirl", "warrior.hook", "warrior.rising_slash"];

    [Fact]
    public void The_four_sequence_less_base_skills_are_skillbar_skills_with_ranks_and_two_milestone_pairs()
    {
        var skills = ShippedSkills.Load(out _);
        foreach (var id in SequenceLess)
        {
            var s = skills.Single(k => k.Id == id);
            Assert.Equal((SkillRole.Normal, SkillSection.Base, SkillStart.Ground), (s.Role, s.Section, s.StartsOn));
            Assert.Null(s.Sequence);
            Assert.True(s.Slottable, id);
            Assert.Equal(5, s.MaxRank);
            Assert.Equal(4, s.Ranks.Count);
            Assert.Equal([3, 5], s.Milestones.Select(m => m.Rank));
            Assert.All(s.Milestones, m => Assert.Equal(2, m.Options.Count));
            // design.md's examples: at least one pick launches higher or pulls enemies in.
            Assert.Contains(s.Milestones.SelectMany(m => m.Options), o => o.PullIn is not null || o.LaunchHeightFactorAdd > 0f);
            Assert.True(s.GuardWindow.IsEmpty && s.SuperArmorWindow.IsEmpty && s.InvulnerableWindow.IsEmpty, $"{id} has no protected ticks");
        }
    }

    [Fact]
    public void The_lunge_has_srs_numbers_and_its_mp_cost_and_cooldown_fall_with_rank()
    {
        var lunge = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.lunge");
        var ranks = Enumerable.Range(1, 5).Select(r => lunge.Resolve(r)).ToList();
        Assert.Equal([5, 7, 10, 15, 20], ranks.Select(r => Assert.Single(r.Hits).Hit.Damage));
        Assert.Equal((25, 1800), (ranks[0].MpCost, ranks[0].CooldownTicks));
        Assert.Equal([25, 24, 23, 22, 20], ranks.Select(r => r.MpCost));
        Assert.Equal([1800, 1740, 1680, 1620, 1560], ranks.Select(r => r.CooldownTicks));
        // A gap closer: it travels while its hit is live.
        Assert.True(lunge.Frames.LungeDistance >= 2f, $"lunge {lunge.Frames.LungeDistance} m");
        Assert.True(lunge.Hits[0].Window.Start <= lunge.ActiveTicks.Start && lunge.Hits[0].Window.End == lunge.ActiveTicks.End);
    }

    /// <summary>
    /// The MP rotation check judges the kit's total drain, which the launcher dominates, so each skill's own cost and
    /// cooldown are pinned here per rank, and each pick's change to them: a change to one shows up even when the total
    /// stays in its band.
    /// </summary>
    private static readonly Dictionary<string, (int[] Mp, int[] Cooldown, Dictionary<(int Rank, string Id), (int Mp, int Cooldown)> Picks)> PinnedMpPace = new()
    {
        ["warrior.dash_cut"] = ([22, 22, 21, 21, 20], [1140, 1110, 1080, 1050, 1020],
            new() { [(3, "far")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "cheap")] = (-4, 0) }),
        ["warrior.bulwark_bash"] = ([25, 25, 24, 24, 23], [1200, 1170, 1140, 1110, 1080],
            new() { [(3, "pull")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "quick")] = (0, -120) }),
        ["warrior.heaving_stomp"] =([20, 20, 19, 19, 18], [1080, 1050, 1020, 990, 960],
            new() { [(3, "higher")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "quick")] = (0, -120) }),
        ["warrior.shield_sweep"] = ([15, 15, 14, 14, 13], [900, 885, 870, 855, 840],
            new() { [(3, "reel")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "cheap")] = (-4, 0) }),
        ["warrior.hook"] = ([15, 15, 14, 14, 13], [600, 588, 576, 564, 552],
            new() { [(3, "reel")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "quick")] = (0, -120) }),
        ["warrior.launcher"] = ([25, 24, 23, 22, 21], [150, 144, 138, 132, 126], []),
        ["warrior.lunge"] = ([25, 24, 23, 22, 20], [1800, 1740, 1680, 1620, 1560],
            new() { [(3, "pull")] = (0, 0), [(3, "far")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "quick")] = (0, -300) }),
        ["warrior.rapid_cuts"] = ([12, 12, 11, 11, 10], [560, 540, 500, 470, 460],
            new() { [(3, "pull")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "cheap")] = (-3, 0) }),
        ["warrior.rising_slash"] = ([20, 20, 19, 19, 18], [420, 408, 396, 384, 372],
            new() { [(3, "higher")] = (0, 0), [(3, "pull")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "quick")] = (0, -60) }),
        ["warrior.shield_blast"] = ([10, 10, 9, 9, 8], [480, 468, 456, 444, 432], []),
        ["warrior.side_swing"] = ([6, 6, 5, 5, 5], [360, 354, 348, 342, 336], []),
        ["warrior.twin_cross"] = ([18, 18, 17, 17, 16], [960, 940, 920, 900, 880],
            new() { [(3, "pull")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "quick")] = (0, -120) }),
        ["warrior.whirl"] = ([20, 20, 19, 19, 18], [720, 700, 680, 660, 640],
            new() { [(3, "pull")] = (0, 0), [(3, "wide")] = (0, 0), [(5, "heavy")] = (0, 0), [(5, "cheap")] = (-5, 0) }),
    };

    [Fact]
    public void Every_rotation_skills_mp_cost_and_cooldown_are_pinned_at_every_rank_and_pick()
    {
        var skills = ShippedSkills.Load(out _);
        // The branch choice is final, so each rotation plays the base section and one branch (as the feel checks do).
        var played = ShippedSkills.BranchSets(skills).SelectMany(set => SkillFeel.RotationSet(set, ShippedSkills.Feel().RotationSlots)).DistinctBy(s => s.Id).ToList();
        Assert.Equal(PinnedMpPace.Keys.Order(StringComparer.Ordinal), played.Select(s => s.Id).Order(StringComparer.Ordinal));
        foreach (var skill in played)
        {
            var (mp, cooldown, picks) = PinnedMpPace[skill.Id];
            var offered = skill.Milestones.SelectMany(m => m.Options.Select(o => (m.Rank, o.Id))).ToList();
            Assert.True(picks.Keys.ToHashSet().SetEquals(offered), $"{skill.Id} picks {string.Join(", ", offered)}");
            var rankOf = offered.ToDictionary(o => o.Id, o => o.Rank);
            var variants = skill.AllVariants().ToList();
            Assert.Equal(skill.MaxRank, variants.Count(v => v.Modifiers.Count == 0));
            foreach (var v in variants)
            {
                var want = (Mp: mp[v.Rank - 1] + v.Modifiers.Sum(m => picks[(rankOf[m], m)].Mp), Cooldown: cooldown[v.Rank - 1] + v.Modifiers.Sum(m => picks[(rankOf[m], m)].Cooldown));
                Assert.True(want == (v.MpCost, v.CooldownTicks), $"{v.Name}: MP {v.MpCost}, cooldown {v.CooldownTicks}; pinned {want.Mp}, {want.Cooldown}");
            }
        }
    }

    [Fact]
    public void Only_the_lunge_and_the_hook_set_their_own_damage_share_floor()
    {
        var own = ShippedSkills.Load(out _).Where(s => s.MinDamageShare >= 0).ToDictionary(s => s.Id, s => s.MinDamageShare);
        Assert.Equal(["warrior.hook", "warrior.lunge"], own.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(0.3, own["warrior.lunge"], 5);
        Assert.Equal(0.4, own["warrior.hook"], 5);
    }

    [Fact]
    public void The_whirl_gains_hits_with_rank_each_under_its_own_attack_id()
    {
        var whirl = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.whirl");
        Assert.Equal([3, 3, 4, 4, 5], Enumerable.Range(1, 5).Select(r => whirl.Resolve(r).Hits.Count));
        var top = whirl.Resolve(5);
        Assert.Equal(top.Hits.Count, top.Hits.Select(h => h.AttackId).Distinct().Count());
        // Hits one after another, never two live on the same tick, all around the user.
        var windows = top.Hits.Select(h => h.Hit.Window).OrderBy(w => w.Start).ToList();
        for (var i = 1; i < windows.Count; i++) Assert.True(windows[i].Start > windows[i - 1].End);
        Assert.All(top.Hits, h => Assert.Equal(0f, h.Hit.HitboxOffset.Z));
    }

    [Fact]
    public void The_hook_pulls_every_hit_in_at_every_rank_and_pick()
    {
        var hook = ShippedSkills.Load(out _).Single(s => s.Id == "warrior.hook");
        Assert.All(hook.AllVariants().SelectMany(v => v.Hits), h =>
        {
            Assert.Equal(KnockbackMode.PullIn, h.Hit.Mode);
            Assert.True(h.Hit.KnockbackDistance > 1f, $"{h.AttackId} pulls {h.Hit.KnockbackDistance} m");
        });
        // It reaches in front of the user, past a basic swing.
        var hit = hook.Hits[0];
        Assert.True(-hit.HitboxOffset.Z + hit.HitboxSize.Z / 2f >= 3f);
    }

    [Fact]
    public void The_rising_slash_launches_and_its_cooldown_is_longer_than_the_launchers_at_every_rank_and_pick()
    {
        var skills = ShippedSkills.Load(out _);
        var rising = skills.Single(s => s.Id == "warrior.rising_slash");
        var launcher = skills.Single(s => s.Id == "warrior.launcher");
        Assert.All(rising.AllVariants(), v => Assert.True(v.Launches, v.Name));
        var longestLauncher = launcher.AllVariants().Max(v => v.CooldownTicks);
        Assert.True(rising.AllVariants().Min(v => v.CooldownTicks) > longestLauncher);
        Assert.Contains(rising.AllVariants(), v => v.Hits.Any(h => h.Hit.LaunchHeightFactor > 1f));
    }

    [Fact]
    public void Every_hit_of_the_sequence_less_skills_reaches_a_target_at_launch_height()
    {
        var skills = ShippedSkills.Load(out _).Where(s => SequenceLess.Contains(s.Id));
        var problems = LaunchReach.SkillProblems(new TargetTuning().LaunchHeight, skills.SelectMany(s => s.AllVariants()));
        foreach (var line in problems) output.WriteLine(line);
        Assert.Empty(problems);
        // Red check: a target a metre higher is out of reach.
        Assert.NotEmpty(LaunchReach.SkillProblems(new TargetTuning().LaunchHeight + 1f, skills.Select(s => s.Resolve(1))));
    }

    [Fact]
    public void The_sequence_less_skills_need_their_level_and_prerequisite_in_the_tree()
    {
        var skills = ShippedSkills.Load(out _);
        var data = ShippedSkills.Tree();
        var entries = SequenceLess.ToDictionary(id => id, id => data.Entries.Single(e => e.SkillId == id));
        Assert.Equal([2, 4, 3, 6], SequenceLess.Select(id => entries[id].RequiredLevel));
        Assert.Null(entries["warrior.lunge"].Prerequisite);
        Assert.Null(entries["warrior.hook"].Prerequisite);
        Assert.Equal(new SkillPrerequisite("warrior.lunge", 1), entries["warrior.whirl"].Prerequisite);
        Assert.Equal(new SkillPrerequisite("warrior.launcher", 2), entries["warrior.rising_slash"].Prerequisite);

        var tree = new SkillTree(data, skills);
        Assert.All(SequenceLess, id => Assert.False(tree.IsLearned(id)));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.lunge", 1, 10));
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, tree.CanUnlock("warrior.whirl", 20, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.lunge", 2, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.whirl", 4, 10));
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, tree.CanUnlock("warrior.rising_slash", 20, 10));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.launcher", 20, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.rising_slash", 6, 10));
    }

    [Fact]
    public void The_rotation_plays_the_slotless_skills_and_at_most_the_slot_count_of_the_others()
    {
        var skills = ShippedSkills.Load(out _);
        var feel = ShippedSkills.Feel();
        Assert.Equal(Skillbar.SlotCount, feel.RotationSlots);
        // Every shipped skill of the base section and one branch but the movement skill and the passives, which take no part.
        Assert.Contains(skills, s => s.Role == SkillRole.Movement);
        foreach (var set in ShippedSkills.BranchSets(skills))
            Assert.Equal(set.Where(s => s.Role is not (SkillRole.Movement or SkillRole.Ultimate) && !s.IsPassive).Select(s => s.Id).Order(),
                SkillFeel.RotationSet(set, feel.RotationSlots).Select(s => s.Id).Order());
        skills = skills.Where(s => s.Section == SkillSection.Base).ToList();
        // With two slots: the basic set, then the two skills draining the most MP per tick at rank 1.
        var two = SkillFeel.RotationSet(skills, 2).Select(s => s.Id).ToList();
        Assert.Equal(5, two.Count);
        Assert.Contains("warrior.launcher", two);
        Assert.Contains("warrior.side_swing", two);
        Assert.Contains("warrior.rising_slash", two);
        Assert.Contains("warrior.whirl", two);
    }

    private static readonly string[] BranchASkills = ["warrior.shield_sweep", "warrior.bulwark_bash", "warrior.heaving_stomp"];

    [Fact]
    public void A_branch_with_only_its_ultimate_makes_no_set_of_its_own()
    {
        var skills = ShippedSkills.Load(out _)
            .Where(s => s.Section != SkillSection.BranchB)
            .Append(new SkillData { Id = "warrior.test_ultimate", Section = SkillSection.BranchB, Role = SkillRole.Ultimate })
            .ToList();

        var sets = ShippedSkills.BranchSets(skills);

        Assert.DoesNotContain(sets, set => set.Any(s => s.Section == SkillSection.BranchB));
        Assert.False(ShippedSkills.HasBranchSkills(skills, SkillSection.BranchB));
        Assert.Equal(new[] { SkillSection.BranchA, SkillSection.BranchB }.Count(b => ShippedSkills.HasBranchSkills(skills, b)), sets.Count);
    }

    [Fact]
    public void The_tree_names_both_branches_and_only_branch_b_carries_the_shield_on_the_back()
    {
        var data = new SkillTree(ShippedSkills.Tree(), ShippedSkills.Load(out _)).Data;
        var a = data.BranchInfo(SkillSection.BranchA);
        var b = data.BranchInfo(SkillSection.BranchB);
        Assert.Equal(2, data.Branches.Count);
        Assert.NotEqual(SkillBranchInfo.DefaultName(SkillSection.BranchA), a.Name);
        Assert.NotEqual(SkillBranchInfo.DefaultName(SkillSection.BranchB), b.Name);
        Assert.NotEqual(a.Name, b.Name);
        Assert.False(string.IsNullOrWhiteSpace(a.Description) || string.IsNullOrWhiteSpace(b.Description));
        Assert.False(a.ShieldOnBack);
        Assert.True(b.ShieldOnBack);
        Assert.Equal(10, data.AdvancedLevel);
    }

    [Fact]
    public void Branch_a_ships_three_skillbar_skills_with_ranks_and_two_milestone_pairs_learned_from_the_advanced_level()
    {
        var skills = ShippedSkills.Load(out _);
        var data = ShippedSkills.Tree();
        Assert.Equal(BranchASkills.Order(), skills.Where(s => s.Section == SkillSection.BranchA && s.Role != SkillRole.Ultimate).Select(s => s.Id).Order());
        foreach (var id in BranchASkills)
        {
            var s = skills.Single(k => k.Id == id);
            Assert.Equal((SkillRole.Normal, SkillStart.Ground), (s.Role, s.StartsOn));
            Assert.Null(s.Sequence);
            Assert.True(s.Slottable, id);
            Assert.Equal(5, s.MaxRank);
            Assert.Equal([3, 5], s.Milestones.Select(m => m.Rank));
            Assert.All(s.Milestones, m => Assert.Equal(2, m.Options.Count));
            Assert.InRange(data.Entries.Single(e => e.SkillId == id).RequiredLevel, data.AdvancedLevel, LevelTuning.LevelCap);
        }
        // Guard and control: one skill keeps super armor up to its hit, one pulls in at every rank and pick, one launches at every rank and pick.
        var bash = skills.Single(s => s.Id == "warrior.bulwark_bash");
        Assert.Equal(new TickWindow(0, bash.Hits[0].Window.End), bash.SuperArmorWindow);
        Assert.All(skills.Single(s => s.Id == "warrior.shield_sweep").AllVariants().SelectMany(v => v.Hits), h => Assert.Equal(KnockbackMode.PullIn, h.Hit.Mode));
        Assert.All(skills.Single(s => s.Id == "warrior.heaving_stomp").AllVariants(), v => Assert.True(v.Launches, v.Name));
    }

    [Fact]
    public void Branch_skills_need_the_branch_the_advanced_level_and_their_prerequisite()
    {
        var tree = new SkillTree(ShippedSkills.Tree(), ShippedSkills.Load(out _));
        Assert.Equal(SkillTreeResult.BranchLocked, tree.CanUnlock("warrior.shield_sweep", 20, 19));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.ChooseBranch(SkillSection.BranchA, 9));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchA, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.shield_sweep", 10, 19));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.bulwark_bash", 10, 19));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.bulwark_bash", 11, 19));
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, tree.CanUnlock("warrior.heaving_stomp", 20, 19));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.shield_sweep", 13, 19));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.heaving_stomp", 13, 19));
        // A reset keeps the branch.
        Assert.Equal(SkillTreeResult.Done, tree.Reset(runActive: false, out _));
        Assert.Equal(SkillSection.BranchA, tree.Branch);
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.shield_sweep", 10, 19));
    }

    private static readonly string[] BranchBSkills = ["warrior.rapid_cuts", "warrior.twin_cross", "warrior.dash_cut"];

    [Theory]
    [InlineData("warrior.rapid_cuts", "warrior.whirl")]
    [InlineData("warrior.twin_cross", "warrior.hook")]
    [InlineData("warrior.dash_cut", "warrior.lunge")]
    public void A_branch_b_skill_deals_more_damage_per_cooldown_second_than_its_nearest_base_skill_at_every_rank(string branchId, string baseId)
    {
        // Branch B's edge is speed: a branch B player still has the base skill, so its branch twin must pay off more often.
        var skills = ShippedSkills.Load(out _);
        var branch = skills.Single(s => s.Id == branchId);
        var basic = skills.Single(s => s.Id == baseId);
        for (var rank = 1; rank <= Math.Min(branch.MaxRank, basic.MaxRank); rank++)
        {
            var (b, s) = (branch.Resolve(rank), basic.Resolve(rank));
            Assert.True((long)b.TotalDamage * s.CooldownTicks > (long)s.TotalDamage * b.CooldownTicks,
                $"rank {rank}: {branchId} deals {b.TotalDamage} per {b.CooldownTicks} cooldown ticks, {baseId} {s.TotalDamage} per {s.CooldownTicks}");
        }
    }

    [Fact]
    public void Branch_b_ships_three_sword_only_multi_hit_skillbar_skills_with_ranks_and_two_milestone_pairs()
    {
        var skills = ShippedSkills.Load(out _);
        var data = ShippedSkills.Tree();
        Assert.Equal(BranchBSkills.Order(), skills.Where(s => s.Section == SkillSection.BranchB && s.Role != SkillRole.Ultimate).Select(s => s.Id).Order());
        foreach (var id in BranchBSkills)
        {
            var s = skills.Single(k => k.Id == id);
            Assert.Equal((SkillRole.Normal, SkillStart.Ground), (s.Role, s.StartsOn));
            Assert.Null(s.Sequence);
            Assert.True(s.Slottable, id);
            Assert.Equal(5, s.MaxRank);
            Assert.Equal([3, 5], s.Milestones.Select(m => m.Rank));
            Assert.All(s.Milestones, m => Assert.Equal(2, m.Options.Count));
            Assert.InRange(data.Entries.Single(e => e.SkillId == id).RequiredLevel, data.AdvancedLevel, LevelTuning.LevelCap);
            // Fast blade, sword only: no skill guard (nor its perfect guard), and more than one hit at every rank and pick.
            Assert.True(s.GuardWindow.IsEmpty && s.PerfectGuardTicks == 0, $"{id} has a guard window");
            Assert.All(s.AllVariants(), v => Assert.True(v.Hits.Count >= 2, $"{v.Name} has {v.Hits.Count} hit"));
        }
    }

    [Fact]
    public void Branch_b_skills_need_branch_b_the_advanced_level_and_their_prerequisite()
    {
        var skills = ShippedSkills.Load(out _);
        var other = new SkillTree(ShippedSkills.Tree(), skills);
        Assert.Equal(SkillTreeResult.Done, other.ChooseBranch(SkillSection.BranchA, 10));
        Assert.All(BranchBSkills, id => Assert.Equal(SkillTreeResult.BranchLocked, other.CanUnlock(id, 20, 19)));

        var tree = new SkillTree(ShippedSkills.Tree(), skills);
        Assert.Equal(SkillTreeResult.BranchLocked, tree.CanUnlock("warrior.rapid_cuts", 20, 19));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.ChooseBranch(SkillSection.BranchB, 9));
        Assert.Equal(SkillTreeResult.Done, tree.ChooseBranch(SkillSection.BranchB, 10));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.rapid_cuts", 10, 19));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.twin_cross", 10, 19));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.twin_cross", 11, 19));
        Assert.Equal(SkillTreeResult.PrerequisiteMissing, tree.CanUnlock("warrior.dash_cut", 20, 19));
        Assert.Equal(SkillTreeResult.Done, tree.RankUp("warrior.rapid_cuts", 13, 19));
        Assert.Equal(SkillTreeResult.LevelTooLow, tree.CanUnlock("warrior.dash_cut", 12, 19));
        Assert.Equal(SkillTreeResult.Done, tree.Unlock("warrior.dash_cut", 13, 19));
    }

    [Fact]
    public void Every_hit_of_the_branch_skills_reaches_a_target_at_launch_height()
    {
        var skills = ShippedSkills.Load(out _).Where(s => s.Section != SkillSection.Base && s.Role != SkillRole.Ultimate).ToList();
        Assert.NotEmpty(skills);
        var problems = LaunchReach.SkillProblems(new TargetTuning().LaunchHeight, skills.SelectMany(s => s.AllVariants()));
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
