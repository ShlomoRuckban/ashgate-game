using Ashgate.Combat.Bosses;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Bosses;

public class BossTuningTests
{
    // A windup of 30 lets one dodge cover it after the reaction time and the dealt hit-stop (the avoidability check).
    private static EnemyAttack Attack(string id) => new() { Id = id, Zones = [new EnemyAttackZone(ZoneShape.Circle(2f))], WindupTicks = 30, Range = 3f };

    private static BossPhase Phase(float threshold, params string[] ids) => new()
    {
        HpThreshold = threshold,
        Pattern = ids.Select(id => new BossPatternStep(id)).ToList(),
    };

    private static BossTuning Tuning(params BossPhase[] phases) => new()
    {
        Body = new EnemyTuning { MaxHp = 1000 },
        Brain = new EnemyBrainTuning { Attacks = [Attack("a"), Attack("b")] },
        Phases = phases,
    };

    [Fact]
    public void Good_data_passes_unchanged_in_its_phases_and_numbers()
    {
        var source = Tuning(Phase(1f, "a", "b"), Phase(0.5f, "b"));
        var t = source.Sanitized(out var problems);
        Assert.Empty(problems);
        Assert.Equal(2, t.Phases.Count);
        Assert.Equal([500], t.Phases.Skip(1).Select(p => p.ThresholdHp(1000)));
        Assert.Equal(source.BreakGauge, t.BreakGauge);
        Assert.Equal(source.BrokenTicks, t.BrokenTicks);
        Assert.Equal(source.PerfectGuardBreak, t.PerfectGuardBreak);
    }

    [Fact]
    public void It_forces_what_makes_it_a_boss()
    {
        var t = Tuning(Phase(1f, "a")).Sanitized(out _);
        Assert.Equal(SlotClass.None, t.Brain.SlotClass);
        Assert.Equal(0, t.Body.Target.Poise.MaxPoise);
        Assert.Equal(LaunchRule.WhileGaugeBroken, t.Body.Target.Launch);
        Assert.False(t.Body.Target.ReceivesHitStop);
        Assert.Equal(t.StaggerTicks, t.Body.Target.StaggerTicks);
    }

