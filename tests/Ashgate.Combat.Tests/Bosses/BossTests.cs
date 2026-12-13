using System.Numerics;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Bosses;

public class BossTests
{
    private const int Windup = 30;
    private const int Active = 4;
    private const int Recovery = 20;

    // Start to start of two attacks with no wait between them: windup, active, recovery.
    private const int Cycle = Windup + Active + Recovery;

    private static EnemyAttack Attack(string id, params EnemyAttackZone[] zones) => new()
    {
        Id = id,
        Zones = zones.Length == 0 ? [new EnemyAttackZone(ZoneShape.Circle(2f))] : zones,
        WindupTicks = Windup,
        ActiveTicks = Active,
        RecoveryTicks = Recovery,
        Damage = 20,
        Range = 3f,
        CooldownTicks = 0,
    };

    private static BossPhase Phase(float threshold, params (string Id, int Wait)[] steps) => new()
    {
        HpThreshold = threshold,
        Pattern = steps.Select(s => new BossPatternStep(s.Id, s.Wait)).ToList(),
    };

    private static BossTuning Tuning(BossPhase[] phases, EnemyAttack[]? attacks = null, int gauge = 200, int brokenTicks = 100, int stagger = 30,
        int perfectGuardBreak = 40) => new()
    {
        Body = new EnemyTuning { MaxHp = 1000, SpawnInTicks = 0 },
        Brain = new EnemyBrainTuning
        {
            SlotClass = SlotClass.None,
            MinAttackCycleTicks = 0,
            Attacks = attacks ?? [Attack("a"), Attack("b"), Attack("c")],
        },
        BreakGauge = gauge,
        BrokenTicks = brokenTicks,
        StaggerTicks = stagger,
        PerfectGuardBreak = perfectGuardBreak,
        Phases = phases,
    };

    private static BossSim Sim(params BossPhase[] phases) => new(Tuning(phases));

    // Damage that leaves the break gauge alone, for the phase tests.
    private static EnemyHitResult Wound(BossSim sim, int damage) => sim.Hit(damage, breakDamage: 0);

    [Fact]
    public void It_plays_its_pattern_in_order_with_the_waits_between_and_loops()
    {
        var sim = Sim(Phase(1f, ("a", 0), ("b", 10), ("c", 25)));
        Assert.Empty(sim.Boss.Problems);
        sim.StepUntil(() => sim.Starts.Count >= 5);
        Assert.Equal(["a", "b", "c", "a", "b"], sim.Starts.Select(s => s.AttackId));
        var gaps = sim.Starts.Zip(sim.Starts.Skip(1), (x, y) => y.Tick - x.Tick).ToArray();
        Assert.Equal([Cycle + 0, Cycle + 10, Cycle + 25, Cycle + 0], gaps);
        // Each attack's zone hits on its windup's last tick + 1.
        Assert.Equal(sim.Starts.Take(4).Select(s => s.Tick + Windup), sim.Activations.Take(4).Select(a => a.Tick));
    }

    [Fact]
    public void A_wait_counts_only_while_it_is_free_to_attack()
    {
        // A perfect guard during the wait staggers it: the stagger's ticks don't count toward the wait.
        var sim = Sim(Phase(1f, ("a", 40), ("b", 0)));
        sim.StepUntil(() => sim.Starts.Count == 1);
        var start = sim.Starts[0].Tick;
        sim.StepUntil(() => sim.Tick == start + Cycle + 5);
        Assert.Equal(BrainPhase.Chase, sim.Boss.Brain.Phase);
        sim.Boss.PerfectGuarded();
        sim.StepUntil(() => sim.Starts.Count == 2);
        // The stagger (30) holds the remaining wait; the tick it ends is a decide tick again.
        Assert.Equal(start + Cycle + 40 + 30, sim.Starts[1].Tick);
    }

    [Fact]
    public void A_multi_zone_attack_shows_and_hits_with_every_zone_together()
    {
        var twin = Attack("twin",
            new EnemyAttackZone(ZoneShape.Circle(1f) with { Offset = new Vector2(-1.5f, 0f) }),
            new EnemyAttackZone(ZoneShape.Circle(1f) with { Offset = new Vector2(1.5f, 0f) }));
        var sim = new BossSim(Tuning([Phase(1f, ("twin", 0))], [twin]));
        sim.StepUntil(() => sim.Starts.Count == 1);
        var start = sim.Starts[0].Tick;
        Assert.Equal(2, sim.Runs.Count);
        sim.StepUntil(() => sim.Activations.Count == 2);
        Assert.All(sim.Activations, a => Assert.Equal(start + Windup, a.Tick));
    }

