using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillFeelTests
{
    private static List<string> Problems(IEnumerable<SkillData> skills, SkillFeelTuning? tuning = null) =>
        SkillFeel.Problems(skills.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(), new MpTuning(), tuning ?? new SkillFeelTuning());

    [Fact]
    public void The_mp_tuning_is_sanitized_and_its_numbers_used()
    {
        var p = SkillFeel.Problems(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(),
            new MpTuning { MaxMp = 0 }, new SkillFeelTuning());
        Assert.Contains(p, line => line.StartsWith("mp: MaxMp 0"));
        Assert.Single(p);

        var slow = SkillFeel.Problems(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(),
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
        var skill = (Lunge with { MpCost = 10, CooldownTicks = 60, Ranks = [], Milestones = [] }).Sanitized(out _).Resolve(1);
        Assert.Equal(10.0, SkillFeel.RotationEmptySeconds([skill], 100, 0, 3600));
        Assert.Null(SkillFeel.RotationEmptySeconds([skill], 100, 10, 3600));
    }

    [Fact]
    public void A_rotation_waits_for_the_running_skill_unless_it_cancels_into_the_next()
    {
        // Two skills, 34 ticks each, 10 MP, long cooldowns: the second starts at the cancel window (tick 30) or at the end (tick 34).
        var a = (Lunge with { Id = "a", MpCost = 10, CooldownTicks = 3000, CancelInto = ["b"], Ranks = [], Milestones = [] }).Sanitized(out _);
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
    }

    [Fact]
    public void The_rotation_check_judges_how_long_a_full_pool_lasts_at_the_sustained_drain()
    {
        // The sample set drains 10.25 MP/s against 5 regen: a full pool of 100 lasts 19.0 s, whatever the opening does.
        Assert.DoesNotContain(Problems(SkillSamples.Set, new SkillFeelTuning { RotationEmptySeconds = 19, RotationTolerance = 0.05 }),
            line => line.StartsWith("rotation at rank 1"));
        Assert.Contains(Problems(SkillSamples.Set, new SkillFeelTuning { RotationEmptySeconds = 30, RotationTolerance = 0.3 }),
            line => line.StartsWith("rotation at rank 1: a full pool of 100 MP lasts 19.0 s"));
        // An opening burst (50 MP) above max MP (40) doesn't decide it: 40 MP last 7.6 s.
        var small = SkillFeel.Problems(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(),
            new MpTuning { MaxMp = 40 }, new SkillFeelTuning { RotationEmptySeconds = 7.6, RotationTolerance = 0.05 });
        Assert.DoesNotContain(small, line => line.StartsWith("rotation at rank 1"));
        // Regen at or above the drain never empties the pool.
        var slow = SkillFeel.Problems(SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList(), new AttackChainTuning(),
            new MpTuning { RegenPerSecond = 20 }, new SkillFeelTuning());
        Assert.Contains(slow, line => line.StartsWith("rotation at rank 1 never empties 100 MP"));
    }

    [Fact]
    public void Protected_ticks_do_not_chain_through_the_chain_window_and_L1()
    {
        // Armor on ticks 0-29 of 40 and no cancel into each other. Through the chain window (tick 10) b could start on L1's
        // tick 9, but starting L1 ends a's armor and L1 has none, so the motor leaves a gap: one skill's 30 ticks.
        var a = (Plain("a", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 29) }).Sanitized(out _);
        a = a with { Frames = a.Frames with { ChainWindow = new(10, 39) }, CancelledByAttacks = SkillAttackCancels.Known };
        var b = a with { Id = "b" };
        Assert.Equal(30, SkillFeel.LongestProtected([a, b], 3600).Ticks);
        Assert.DoesNotContain(SkillFeel.Problems([a, b], new AttackChainTuning(), new MpTuning(), new SkillFeelTuning { MaxProtectedTicks = 50, RotationTolerance = 1 }),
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
        late = late with { Frames = late.Frames with { ChainWindow = new(10, 15) }, CancelledByAttacks = SkillAttackCancels.Known };
        Assert.Equal(2, late.Resolve(1).Hits.Count);
        Assert.Equal(0, SkillFeel.LinkedDamagePerTick(late.Resolve(1), new AttackChainTuning().Left[0], 9, false));
        // Open until tick 23: L1 starts there.
        var open = late with { Frames = late.Frames with { ChainWindow = new(10, 23) } };
        Assert.Equal(50.0 / 32, SkillFeel.LinkedDamagePerTick(open.Resolve(1), new AttackChainTuning().Left[0], 9, false));
    }

    [Fact]
    public void A_chain_window_no_basic_attack_may_cancel_through_links_nothing()
    {
        var none = (Rise with { CancelledByAttacks = SkillAttackCancels.None, CancelInto = [] }).Sanitized(out _).Resolve(1);
        Assert.Equal(0, SkillFeel.LinkedDamagePerTick(none, new AttackChainTuning().Left[0], 9, false));
        Assert.Equal(34, none.ExitTicks);
        var withL = (Rise with { CancelledByAttacks = SkillAttackCancels.Left, CancelInto = [] }).Sanitized(out _).Resolve(1);
        Assert.Equal(14, withL.ExitTicks);
    }

    [Fact]
    public void The_damage_check_follows_a_skill_only_with_the_step_1s_its_data_lets_cancel_it()
    {
        // R1 hits for 1000, so Rise then R1 is far outside the band; a Rise only L1 may cancel never meets R1.
        var c = new AttackChainTuning();
        var chains = c with { Right = [c.Right[0] with { Damage = 1000 }, .. c.Right.Skip(1)] };
        var tuning = new SkillFeelTuning { MinDamageShare = 0, MaxDamageShare = 20, RotationTolerance = 1 };
        bool R1Line(SkillAttackCancels cancels) =>
            SkillFeel.Problems([(Rise with { CancelledByAttacks = cancels, CancelInto = [] }).Sanitized(out _)], chains, new MpTuning(), tuning)
                .Any(line => line.Contains("then R1"));
        Assert.True(R1Line(SkillAttackCancels.Known));
        Assert.False(R1Line(SkillAttackCancels.Left));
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
        Assert.Contains(SkillFeel.Problems(skills, chains, new MpTuning(), tuning), line => line.StartsWith("warrior.rise.r1 then R1 deals"));
        Assert.DoesNotContain(SkillFeel.Problems(skills, NoSkillLink(), new MpTuning(), tuning), line => line.StartsWith("warrior.rise"));
    }

    [Fact]
    public void A_skills_own_damage_share_floor_replaces_the_tunings_for_that_skill_only()
    {
        var chains = new AttackChainTuning();
        var tuning = new SkillFeelTuning { MinDamageShare = 5, MaxDamageShare = 10, RotationTolerance = 1 };
        List<string> RiseLines(SkillData rise) => SkillFeel.Problems(
            SkillSamples.Set.Select(s => s.Id == Rise.Id ? rise : s).Select(s => s.Sanitized(out _)).ToList(), chains, new MpTuning(), tuning);

        Assert.Contains(RiseLines(Rise), line => line.StartsWith("warrior.rise") && line.Contains("outside 5-10"));
        var own = RiseLines(Rise with { MinDamageShare = 0.1 });
        Assert.DoesNotContain(own, line => line.StartsWith("warrior.rise"));
        // Every other damaging skill still answers to the tuning's floor.
        Assert.Contains(own, line => line.StartsWith("warrior.lunge") && line.Contains("outside 5-10"));
    }

    [Fact]
    public void A_skills_damage_share_floor_out_of_range_falls_back_to_the_tunings()
    {
        Assert.Equal(-1, (Rise with { MinDamageShare = -7 }).Sanitized(out var problems).MinDamageShare);
        Assert.Empty(problems);
        Assert.Equal(0.3, (Rise with { MinDamageShare = 0.3 }).Sanitized(out _).MinDamageShare);
        foreach (var bad in new[] { double.NaN, SkillFeelTuning.MaxShare + 1 })
        {
            Assert.Equal(-1, (Rise with { MinDamageShare = bad }).Sanitized(out problems).MinDamageShare);
            Assert.Contains(problems, line => line.Contains(nameof(SkillData.MinDamageShare)));
        }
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
        // Rank 5 triples rank 4's damage.
        var p = Problems([Lunge with { Ranks = [.. Lunge.Ranks.Take(3), new() { HitDamage = [66, 51, 30] }] }, Rise, Bulwark]);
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
    public void A_launch_cycle_with_no_landing_is_not_a_problem()
    {
        // Two launchers on short cooldowns cancelling into each other relaunch before the target can land: skills may
        // juggle without limit (design.md), so nothing reports it.
        var a = Rise with { Id = "warrior.rise", CooldownTicks = 120, CancelInto = ["warrior.rise2"] };
        var b = Rise with { Id = "warrior.rise2", Sequence = null, Role = SkillRole.Normal, CooldownTicks = 120, CancelInto = ["warrior.rise"] };
        var p = Problems([a, b], new SkillFeelTuning { RotationTolerance = 1 });
        Assert.Empty(p);
    }

    [Fact]
    public void Ultimates_take_no_part_in_the_checks()
    {
        var ultimate = Rise with { Id = "warrior.wrath", Role = SkillRole.Ultimate, Sequence = null, MpCost = 0, CooldownTicks = 0, Hits = [Hit(8, 11, 400, AttackKind.Launcher)] };
        Assert.Empty(Problems([.. SkillSamples.Set, ultimate]));
        // Not the chained protected-ticks cap either: a full Wrath gauge gates an ultimate's super armor. Its own cap bounds it.
        var armored = (ultimate with { SuperArmorWindow = new(0, 200) }).Sanitized(out _);
        Assert.Equal(0, SkillFeel.LongestProtectedTicks([armored], 3600));
        Assert.DoesNotContain(Problems([.. SkillSamples.Set, armored]), line => line.StartsWith("chaining", StringComparison.Ordinal));
    }

    [Fact]
    public void An_ultimate_has_its_own_protection_cap_and_frame_bounds()
    {
        var feel = new SkillFeelTuning { MaxUltimateProtectedTicks = 40, MaxUltimateStartupTicks = 10, MaxUltimateRecoveryTicks = 20 };
        // 30 armored ticks, one 4-tick hit-stop inside them, and the dodge's 12 invulnerable ticks after: 46.
        var ultimate = (Plain("warrior.wrath", 6, 3, 21, 0, 0, Hit(6, 8, 20)) with
        {
            Role = SkillRole.Ultimate, Section = SkillSection.BranchA, SuperArmorWindow = new(0, 29),
        }).Sanitized(out _);
        Assert.Equal(30 + 4 + 12, SkillFeel.UltimateProtectedTicks(ultimate.Resolve(1), new DodgeTuning()));
        var lines = SkillFeel.Problems([ultimate], new AttackChainTuning(), new MpTuning(), feel);
        Assert.Contains(lines, l => l.Contains("protects 46 ticks", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("21-tick recovery", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("startup", StringComparison.Ordinal));
        Assert.DoesNotContain(SkillFeel.Problems([ultimate], new AttackChainTuning(), new MpTuning(),
            feel with { MaxUltimateProtectedTicks = 46, MaxUltimateRecoveryTicks = 21 }), l => l.Contains("warrior.wrath", StringComparison.Ordinal));
    }

    [Fact]
    public void Feel_thresholds_are_data()
    {
        Assert.NotEmpty(Problems(SkillSamples.Set, new SkillFeelTuning { MaxDamageShare = 1.0 }));
        Assert.NotEmpty(Problems(SkillSamples.Set, new SkillFeelTuning { RotationEmptySeconds = 60, RotationTolerance = 0.1 }));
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
        var s = new SkillFeelTuning { RotationEmptySeconds = 0, RotationTolerance = double.NaN, MinDamageShare = -1, MaxDamageShare = 99, MaxRunDamageShare = 0 }
            .Sanitized(out var problems);
        Assert.Equal(d, s);
        Assert.Equal(5, problems.Count);
        var swapped = new SkillFeelTuning { MinDamageShare = 3, MaxDamageShare = 2 }.Sanitized(out problems);
        Assert.Equal((d.MinDamageShare, d.MaxDamageShare), (swapped.MinDamageShare, swapped.MaxDamageShare));
        Assert.Single(problems);
        var noCap = new SkillFeelTuning { MaxSustainedSecondsAtCap = double.PositiveInfinity }.Sanitized(out problems);
        Assert.Equal(d.MaxSustainedSecondsAtCap, noCap.MaxSustainedSecondsAtCap);
        Assert.Single(problems);
        var noProtected = new SkillFeelTuning { MaxProtectedTicks = 0 }.Sanitized(out problems);
        Assert.Equal(d.MaxProtectedTicks, noProtected.MaxProtectedTicks);
        Assert.Single(problems);
        var slots = new SkillFeelTuning { RotationSlots = -1 }.Sanitized(out problems);
        Assert.Equal(d.RotationSlots, slots.RotationSlots);
        Assert.Single(problems);
    }

    [Fact]
    public void The_rotation_counts_only_the_slot_count_of_skills_that_need_a_slot()
    {
        // Rise and Bulwark have sequences; three lunges need a slot, the costliest per tick being "heavy", then "lunge", then "light".
        var heavy = SkillSamples.Lunge with { Id = "warrior.heavy", MpCost = 40 };
        var light = SkillSamples.Lunge with { Id = "warrior.light", MpCost = 5 };
        SkillData[] set = [light, .. SkillSamples.Set, heavy];
        Assert.Equal(set.Select(s => s.Id), SkillFeel.RotationSet(set, 100).Select(s => s.Id));
        Assert.Equal(["warrior.lunge", "warrior.rise", "warrior.bulwark", "warrior.heavy"], SkillFeel.RotationSet(set, 2).Select(s => s.Id));
        Assert.Equal(["warrior.rise", "warrior.bulwark", "warrior.heavy"], SkillFeel.RotationSet(set, 1).Select(s => s.Id));
        Assert.Equal(["warrior.rise", "warrior.bulwark"], SkillFeel.RotationSet(set, 0).Select(s => s.Id));
    }

    [Fact]
    public void The_rotation_drain_gives_the_opening_burst_and_the_sustained_net_drain_of_the_played_set()
    {
        var set = SkillSamples.Set.Select(s => s.Sanitized(out _)).ToList();
        var rank1 = SkillFeel.RotationDrains(set, 100, 5, new SkillFeelTuning()).Single(r => r.Name == "rank 1");
        // Lunge 20 MP / 300 ticks, Rise 15 / 240, Bulwark 15 / 360: 4 + 3.75 + 2.5 MP/s.
        Assert.Equal((3, 50), (rank1.Skills, rank1.BurstMp));
        Assert.Equal(10.25, rank1.DrainPerSecond, 9);
        Assert.Equal(5.25, rank1.NetPerSecond, 9);
        Assert.Equal(100 / 5.25, rank1.FullPoolSeconds, 9);
        // Without a slot the lunge sits out; regen above the drain never empties the pool.
        var slotless = SkillFeel.RotationDrains(set, 100, 7, new SkillFeelTuning { RotationSlots = 0 }).Single(r => r.Name == "rank 1");
        Assert.Equal((2, 30), (slotless.Skills, slotless.BurstMp));
        Assert.Equal(double.PositiveInfinity, slotless.FullPoolSeconds);
    }

    [Fact]
    public void A_skill_costing_more_than_max_mp_is_reported()
    {
        Assert.DoesNotContain(Problems(SkillSamples.Set), line => line.Contains("more than max MP"));
        var dear = SkillSamples.Lunge with { Id = "warrior.dear", MpCost = 101 };
        Assert.Contains(Problems([.. SkillSamples.Set, dear], new SkillFeelTuning { RotationTolerance = 1 }),
            line => line.StartsWith("warrior.dear.r1") && line.Contains("101 MP, more than max MP 100"));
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
    public void Skill_guard_windows_count_as_protected_ticks()
    {
        // Each 40-tick skill has super armor on ticks 0-19 and a guard over all 40: the armor alone leaves a gap before
        // the other skill can start, while the guard windows run back to back for 80 ticks, past the 60-tick cap.
        var a = Plain("a", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 19), GuardWindow = new(0, 39) };
        var b = a with { Id = "b" };
        var tuning = new SkillFeelTuning { RotationTolerance = 1 };
        Assert.Equal(40, SkillFeel.LongestProtectedTicks([a.Sanitized(out _)], 3600));
        Assert.Equal(80, SkillFeel.LongestProtectedTicks([a.Sanitized(out _), b.Sanitized(out _)], 3600));
        Assert.Contains(Problems([Lunge, Rise, a, b], tuning), line => line.Contains("protected ticks"));

        var unguarded = new[] { a, b }.Select(s => s with { GuardWindow = TickWindow.None }).ToArray();
        Assert.Equal(20, SkillFeel.LongestProtectedTicks(unguarded.Select(s => s.Sanitized(out _)).ToList(), 3600));
        Assert.DoesNotContain(Problems([Lunge, Rise, .. unguarded], tuning), line => line.Contains("protected ticks"));
    }

    [Fact]
    public void A_perfect_guard_skill_cancelling_into_another_perfect_guard_skill_gets_one_problem_line()
    {
        var a = Bulwark with { Id = "warrior.guard_a", Sequence = InputSequence.Parse("S+R"), PerfectGuardTicks = 6, CancelInto = ["warrior.guard_b"] };
        var b = Bulwark with { Id = "warrior.guard_b", Sequence = InputSequence.Parse("A+R"), PerfectGuardTicks = 6 };
        var lines = Problems([Lunge, Rise, a, b]).Where(line => line.Contains("perfect-guard window")).ToList();
        Assert.Contains("warrior.guard_a", Assert.Single(lines));

        var plain = b with { PerfectGuardTicks = 0 };
        Assert.DoesNotContain(Problems([Lunge, Rise, a, plain]), line => line.Contains("perfect-guard window"));
    }

    [Fact]
    public void A_guard_window_inside_super_armor_adds_nothing()
    {
        var armor = Plain("a", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 29) };
        var both = armor with { GuardWindow = new(5, 20) };
        Assert.Equal(30, SkillFeel.LongestProtectedTicks([armor.Sanitized(out _)], 3600));
        Assert.Equal(30, SkillFeel.LongestProtectedTicks([both.Sanitized(out _)], 3600));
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
    public void Damage_gets_one_line_per_skill()
    {
        // Six times the damage from rank 2 up.
        var p = Problems([Lunge with { Ranks = [new() { HitDamage = [120, 90] }] }, Rise, Bulwark]);
        var lines = p.Where(line => line.StartsWith("warrior.lunge.")).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Single(lines, line => line.Contains("hit-stop"));
        Assert.All(lines, line => Assert.Contains("rank and pick sets of warrior.lunge are outside", line));
    }

    [Fact]
    public void Problems_sanitizes_its_tuning()
    {
        // Armor over a whole 40-tick skill twice in a row: 80 ticks, past the default cap the bad value falls back to.
        var a = Plain("a", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 39) };
        var p = Problems([a, a with { Id = "b" }], new SkillFeelTuning { MaxProtectedTicks = int.MaxValue, RotationTolerance = 1 });
        Assert.Contains(p, line => line.StartsWith("tuning: MaxProtectedTicks"));
        Assert.Contains(p, line => line.StartsWith("chaining the skills and the dodge gives 80"));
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
        // Two skills armored over all 40 of their ticks give 80 protected ticks back to back; one alone stays under 60.
        var b = Plain("b", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 39) };
        var c = b with { Id = "c" };
        var tuning = new SkillFeelTuning { RotationTolerance = 1 };
        bool Juggles(IEnumerable<string> lines, string prefix) => lines.Any(line => line.StartsWith($"{prefix}chaining the skills and the dodge gives"));
        var pair = Linked(2, i => i == 0 ? b : c);
        Assert.True(Juggles(Problems(pair, tuning), ""));
        Assert.False(Juggles(Problems([pair[0] with { Section = SkillSection.BranchA }, pair[1] with { Section = SkillSection.BranchB }], tuning), ""));
        // Both in branch A: only base + branch A finds it, and the line says so.
        var bothA = Problems([pair[0] with { Section = SkillSection.BranchA }, pair[1] with { Section = SkillSection.BranchA }, Lunge with { Section = SkillSection.BranchB }], tuning);
        Assert.True(Juggles(bothA, "base + branch A: "), string.Join(" | ", bothA));
        Assert.False(Juggles(bothA, ""));
        Assert.False(Juggles(bothA, "base + branch B: "));
        // A base skill with one in a branch is checked together.
        Assert.True(Juggles(Problems([pair[0], pair[1] with { Section = SkillSection.BranchB }, Lunge with { Section = SkillSection.BranchA }], tuning), "base + branch B: "));
    }

    private static List<SkillData> Linked(int count, Func<int, SkillData> make)
    {
        var skills = Enumerable.Range(0, count).Select(make).ToList();
        var ids = skills.Select(s => s.Id).ToList();
        return skills.Select(s => (s with { CancelInto = ids.Where(id => id != s.Id).ToList() }).Sanitized(out _)).ToList();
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
        Assert.True(SkillFeel.LongestProtected(ring, 120).Exact);
        Assert.DoesNotContain(Problems(ring, new SkillFeelTuning { RotationTolerance = 1 }), line => line.Contains("upper bound"));
    }

    [Fact]
    public void A_search_past_its_budget_checks_an_upper_bound_and_says_so()
    {
        // Two skills armored on ticks 0-24 of 40 on 600-tick cooldowns: 25 ticks each, with a gap between them.
        var b = Plain("b", 6, 3, 31, 600, 10, Hit(6, 8, 20)) with { SuperArmorWindow = new(0, 24) };
        var pair = new[] { b, b with { Id = "c" } }.Select(s => s.Sanitized(out _)).ToList();
        var exact = SkillFeel.LongestProtected(pair, 1200);
        var bounded = SkillFeel.LongestProtected(pair, 1200, maxStates: 1);
        Assert.True(exact.Exact);
        Assert.Equal(25, exact.Ticks);
        Assert.False(bounded.Exact);
        Assert.True(bounded.Ticks >= exact.Ticks, $"{bounded} vs {exact}");
        // The pair never chains, so only a run that takes a step (a dodge into the movement skill) passes a depth of 0.
        Assert.True(SkillFeel.LongestProtected(pair, 1200, maxDepth: 0).Exact);
        var charge = (Plain("charge", 6, 30, 20, 600, 10, Hit(6, 35, 10)) with { Role = SkillRole.Movement, SuperArmorWindow = new(0, 49) }).Sanitized(out _);
        Assert.False(SkillFeel.LongestProtected([charge], 3600, maxDepth: 0, longPressTicks: 16).Exact);
        // A bound under the threshold still passes; one over it fails, naming the budget.
        Assert.Empty(Problems(SkillSamples.Set, new SkillFeelTuning { MaxSearchStates = 1 }));
        Assert.DoesNotContain(Problems(pair, new SkillFeelTuning { RotationTolerance = 1 }), line => line.Contains("protected ticks"));
        var p = Problems(pair, new SkillFeelTuning { MaxSearchStates = 1, RotationTolerance = 1 });
        Assert.Contains(p, line => line.StartsWith("chaining the skills and the dodge gives") && line.Contains("upper bound") && line.Contains("1 states"));
    }

    [Fact]
    public void The_dodge_joins_a_protected_chain()
    {
        // A dodge (invulnerable on ticks 3-14) turns into the movement skill, whose armor covers its first 50 ticks, on its
        // long-press tick: with 16 that is tick 15, as the invulnerability ends, so the two run on for 12 + 50 ticks.
        var charge = (Plain("charge", 6, 30, 20, 600, 10, Hit(6, 35, 10)) with { Role = SkillRole.Movement, SuperArmorWindow = new(0, 49) }).Sanitized(out _);
        Assert.Equal(12 + 50, SkillFeel.LongestProtected([charge], 3600, longPressTicks: 16).Ticks);
        Assert.Equal(20 + 50, SkillFeel.LongestProtected([charge], 3600, new DodgeTuning { InvulnerableTicks = 20 }, longPressTicks: 16).Ticks);
        // With the default 18 it starts on tick 17, after a gap, not on any earlier dodge tick.
        Assert.Equal(50, SkillFeel.LongestProtected([charge], 3600).Ticks);
        // A skill that isn't the movement skill starts only once the dodge is over (tick 24), after a gap.
        var plain = charge with { Role = SkillRole.Normal };
        Assert.Equal(50, SkillFeel.LongestProtected([plain], 3600, longPressTicks: 16).Ticks);
        var set = new[] { Lunge, Rise, Bulwark, charge }.Select(s => s.Sanitized(out _)).ToList();
        Assert.Contains(SkillFeel.Problems(set, new AttackChainTuning(), new MpTuning(), new SkillFeelTuning { RotationTolerance = 1 }, longPressTicks: 16),
            line => line.StartsWith("chaining the skills and the dodge gives 62"));
    }

    [Fact]
    public void A_skill_that_keeps_super_armor_when_halted_counts_as_protected_to_its_last_tick()
    {
        var armored = (Plain("armored", 6, 30, 20, 600, 10, Hit(6, 35, 10)) with { SuperArmorWindow = new(0, 19) }).Sanitized(out _);
        var total = armored.TotalTicks;
        Assert.True(total > 20, $"{total} ticks");
        Assert.Equal(20, SkillFeel.LongestProtected([armored], 3600).Ticks);
        var kept = (armored with { KeepsSuperArmorWhenHalted = true }).Sanitized(out _);
        Assert.Equal(new TickWindow(0, total - 1), kept.ProtectedSuperArmorWindow);
        Assert.Equal(total, SkillFeel.LongestProtected([kept], 3600).Ticks);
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
