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
        // Two skills, 34 ticks each, 10 MP, long cooldowns: the second starts at the cancel window (tick 30) or at the end (tick 34).
        var a = (Lunge with { Id = "a", MpCost = 10, CooldownTicks = 3000, CancelInto = ["b"], RankChanges = [], Milestones = [] }).Sanitized(out _);
        var b = a with { Id = "b", CancelInto = [] };
        // 20 MP, no regen: the third start (a again, tick 3000) can't pay; what matters is that b started.
        Assert.Equal(50.0, SkillFeel.RotationEmptySeconds([a.Resolve(1), b.Resolve(1)], 20, 0, 6000));
        Assert.Equal(30.0 / 60, SkillFeel.RotationEmptySeconds([a.Resolve(1), b.Resolve(1)], 10, 0, 6000));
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
    public void Damage_per_tick_counts_every_hit_until_the_skill_can_be_left_and_hit_stop_lengthens_it()
    {
        // 20 + 15 damage until the chain and cancel windows open on tick 30 (34 ticks long); each hit adds 4 ticks of hit-stop.
        var lunge = Lunge.Sanitized(out _).Resolve(1);
        Assert.Equal(30, lunge.ExitTicks);
        Assert.Equal(35.0 / 30, SkillFeel.DamagePerTick(lunge, false));
        Assert.Equal(35.0 / 38, SkillFeel.DamagePerTick(lunge, true));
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
        // From the window's first tick (8) until a launch on its last tick (11) lands.
        Assert.Equal(11 - 8 + JuggleMath.AirtimeBoundTicks(target, heightFactor: 1.3f), SkillFeel.LongestJuggleTicks([rise], target, 3600));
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
        var noProtected = new SkillFeelTuning { MaxProtectedTicks = 0 }.Sanitized(out problems);
        Assert.Equal(d.MaxProtectedTicks, noProtected.MaxProtectedTicks);
        Assert.Single(problems);
    }

    [Fact]
    public void A_slower_launcher_in_the_set_doesnt_hide_an_endless_juggle()
    {
        // B relaunches every 50 ticks, far inside a launch's airtime; A is a slow launcher that lands first.
        var a = Plain("a", 0, 1, 299, 300, 10, Hit(0, 0, 1, AttackKind.Launcher)).Sanitized(out _);
        var b = Plain("b", 5, 1, 14, 50, 10, Hit(5, 5, 1, AttackKind.Launcher)).Sanitized(out _);
        var target = new TargetTuning();
        Assert.Equal(1200, SkillFeel.LongestJuggleTicks([b], target, 1200));
        Assert.Equal(1200, SkillFeel.LongestJuggleTicks([a, b], target, 1200));
        Assert.Equal(1200, SkillFeel.LongestJuggleTicks([b, a], target, 1200));
        Assert.Contains(Problems([a, b], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void Every_launcher_hit_is_its_own_launch()
    {
        var target = new TargetTuning();
        var airtime = JuggleMath.AirtimeBoundTicks(target);
        var hits = new[] { 5, 60, 120, 180, 240, 300, 360 }.Select(t => Hit(t, t, 1, AttackKind.Launcher)).ToArray();
        var many = Plain("many", 5, 400, 10, 3000, 10, hits).Sanitized(out _);
        // The first launch on tick 5, the last on tick 360, each well inside the one before's airtime.
        Assert.Equal(360 + airtime - 5, SkillFeel.LongestJuggleTicks([many], target, 3600));
        // Relaunched as soon as it is ready again (tick 415), the first launch comes before the last one lands.
        var again = Plain("again", 5, 400, 10, 415, 10, hits).Sanitized(out _);
        Assert.Equal(3600, SkillFeel.LongestJuggleTicks([again], target, 3600));
    }

    [Fact]
    public void A_skill_cancelled_early_counts_its_damage_until_it_can_be_left()
    {
        // 127 damage, dodge-cancellable from tick 9 of 69: only 9 ticks of the user's time.
        var nuke = Plain("nuke", 6, 3, 60, 300, 10, Hit(6, 8, 127)).Sanitized(out _);
        Assert.Equal(9, nuke.Resolve(1).ExitTicks);
        Assert.Equal(127.0 / 9, SkillFeel.DamagePerTick(nuke.Resolve(1), false));
        Assert.Contains(Problems([Lunge, Rise, Bulwark, nuke], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("nuke.r1 deals") && !line.Contains("hit-stop"));
        // Nothing may cancel it and it has no chain window: the user waits out its whole length.
        var stuck = nuke with { Frames = nuke.Frames with { CancelledBy = AttackCancels.None } };
        Assert.Equal(69, stuck.Resolve(1).ExitTicks);
        Assert.Equal(9, (stuck with { CancelInto = ["warrior.rise"] }).Resolve(1).ExitTicks);
    }

    [Fact]
    public void The_rotation_doesnt_depend_on_the_list_order()
    {
        var free = Plain("free", 6, 3, 21, 30, 0, Hit(6, 8, 10)).Sanitized(out _).Resolve(1);
        var cost = Plain("cost", 6, 3, 21, 120, 25, Hit(6, 8, 30)).Sanitized(out _).Resolve(1);
        var first = SkillFeel.RotationEmptySeconds([free, cost], 100, 5, 3600);
        Assert.NotNull(first);
        Assert.Equal(first, SkillFeel.RotationEmptySeconds([cost, free], 100, 5, 3600));
    }

    [Fact]
    public void Protected_ticks_chained_past_the_cap_fail()
    {
        Assert.Equal(20, SkillFeel.LongestProtectedTicks([Bulwark.Sanitized(out _)], 3600));
        // Super armor over a whole 40-tick skill: each alone is under 60, back to back they give 80.
        var a = Plain("a", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 39) };
        var b = a with { Id = "b" };
        Assert.Equal(40, SkillFeel.LongestProtectedTicks([a.Sanitized(out _)], 3600));
        Assert.Equal(80, SkillFeel.LongestProtectedTicks([a.Sanitized(out _), b.Sanitized(out _)], 3600));
        Assert.Contains(Problems([Lunge, Rise, a, b], new SkillFeelTuning { RotationTolerance = 1 }), line => line.Contains("protected ticks"));
        // Starting the next skill ends the running one's window: y's armor (ticks 20-49 of 60) can't join a's,
        // because cancelling into y on tick 20 ends a's armor there, and y's armor ends 10 ticks before a can start.
        var x = a with { Id = "x", CancelInto = ["y"] };
        var y = Plain("y", 6, 3, 51, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(20, 49) };
        Assert.Equal(40, SkillFeel.LongestProtectedTicks([x.Sanitized(out _), y.Sanitized(out _)], 3600));
    }

    [Fact]
    public void An_invulnerable_skill_on_its_own_length_cooldown_is_endless()
    {
        var i = Plain("i", 6, 3, 21, 0, 0, Hit(6, 8, 10)) with { InvulnerableWindow = new(0, 999) };
        Assert.Equal(3600, SkillFeel.LongestProtectedTicks([i.Sanitized(out _)], 3600));
        Assert.Contains(Problems([Lunge, Rise, Bulwark, i], new SkillFeelTuning { RotationTolerance = 1 }), line => line.Contains("protected ticks"));
        Assert.NotEmpty(Problems(SkillSamples.Set, new SkillFeelTuning { MaxProtectedTicks = 10 }));
    }

    [Fact]
    public void The_run_search_stays_fast_with_many_skills_each_used_once()
    {
        // Ten skills, each invulnerable for ticks 0-5, cancellable into any other from tick 3, on a cooldown past the horizon.
        var ids = Enumerable.Range(0, 10).Select(i => $"s{i}").ToList();
        var skills = ids.Select(id => (Plain(id, 1, 2, 10, 36_000, 10, Hit(1, 2, 5)) with
        {
            InvulnerableWindow = new(0, 5), CancelInto = ids.Where(x => x != id).ToList(),
        }).Sanitized(out _)).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var run = SkillFeel.LongestProtectedTicks(skills, 120);
        clock.Stop();
        // Each starts as the one before's window ends: 10 x 6 ticks.
        Assert.Equal(60, run);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"{clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A_pull_in_launcher_counts_from_its_latest_launch()
    {
        var target = new TargetTuning();
        var airtime = JuggleMath.AirtimeBoundTicks(target);
        var pull = Hit(6, 8, 10, AttackKind.Launcher) with { Mode = KnockbackMode.PullIn, PullStopDistance = 1.5f, KnockbackDistance = 3f, KnockbackTicks = 60 };
        var slow = Plain("pull", 6, 3, 21, 3000, 10, pull).Sanitized(out var problems);
        Assert.Empty(problems);
        // The window's last tick (8), the 60-tick drive and the tick after it: launched on tick 69 at the latest.
        Assert.Equal(69, SkillFeel.LatestLaunchTick(slow.Hits[0]));
        Assert.Equal(69 + airtime - 6, SkillFeel.LongestJuggleTicks([slow], target, 3600));
        // Back every 150 ticks, its next launch comes before the latest one lands.
        var quick = slow with { CooldownTicks = 150 };
        Assert.Equal(1200, SkillFeel.LongestJuggleTicks([quick], target, 1200));
        Assert.Contains(Problems([quick], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void Damage_gets_one_line_per_skill()
    {
        var p = Problems([Lunge with { RankChanges = [new() { DamagePercent = 500 }] }, Rise, Bulwark]);
        var lines = p.Where(line => line.StartsWith("warrior.lunge.")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Single(lines, line => line.Contains("hit-stop"));
        Assert.All(lines, line => Assert.Contains("rank and pick sets of warrior.lunge are outside", line));
    }

    [Fact]
    public void Problems_sanitizes_its_tuning()
    {
        var b = Plain("b", 5, 1, 14, 50, 10, Hit(5, 5, 1, AttackKind.Launcher));
        var p = Problems([b], new SkillFeelTuning { MaxJuggleTicks = int.MaxValue, MaxProtectedTicks = int.MaxValue, RotationTolerance = 1 });
        Assert.Contains(p, line => line.StartsWith("tuning: MaxJuggleTicks"));
        Assert.Contains(p, line => line.StartsWith("tuning: MaxProtectedTicks"));
        Assert.Contains(p, line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void Cancel_targets_outside_the_set_are_reported_and_dont_end_a_skill_early()
    {
        // 100 damage over 69 ticks that nothing cancels: inside the band; cancellable from tick 9, far above it.
        var burst = Plain("burst", 6, 3, 60, 300, 10, Hit(6, 8, 100));
        burst = burst with { Frames = burst.Frames with { CancelledBy = AttackCancels.None } };
        var p = Problems([Lunge, Rise, Bulwark, burst with { CancelInto = ["nowhere"] }], new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Contains("burst CancelInto lists 'nowhere', not in the set; ignored", p);
        Assert.DoesNotContain(p, line => line.StartsWith("burst.r1 deals"));
        var real = Problems([Lunge, Rise, Bulwark, burst with { CancelInto = ["warrior.rise"] }], new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Contains(real, line => line.StartsWith("burst.r1 deals"));
        Assert.DoesNotContain(real, line => line.Contains("not in the set"));
    }

    [Fact]
    public void Huge_hits_dont_overflow_the_checks()
    {
        var o = Plain("o", 6, 3, 21, 60, 10, Hit(6, 8, int.MaxValue), Hit(6, 8, int.MaxValue));
        var p = Problems([Lunge, Rise, Bulwark, o]);
        Assert.Contains(p, line => line.StartsWith("o.r1 deals"));
    }
}