    [Fact]
    public void Zones_in_sequence_show_from_the_windup_and_hit_one_after_another()
    {
        var trail = Attack("trail",
            new EnemyAttackZone(ZoneShape.Circle(1f) with { Offset = new Vector2(0f, 1f) }),
            new EnemyAttackZone(ZoneShape.Circle(1f) with { Offset = new Vector2(0f, 3f) }, DelayTicks: 12),
            new EnemyAttackZone(ZoneShape.Circle(1f) with { Offset = new Vector2(0f, 5f) }, DelayTicks: 24));
        var sim = new BossSim(Tuning([Phase(1f, ("trail", 0), ("a", 0))], [trail, Attack("a")]));
        sim.StepUntil(() => sim.Starts.Count == 1);
        var start = sim.Starts[0].Tick;
        // Every zone shows from the windup's first tick.
        Assert.Equal(3, sim.Runs.Count);
        Assert.All(sim.Runs, r => Assert.Equal(TelegraphPhase.Lead, r.Run.Phase));
        sim.StepUntil(() => sim.Starts.Count == 2);
        Assert.Equal([start + Windup, start + Windup + 12, start + Windup + 24], sim.Activations.Where(a => a.AttackId == "trail").Select(a => a.Tick));
        // The recovery comes after the last zone's active ticks.
        Assert.Equal(start + Windup + 24 + Active + Recovery, sim.Starts[1].Tick);
    }

    [Fact]
    public void An_interrupt_between_zones_of_a_sequence_cancels_the_zones_still_to_come()
    {
        var trail = Attack("trail",
            new EnemyAttackZone(ZoneShape.Circle(1f)),
            new EnemyAttackZone(ZoneShape.Circle(1f) with { Offset = new Vector2(0f, 3f) }, DelayTicks: 12));
        var sim = new BossSim(Tuning([Phase(1f, ("trail", 0), ("a", 0))], [trail, Attack("a")]));
        sim.StepUntil(() => sim.Starts.Count == 1);
        var start = sim.Starts[0].Tick;
        sim.StepUntil(() => sim.Tick == start + Windup + 5);
        Assert.Equal(BrainPhase.Attack, sim.Boss.Brain.Phase);
        Assert.Single(sim.Activations);
        sim.Boss.PerfectGuarded();
        sim.Step();
        Assert.True(sim.Last.CancelZones);
        sim.StepUntil(() => sim.Starts.Count == 2);
        Assert.Equal("trail", Assert.Single(sim.Activations, a => a.AttackId == "trail").AttackId);
        Assert.Equal("a", sim.Starts[1].AttackId);
    }

    [Fact]
    public void A_phase_starts_at_its_threshold_after_the_current_attack_never_mid_attack()
    {
        var sim = Sim(Phase(1f, ("a", 0)), Phase(0.5f, ("b", 0), ("c", 0)));
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Run(5);
        Wound(sim, 600);
        Assert.Equal(500, sim.Boss.Life.Health.Hp);
        Assert.True(sim.Boss.PhaseChangePending);
        // HP stops at the threshold until the phase starts.
        Wound(sim, 100);
        Assert.Equal(500, sim.Boss.Life.Health.Hp);
        while (sim.Starts.Count == 1)
        {
            sim.Step();
            if (sim.Boss.Brain.Phase is BrainPhase.Windup or BrainPhase.Attack or BrainPhase.Recover && sim.Starts.Count == 1)
                Assert.Equal(0, sim.Boss.PhaseIndex);
            Assert.True(sim.Tick < 1000);
        }
        Assert.Contains(sim.Activations, a => a.AttackId == "a");
        Assert.Equal(("b", 1), (sim.Starts[1].AttackId, sim.Starts[1].Phase));
        Assert.Equal(sim.Starts[0].Tick + Cycle, sim.Starts[1].Tick);
        Wound(sim, 100);
        Assert.Equal(400, sim.Boss.Life.Health.Hp);
    }