    [Fact]
    public void Data_set_against_the_boss_rules_is_reported_and_replaced()
    {
        var source = Tuning(Phase(1f, "a")) with
        {
            Body = new EnemyTuning
            {
                MaxHp = 1000,
                Target = new TargetTuning { Poise = new PoiseTuning { MaxPoise = 50 }, Launch = LaunchRule.WhilePoiseBroken, StaggerTicks = 70 },
            },
            Brain = new EnemyBrainTuning { SlotClass = SlotClass.Ranged, Attacks = [Attack("a")] },
        };
        var t = source.Sanitized(out var problems);
        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, p => p.Contains(nameof(PoiseTuning.MaxPoise)));
        Assert.Contains(problems, p => p.Contains(nameof(TargetTuning.Launch)));
        Assert.Contains(problems, p => p.Contains(nameof(TargetTuning.StaggerTicks)));
        Assert.Contains(problems, p => p.Contains(nameof(EnemyBrainTuning.SlotClass)));
        Assert.Equal(SlotClass.None, t.Brain.SlotClass);
        Assert.Equal(0, t.Body.Target.Poise.MaxPoise);
        Assert.Equal(LaunchRule.WhileGaugeBroken, t.Body.Target.Launch);
        Assert.Equal(t.StaggerTicks, t.Body.Target.StaggerTicks);
    }

    [Theory]
    [InlineData(0.3f, 0.6f)]
    [InlineData(0.5f, 0.5f)]
    public void A_threshold_not_below_the_one_before_is_dropped(float first, float second)
    {
        var t = Tuning(Phase(1f, "a"), Phase(first, "b"), Phase(second, "a")).Sanitized(out var problems);
        Assert.Equal(2, t.Phases.Count);
        Assert.Equal(first, t.Phases[1].HpThreshold);
        Assert.Single(problems, p => p.Contains("phase 2") && p.Contains("not below"));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    [InlineData(-0.2f)]
    [InlineData(1.5f)]
    [InlineData(float.NaN)]
    public void A_threshold_outside_zero_and_one_is_dropped(float threshold)
    {
        var t = Tuning(Phase(1f, "a"), Phase(threshold, "b")).Sanitized(out var problems);
        Assert.Single(t.Phases);
        Assert.Single(problems, p => p.Contains("phase 1"));
    }

    [Fact]
    public void Thresholds_that_round_to_the_same_hp_keep_only_the_first()
    {
        var t = (Tuning(Phase(1f, "a"), Phase(0.5004f, "b"), Phase(0.5001f, "a")) with { Body = new EnemyTuning { MaxHp = 100 } }).Sanitized(out var problems);
        Assert.Equal(2, t.Phases.Count);
        Assert.Single(problems, p => p.Contains("phase 2"));
    }

    [Fact]
    public void Empty_patterns_and_unknown_attacks_are_dropped()
    {
        var phases = new[]
        {
            new BossPhase { Pattern = [] },
            new BossPhase { HpThreshold = 0.8f, Pattern = [new BossPatternStep("nope"), new BossPatternStep("a", -5), new BossPatternStep("b", 99999)] },
            new BossPhase { HpThreshold = 0.6f, Pattern = null! },
            null!,
        };
        var t = Tuning(phases).Sanitized(out var problems);
        var only = Assert.Single(t.Phases);
        // The first phase left starts at full HP.
        Assert.Equal(1f, only.HpThreshold);
        Assert.Equal([new BossPatternStep("a", 0), new BossPatternStep("b", BossTuning.MaxTicks)], only.Pattern);
        Assert.Contains(problems, p => p.Contains("phase 0 has an empty pattern"));
        Assert.Contains(problems, p => p.Contains("phase 1 is the first phase left"));
        Assert.Contains(problems, p => p.Contains("nope"));
        Assert.Contains(problems, p => p.Contains("phase 2 has an empty pattern"));
        Assert.Contains(problems, p => p.Contains("phase 3 is missing"));
    }

    [Fact]
    public void A_step_naming_an_attack_that_sanitizing_dropped_is_dropped_too()
    {
        var source = Tuning(Phase(1f, "a", "broken")) with
        {
            Brain = new EnemyBrainTuning { Attacks = [Attack("a"), new EnemyAttack { Id = "broken", Zones = [] }] },
        };
        var t = source.Sanitized(out var problems);
        Assert.Equal([new BossPatternStep("a")], t.Phases[0].Pattern);
        Assert.Contains(problems, p => p.Contains("broken") && p.Contains("not one of the boss's attacks"));
    }

    [Fact]
    public void No_phase_left_is_reported()
    {
        Tuning().Sanitized(out var none);
        Assert.Contains(none, p => p.Contains("never attacks"));
        Tuning(Phase(1f)).Sanitized(out var empty);
        Assert.Contains(empty, p => p.Contains("never attacks"));
    }

    [Fact]
    public void Gauge_numbers_out_of_range_fall_back()
    {
        var defaults = new BossTuning();
        var t = (Tuning(Phase(1f, "a")) with { BreakGauge = 0, BrokenTicks = -1, StaggerTicks = 90, PerfectGuardBreak = -3 }).Sanitized(out var problems);
        Assert.Equal(defaults.BreakGauge, t.BreakGauge);
        Assert.Equal(defaults.BrokenTicks, t.BrokenTicks);
        Assert.Equal(defaults.StaggerTicks, t.StaggerTicks);
        Assert.Equal(defaults.PerfectGuardBreak, t.PerfectGuardBreak);
        Assert.Equal(4, problems.Count);
        // The stagger must stay shorter than an enemy's.
        Assert.True(t.StaggerTicks < new TargetTuning().StaggerTicks);

        var chunk = (Tuning(Phase(1f, "a")) with { BreakGauge = 20, PerfectGuardBreak = 30 }).Sanitized(out _);
        Assert.Equal(20, chunk.PerfectGuardBreak);
    }

    [Fact]
    public void A_duplicate_attack_id_is_dropped_with_a_problem_line()
    {
        var source = Tuning(Phase(1f, "a")) with
        {
            Brain = new EnemyBrainTuning { Attacks = [Attack("a"), Attack("a") with { Range = 9f }, Attack("b")] },
        };
        var t = source.Sanitized(out var problems);
        Assert.Equal(["a", "b"], t.Brain.Attacks.Select(a => a.Id));
        Assert.Equal(3f, t.Brain.Attacks[0].Range);
        Assert.Single(problems, p => p.Contains("attack a appears twice"));
    }

    [Fact]
    public void The_cycle_floor_is_off_so_waits_space_the_attacks()
    {
        // A short attack the grunt floor (45) would slow: windup 24, active 4, recovery 0, cooldown 0.
        var quick = Attack("a") with { RecoveryTicks = 0, CooldownTicks = 0 };
        var t = (Tuning(Phase(1f, "a")) with { Brain = new EnemyBrainTuning { Attacks = [quick] } }).Sanitized(out var problems);
        Assert.Equal(0, t.Brain.MinAttackCycleTicks);
        Assert.Equal(0, t.Brain.Attacks[0].CooldownTicks);
        Assert.Empty(problems);

        (Tuning(Phase(1f, "a")) with { Brain = new EnemyBrainTuning { MinAttackCycleTicks = 90, Attacks = [quick] } }).Sanitized(out var set);
        Assert.Single(set, p => p.Contains(nameof(EnemyBrainTuning.MinAttackCycleTicks)));
    }

    [Fact]
    public void The_broken_time_is_raised_to_the_stagger()
    {
        var t = (Tuning(Phase(1f, "a")) with { BrokenTicks = 20, StaggerTicks = 30 }).Sanitized(out var problems);
        Assert.Equal(30, t.BrokenTicks);
        Assert.Single(problems, p => p.Contains(nameof(BossTuning.BrokenTicks)));
        (Tuning(Phase(1f, "a")) with { BrokenTicks = 30, StaggerTicks = 30 }).Sanitized(out var equal);
        Assert.Empty(equal);
    }

    [Fact]
    public void A_perfect_guard_chunk_that_empties_the_gauge_is_reported()
    {
        var t = (Tuning(Phase(1f, "a")) with { BreakGauge = 40, PerfectGuardBreak = 40 }).Sanitized(out var problems);
        Assert.Equal(40, t.PerfectGuardBreak);
        Assert.Single(problems, p => p.Contains(nameof(BossTuning.PerfectGuardBreak)));
        (Tuning(Phase(1f, "a")) with { BreakGauge = 40, PerfectGuardBreak = 39 }).Sanitized(out var below);
        Assert.Empty(below);
    }

    [Fact]
    public void Missing_body_and_brain_use_the_defaults()
    {
        var t = (Tuning() with { Body = null!, Brain = null! }).Sanitized(out var problems);
        Assert.Equal(new BossTuning().Body.MaxHp, t.Body.MaxHp);
        Assert.Contains(problems, p => p.Contains("Body is missing"));
        Assert.Contains(problems, p => p.Contains("Brain is missing"));
    }

    [Fact]
    public void A_boss_keeps_its_tuning_problems()
    {
        var boss = new Boss(1, Tuning(Phase(1f, "nope")), new AttackSlots());
        Assert.Contains(boss.Problems, p => p.Contains("nope"));
    }
}

