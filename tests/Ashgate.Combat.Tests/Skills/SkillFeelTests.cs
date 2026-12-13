using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillFeelTests
{
    private static List<string> Problems(IEnumerable<SkillData> skills, SkillFeelTuning? tuning = null) =>
        SkillFeel.Problems(skills.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(), new TargetTuning(), new MpTuning(), tuning ?? new SkillFeelTuning());

    [Fact]
    public void The_mp_tuning_is_sanitized_and_its_numbers_used()
    {
        var p = SkillFeel.Problems(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(), new TargetTuning(),
            new MpTuning { MaxMp = 0 }, new SkillFeelTuning());
        Assert.Contains(p, line => line.StartsWith("mp: MaxMp 0"));
        Assert.Single(p);

        var slow = SkillFeel.Problems(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(), new TargetTuning(),
            new MpTuning { MaxMp = 10_000 }, new SkillFeelTuning());
        Assert.Contains(slow, line => line.Contains("10000 MP"));
    }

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

    /// <summary>The default chains with no skill cancel on L1 and R1, so a chain window leads to no skill sooner.</summary>
    private static AttackChainTuning NoSkillLink()
    {
        var c = new AttackChainTuning();
        AttackData NoSkill(AttackData a) => a with { CancelledBy = a.CancelledBy & ~AttackCancels.Skill };
        return c with { Left = [NoSkill(c.Left[0]), .. c.Left.Skip(1)], Right = [NoSkill(c.Right[0]), .. c.Right.Skip(1)] };
    }

    [Fact]
    public void A_rotation_reaches_any_skill_through_the_chain_window_and_L1()
    {
        // Rise lists only Lunge, but its chain window (tick 14) leads into L1, which a skill cancels from its tick 9.
        var rise = Rise.Sanitized(out _).Resolve(1);
        var bulwark = (Bulwark with { MpCost = 10 }).Sanitized(out _).Resolve(1);
        // 20 MP, no regen: Rise (15) on tick 0, then Bulwark (10) can't pay on the first tick it could start.
        Assert.Equal(23.0 / 60, SkillFeel.RotationEmptySeconds([rise, bulwark], 20, 0, 6000, new AttackChainTuning()));
        Assert.Equal(34.0 / 60, SkillFeel.RotationEmptySeconds([rise, bulwark], 20, 0, 6000, NoSkillLink()));
        Assert.Equal(34.0 / 60, SkillFeel.RotationEmptySeconds([rise, bulwark], 20, 0, 6000));

        // The same through the checks: 23 ticks is inside 0.21-0.39 s, 34 isn't.
        var set = new[] { Rise with { RankChanges = [], Milestones = [] }, Bulwark with { MpCost = 10, RankChanges = [], Milestones = [] } }
            .Select(s => s.Sanitized(out _)).ToList();
        var mp = new MpTuning { MaxMp = 20, RegenPerSecond = 0 };
        var tuning = new SkillFeelTuning { RotationEmptySeconds = 0.3, RotationTolerance = 0.3 };
        Assert.DoesNotContain(SkillFeel.Problems(set, new AttackChainTuning(), new TargetTuning(), mp, tuning), line => line.StartsWith("rotation"));
        Assert.Contains(SkillFeel.Problems(set, NoSkillLink(), new TargetTuning(), mp, tuning), line => line.StartsWith("rotation at rank 1 empties"));
    }

    [Fact]
    public void Protected_ticks_do_not_chain_through_the_chain_window_and_L1()
    {
        // Armor on ticks 0-29 of 40 and no cancel into each other. Through the chain window (tick 10) b could start on L1's
        // tick 9, but starting L1 ends a's armor and L1 has none, so the motor leaves a gap: one skill's 30 ticks.
        var a = (Plain("a", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 29) }).Sanitized(out _);
        a = a with { Frames = a.Frames with { ChainWindow = new(10, 39) } };
        var b = a with { Id = "b" };
        Assert.Equal(30, SkillFeel.LongestProtected([a, b], 3600).Ticks);
        Assert.DoesNotContain(SkillFeel.Problems([a, b], new AttackChainTuning(), new TargetTuning(), new MpTuning(), new SkillFeelTuning { MaxProtectedTicks = 50, RotationTolerance = 1 }),
            line => line.Contains("protected ticks"));
    }

    [Fact]
    public void An_air_only_skills_chain_window_leads_to_no_skill()
    {
        // In the air a click during an attack starts no ground step, so Rise as an air skill reaches Bulwark only at its end.
        var rise = (Rise with { StartsOn = SkillStart.Air, Sequence = null, Role = SkillRole.Normal }).Sanitized(out _).Resolve(1);
        Assert.Equal(SkillStart.Air, rise.Data.StartsOn);
        var bulwark = (Bulwark with { MpCost = 10 }).Sanitized(out _).Resolve(1);
        Assert.Equal(34.0 / 60, SkillFeel.RotationEmptySeconds([rise, bulwark], 20, 0, 6000, new AttackChainTuning()));
        Assert.Equal(0, SkillFeel.LinkedDamagePerTick(rise, new AttackChainTuning().Left[0], 9, false));
        // Ground or air: the ground start counts.
        var both = (Rise with { StartsOn = SkillStart.Both, Sequence = null, Role = SkillRole.Normal }).Sanitized(out _).Resolve(1);
        Assert.Equal(SkillStart.Both, both.Data.StartsOn);
        Assert.Equal(23.0 / 60, SkillFeel.RotationEmptySeconds([both, bulwark], 20, 0, 6000, new AttackChainTuning()));
        Assert.Equal(32.0 / 23, SkillFeel.LinkedDamagePerTick(both, new AttackChainTuning().Left[0], 9, false));
    }

    [Fact]
    public void A_chain_window_closed_before_the_last_hit_has_passed_links_no_damage()
    {
        // Hits on ticks 6-8 and 20-22 (active 6-22), chain window 10-15: L1 can't start after the last hit inside it.
        var late = (Plain("late", 6, 17, 17, 600, 10, Hit(6, 8, 20), Hit(20, 22, 20))).Sanitized(out _);
        late = late with { Frames = late.Frames with { ChainWindow = new(10, 15) } };
        Assert.Equal(2, late.Resolve(1).Hits.Count);
        Assert.Equal(0, SkillFeel.LinkedDamagePerTick(late.Resolve(1), new AttackChainTuning().Left[0], 9, false));
        // Open until tick 23: L1 starts there.
        var open = late with { Frames = late.Frames with { ChainWindow = new(10, 23) } };
        Assert.Equal(50.0 / 32, SkillFeel.LinkedDamagePerTick(open.Resolve(1), new AttackChainTuning().Left[0], 9, false));
    }

    [Fact]
    public void A_launch_cycle_goes_through_the_chain_window_and_L1()
    {
        // 200 ticks long, launching on ticks 8-11, chain window from tick 10: without the link the next launcher
        // starts long after the target landed; with it from tick 19, so it relaunches just as the target lands.
        var target = new TargetTuning();
        var a = (Plain("a", 8, 4, 188, 3000, 10, Hit(8, 11, 22, AttackKind.Launcher)) with { }).Sanitized(out _);
        a = a with { Frames = a.Frames with { ChainWindow = new(10, 199) } };
        var b = a with { Id = "b" };
        var one = SkillFeel.LongestJuggleTicks([a], target, 3600);
        Assert.True(one < 200 - 11, $"one launch keeps it up {one} ticks");
        Assert.Equal(one, SkillFeel.LongestJuggle([a, b], target, 3600, chains: NoSkillLink()).Ticks);
        Assert.Equal(2 * one, SkillFeel.LongestJuggle([a, b], target, 3600, chains: new AttackChainTuning()).Ticks);
        var tuning = new SkillFeelTuning { MaxJuggleTicks = one + 1, RotationTolerance = 1 };
        Assert.Contains(SkillFeel.Problems([a, b], new AttackChainTuning(), target, new MpTuning(), tuning), line => line.StartsWith("the shortest launch cycle"));
        Assert.DoesNotContain(SkillFeel.Problems([a, b], NoSkillLink(), target, new MpTuning(), tuning), line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void The_damage_check_counts_L1_after_a_skills_chain_window()
    {
        var rise = Rise.Sanitized(out _).Resolve(1);
        var l1 = new AttackChainTuning().Left[0];
        // 22 + L1's 10, from the start until L1's skill cancel: chain window 14 + 9; hit-stop adds Rise's 4 and L1's 4.
        Assert.Equal(32.0 / 23, SkillFeel.LinkedDamagePerTick(rise, l1, 9, false));
        Assert.Equal(32.0 / 31, SkillFeel.LinkedDamagePerTick(rise, l1, 9, true));
        Assert.Equal(0, SkillFeel.LinkedDamagePerTick(Bulwark.Sanitized(out _).Resolve(1), l1, 9, false));

        // A band Rise alone (22 over 14 ticks) passes but Rise then L1 doesn't; then R1 (skill cancel from its tick 13) is lower still.
        var chains = new AttackChainTuning();
        var basic = AttackChainBalance.DamagePerTick(chains, AttackChainBalance.Plain(chains, AttackButton.Left));
        var tuning = new SkillFeelTuning { MinDamageShare = (22.0 / 14 + 32.0 / 23) / 2 / basic, RotationTolerance = 1 };
        var skills = SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList();
        Assert.Contains(SkillFeel.Problems(skills, chains, new TargetTuning(), new MpTuning(), tuning), line => line.StartsWith("warrior.rise.r1 then R1 deals"));
        Assert.DoesNotContain(SkillFeel.Problems(skills, NoSkillLink(), new TargetTuning(), new MpTuning(), tuning), line => line.StartsWith("warrior.rise"));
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
    public void A_long_recovery_doesnt_dilute_a_skills_damage()
    {
        // 127 damage on ticks 6-8, then 60 recovery ticks: only the hits and 30 recovery ticks count (39), not 69.
        var nuke = Plain("nuke", 6, 3, 60, 300, 10, Hit(6, 8, 127)).Sanitized(out _);
        Assert.Equal(69, nuke.Resolve(1).ExitTicks);
        Assert.Equal(39, SkillFeel.CountedTicks(nuke.Resolve(1), 30));
        Assert.Equal(127.0 / 39, SkillFeel.DamagePerTick(nuke.Resolve(1), false));
        Assert.Contains(Problems([Lunge, Rise, Bulwark, nuke], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("nuke.r1 deals") && !line.Contains("hit-stop"));
        // A skill it cancels into follows it on tick 9.
        Assert.Equal(9, (nuke with { CancelInto = ["warrior.rise"] }).Resolve(1).ExitTicks);
        // Round 1's case: 2000 recovery ticks still count as 30.
        var huge = Plain("huge", 6, 3, 2000, 2009, 10, Hit(6, 8, 3708)).Sanitized(out _);
        Assert.Contains(Problems([Lunge, Rise, Bulwark, huge], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("huge.r1 deals") && !line.Contains("hit-stop"));
        Assert.Equal(9, SkillFeel.CountedTicks(nuke.Resolve(1), 0));
    }

    [Fact]
    public void A_dodge_or_guard_cancel_doesnt_shorten_the_damage_check()
    {
        // One 40-damage hit on ticks 12-15 of 46, dodge-cancellable from tick 16: measured over 46 like the LMB finisher.
        var swing = Plain("swing", 12, 4, 30, 300, 10, Hit(12, 15, 40));
        var resolved = swing.Sanitized(out _).Resolve(1);
        Assert.Equal(46, resolved.ExitTicks);
        Assert.Equal(40.0 / 46, SkillFeel.DamagePerTick(resolved, false));
        var guarded = swing with { Frames = swing.Frames with { CancelledBy = AttackCancels.Dodge | AttackCancels.Guard } };
        Assert.Equal(46, guarded.Sanitized(out _).Resolve(1).ExitTicks);
        Assert.DoesNotContain(Problems([Lunge, Rise, Bulwark, swing], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("swing.r1 deals"));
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

    // The search below visits 6771 states; without the horizon clamp it runs into the 200,000-state budget.
    private const int StatesOnce = 10_000;

    [Fact]
    public void The_run_search_stays_small_with_many_skills_each_used_once()
    {
        // Ten skills, each invulnerable for ticks 0-5, cancellable into any other from tick 3, on a cooldown past the horizon.
        var ids = Enumerable.Range(0, 10).Select(i => $"s{i}").ToList();
        var skills = ids.Select(id => (Plain(id, 1, 2, 10, 36_000, 10, Hit(1, 2, 5)) with
        {
            InvulnerableWindow = new(0, 5), CancelInto = ids.Where(x => x != id).ToList(),
        }).Sanitized(out _)).ToList();
        var run = SkillFeel.LongestProtected(skills, 120);
        // Each starts as the one before's window ends: 10 x 6 ticks.
        Assert.Equal(new RunLength(60, true, run.States), run);
        Assert.True(run.States <= StatesOnce, $"{run}");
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
        // 55 damage over 39 ticks with nothing following it: inside the band; cancelled into a skill on tick 9, far above it.
        var burst = Plain("burst", 6, 3, 30, 300, 10, Hit(6, 8, 55));
        burst = burst with { Frames = burst.Frames with { CancelledBy = AttackCancels.None } };
        var p = Problems([Lunge, Rise, Bulwark, burst with { CancelInto = ["nowhere"] }], new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Contains("burst CancelInto lists 'nowhere', not in the set; ignored", p);
        Assert.DoesNotContain(p, line => line.StartsWith("burst.r1 deals"));
        var real = Problems([Lunge, Rise, Bulwark, burst with { CancelInto = ["warrior.rise"] }], new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Contains(real, line => line.StartsWith("burst.r1 deals"));
        Assert.DoesNotContain(real, line => line.Contains("not in the set"));
    }

    [Fact]
    public void A_cancel_into_an_ultimate_or_a_harmless_skill_doesnt_shorten_the_damage_check()
    {
        // The same burst as above: only a target that deals damage and isn't Wrath-gated follows it on tick 9.
        var burst = Plain("burst", 6, 3, 30, 300, 10, Hit(6, 8, 55));
        burst = burst with { Frames = burst.Frames with { CancelledBy = AttackCancels.None } };
        var ultimate = Rise with { Id = "warrior.wrath", Role = SkillRole.Ultimate, Sequence = null, MpCost = 0, CooldownTicks = 0, Hits = [Hit(8, 11, 400)] };
        var step = Plain("step", 4, 4, 20, 200, 5);
        var tuning = new SkillFeelTuning { RotationTolerance = 1 };
        Assert.DoesNotContain(Problems([Lunge, Rise, Bulwark, ultimate, burst with { CancelInto = ["warrior.wrath"] }], tuning), line => line.StartsWith("burst.r1 deals"));
        Assert.DoesNotContain(Problems([Lunge, Rise, Bulwark, step, burst with { CancelInto = ["step"] }], tuning), line => line.StartsWith("burst.r1 deals"));
        Assert.Contains(Problems([Lunge, Rise, Bulwark, step, burst with { CancelInto = ["step", "warrior.rise"] }], tuning), line => line.StartsWith("burst.r1 deals"));
    }

    [Fact]
    public void Each_branch_is_checked_with_the_base_skills_but_never_with_the_other_branch()
    {
        // Two launchers on 200-tick cooldowns cancelling into each other never let the target land; one alone does.
        var b = Plain("b", 5, 1, 14, 200, 10, Hit(5, 5, 1, AttackKind.Launcher));
        var c = b with { Id = "c" };
        var tuning = new SkillFeelTuning { RotationTolerance = 1 };
        bool Juggles(IEnumerable<string> lines, string prefix) => lines.Any(line => line.StartsWith($"{prefix}the shortest launch cycle"));
        var pair = Linked(2, i => i == 0 ? b : c);
        Assert.True(Juggles(Problems(pair, tuning), ""));
        Assert.False(Juggles(Problems([pair[0] with { Section = SkillSection.BranchA }, pair[1] with { Section = SkillSection.BranchB }], tuning), ""));
        // Both in branch A: only base + branch A finds it, and the line says so.
        var bothA = Problems([pair[0] with { Section = SkillSection.BranchA }, pair[1] with { Section = SkillSection.BranchA }, Lunge with { Section = SkillSection.BranchB }], tuning);
        Assert.True(Juggles(bothA, "base + branch A: "), string.Join(" | ", bothA));
        Assert.False(Juggles(bothA, ""));
        Assert.False(Juggles(bothA, "base + branch B: "));
        // A base launcher with one in a branch is checked together.
        Assert.True(Juggles(Problems([pair[0], pair[1] with { Section = SkillSection.BranchB }, Lunge with { Section = SkillSection.BranchA }], tuning), "base + branch B: "));
    }

    private static List<SkillData> Linked(int count, Func<int, SkillData> make)
    {
        var skills = Enumerable.Range(0, count).Select(make).ToList();
        var ids = skills.Select(s => s.Id).ToList();
        return skills.Select(s => (s with { CancelInto = ids.Where(id => id != s.Id).ToList() }).Sanitized(out _)).ToList();
    }

    [Fact]
    public void Ten_launchers_cancelling_into_each_other_stay_within_the_search_budget()
    {
        // Cooldowns 1300 + 23 i: each launcher at most once in the 1200-tick horizon, in any order.
        var skills = Linked(10, i =>
        {
            int st = 5 + i % 4, ac = 3 + i % 3, rec = 16 + i * 5 % 9;
            return Plain($"j{i}", st, ac, rec, 1300 + 23 * i, 10, Hit(st, st + ac - 1, 10, AttackKind.Launcher) with { KnockbackDistance = 0f, LaunchHeightFactor = 0.5f + 0.1f * (i % 5) });
        });
        var run = SkillFeel.LongestJuggle(skills, new TargetTuning(), 1200);
        Assert.True(run.States <= SkillFeelTuning.DefaultMaxSearchStates, $"{run}");
        // Ten launches of 100+ ticks each, back to back, keep the target up past the threshold either way.
        Assert.True(run.Ticks >= 600, $"{run}");
        var p = Problems(skills, new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Contains(p, line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void Ten_protected_skills_cancelling_into_each_other_stay_within_the_search_budget()
    {
        var skills = Linked(10, i =>
        {
            int st = 4 + i % 3, ac = 4 + i % 4, rec = 14 + i * 7 % 11;
            return Plain($"p{i}", st, ac, rec, 60 + 30 * i, 10, Hit(st, st + ac - 1, 15)) with
            {
                SuperArmorWindow = new(0, st + ac - 1 + i % 5),
                InvulnerableWindow = i % 3 == 0 ? new(st + ac + i % 5 + 1, st + ac + rec - 2) : TickWindow.None,
            };
        });
        var run = SkillFeel.LongestProtected(skills, 600);
        Assert.True(run.States <= SkillFeelTuning.DefaultMaxSearchStates, $"{run}");
        Assert.True(run.Ticks > 60, $"{run}");
    }

    [Fact]
    public void Five_linked_double_launchers_are_searched_exactly()
    {
        // Two launches per use on 600 + 37 i cooldowns: each launcher can come twice in the 1200-tick horizon.
        var skills = Linked(5, i =>
        {
            int st = 5 + i % 4, ac = 3 + i % 3, rec = 16 + i * 5 % 9;
            return Plain($"d{i}", st, ac, rec, 600 + 37 * i, 10,
                Hit(st, st, 10, AttackKind.Launcher) with { KnockbackDistance = 0f, LaunchHeightFactor = 0.6f },
                Hit(st + 2, st + 2, 5, AttackKind.Launcher) with { KnockbackDistance = 0f, LaunchHeightFactor = 0.3f });
        });
        var run = SkillFeel.LongestJuggle(skills, new TargetTuning(), 1200);
        Assert.True(run.Exact, $"{run}");
        Assert.True(run.Ticks < 600, $"{run}");
        // It needs more than 20,000 states: a smaller budget stops there and gives a bound.
        var small = SkillFeel.LongestJuggle(skills, new TargetTuning(), 1200, maxStates: 20_000);
        Assert.Equal((false, 20_000), (small.Exact, small.States));
        Assert.True(small.Ticks >= run.Ticks, $"{small}");
        Assert.DoesNotContain(Problems(skills, new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("the shortest launch cycle"));
    }

    [Fact]
    public void A_warrior_sized_set_is_searched_exactly()
    {
        // The samples plus five more: two more launchers, a protected skill and two plain ones, cancelling in a ring.
        var more = new[]
        {
            Plain("w.uppercut", 6, 4, 24, 420, 15, Hit(6, 9, 20, AttackKind.Launcher) with { KnockbackDistance = 0f }),
            Plain("w.rising", 8, 4, 22, 480, 15, Hit(8, 11, 22, AttackKind.Launcher) with { KnockbackDistance = 0f, LaunchHeightFactor = 1.3f }),
            Plain("w.brace", 4, 16, 16, 600, 15, Hit(16, 19, 20)) with { SuperArmorWindow = new(4, 19) },
            Plain("w.cleave", 8, 4, 22, 300, 15, Hit(8, 11, 25)),
            Plain("w.thrust", 6, 3, 21, 240, 10, Hit(6, 8, 18)),
        };
        var set = SkillSamples.Set.Concat(more).ToList();
        var ids = set.Select(s => s.Id).ToList();
        var ring = set.Select((s, i) => (s with { CancelInto = [ids[(i + 1) % ids.Count]] }).Sanitized(out _)).ToList();
        Assert.True(SkillFeel.LongestJuggle(ring, new TargetTuning(), 1200).Exact);
        Assert.True(SkillFeel.LongestProtected(ring, 120).Exact);
        Assert.True(SkillFeel.LongestJuggle(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new TargetTuning(), 1200).Exact);
        Assert.DoesNotContain(Problems(ring, new SkillFeelTuning { RotationTolerance = 1 }), line => line.Contains("upper bound"));
    }

    [Fact]
    public void A_search_past_its_budget_checks_an_upper_bound_and_says_so()
    {
        // Two launchers on 400-tick cooldowns: the second launches just as the first lands, then both wait.
        var target = new TargetTuning();
        var b = Plain("b", 5, 1, 14, 400, 10, Hit(5, 5, 1, AttackKind.Launcher));
        var pair = new[] { b, b with { Id = "c" } }.Select(s => s.Sanitized(out _)).ToList();
        var exact = SkillFeel.LongestJuggle(pair, target, 1200);
        var bounded = SkillFeel.LongestJuggle(pair, target, 1200, maxStates: 1);
        Assert.True(exact.Exact);
        Assert.False(bounded.Exact);
        Assert.True(bounded.Ticks >= exact.Ticks, $"{bounded} vs {exact}");
        Assert.False(SkillFeel.LongestJuggle(pair, target, 1200, maxDepth: 0).Exact);
        // A bound under the threshold still passes; one over it fails, naming the budget.
        Assert.Empty(Problems(SkillSamples.Set, new SkillFeelTuning { MaxSearchStates = 1 }));
        Assert.DoesNotContain(Problems(pair, new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("the shortest launch cycle"));
        var p = Problems(pair, new SkillFeelTuning { MaxSearchStates = 1, RotationTolerance = 1 });
        Assert.Contains(p, line => line.StartsWith("the shortest launch cycle") && line.Contains("upper bound") && line.Contains("1 states"));
    }

    [Fact]
    public void The_dodge_joins_a_protected_chain()
    {
        // A dodge (invulnerable on ticks 3-14) can turn into the movement skill, whose armor covers its first 50 ticks:
        // started as the invulnerability ends, the two run on for 12 + 50 ticks.
        var charge = (Plain("charge", 6, 30, 20, 600, 10, Hit(6, 35, 10)) with { Role = SkillRole.Movement, SuperArmorWindow = new(0, 49) }).Sanitized(out _);
        Assert.Equal(12 + 50, SkillFeel.LongestProtected([charge], 3600).Ticks);
        Assert.Equal(20 + 50, SkillFeel.LongestProtected([charge], 3600, new DodgeTuning { InvulnerableTicks = 20 }).Ticks);
        // A skill that isn't the movement skill starts only once the dodge is over (tick 24), after a gap.
        var plain = charge with { Role = SkillRole.Normal };
        Assert.Equal(50, SkillFeel.LongestProtected([plain], 3600).Ticks);
        Assert.Contains(Problems([Lunge, Rise, Bulwark, charge], new SkillFeelTuning { RotationTolerance = 1 }), line => line.StartsWith("chaining the skills and the dodge gives 62"));
    }

    [Fact]
    public void Protected_ticks_have_their_own_cap()
    {
        var t = new SkillFeelTuning { MaxProtectedTicks = 601 }.Sanitized(out var problems);
        Assert.Equal(new SkillFeelTuning().MaxProtectedTicks, t.MaxProtectedTicks);
        Assert.Single(problems);
        Assert.Equal(600, new SkillFeelTuning { MaxProtectedTicks = 600 }.Sanitized(out _).MaxProtectedTicks);
        var bad = new SkillFeelTuning { MaxSearchStates = 0, MaxCountedRecoveryTicks = -1 }.Sanitized(out problems);
        Assert.Equal(2, problems.Count);
        Assert.Equal((SkillFeelTuning.DefaultMaxSearchStates, SkillFeelTuning.DefaultMaxCountedRecoveryTicks), (bad.MaxSearchStates, bad.MaxCountedRecoveryTicks));
    }

    [Fact]
    public void Huge_hits_dont_overflow_the_checks()
    {
        var o = Plain("o", 6, 3, 21, 60, 10, Hit(6, 8, int.MaxValue), Hit(6, 8, int.MaxValue));
        var p = Problems([Lunge, Rise, Bulwark, o]);
        Assert.Contains(p, line => line.StartsWith("o.r1 deals"));
    }
}