    [Fact]
    public void Hits_on_a_boss_held_at_its_phase_floor_leave_the_gauge_alone()
    {
        var sim = Sim(Phase(1f, ("a", 0)), Phase(0.5f, ("b", 0)));
        sim.StepUntil(() => sim.Starts.Count == 1);
        Assert.Equal(500, sim.Hit(500, breakDamage: 30).HpRemoved);
        Assert.Equal(500, sim.Boss.Life.Health.Hp);
        Assert.Equal(170, sim.Boss.Gauge.Current);
        Assert.Equal(0, sim.Hit(100, breakDamage: 30).HpRemoved);
        Assert.Equal(500, sim.Boss.Life.Health.Hp);
        Assert.Equal(170, sim.Boss.Gauge.Current);
        // Once the phase has started the floor is gone and hits break again.
        sim.StepUntil(() => sim.Starts.Count == 2);
        sim.Hit(100, breakDamage: 30);
        Assert.Equal(400, sim.Boss.Life.Health.Hp);
        Assert.Equal(140, sim.Boss.Gauge.Current);
    }

    [Fact]
    public void A_hit_across_two_thresholds_stops_at_the_first_and_the_second_phase_plays_before_the_third()
    {
        var sim = Sim(Phase(1f, ("a", 0)), Phase(0.6f, ("b", 0)), Phase(0.3f, ("c", 0)));
        sim.StepUntil(() => sim.Starts.Count == 1);
        Wound(sim, 900);
        Assert.Equal(600, sim.Boss.Life.Health.Hp);
        sim.StepUntil(() => sim.Starts.Count == 2);
        // The second phase's first attack has just started; another big hit stops at the second threshold.
        Wound(sim, 900);
        Assert.Equal(300, sim.Boss.Life.Health.Hp);
        sim.StepUntil(() => sim.Starts.Count == 3);
        Assert.Equal([("a", 0), ("b", 1), ("c", 2)], sim.Starts.Select(s => (s.AttackId, s.Phase)));
        Assert.Contains(sim.Activations, a => a.AttackId == "b");
        // The last phase has no floor.
        Assert.True(Wound(sim, 900).Killed);
    }

    [Fact]
    public void A_new_phase_must_start_an_attack_before_the_next_threshold_counts()
    {
        // b reaches only 0.5 m and the player stands 1 m away, so phase 1 starts while the boss still walks in.
        var attacks = new[] { Attack("a"), Attack("b") with { Range = 0.5f }, Attack("c") };
        var sim = new BossSim(Tuning([Phase(1f, ("a", 50)), Phase(0.6f, ("b", 0)), Phase(0.3f, ("c", 0))], attacks));
        sim.StepUntil(() => sim.Starts.Count == 1);
        Wound(sim, 400);
        sim.StepUntil(() => sim.Boss.PhaseIndex == 1);
        Assert.Single(sim.Starts);
        Wound(sim, 500);
        Assert.Equal(300, sim.Boss.Life.Health.Hp);
        Assert.False(sim.Boss.PhaseChangePending);
        sim.StepUntil(() => sim.Starts.Count == 3);
        Assert.Equal([0, 1, 2], sim.Starts.Select(s => s.Phase));
        Assert.Contains(sim.Activations, a => a.AttackId == "b");
        // The phase change dropped the 50-tick wait after a: b started as soon as it reached.
        Assert.InRange(sim.Starts[1].Tick - sim.Starts[0].Tick, Cycle, Cycle + 20);
    }

    [Fact]
    public void Hits_lower_the_gauge_by_their_break_value_which_defaults_to_their_damage()
    {
        var sim = Sim(Phase(1f, ("a", 0)));
        sim.Step();
        sim.Hit(10, breakDamage: 7);
        Assert.Equal(193, sim.Boss.Gauge.Current);
        sim.Hit(10);
        Assert.Equal(183, sim.Boss.Gauge.Current);
        sim.Hit(10, breakDamage: 0);
        Assert.Equal(183, sim.Boss.Gauge.Current);
        sim.Hit(10, outcome: HitOutcome.Invulnerable);
        Assert.Equal(183, sim.Boss.Gauge.Current);
        Assert.False(sim.Boss.Gauge.IsBroken);
    }