public class BreakGaugeTests
{
    [Fact]
    public void It_breaks_at_zero_stays_broken_for_its_ticks_then_waits_for_standing_to_refill()
    {
        var g = new BreakGauge(50, 5);
        Assert.False(g.TakeBreak(30));
        Assert.Equal(20, g.Current);
        Assert.True(g.TakeBreak(30));
        Assert.Equal(0, g.Current);
        Assert.True(g.IsBroken);
        Assert.False(g.TakeBreak(10));
        for (var i = 1; i < 5; i++)
        {
            Assert.False(g.Step(TargetState.Standing));
            Assert.True(g.BrokenTimeRunning);
        }
        Assert.False(g.Step(TargetState.Downed));
        Assert.True(g.IsBroken);
        Assert.False(g.BrokenTimeRunning);
        Assert.False(g.Step(TargetState.GettingUp));
        Assert.True(g.Step(TargetState.Standing));
        Assert.False(g.IsBroken);
        Assert.Equal(50, g.Current);
    }

    [Fact]
    public void It_refills_on_its_last_broken_tick_when_standing()
    {
        var g = new BreakGauge(10, 3);
        g.TakeBreak(10);
        Assert.False(g.Step(TargetState.Staggered));
        Assert.False(g.Step(TargetState.Standing));
        Assert.True(g.Step(TargetState.Standing));
    }

    [Fact]
    public void Bad_sizes_are_raised_to_one()
    {
        var g = new BreakGauge(0, 0);
        Assert.Equal(1, g.Max);
        Assert.Equal(1, g.BrokenTicks);
        Assert.False(g.TakeBreak(0));
        Assert.False(g.TakeBreak(-4));
        Assert.True(g.TakeBreak(1));
    }
}
