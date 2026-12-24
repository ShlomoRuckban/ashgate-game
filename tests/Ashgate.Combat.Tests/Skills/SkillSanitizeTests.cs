using System.Numerics;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using static Ashgate.Combat.Tests.Skills.SkillSamples;

namespace Ashgate.Combat.Tests.Skills;

public class SkillSanitizeTests
{
    [Fact]
    public void The_samples_and_the_defaults_are_clean()
    {
        foreach (var s in SkillSamples.Set.Append(new SkillData()))
        {
            s.Sanitized(out var problems);
            Assert.Empty(problems);
        }
    }

    [Fact]
    public void A_skill_listing_itself_as_a_cancel_target_loses_that_entry()
    {
        var s = (Lunge with { CancelInto = ["warrior.lunge", "warrior.rise"] }).Sanitized(out var problems);
        Assert.Equal(["warrior.rise"], s.CancelInto);
        Assert.Contains(problems, p => p.Contains("itself"));
    }

    [Fact]
    public void By_default_no_basic_attack_cancels_a_skill_and_it_does_not_hover()
    {
        var d = new SkillData();
        Assert.Equal(SkillAttackCancels.None, d.CancelledByAttacks);
        Assert.False(d.HoversInAir);
    }

    [Fact]
    public void Unknown_attack_cancel_flags_are_dropped_with_one_line()
    {
        var s = (Lunge with { CancelledByAttacks = SkillAttackCancels.Right | (SkillAttackCancels)8 }).Sanitized(out var problems);
        Assert.Equal(SkillAttackCancels.Right, s.CancelledByAttacks);
        Assert.Single(problems, p => p.Contains(nameof(SkillData.CancelledByAttacks)));
    }