    [Fact]
    public void A_perfect_guard_staggers_for_the_boss_stagger_length_and_lowers_the_gauge_by_the_chunk()
    {
        var sim = Sim(Phase(1f, ("a", 0), ("b", 0)));
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Run(10);
        sim.Boss.PerfectGuarded();
        Assert.Equal(160, sim.Boss.Gauge.Current);
        Assert.False(sim.Boss.Gauge.IsBroken);
        Assert.Equal(TargetState.Staggered, sim.Body.State);
        var staggered = 0;
        while (sim.Body.State == TargetState.Staggered && staggered < 500)
        {
            sim.Step();
            staggered++;
        }
        Assert.Equal(30, staggered);
        Assert.True(30 < new TargetTuning().StaggerTicks);
        // The windup was cancelled and the pattern goes on from the next attack.
        sim.StepUntil(() => sim.Starts.Count == 2);
        Assert.DoesNotContain(sim.Activations, a => a.AttackId == "a");
        Assert.Equal("b", sim.Starts[1].AttackId);
    }

    [Fact]
    public void At_zero_it_is_broken_for_exactly_its_ticks_with_the_pattern_stopped_then_resumes_from_the_next_attack()
    {
        var sim = Sim(Phase(1f, ("a", 0), ("b", 0), ("c", 0)));
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Run(10);
        sim.Hit(10, breakDamage: 500, hitStop: 0);
        Assert.True(sim.Boss.Gauge.IsBroken);
        Assert.Equal(0, sim.Boss.Gauge.Current);
        Assert.Equal(TargetState.Staggered, sim.Body.State);
        Assert.False(sim.Boss.SuperArmor);
        for (var i = 1; i < 100; i++)
        {
            sim.Step();
            Assert.True(sim.Boss.Gauge.IsBroken, $"step {i}");
            Assert.Equal(BrainPhase.Interrupted, sim.Boss.Brain.Phase);
            Assert.Null(sim.Last.Started);
            // A flinch during the broken time (after the stagger) ends before the time does.
            if (i == 40)
            {
                Assert.Equal(TargetState.Standing, sim.Body.State);
                Assert.Equal(TargetReaction.Moved, sim.Hit(10, hitStop: 0).Reaction);
                Assert.Equal(TargetState.Flinch, sim.Body.State);
                Assert.True(sim.Body.DriveTicksLeft > 0);
            }
        }
        sim.Step();
        Assert.False(sim.Boss.Gauge.IsBroken);
        Assert.Equal(200, sim.Boss.Gauge.Current);
        Assert.True(sim.Boss.SuperArmor);
        sim.StepUntil(() => sim.Starts.Count == 2);
        Assert.DoesNotContain(sim.Activations, a => a.AttackId == "a");
        Assert.Equal("b", sim.Starts[1].AttackId);
    }

