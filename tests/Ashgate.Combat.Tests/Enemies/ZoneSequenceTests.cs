using System.Numerics;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

/// <summary>Zones of one enemy attack that hit in sequence (<see cref="EnemyAttackZone.DelayTicks"/>).</summary>
public class ZoneSequenceTests
{
    private const int Windup = 30;
    private const int Active = 4;
    private const int Recovery = 20;

    private static EnemyAttack Sequence(params int[] delays) => new()
    {
        Id = "sequence",
        Zones = delays.Select(d => new EnemyAttackZone(ZoneShape.Circle(1f), ZoneAnchor.Caster, d)).ToList(),
        WindupTicks = Windup,
        ActiveTicks = Active,
        RecoveryTicks = Recovery,
        Range = 1.5f,
        CooldownTicks = 0,
    };

    [Fact]
    public void A_delayed_zone_warns_longer_by_its_delay_and_the_active_span_covers_the_last()
    {
        var attack = Sequence(0, 10, 25);
        Assert.Equal([Windup, Windup + 10, Windup + 25], attack.Zones.Select(z => attack.ZoneData(z).LeadTicks));
        Assert.All(attack.Zones, z => Assert.Equal(Active, attack.ZoneData(z).ActiveTicks));
        Assert.Equal(25, attack.MaxZoneDelay);
        Assert.Equal(25 + Active, attack.ActiveSpanTicks);
        Assert.Equal(Active, Sequence(0, 0).ActiveSpanTicks);
    }

    [Fact]
    public void Delays_are_sanitized_to_what_the_windup_leaves()
    {
        var clean = Sequence(-3, TelegraphZone.MaxTicks).Sanitized(out var problems)!;
        Assert.Equal([0, TelegraphZone.MaxTicks - Windup], clean.Zones.Select(z => z.DelayTicks));
        Assert.Equal(2, problems.Count);
        Assert.All(clean.Zones, z => Assert.True(clean.ZoneData(z).LeadTicks <= TelegraphZone.MaxTicks));
        Sequence(0, 12).Sanitized(out var none);
        Assert.Empty(none);
    }

    [Fact]
    public void The_cycle_floor_counts_the_active_span()
    {
        var attack = Sequence(0, 20) with { RecoveryTicks = 0 };
        // Windup 30 + span 24 = 54: a 60-tick floor raises the cooldown; without the delay the cycle would be 34.
        var t = new EnemyBrainTuning { MinAttackCycleTicks = 60, Attacks = [attack] }.Sanitized(out _);
        Assert.Equal(30, t.Attacks[0].CooldownTicks);
        var short54 = new EnemyBrainTuning { MinAttackCycleTicks = 54, Attacks = [attack] }.Sanitized(out var problems);
        Assert.Equal(0, short54.Attacks[0].CooldownTicks);
        Assert.DoesNotContain(problems, p => p.Contains("cycle"));
    }

    [Fact]
    public void The_brain_stays_in_its_attack_until_the_last_zone_is_done()
    {
        var sim = new EnemySim(1, new EnemyBrainTuning { Attacks = [Sequence(0, 12)], MinAttackCycleTicks = 0 }, new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [new(100, Vector2.Zero)];
        var tick = 0L;
        while (sim.AttacksStarted == 0 && tick < 200) sim.Step(++tick, players);
        var start = tick;
        var phases = new List<BrainPhase>();
        while (sim.AttacksStarted == 1 && tick < 400)
        {
            sim.Step(++tick, players);
            phases.Add(sim.Brain.Phase);
        }
        Assert.Equal([start + Windup, start + Windup + 12], sim.ActivationTicks);
        Assert.Equal(12 + Active, phases.Count(p => p == BrainPhase.Attack));
        Assert.Equal(start + Windup + 12 + Active + Recovery, tick);
    }

    [Fact]
    public void A_flinch_between_zones_cancels_the_zone_still_to_come()
    {
        var sim = new EnemySim(1, new EnemyBrainTuning { Attacks = [Sequence(0, 12)], MinAttackCycleTicks = 0 }, new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [new(100, Vector2.Zero)];
        var tick = 0L;
        while (sim.AttacksStarted == 0 && tick < 200) sim.Step(++tick, players);
        var start = tick;
        while (tick < start + Windup + 3) sim.Step(++tick, players);
        Assert.Equal(BrainPhase.Attack, sim.Brain.Phase);
        sim.Hit(tick);
        sim.Step(++tick, players);
        Assert.True(sim.Last.CancelZones);
        Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);
        for (var i = 0; i < 30; i++) sim.Step(++tick, players);
        Assert.Equal([start + Windup], sim.ActivationTicks);
        Assert.All(sim.Runs.Take(2), r => Assert.Equal(TelegraphPhase.Done, r.Phase));
    }

    [Fact]
    public void An_interrupt_during_the_attack_of_zones_that_hit_together_still_cancels_nothing()
    {
        var sim = new EnemySim(1, new EnemyBrainTuning { Attacks = [Sequence(0, 0)], MinAttackCycleTicks = 0 }, new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [new(100, Vector2.Zero)];
        var tick = 0L;
        while (sim.Brain.Phase != BrainPhase.Attack && tick < 200) sim.Step(++tick, players);
        sim.Hit(tick);
        sim.Step(++tick, players);
        Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);
        Assert.False(sim.Last.CancelZones);
    }
}