    [Fact]
    public void Empty_and_repeated_cancel_targets_are_dropped()
    {
        var s = (Lunge with { CancelInto = ["", "warrior.rise", "warrior.rise"] }).Sanitized(out var problems);
        Assert.Equal(["warrior.rise"], s.CancelInto);
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void A_rank_that_lowers_the_cooldown_below_the_skills_length_is_reported_and_raised()
    {
        // 34 ticks long; rank 3's cooldown of 20 is raised to 34.
        var s = (Lunge with { CooldownTicks = 60, Ranks = [new(), new() { CooldownTicks = 20 }], Milestones = [] }).Sanitized(out var problems);
        Assert.Equal("warrior.lunge rank 3 CooldownTicks 20 with the picks' 0 would take the cooldown under the skill's 34 ticks; using 34", Assert.Single(problems));
        Assert.Equal(34, s.Ranks[1].CooldownTicks);
        Assert.Equal(60, s.Resolve(2).CooldownTicks);
        Assert.Equal(34, s.Resolve(3).CooldownTicks);
        s.Sanitized(out problems);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_modifier_that_lowers_the_cooldown_below_the_skills_length_is_reported_and_raised()
    {
        // 90 (rank 3 on) - 60 (the rank 5 pick "fast") = 30 < 34, so "fast" becomes -56.
        var s = (Lunge with { CooldownTicks = 120, Ranks = [Lunge.Ranks[0], new() { CooldownTicks = 90 }, Lunge.Ranks[2], Lunge.Ranks[3]] }).Sanitized(out var problems);
        var line = Assert.Single(problems);
        Assert.Contains("rank 5 modifier 'fast'", line);
        Assert.Contains("using -56", line);
        Assert.Equal(-56, s.FindModifier("fast")!.Value.Modifier.CooldownTicks);
        Assert.Equal(34, s.Resolve(5, "fast").CooldownTicks);
        Assert.Equal(34, s.Resolve(5, "pull", "fast").CooldownTicks);
        Assert.Equal(90, s.Resolve(5, "cheap").CooldownTicks);
    }

    [Fact]
    public void A_rank_and_a_pick_lowering_the_cooldown_together_are_both_raised_and_sanitizing_again_is_clean()
    {
        // Rank 2's 30 with its pick's -70 would give -40, 74 short of 34: the pick gives way first (to 0), then the rank (to 34).
        var s = (Lunge with
        {
            CooldownTicks = 100, Ranks = [new() { CooldownTicks = 30 }],
            Milestones = [new() { Rank = 2, Options = [new() { Id = "quick", CooldownTicks = -70 }, new() { Id = "slow", CooldownTicks = 20 }] }],
        }).Sanitized(out var problems);
        Assert.Equal(2, problems.Count);
        Assert.Equal(34, s.Ranks[0].CooldownTicks);
        Assert.Equal(0, s.FindModifier("quick")!.Value.Modifier.CooldownTicks);
        Assert.Equal(20, s.FindModifier("slow")!.Value.Modifier.CooldownTicks);
        Assert.All(s.AllVariants(), v => Assert.True(v.CooldownTicks >= 34));
        Assert.Equal(34, s.Resolve(2, "quick").CooldownTicks);
        s.Sanitized(out problems);
        Assert.Empty(problems);

        // Rank 2's 90 with -70 is 14 short: raising the pick to -56 is enough, and the rank keeps its 90.
        var pickOnly = (Lunge with
        {
            CooldownTicks = 100, Ranks = [new() { CooldownTicks = 90 }],
            Milestones = [new() { Rank = 2, Options = [new() { Id = "quick", CooldownTicks = -70 }, new() { Id = "slow", CooldownTicks = 20 }] }],
        }).Sanitized(out problems);
        Assert.Contains("using -56", Assert.Single(problems));
        Assert.Equal(90, pickOnly.Ranks[0].CooldownTicks);
        Assert.Equal(34, pickOnly.Resolve(5, "quick").CooldownTicks);
    }

    [Fact]
    public void A_cooldown_shorter_than_the_skill_at_rank_1_is_reported()
    {
        var s = (Bulwark with { CooldownTicks = 10 }).Sanitized(out var problems);
        Assert.Single(problems);
        Assert.Equal(40, s.CooldownTicks);
        Assert.All(s.AllVariants(), v => Assert.Equal(40, v.CooldownTicks));
    }

    [Fact]
    public void A_directed_sequence_skill_gets_turn_factor_0()
    {
        var s = (Bulwark with { Frames = Bulwark.Frames with { TurnSpeedFactor = 0.5f } }).Sanitized(out var problems);
        Assert.Equal(0f, s.Frames.TurnSpeedFactor);
        Assert.Contains(problems, p => p.Contains(nameof(AttackData.TurnSpeedFactor)));
    }

    [Fact]
    public void A_skill_without_a_sequence_keeps_its_turn_factor()
    {
        var skillbar = (Lunge with { Frames = Lunge.Frames with { TurnSpeedFactor = 0.5f } }).Sanitized(out var problems);
        Assert.Equal(0.5f, skillbar.Frames.TurnSpeedFactor);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_sequence_needs_the_basic_set_and_a_long_press_needs_a_sequence()
    {
        var s = (Lunge with { Sequence = InputSequence.Parse("S+L"), LongPress = true }).Sanitized(out var problems);
        Assert.Null(s.Sequence);
        Assert.False(s.LongPress);
        Assert.Equal(2, problems.Count);
        var side = (Rise with { Sequence = InputSequence.Parse("A+L"), LongPress = true, Slottable = false }).Sanitized(out problems);
        Assert.True(side.LongPress);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_long_press_on_a_or_d_is_not_slottable_and_other_skills_keep_their_choice()
    {
        var side = (Rise with { Sequence = InputSequence.Parse("D+L"), LongPress = true }).Sanitized(out var problems);
        Assert.False(side.Slottable);
        Assert.Single(problems, p => p.Contains(nameof(SkillData.Slottable)));

        // A long press on S, a plain sequence and a skillbar skill may be slotted, or not if the data says so.
        Assert.True((Rise with { LongPress = true }).Sanitized(out problems).Slottable);
        Assert.Empty(problems);
        Assert.True(Rise.Sanitized(out _).Slottable);
        Assert.False((Lunge with { Slottable = false }).Sanitized(out problems).Slottable);
        Assert.Empty(problems);
    }

    [Fact]
    public void Moves_stay_inside_the_skill_and_the_lunge_limit()
    {
        var length = Lunge.Frames.TotalTicks;
        var s = (Lunge with
        {
            Moves =
            [
                new SkillMove { Ticks = new(0, 9), Distance = -1.2f },
                new SkillMove { Ticks = new(length - 2, length + 10), Distance = 0.4f },
                new SkillMove { Ticks = new(length + 1, length + 5), Distance = 1f },
                new SkillMove { Ticks = new(2, 3), Distance = -9f },
                new SkillMove { Ticks = new(2, 3), Distance = float.NaN },
                null!,
            ],
        }).Sanitized(out var problems);

        Assert.Equal(
            [
                new SkillMove { Ticks = new(0, 9), Distance = -1.2f },
                new SkillMove { Ticks = new(length - 2, length - 1), Distance = 0.4f },
                new SkillMove { Ticks = new(2, 3), Distance = -AttackData.MaxLungeDistance },
                new SkillMove { Ticks = new(2, 3), Distance = 0f },
            ],
            s.Moves);
        // The clipped one, the one past the end (clipped to nothing, then dropped), the two distances and the missing one.
        Assert.Equal(6, problems.Count);
        Assert.Equal(-0.12f, s.Moves[0].PerTick, 5);
    }

    private static SkillData Runner(SkillRole role = SkillRole.Movement, float distance = 5f) => new()
    {
        Id = "warrior.charge", Role = role, MpCost = 10, CooldownTicks = 60,
        Frames = new AttackData { StartupTicks = 0, ActiveTicks = 20, RecoveryTicks = 8, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None },
        Moves = [new SkillMove { Ticks = new(0, 19), Distance = distance }],
        RunBlast = new SkillHit { Window = new(0, 0), Damage = 1, KnockbackDistance = 2f, Mode = Ashgate.Combat.Damage.KnockbackMode.Aside },
        RunBlastIntervalTicks = 8,
    };

    [Fact]
    public void A_movement_skill_keeps_its_run_blast_with_the_last_active_ticks_speed()
    {
        var s = Runner().Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.True(s.HasRun);
        Assert.Equal(0.25f, s.RunPerTick, 5);
        Assert.Equal(8, s.RunBlastIntervalTicks);
    }

    [Theory]
    [InlineData(SkillRole.Normal, 5f)]
    [InlineData(SkillRole.Movement, 0f)]
    [InlineData(SkillRole.Movement, -2f)]
    public void A_run_blast_is_dropped_off_a_movement_skill_or_without_a_forward_move_on_the_last_active_tick(SkillRole role, float distance)
    {
        var s = Runner(role, distance).Sanitized(out var problems);
        Assert.False(s.HasRun);
        Assert.Null(s.Resolve(1).RunBlast);
        Assert.Single(problems, line => line.Contains(nameof(SkillData.RunBlast)));
    }

    [Fact]
    public void A_run_blasts_interval_and_window_are_kept_inside_their_limits()
    {
        var s = (Runner() with { RunBlastIntervalTicks = 0 }).Sanitized(out var problems);
        Assert.Equal(new SkillData().RunBlastIntervalTicks, s.RunBlastIntervalTicks);
        Assert.Single(problems);

        // The blast's window counts from each blast's start, so it must end before the next one.
        s = (Runner() with { RunBlastIntervalTicks = 4, RunBlast = Runner().RunBlast! with { Window = new(2, 9) } }).Sanitized(out problems);
        Assert.Equal(new TickWindow(2, 3), s.RunBlast!.Window);
        Assert.Single(problems);
    }

    [Theory]
    [InlineData(0, 0.5f)]
    [InlineData(601, 0.5f)]
    [InlineData(6, 0f)]
    [InlineData(6, 1.5f)]
    [InlineData(6, float.NaN)]
    public void A_runs_stall_rule_falls_back_outside_its_limits(int ticks, float share)
    {
        var s = (Runner() with { RunStallTicks = ticks, RunStallShare = share }).Sanitized(out var problems);
        Assert.Equal(ticks is >= 1 and <= 600 ? ticks : new SkillData().RunStallTicks, s.RunStallTicks);
        Assert.Equal(share is > 0f and <= 1f ? share : new SkillData().RunStallShare, s.RunStallShare);
        Assert.Single(problems);
    }

    /// <summary>The freeze density search doesn't see the run's blasts, so a blast never freezes anyone: its hit-stop is forced to 0.</summary>
    [Fact]
    public void A_run_blast_has_no_hit_stop()
    {
        var s = (Runner() with { RunBlast = Runner().RunBlast! with { HitStopTicks = 4 } }).Sanitized(out var problems);
        Assert.Equal(0, s.RunBlast!.HitStopTicks);
        Assert.Equal(0, s.Resolve(1).RunBlast!.Hit.HitStopTicks);
        Assert.Contains(problems, line => line.Contains("HitStopTicks"));
    }

    /// <summary>The run holds the skill on its first recovery tick, so a skill without one can't run.</summary>
    [Fact]
    public void A_run_blast_is_dropped_from_a_skill_with_no_recovery()
    {
        var s = (Runner() with { Frames = Runner().Frames with { RecoveryTicks = 0 } }).Sanitized(out var problems);
        Assert.Null(s.RunBlast);
        Assert.False(s.HasRun);
        Assert.Contains(problems, line => line.Contains(nameof(SkillData.RunBlast)) && line.Contains("recovery"));
    }

    [Fact]
    public void A_run_blast_never_launches_or_pulls_in_from_its_data_its_picks_or_its_effects()
    {
        var data = (Runner() with { RunBlast = Runner().RunBlast! with { Kind = AttackKind.Launcher, Mode = Ashgate.Combat.Damage.KnockbackMode.PullIn } }).Sanitized(out var problems);
        Assert.Equal(AttackKind.Basic, data.RunBlast!.Kind);
        Assert.Equal(Ashgate.Combat.Damage.KnockbackMode.Aside, data.RunBlast.Mode);
        Assert.Equal(2, problems.Count(line => line.Contains(nameof(SkillData.RunBlast))));

        var picked = (Runner() with
        {
            Ranks = [new(), new()],
            Milestones = [new() { Rank = 3, Options = [new() { Id = "pull", PullIn = new PullInChange(1.5f, 3f) }, new() { Id = "wide", HitboxScale = 1.5f }] }],
        }).Sanitized(out problems);
        Assert.Empty(problems);
        var blast = picked.Resolve(3, [new PullLaunchEffect()], "pull").RunBlast!.Hit;
        Assert.Equal(AttackKind.Basic, blast.Kind);
        Assert.Equal(Ashgate.Combat.Damage.KnockbackMode.Aside, blast.Mode);
        Assert.Equal(2f, blast.KnockbackDistance);
    }

    private sealed record PullLaunchEffect : SkillEffect
    {
        public override SkillHit Hit(SkillData skill, SkillHit hit) => hit with { Kind = AttackKind.Launcher, Mode = Ashgate.Combat.Damage.KnockbackMode.PullIn };
    }

    [Fact]
    public void A_passive_drops_a_run_blast()
    {
        var s = new SkillData
        {
            Id = "warrior.toughness", Role = SkillRole.Passive, MpCost = 0, CooldownTicks = 0, RunBlast = new SkillHit(),
            Passive = [new PassiveEffects { MaxHp = 10 }],
        }.Sanitized(out var problems);
        Assert.Null(s.RunBlast);
        Assert.Single(problems, line => line.Contains(nameof(SkillData.RunBlast)));
    }

    [Fact]
    public void An_ultimate_costs_no_mp_and_has_no_cooldown()
    {
        var s = (Lunge with { Role = SkillRole.Ultimate, MpCost = 20, CooldownTicks = 300, Ranks = [] }).Sanitized(out var problems);
        Assert.Equal(0, s.MpCost);
        Assert.Equal(0, s.CooldownTicks);
        Assert.Equal(2, problems.Count);
    }

    [Theory]
    [InlineData("Warrior.Lunge")]
    [InlineData("")]
    [InlineData("warrior..lunge")]
    [InlineData("warrior lunge")]
    [InlineData("warrior.r3")]
    [InlineData("h1.lunge")]
    public void A_bad_id_falls_back(string id)
    {
        var s = (Lunge with { Id = id }).Sanitized(out var problems);
        Assert.Equal("skill", s.Id);
        Assert.Contains(problems, p => p.Contains(nameof(SkillData.Id)));
    }

    [Theory]
    [InlineData("warrior.lunge")]
    [InlineData("warrior.r3x")]
    [InlineData("shaman.h_1")]
    public void Good_ids_are_kept(string id)
    {
        Assert.Equal(id, (Lunge with { Id = id, CancelInto = [] }).Sanitized(out _).Id);
    }

    [Fact]
    public void Bad_costs_cooldowns_ranks_and_enums_fall_back()
    {
        var s = (Lunge with
        {
            MpCost = -1, CooldownTicks = -5, MaxRank = 0, Section = (SkillSection)9, Role = (SkillRole)9, StartsOn = (SkillStart)9,
            ClassId = " ", Ranks = [], Milestones = [],
        }).Sanitized(out var problems);
        var d = new SkillData();
        Assert.Equal(d.MpCost, s.MpCost);
        Assert.Equal(d.CooldownTicks, s.CooldownTicks);
        Assert.Equal(d.MaxRank, s.MaxRank);
        Assert.Equal(d.Section, s.Section);
        Assert.Equal(d.Role, s.Role);
        Assert.Equal(d.StartsOn, s.StartsOn);
        Assert.Equal(d.ClassId, s.ClassId);
        Assert.Equal(7, problems.Count);
    }

    [Fact]
    public void Frames_are_sanitized_and_their_hit_fields_zeroed()
    {
        var s = (Lunge with { Frames = Lunge.Frames with { ActiveTicks = 0, Damage = 40, HitStopTicks = 5, KnockbackDistance = 1f, CancelledBy = AttackCancels.Dodge | AttackCancels.Skill } })
            .Sanitized(out var problems);
        Assert.Equal(new AttackData().ActiveTicks, s.Frames.ActiveTicks);
        Assert.Equal(0, s.Frames.Damage);
        Assert.Equal(0, s.Frames.HitStopTicks);
        Assert.Equal(0f, s.Frames.KnockbackDistance);
        Assert.Equal("warrior.lunge", s.Frames.Id);
        Assert.Equal(AttackCancels.Dodge, s.Frames.CancelledBy);
        Assert.Contains(problems, p => p.Contains("frames") && p.Contains(nameof(AttackData.ActiveTicks)));
        Assert.Contains(problems, p => p.Contains(nameof(AttackCancels.Skill)));
    }

    [Fact]
    public void Hit_windows_are_clipped_to_the_active_ticks()
    {
        // Active ticks 8-13.
        var s = (Lunge with { Hits = [Hit(5, 9, 10), Hit(13, 20, 10), Hit(20, 25, 10)] }).Sanitized(out var problems);
        Assert.Equal([new TickWindow(8, 9), new TickWindow(13, 13), new TickWindow(8, 13)], s.Hits.Select(h => h.Window));
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Rank_and_modifier_extra_hits_are_clipped_too()
    {
        var s = (Lunge with { Ranks = [new() { ExtraHits = [Hit(30, 31, 5)] }] }).Sanitized(out var problems);
        Assert.Equal(new TickWindow(8, 13), s.Ranks[0].ExtraHits[0].Window);
        Assert.Single(problems);
        Assert.Contains("rank 2 extra hit 1", problems[0]);
    }

    [Fact]
    public void Bad_hit_values_fall_back_or_are_clamped()
    {
        var bad = new SkillHit
        {
            Window = new(8, 9), Damage = -1, HitboxSize = new Vector3(0, 1, 1), HitboxOffset = new Vector3(9, 0, 0), Kind = AttackKind.DownAttack,
            HitStopTicks = 99, KnockbackDistance = float.NaN, KnockbackTicks = 0, Mode = (KnockbackMode)7, PullStopDistance = 2f,
            PoiseDamage = -3, BreakDamage = -4, LaunchHeightFactor = 3f,
        };
        var h = (Lunge with { Hits = [bad], Ranks = [] }).Sanitized(out var problems).Hits[0];
        var d = new SkillHit();
        Assert.Equal(d.Damage, h.Damage);
        Assert.Equal(d.HitboxSize, h.HitboxSize);
        Assert.Equal(new Vector3(new SkillLimits().MaxHitboxReach - d.HitboxSize.X / 2, 0, 0), h.HitboxOffset);
        Assert.Equal(AttackKind.Basic, h.Kind);
        Assert.Equal(HitReaction.MaxHitStopTicks, h.HitStopTicks);
        Assert.Equal(d.KnockbackDistance, h.KnockbackDistance);
        Assert.Equal(d.KnockbackTicks, h.KnockbackTicks);
        Assert.Equal(KnockbackMode.Away, h.Mode);
        Assert.Equal(0f, h.PullStopDistance);
        Assert.Null(h.PoiseDamage);
        Assert.Null(h.BreakDamage);
        Assert.Equal(AttackSpec.MaxLaunchHeightFactor, h.LaunchHeightFactor);
        Assert.Equal(12, problems.Count);
    }

    [Theory]
    [InlineData(0.5f, HitReaction.MinPullStopDistance)]
    [InlineData(4f, HitReaction.MaxPullStopDistance)]
    [InlineData(float.NaN, HitReaction.MinPullStopDistance)]
    public void A_pull_in_hit_keeps_its_stop_within_the_resolvers_limits(float stop, float expected)
    {
        var h = (Lunge with { Hits = [Hit(8, 9, 10) with { Mode = KnockbackMode.PullIn, PullStopDistance = stop }], Ranks = [] }).Sanitized(out var problems).Hits[0];
        Assert.Equal(expected, h.PullStopDistance);
        Assert.Single(problems);
        var spec = h.ToSpec("x");
        Assert.Equal(spec.Reaction, spec.Reaction.Clamped());
    }

    [Fact]
    public void Self_effect_windows_are_clipped_to_the_skill()
    {
        // 40 ticks: 0-39.
        var s = (Bulwark with { GuardWindow = new(-5, 10), SuperArmorWindow = new(30, 60), InvulnerableWindow = new(50, 60) }).Sanitized(out var problems);
        Assert.Equal(new TickWindow(0, 10), s.GuardWindow);
        Assert.Equal(new TickWindow(30, 39), s.SuperArmorWindow);
        Assert.True(s.InvulnerableWindow.IsEmpty);
        Assert.Equal(3, problems.Count);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(101, 100)]
    [InlineData(int.MaxValue, 100)]
    public void A_super_armor_resistance_outside_0_to_100_is_clamped_with_one_problem_line(int resistance, int expected)
    {
        var s = (Bulwark with { SuperArmorResistance = resistance }).Sanitized(out var problems);
        Assert.Equal(expected, s.SuperArmorResistance);
        Assert.Contains(nameof(SkillData.SuperArmorResistance), Assert.Single(problems));
        s.Sanitized(out var again);
        Assert.Empty(again);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(100)]
    public void A_super_armor_resistance_inside_0_to_100_is_kept(int resistance)
    {
        var s = (Bulwark with { SuperArmorResistance = resistance }).Sanitized(out var problems);
        Assert.Equal(resistance, s.SuperArmorResistance);
        Assert.Empty(problems);
    }

    [Fact]
    public void The_super_armor_resistance_defaults_to_30_and_the_perfect_guard_to_none()
    {
        Assert.Equal(30, new SkillData().SuperArmorResistance);
        Assert.Equal(0, new SkillData().PerfectGuardTicks);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(61, 60)]
    public void A_perfect_guard_window_outside_its_limits_is_clamped_with_one_problem_line(int ticks, int expected)
    {
        // An 80-tick guard window and a Guard (Q) window longer than any skill's, so only the 0 to 60 range applies here.
        var longGuard = Bulwark with { Frames = Bulwark.Frames with { RecoveryTicks = 56 }, GuardWindow = new(0, 79), PerfectGuardTicks = ticks };
        var s = longGuard.Sanitized(out var problems, new SkillLimits { GuardPerfectGuardTicks = 100 });
        Assert.Equal(expected, s.PerfectGuardTicks);
        Assert.Contains(nameof(SkillData.PerfectGuardTicks), Assert.Single(problems));
    }

    [Fact]
    public void A_perfect_guard_window_as_long_as_the_guards_is_cut_to_one_tick_shorter_with_one_problem_line()
    {
        var skill = Bulwark with { GuardWindow = new(0, 30), PerfectGuardTicks = 20 };
        var s = skill.Sanitized(out var problems, new SkillLimits { GuardPerfectGuardTicks = 8 });
        Assert.Equal(7, s.PerfectGuardTicks);
        Assert.Contains("fewer than the Guard's 8", Assert.Single(problems));

        Assert.Equal(7, (skill with { PerfectGuardTicks = 8 }).Sanitized(out var atEight, new SkillLimits { GuardPerfectGuardTicks = 8 }).PerfectGuardTicks);
        Assert.Single(atEight);
        Assert.Equal(7, (skill with { PerfectGuardTicks = 7 }).Sanitized(out var under, new SkillLimits { GuardPerfectGuardTicks = 8 }).PerfectGuardTicks);
        Assert.Empty(under);
    }

    [Fact]
    public void The_perfect_window_length_counts_only_the_ticks_inside_the_guard_window()
    {
        // Bulwark's guard window opens on tick 4: 11 perfect ticks reach 7 ticks into it, under the Guard's 8; 12 reach 8.
        Assert.Equal(11, (Bulwark with { PerfectGuardTicks = 11 }).Sanitized(out var under).PerfectGuardTicks);
        Assert.Empty(under);
        Assert.Equal(11, (Bulwark with { PerfectGuardTicks = 12 }).Sanitized(out var over).PerfectGuardTicks);
        Assert.Single(over);
    }

    // A 10-tick skill with a guard window and a 5-tick perfect window, so sanitizing lets its cooldown go down to 10.
    private static SkillData QuickGuard(int cooldown) => new()
    {
        Id = "warrior.quick_guard", Role = SkillRole.Normal, MpCost = 5, CooldownTicks = cooldown,
        Frames = new AttackData { StartupTicks = 2, ActiveTicks = 2, RecoveryTicks = 6, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None, CancelledBy = AttackCancels.None },
        GuardWindow = new(0, 9), PerfectGuardTicks = 5,
    };

    [Fact]
    public void A_perfect_guard_skill_with_a_cooldown_under_the_guards_fresh_press_ticks_loses_its_perfect_window_with_one_problem_line()
    {
        var s = QuickGuard(10).Sanitized(out var problems, new SkillLimits { GuardFreshPressTicks = 20 });
        Assert.Equal(0, s.PerfectGuardTicks);
        Assert.Contains("fresh-press", Assert.Single(problems));

        var kept = QuickGuard(20).Sanitized(out var none, new SkillLimits { GuardFreshPressTicks = 20 });
        Assert.Equal(5, kept.PerfectGuardTicks);
        Assert.Empty(none);
    }

    [Fact]
    public void The_fresh_press_check_takes_the_shortest_cooldown_at_any_rank_and_pick()
    {
        var picked = QuickGuard(30) with
        {
            MaxRank = 2, Milestones = [new() { Rank = 2, Options = [new() { Id = "quick", CooldownTicks = -15 }, new() { Id = "slow", CooldownTicks = 5 }] }],
        };
        var s = picked.Sanitized(out var problems, new SkillLimits { GuardFreshPressTicks = 20 });
        Assert.Equal(0, s.PerfectGuardTicks);
        Assert.Contains("the shortest is 15", Assert.Single(problems));

        var ranked = QuickGuard(30) with { MaxRank = 2, Milestones = [], Ranks = [new() { CooldownTicks = 12 }] };
        Assert.Equal(0, ranked.Sanitized(out var rankProblems, new SkillLimits { GuardFreshPressTicks = 20 }).PerfectGuardTicks);
        Assert.Contains("the shortest is 12", Assert.Single(rankProblems));
    }

    [Fact]
    public void The_default_limits_take_the_guards_perfect_guard_ticks_from_its_tuning()
    {
        Assert.Equal(new GuardTuning().PerfectGuardTicks, new SkillLimits().GuardPerfectGuardTicks);
        Assert.Equal(new GuardTuning().FreshPressTicks, new SkillLimits().GuardFreshPressTicks);
        Assert.Equal(0, new SkillLimits { GuardPerfectGuardTicks = -3 }.Sanitized(out var problems).GuardPerfectGuardTicks);
        Assert.Single(problems);
    }

    [Fact]
    public void A_perfect_guard_window_running_past_the_guard_windows_end_is_cut_to_it_with_one_problem_line()
    {
        var shortGuard = Bulwark with { GuardWindow = new(0, 3), PerfectGuardTicks = 60 };
        var s = shortGuard.Sanitized(out var problems, new SkillLimits { GuardPerfectGuardTicks = 100 });
        Assert.Equal(4, s.PerfectGuardTicks);
        Assert.Contains("runs past", Assert.Single(problems));

        var kept = (Bulwark with { GuardWindow = new(0, 30), PerfectGuardTicks = 6 }).Sanitized(out var none);
        Assert.Equal(6, kept.PerfectGuardTicks);
        Assert.Empty(none);
    }

    [Fact]
    public void A_perfect_guard_window_without_a_guard_window_is_dropped_with_one_problem_line()
    {
        var s = (Bulwark with { GuardWindow = TickWindow.None, PerfectGuardTicks = 8 }).Sanitized(out var problems);
        Assert.Equal(0, s.PerfectGuardTicks);
        Assert.Contains(nameof(SkillData.PerfectGuardTicks), Assert.Single(problems));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(3)]
    public void A_perfect_guard_window_that_ends_before_the_guard_window_opens_is_dropped_with_one_problem_line(int ticks)
    {
        // Bulwark's guard window opens on tick 4; the perfect window covers ticks 0 to ticks - 1 from the skill's start.
        var s = (Bulwark with { PerfectGuardTicks = ticks }).Sanitized(out var problems);
        Assert.Equal(0, s.PerfectGuardTicks);
        Assert.Contains(nameof(SkillData.GuardWindow), Assert.Single(problems));
    }

    [Fact]
    public void A_perfect_guard_window_reaching_one_tick_into_the_guard_window_is_kept()
    {
        var s = (Bulwark with { PerfectGuardTicks = 5 }).Sanitized(out var problems);
        Assert.Equal(5, s.PerfectGuardTicks);
        Assert.Empty(problems);
    }

    [Fact]
    public void Ranks_past_the_max_rank_are_dropped_and_bad_values_keep_the_rank_below()
    {
        var s = (Lunge with
        {
            MaxRank = 3, Milestones = [],
            Ranks = [new() { MpCost = -5, HitDamage = [200_000, 10, 7] }, new() { CooldownTicks = 99_999 }, new(), new()],
        }).Sanitized(out var problems);
        // Extra entries; a bad MP cost; three damages for two hits; a damage past the cap; a bad cooldown.
        Assert.Equal(5, problems.Count);
        Assert.Equal(2, s.Ranks.Count);
        Assert.Null(s.Ranks[0].MpCost);
        Assert.Equal([null, 10], s.Ranks[0].HitDamage);
        Assert.Null(s.Ranks[1].CooldownTicks);
        Assert.Equal(20, s.Resolve(2).MpCost);
        Assert.Equal([20, 10], s.Resolve(2).Hits.Select(h => h.Hit.Damage));
        Assert.Equal(300, s.Resolve(3).CooldownTicks);
    }

    [Fact]
    public void An_ultimates_ranks_cost_no_mp_and_have_no_cooldown()
    {
        var s = (Lunge with { Id = "warrior.wrath", Role = SkillRole.Ultimate, MpCost = 0, CooldownTicks = 0, Ranks = [new() { MpCost = 5, CooldownTicks = 600 }] })
            .Sanitized(out var problems);
        Assert.Equal(2, problems.Count);
        Assert.Equal((0, 0), (s.Ranks[0].MpCost, s.Ranks[0].CooldownTicks));
    }

    [Fact]
    public void Modifiers_live_only_at_milestone_ranks_2_to_max_with_two_options_each()
    {
        SkillModifier M(string id) => new() { Id = id };
        var s = (Lunge with
        {
            MaxRank = 4, Ranks = [],
            Milestones =
            [
                new() { Rank = 1, Options = [M("a"), M("b")] },
                new() { Rank = 5, Options = [M("c"), M("d")] },
                new() { Rank = 2, Options = [M("e")] },
                new() { Rank = 3, Options = [M("f"), M("g")] },
                new() { Rank = 3, Options = [M("h"), M("i")] },
                new() { Rank = 4, Options = [M("f"), M("j")] },
            ],
        }).Sanitized(out var problems);
        Assert.Equal([3], s.Milestones.Select(m => m.Rank));
        Assert.Equal(["f", "g"], s.Milestones[0].Options.Select(o => o.Id));
        Assert.Equal(5, problems.Count);
        Assert.False(s.TryResolve(4, ["a"], out _, out _));
    }

    [Theory]
    [InlineData("Pull")]
    [InlineData("r3")]
    [InlineData("h2")]
    [InlineData("a.b")]
    [InlineData("")]
    public void A_bad_modifier_id_drops_its_milestone(string id)
    {
        var s = (Lunge with { Milestones = [new() { Rank = 3, Options = [new() { Id = id }, new() { Id = "ok" }] }] }).Sanitized(out var problems);
        Assert.Empty(s.Milestones);
        Assert.Single(problems);
    }

    [Fact]
    public void A_modifier_id_of_64_characters_is_kept_and_one_of_65_drops_its_milestone_with_one_line()
    {
        SkillData With(string id) => Lunge with { Milestones = [new() { Rank = 3, Options = [new() { Id = id }, new() { Id = "ok" }] }] };
        var edge = new string('m', 64);
        Assert.Equal(edge, With(edge).Sanitized(out var none).Milestones.Single().Options[0].Id);
        Assert.Empty(none);
        Assert.Empty(With(edge + "m").Sanitized(out var problems).Milestones);
        Assert.Single(problems);
    }

    [Fact]
    public void A_skill_id_of_64_characters_is_kept_and_one_of_65_falls_back_with_one_line()
    {
        string Id(int length) => "warrior." + new string('a', length - "warrior.".Length);
        Assert.Equal(Id(64), (Lunge with { Id = Id(64), CancelInto = [] }).Sanitized(out var none).Id);
        Assert.Empty(none);
        Assert.Equal("skill", (Lunge with { Id = Id(65), CancelInto = [] }).Sanitized(out var problems).Id);
        Assert.Single(problems);
    }

    [Fact]
    public void Bad_modifier_values_are_fixed()
    {
        var m = new SkillModifier
        {
            Id = "bad", DamagePercent = -500, LaunchHeightFactorAdd = float.PositiveInfinity, PullIn = new PullInChange(9f, -1f),
            CooldownTicks = 50_000, MpCost = 20_000, HitboxScale = 0f, LungeDistance = float.NaN,
        };
        var s = (Lunge with { Milestones = [new() { Rank = 3, Options = [m, new() { Id = "ok" }] }] }).Sanitized(out var problems);
        var o = s.Milestones[0].Options[0];
        Assert.Equal(0, o.DamagePercent);
        Assert.Equal(0f, o.LaunchHeightFactorAdd);
        Assert.Null(o.PullIn);
        Assert.Equal(0, o.CooldownTicks);
        Assert.Equal(0, o.MpCost);
        Assert.Equal(1f, o.HitboxScale);
        Assert.Equal(0f, o.LungeDistance);
        Assert.Equal(8, problems.Count);
    }

    [Fact]
    public void Null_lists_and_entries_become_empty_or_defaults()
    {
        var s = (Lunge with { Hits = null!, CancelInto = null!, Ranks = [null!], Milestones = null!, Frames = null! }).Sanitized(out var problems);
        Assert.Empty(s.Hits);
        Assert.Empty(s.CancelInto);
        Assert.Empty(s.Milestones);
        Assert.Single(s.Ranks);
        Assert.Single(problems); // the missing frames
        Assert.Equal(new SkillData().TotalTicks, s.TotalTicks);
    }

    [Fact]
    public void Sanitizing_a_clean_skill_again_changes_nothing()
    {
        var once = (Lunge with { CancelInto = ["warrior.lunge"], Hits = [Hit(1, 30, 5)] }).Sanitized(out _);
        var twice = once.Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.Equal(once.Hits, twice.Hits);
        Assert.Equal(once.CancelInto, twice.CancelInto);
    }

    private static void AssertInsideLimits(SkillHit h, SkillLimits limits)
    {
        foreach (var (size, offset) in new[] { (h.HitboxSize.X, h.HitboxOffset.X), (h.HitboxSize.Y, h.HitboxOffset.Y), (h.HitboxSize.Z, h.HitboxOffset.Z) })
        {
            Assert.True(size <= limits.MaxHitboxSize, $"size {h.HitboxSize}");
            Assert.True(Math.Abs(offset) + size / 2 <= limits.MaxHitboxReach + 1e-4f, $"offset {h.HitboxOffset} size {h.HitboxSize}");
        }
    }

    [Fact]
    public void A_huge_hitbox_is_capped_and_scaling_picks_keep_it_inside_the_limits()
    {
        var limits = new SkillLimits();
        var huge = Lunge with
        {
            Hits = [Hit(8, 10, 20) with { HitboxSize = new Vector3(500f), HitboxOffset = new Vector3(0f, 1f, -5f) }, Hit(12, 13, 15) with { HitboxSize = new Vector3(3f), HitboxOffset = new Vector3(0f, 1f, -4f) }],
            Milestones =
            [
                new() { Rank = 3, Options = [new() { Id = "big", HitboxScale = 4f }, new() { Id = "x" }] },
                new() { Rank = 5, Options = [new() { Id = "huge", HitboxScale = 4f }, new() { Id = "y" }] },
            ],
        };
        var s = huge.Sanitized(out var problems);
        Assert.Equal(new Vector3(limits.MaxHitboxSize), s.Hits[0].HitboxSize);
        Assert.Contains(problems, p => p.Contains("HitboxSize") && p.Contains("at most"));
        Assert.Contains(problems, p => p.Contains("HitboxOffset") && p.Contains("edge"));
        foreach (var hit in s.Hits) AssertInsideLimits(hit, limits);
        foreach (var v in s.AllVariants())
            foreach (var h in v.Hits) AssertInsideLimits(h.Hit, limits);
        // The second hit, 3 m scaled 16 times, is held at the size limit and moved in to keep its edge inside the reach.
        var scaled = s.Resolve(5, "big", "huge").Hits[1].Hit;
        Assert.Equal(new Vector3(limits.MaxHitboxSize), scaled.HitboxSize);

        var tight = new SkillLimits { MaxHitboxSize = 2f, MaxHitboxReach = 3f };
        var t = huge.Sanitized(out _, tight);
        Assert.Same(tight, t.Limits);
        foreach (var v in t.AllVariants())
            foreach (var h in v.Hits) AssertInsideLimits(h.Hit, tight);
    }

    [Fact]
    public void A_hit_above_the_damage_limit_is_capped_and_ranks_cant_push_it_past()
    {
        var s = (Lunge with { Hits = [Hit(8, 10, int.MaxValue), Hit(12, 13, int.MaxValue)] }).Sanitized(out var problems);
        Assert.All(s.Hits, h => Assert.Equal(SkillHit.MaxDamage, h.Damage));
        Assert.Equal(2, problems.Count(p => p.Contains("Damage") && p.Contains("at most")));
        var r5 = s.Resolve(5);
        Assert.All(r5.Hits, h => Assert.True(h.Hit.Damage <= SkillHit.MaxDamage));
        Assert.Equal(r5.Hits.Sum(h => (long)h.Hit.Damage), r5.TotalDamage);
    }

    [Theory]
    [InlineData("S+L", SkillStart.Air)]
    [InlineData("S+L", SkillStart.Both)]
    [InlineData("W+R S+L", SkillStart.Both)]
    public void An_air_skill_cant_take_the_air_slams_input(string sequence, SkillStart start)
    {
        var s = (Rise with { Sequence = InputSequence.Parse(sequence), StartsOn = start }).Sanitized(out var problems);
        Assert.Equal(SkillStart.Ground, s.StartsOn);
        Assert.Contains(problems, p => p.Contains("air slam"));
    }

    [Theory]
    [InlineData("S+L", SkillStart.Ground)]
    [InlineData("S+R", SkillStart.Air)]
    [InlineData("W+L", SkillStart.Both)]
    public void Other_sequences_keep_their_start(string sequence, SkillStart start)
    {
        var s = (Rise with { Sequence = InputSequence.Parse(sequence), StartsOn = start, Frames = Rise.Frames with { TurnSpeedFactor = 0f } }).Sanitized(out var problems);
        Assert.Equal(start, s.StartsOn);
        Assert.Empty(problems);
    }

    [Fact]
    public void Milestones_past_the_limit_are_dropped()
    {
        var many = Lunge with
        {
            MaxRank = 10, Ranks = [],
            Milestones = Enumerable.Range(2, 9).Select(r => new SkillMilestone { Rank = r, Options = [new() { Id = $"a{r}" }, new() { Id = $"b{r}" }] }).ToList(),
        };
        var s = many.Sanitized(out var problems);
        Assert.Equal([2, 3, 4], s.Milestones.Select(m => m.Rank));
        Assert.Equal(6, problems.Count(p => p.Contains("milestones per skill")));
        Assert.Equal(1 + 3 + 9 + 27 * 7, s.AllVariants().Count());
        Assert.Single(many.Sanitized(out _, new SkillLimits { MaxMilestones = 1 }).Milestones);
    }

    [Fact]
    public void Hits_past_the_limit_are_dropped_at_every_rank_and_pick()
    {
        var limits = new SkillLimits { MaxHits = 4 };
        var s = (Lunge with
        {
            Hits = [Hit(8, 8, 1), Hit(9, 9, 1), Hit(10, 10, 1)],
            Ranks = [new() { ExtraHits = [Hit(11, 11, 1)] }, new() { ExtraHits = [Hit(12, 12, 1)] }],
            Milestones = [new() { Rank = 3, Options = [new() { Id = "more", ExtraHits = [Hit(13, 13, 1)] }, new() { Id = "x" }] }],
        }).Sanitized(out var problems, limits);
        Assert.Equal(3, s.Hits.Count);
        Assert.Single(s.Ranks[0].ExtraHits);
        Assert.Empty(s.Ranks[1].ExtraHits);
        Assert.Empty(s.Milestones[0].Options[0].ExtraHits);
        Assert.Equal(2, problems.Count(p => p.Contains("hits per skill")));
        Assert.All(s.AllVariants(), v => Assert.True(v.Hits.Count <= limits.MaxHits));
        var twenty = (Lunge with { Hits = Enumerable.Range(0, 20).Select(_ => Hit(8, 8, 5)).ToList(), Ranks = [], Milestones = [] }).Sanitized(out _);
        Assert.Equal(new SkillLimits().MaxHits, twenty.Hits.Count);
    }

    [Theory]
    [InlineData("R")]
    [InlineData("L")]
    [InlineData("N+L")]
    [InlineData("S+R L")]
    [InlineData("Jump")]
    public void A_basic_set_sequence_with_an_undirected_step_is_refused(string sequence)
    {
        var s = (Bulwark with { Sequence = InputSequence.Parse(sequence), Frames = Bulwark.Frames with { TurnSpeedFactor = 0.5f } }).Sanitized(out var problems);
        Assert.Null(s.Sequence);
        Assert.Equal(SkillRole.Normal, s.Role);
        Assert.Equal(0.5f, s.Frames.TurnSpeedFactor);
        Assert.Contains(problems, p => p.Contains("needs W, A, S or D held on every step"));
    }

    [Fact]
    public void A_basic_set_skill_without_a_sequence_is_reported()
    {
        var s = (Rise with { Sequence = null }).Sanitized(out var problems);
        Assert.Equal(SkillRole.Normal, s.Role);
        Assert.Contains(problems, p => p.Contains("needs a Sequence"));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    public void A_pull_in_modifier_that_pulls_nowhere_is_dropped(float distance)
    {
        var s = (Lunge with { Milestones = [new() { Rank = 3, Options = [new() { Id = "pull", PullIn = new PullInChange(1.5f, distance) }, new() { Id = "x" }] }] }).Sanitized(out var problems);
        Assert.Null(s.Milestones[0].Options[0].PullIn);
        Assert.Single(problems, p => p.Contains("PullIn Distance"));
        var hits = s.Resolve(3, "pull").Hits;
        Assert.All(hits, h => Assert.Equal(KnockbackMode.Away, h.Hit.Mode));
        Assert.Equal(0.3f, hits[0].Hit.KnockbackDistance);
    }

    [Fact]
    public void Poise_and_break_damage_are_capped_and_scale_with_ranks_and_picks()
    {
        var s = (Lunge with
        {
            Hits = [Hit(8, 10, 20) with { PoiseDamage = 2_000_000_000, BreakDamage = 2_000_000_000 }, Hit(12, 13, 15) with { PoiseDamage = 50, BreakDamage = 10 }],
        }).Sanitized(out var problems);
        Assert.Equal(SkillHit.MaxDamage, s.Hits[0].PoiseDamage);
        Assert.Equal(SkillHit.MaxDamage, s.Hits[0].BreakDamage);
        Assert.Equal(2, problems.Count);
        // Rank 2 doubles hit 2's damage (15 -> 30): poise 50 -> 100, break 10 -> 20; the rank 3 pick "wide" doesn't touch them.
        var doubled = (s with { Ranks = [new() { HitDamage = [null, 30] }] }).Sanitized(out _);
        var r2 = doubled.Resolve(2).Hits[1].Hit;
        Assert.Equal((30, 100, 20), (r2.Damage, r2.PoiseDamage, r2.BreakDamage));
        // A damage percent pick scales them like the damage: +10 % on 30 / 100 / 20.
        var picked = (doubled with { Milestones = [new() { Rank = 2, Options = [new() { Id = "hard", DamagePercent = 10 }, new() { Id = "x" }] }] }).Sanitized(out _);
        var hard = picked.Resolve(2, "hard").Hits[1].Hit;
        Assert.Equal((33, 110, 22), (hard.Damage, hard.PoiseDamage, hard.BreakDamage));
        // A hit without its own stays null.
        Assert.Null(Lunge.Sanitized(out _).Resolve(2).Hits[1].Hit.PoiseDamage);
        Assert.Equal(SkillHit.MaxDamage, s.Resolve(5).Hits[0].Hit.BreakDamage);
    }

    [Fact]
    public void Sanitizing_sanitized_data_finds_nothing()
    {
        var messy = Lunge with
        {
            Id = "Bad Id", CooldownTicks = 40, MpCost = -3, LongPress = true, Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("L"),
            Hits = [Hit(0, 99, int.MaxValue) with { HitboxSize = new Vector3(99f), PoiseDamage = -1, Mode = KnockbackMode.PullIn, PullStopDistance = 9f }],
            Ranks = [new() { CooldownTicks = 10, HitDamage = [int.MaxValue, 5, 5], MpCost = -1 }, new() { ExtraHits = Enumerable.Range(0, 30).Select(_ => Hit(8, 8, 1)).ToList() }],
            Milestones =
            [
                new() { Rank = 2, Options = [new() { Id = "a", CooldownTicks = -99, PullIn = new PullInChange(0f, 0f) }, new() { Id = "b", HitboxScale = 9f }] },
                new() { Rank = 3, Options = [new() { Id = "c" }] },
                new() { Rank = 4, Options = [new() { Id = "d", CooldownTicks = -50 }, new() { Id = "e" }] },
            ],
            SuperArmorWindow = new(-5, 999), CancelInto = ["Bad Id", "", "x", "x"],
        };
        var once = messy.Sanitized(out var first);
        Assert.NotEmpty(first);
        once.Sanitized(out var second);
        Assert.Empty(second);
        foreach (var sample in SkillSamples.Set.Select(x => x with { CooldownTicks = 35 }))
        {
            sample.Sanitized(out _).Sanitized(out var again);
            Assert.Empty(again);
        }
    }

    [Fact]
    public void Default_limits_are_clean_and_bad_ones_fall_back()
    {
        var d = new SkillLimits();
        Assert.Same(d, d.Sanitized(out var problems));
        Assert.Empty(problems);
        var bad = new SkillLimits { MaxHitboxSize = float.NaN, MaxHitboxReach = -1f, MaxMilestones = 0, MaxHits = 999 }.Sanitized(out problems);
        Assert.Equal(d, bad);
        Assert.Equal(4, problems.Count);
        var wide = new SkillLimits { MaxHitboxSize = 20f, MaxHitboxReach = 5f }.Sanitized(out problems);
        Assert.Equal(d, wide);
        Assert.Single(problems);
        // Past the caps, the rank and pick sets (and hits per set) would grow too far to check.
        var many = new SkillLimits { MaxMilestones = 5, MaxHits = 65 }.Sanitized(out problems);
        Assert.Equal(d, many);
        Assert.Equal(2, problems.Count);
        var atCaps = new SkillLimits { MaxMilestones = SkillLimits.MaxMilestonesCap, MaxHits = SkillLimits.MaxHitsCap };
        Assert.Same(atCaps, atCaps.Sanitized(out problems));
        Assert.Equal((4, 64), (SkillLimits.MaxMilestonesCap, SkillLimits.MaxHitsCap));
    }
}