    [Fact]
    public void Boss_air_relaunch_after_break_time_never_happens_and_the_pattern_returns_once_it_stands()
    {
        var sim = new BossSim(Tuning([Phase(1f, ("a", 0), ("b", 0))], brokenTicks: 20, stagger: 15));
        Assert.Empty(sim.Boss.Problems);
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Run(10);
        Assert.Equal(TargetReaction.Moved, sim.Hit(10, AttackKind.Launcher, breakDamage: 500, hitStop: 0).Reaction);
        Assert.Equal(TargetState.Airborne, sim.Body.State);
        var breakTick = sim.Tick;

        var seen = new HashSet<TargetState>();
        var lateAirHits = 0;
        long? landed = null;
        var previous = sim.Body.State;
        while (sim.Boss.Gauge.IsBroken)
        {
            previous = sim.Body.State;
            sim.Step();
            Assert.True(sim.Tick < 2000);
            if (!sim.Boss.Gauge.IsBroken) break;
            seen.Add(sim.Body.State);
            Assert.Null(sim.Last.Started);
            if (landed is null && sim.Body.State != TargetState.Airborne) landed = sim.Tick;
            // Past the broken time a launcher in the air never starts a fresh airtime.
            if (sim.Boss.Gauge.BrokenTicksLeft == 0 && sim.Body.State == TargetState.Airborne)
            {
                var (pops, peak) = (sim.Body.PopsUsed, sim.Body.PeakHeight);
                sim.Hit(5, AttackKind.Launcher, hitStop: 0);
                Assert.Equal(TargetState.Airborne, sim.Body.State);
                Assert.True(sim.Body.PopsUsed >= pops && sim.Body.PeakHeight <= peak, $"relaunched on tick {sim.Tick}");
                lateAirHits++;
            }
        }
        Assert.True(lateAirHits > 0);
        // Bounded: one airtime (launched at the break), then the downed and get-up times.
        var target = sim.Boss.Tuning.Body.Target;
        Assert.InRange(landed!.Value - breakTick, 1, 60);
        Assert.True(sim.Tick - landed.Value <= target.DownedTicks + target.GetUpTicks + 2, $"refilled {sim.Tick - landed.Value} ticks after landing");
        Assert.Contains(TargetState.Airborne, seen);
        Assert.Contains(TargetState.Downed, seen);
        Assert.Contains(TargetState.GettingUp, seen);
        // It refilled on the first step that began with it standing.
        Assert.Equal(TargetState.Standing, previous);
        Assert.Equal(200, sim.Boss.Gauge.Current);
        Assert.True(sim.Boss.SuperArmor);
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(5, AttackKind.Launcher).Reaction);
        Assert.Equal(TargetState.Standing, sim.Body.State);
        sim.StepUntil(() => sim.Starts.Count == 2);
        Assert.Equal("b", sim.Starts[1].AttackId);
    }

    [Fact]
    public void After_the_broken_time_hits_stop_flinching_it_but_the_gauge_waits_for_it_to_stand()
    {
        var sim = new BossSim(Tuning([Phase(1f, ("a", 0))], brokenTicks: 40));
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Hit(10, breakDamage: 500, hitStop: 0);
        sim.Run(36);
        Assert.Equal(TargetState.Standing, sim.Body.State);
        Assert.Equal(TargetReaction.Moved, sim.Hit(5, hitStop: 0).Reaction);
        Assert.Equal(TargetState.Flinch, sim.Body.State);
        sim.Run(5);
        Assert.Equal(0, sim.Boss.Gauge.BrokenTicksLeft);
        Assert.True(sim.Boss.Gauge.IsBroken);
        Assert.Equal(TargetState.Flinch, sim.Body.State);
        var left = sim.Body.StateTicksLeft;
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(5, hitStop: 0).Reaction);
        Assert.Equal(left, sim.Body.StateTicksLeft);
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(5, AttackKind.Launcher, hitStop: 0).Reaction);
        Assert.Equal(TargetState.Flinch, sim.Body.State);
        // Standing again with the gauge still broken; a hit's freeze delays the refill, and the pattern stays stopped.
        sim.StepUntil(() => sim.Body.State == TargetState.Standing, 100);
        Assert.True(sim.Boss.Gauge.IsBroken);
        sim.Hit(5, hitStop: 6);
        sim.Step();
        Assert.True(sim.Body.Frozen);
        Assert.True(sim.Boss.Gauge.IsBroken);
        Assert.Equal(BrainPhase.Interrupted, sim.Boss.Brain.Phase);
        sim.StepUntil(() => !sim.Boss.Gauge.IsBroken, 100);
    }

    [Fact]
    public void Steady_hits_past_the_broken_time_cant_flinch_lock_or_relaunch_it()
    {
        // Super armor coming back only on standing would let a hit every 6 ticks restart its 12-tick flinch forever.
        const int brokenTicks = 40;
        var sim = new BossSim(Tuning([Phase(1f, ("a", 0))], brokenTicks: brokenTicks));
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Hit(10, breakDamage: 500, hitStop: 0);
        var breakTick = sim.Tick;
        var flinch = sim.Boss.Tuning.Body.Target.FlinchTicks;
        while (sim.Boss.Gauge.IsBroken && sim.Tick < breakTick + 600)
        {
            sim.Step();
            var since = sim.Tick - breakTick;
            if (since % 6 == 0) sim.Hit(5, hitStop: 0);
            // Launchers only once the broken time is over (during it a launch is allowed).
            if (since % 6 == 3 && sim.Boss.Gauge.BrokenTicksLeft == 0) sim.Hit(5, AttackKind.Launcher, hitStop: 0);
            Assert.NotEqual(TargetState.Airborne, sim.Body.State);
        }
        Assert.False(sim.Boss.Gauge.IsBroken);
        Assert.True(sim.Tick - breakTick <= brokenTicks + flinch + 2, $"refilled {sim.Tick - breakTick} ticks after the break");
    }

    [Fact]
    public void It_takes_hit_stop_only_while_broken()
    {
        var sim = new BossSim(Tuning([Phase(1f, ("a", 0), ("b", 0))], brokenTicks: 60));
        sim.StepUntil(() => sim.Starts.Count == 1);
        sim.Hit(10, hitStop: 6);
        Assert.False(sim.Body.TakesHitStop);
        Assert.Equal(long.MinValue, sim.HitStop.Until);
        sim.Hit(10, breakDamage: 500, hitStop: 6);
        Assert.True(sim.Body.TakesHitStop);
        Assert.Equal(sim.Tick + 6, sim.HitStop.Until);
        var bodyTick = sim.Body.Tick;
        sim.Run(6);
        Assert.Equal(bodyTick, sim.Body.Tick);
        Assert.Equal(60, sim.Boss.Gauge.BrokenTicksLeft);
        sim.StepUntil(() => !sim.Boss.Gauge.IsBroken, 200);
        Assert.False(sim.Body.TakesHitStop);
        var until = sim.HitStop.Until;
        sim.Hit(10, hitStop: 6);
        Assert.Equal(until, sim.HitStop.Until);
    }

    [Fact]
    public void It_takes_no_hit_stop_so_its_pattern_runs_on_the_world_tick_through_a_string_of_hits()
    {
        var calm = Sim(Phase(1f, ("a", 0), ("b", 0)));
        calm.Run(300);

        var sim = Sim(Phase(1f, ("a", 0), ("b", 0)));
        var reactions = new List<TargetReaction>();
        for (var i = 0; i < 300; i++)
        {
            sim.Step();
            Assert.False(sim.Body.Frozen);
            if (i % 5 == 0) reactions.Add(sim.Hit(1, hitStop: 8).Reaction);
        }
        Assert.False(sim.Body.TakesHitStop);
        Assert.Equal(sim.Tick, sim.Body.Tick);
        Assert.Equal(calm.Starts, sim.Starts);
        Assert.Equal(calm.Activations, sim.Activations);
        // And none of those hits flinched it or pushed it.
        Assert.All(reactions, r => Assert.Equal(TargetReaction.Absorbed, r));
        Assert.Equal(TargetState.Standing, sim.Body.State);
        Assert.Equal(0, sim.Body.DriveTicksLeft);
    }

    [Fact]
    public void It_is_launchable_only_while_broken()
    {
        var sim = Sim(Phase(1f, ("a", 0)));
        sim.Step();
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(10, AttackKind.Launcher).Reaction);
        Assert.Equal(TargetState.Standing, sim.Body.State);
        Assert.False(sim.Body.Launchable);
        sim.Hit(10, breakDamage: 500);
        Assert.True(sim.Body.Launchable);
        Assert.Equal(TargetReaction.Moved, sim.Hit(10, AttackKind.Launcher).Reaction);
        Assert.Equal(TargetState.Airborne, sim.Body.State);
    }

    [Fact]
    public void It_takes_no_attack_slot()
    {
        var slots = new AttackSlots();
        var boss = new Boss(1, Tuning([Phase(1f, ("a", 0))]), slots);
        var grunts = new[] { 2UL, 3UL };
        foreach (var g in grunts) Assert.True(slots.Request(g, 100));
        var started = false;
        for (var i = 0; i < 10 && !started; i++)
        {
            started = boss.Step(new BodyPose(Vector2.Zero, 0f), [new BrainPlayer(100, new Vector2(0f, 1f))]).Started is not null;
            boss.Life.State.Step();
        }
        Assert.True(started);
        Assert.False(boss.Brain.HoldsSlot);
        Assert.Equal(grunts, slots.Holders(100));
    }

    [Fact]
    public void Without_a_usable_phase_it_never_attacks()
    {
        var sim = Sim();
        Assert.Contains(sim.Boss.Problems, p => p.Contains("never attacks"));
        sim.Run(300);
        Assert.Empty(sim.Starts);
    }
}
