using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillFeelTests
{
    // The planned MP defaults: max 100, 5 per second.
    private const int MaxMp = 100;
    private const double Regen = 5;

    private static List<string> Problems(IEnumerable<SkillData> skills, SkillFeelTuning? tuning = null) =>
        SkillFeel.Problems(skills.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(), new TargetTuning(), MaxMp, Regen, tuning ?? new SkillFeelTuning());

    [Fact]
    public void The_sample_set_passes_every_feel_check()
    {
        Assert.Empty(Problems(SkillSamples.Set));
    }

    [Fact]
    public void A_rotation_empties_the_pool_on_the_first_start_it_cant_pay()
    {
        // 10 MP every second, no regen: starts on ticks 0, 60, ... 540, and tick 600 can't pay.
        var skill = (Lunge with { MpCost = 10, CooldownTicks = 60, RankChanges = [], Milestones = [] }).Sanitized(out _).Resolve(1);
        Assert.Equal(10.0, SkillFeel.RotationEmptySeconds([skill], 100, 0, 3600));
        Assert.Null(SkillFeel.RotationEmptySeconds([skill], 100, 10, 3600));
    }

    [Fact]
    public void A_rotation_waits_for_the_running_skill_unless_it_cancels_into_the_next()
    {
        // Two skills, 34 ticks each, 10 MP, long cooldowns: the second starts at the cancel window (tick 20) or at the end (tick 34).
        var a = (Lunge with { Id = "a", MpCost = 10, CooldownTicks = 3000, CancelInto = ["b"], RankChanges = [], Milestones = [] }).Sanitized(out _);
        var b = a with { Id = "b", CancelInto = [] };
        // 20 MP, no regen: the third start (a again, tick 3000) can't pay; what matters is that b started.
        Assert.Equal(50.0, SkillFeel.RotationEmptySeconds([a.Resolve(1), b.Resolve(1)], 20, 0, 6000));
        Assert.Equal(20.0 / 60, SkillFeel.RotationEmptySeconds([a.Resolve(1), b.Resolve(1)], 10, 0, 6000));
        var noCancel = a with { CancelInto = [] };
        Assert.Equal(34.0 / 60, SkillFeel.RotationEmptySeconds([noCancel.Resolve(1), b.Resolve(1)], 10, 0, 6000));
    }

    [Fact]
    public void A_rotation_that_empties_the_pool_too_fast_fails()
    {
        var p = Problems([Lunge with { MpCost = 60 }, Rise, Bulwark]);
        Assert.Contains(p, line => line.StartsWith("rotation at rank 1") && line.Contains("outside"));
    }

    [Fact]
    public void A_rotation_that_never_empties_the_pool_fails()
    {
        var p = Problems(SkillSamples.Set.Select(s => s with { MpCost = 1 }));
        Assert.Contains(p, line => line.Contains("never empties"));
    }

    [Fact]
    public void Ranks_that_drain_too_fast_fail_the_max_rank_rotation_only()
    {
        var p = Problems([Lunge with { Milestones = [Lunge.Milestones[0], new() { Rank = 5, Options = [new() { Id = "fast", CooldownTicks = -250 }, new() { Id = "cheap" }] }] }, Rise, Bulwark]);
        Assert.Contains(p, line => line.StartsWith("rotation at max rank"));
        Assert.DoesNotContain(p, line => line.StartsWith("rotation at rank 1"));
    }

    [Fact]
    public void Damage_per_tick_counts_every_hit_over_the_skills_length_and_hit_stop_lengthens_it()
    {
        // 20 + 15 damage over 34 ticks; each hit adds 4 ticks of hit-stop.
        var lunge = Lunge.Sanitized(out _).Resolve(1);
        Assert.Equal(35.0 / 34, SkillFeel.DamagePerTick(lunge, false));
        Assert.Equal(35.0 / 42, SkillFeel.DamagePerTick(lunge, true));
    }

    [Fact]
    public void A_skill_far_above_the_basic_chains_damage_per_tick_fails()
    {
        var p = Problems([Lunge, Rise, Bulwark with { Hits = [Hit(20, 23, 200)] }]);
        Assert.Contains(p, line => line.StartsWith("warrior.bulwark.r1 deals") && !line.Contains("hit-stop"));
        Assert.Contains(p, line => line.StartsWith("warrior.bulwark.r1 deals") && line.Contains("hit-stop"));
    }

    [Fact]
    public void A_rank_that_pushes_damage_out_of_the_band_fails_at_that_rank()
    {
        var p = Problems([Lunge with { RankChanges = [.. Lunge.RankChanges.Take(3), new() { DamagePercent = 200 }] }, Rise, Bulwark]);
        Assert.Contains(p, line => line.StartsWith("warrior.lunge.r5"));
        Assert.DoesNotContain(p, line => line.StartsWith("warrior.lunge.r4"));
    }

    [Fact]
    public void A_damaging_skill_far_below_the_basic_chain_fails_and_a_harmless_one_is_left_alone()
    {
        var p = Problems([Lunge, Rise, Bulwark with { Hits = [Hit(20, 23, 2)] }]);
        Assert.Contains(p, line => line.StartsWith("warrior.bulwark.r1 deals"));
        Assert.Empty(Problems([Lunge, Rise, Bulwark with { Hits = [] }]));
    }

    [Fact]
    public void One_launcher_keeps_a_target_up_for_one_launchs_airtime_at_most()
    {
        var target = new TargetTuning();
        var rise = Rise.Sanitized(out _);
        Assert.Equal(JuggleMath.AirtimeBoundTicks(target, heightFactor: 1.3f), SkillFeel.LongestJuggleTicks([rise], target, 3600));
        Assert.Equal(0, SkillFeel.LongestJuggleTicks([Lunge.Sanitized(out _)], target, 3600));
    }

    [Fact]
    public void A_launch_cycle_with_no_landing_fails()
    {
        // Two launchers on short cooldowns cancelling into each other relaunch before the target can land.
        var a = Rise with { Id = "warrior.rise", CooldownTicks = 120, CancelInto = ["warrior.rise2"] };
        var b = Rise with { Id = "warrior.rise2", Sequence = null, Role = SkillRole.Normal, CooldownTicks = 120, CancelInto = ["warrior.rise"] };
        var p = Problems([a, b], new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Contains(p, line => line.StartsWith("the shortest launch cycle"));
        var juggle = SkillFeel.LongestJuggleTicks([a.Sanitized(out _), b.Sanitized(out _)], new TargetTuning(), 1200);
        Assert.True(juggle >= 1200, $"{juggle}");
    }

    [Fact]
    public void A_launch_modifier_that_lowers_the_cooldown_counts_in_the_cycle()
    {
        var target = new TargetTuning();
        var airtime = JuggleMath.AirtimeBoundTicks(target, heightFactor: 1.3f);
        // Rank 3 "fast" takes the cooldown under the airtime: back-to-back launches never let it land.
        var rise = Rise with
        {
            Milestones = [new() { Rank = 3, Options = [new() { Id = "high", LaunchHeightFactorAdd = 0.3f }, new() { Id = "fast", CooldownTicks = 34 - 240 }] }],
        };
        Assert.True(airtime > 34);
        Assert.Contains(Problems([rise], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void Ultimates_take_no_part_in_the_checks()
    {
        var ultimate = Rise with { Id = "warrior.wrath", Role = SkillRole.Ultimate, Sequence = null, MpCost = 0, CooldownTicks = 0, Hits = [Hit(8, 11, 400, AttackKind.Launcher)] };
        Assert.Empty(Problems([.. SkillSamples.Set, ultimate]));
    }

    [Fact]
    public void Feel_thresholds_are_data()
    {
        Assert.NotEmpty(Problems(SkillSamples.Set, new SkillFeelTuning { MaxDamageShare = 1.0 }));
        Assert.NotEmpty(Problems(SkillSamples.Set, new SkillFeelTuning { RotationEmptySeconds = 60, RotationTolerance = 0.1 }));
        Assert.NotEmpty(Problems(SkillSamples.Set, new SkillFeelTuning { MaxJuggleTicks = 30 }));
    }

    [Fact]
    public void Default_feel_tuning_is_clean()
    {
        var t = new SkillFeelTuning();
        Assert.Same(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Bad_feel_tuning_falls_back()
    {
        var d = new SkillFeelTuning();
        var s = new SkillFeelTuning { RotationEmptySeconds = 0, RotationTolerance = double.NaN, MinDamageShare = -1, MaxDamageShare = 99, MaxJuggleTicks = 0 }.Sanitized(out var problems);
        Assert.Equal(d, s);
        Assert.Equal(5, problems.Count);
        var swapped = new SkillFeelTuning { MinDamageShare = 3, MaxDamageShare = 2 }.Sanitized(out problems);
        Assert.Equal((d.MinDamageShare, d.MaxDamageShare), (swapped.MinDamageShare, swapped.MaxDamageShare));
        Assert.Single(problems);
    }
}
