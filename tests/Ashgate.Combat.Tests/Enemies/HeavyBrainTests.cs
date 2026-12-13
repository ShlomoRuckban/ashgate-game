using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

/// <summary>
/// The heavy's choices with its two attacks (the numbers of <c>config/enemies/heavy.tres</c>): an orange slam around
/// itself, listed first with the shorter range, and a red cone swing. The brain tries attacks in data order, so the
/// slam is picked whenever the target is inside its range and it is off cooldown, and the swing otherwise.
/// </summary>
public class HeavyBrainTests
{
    private const float SlamRange = 2.2f;
    private const float SwingRange = 2.8f;
    private const int SlamCooldown = 300;
    private const int MaxPoise = 50;

    private static EnemyAttack Slam => new()
    {
        Id = "heavy_slam",
        Zones = [new EnemyAttackZone(ZoneShape.Circle(2.6f), ZoneAnchor.Caster)],
        WindupTicks = 54,
        ActiveTicks = 4,
        RecoveryTicks = 48,
        CooldownTicks = SlamCooldown,
        Damage = 24,
        GuardBreak = true,
        Range = SlamRange,
        Reaction = new HitReaction(8, 1.2f, 12, KnocksDown: true),
    };

    private static EnemyAttack Swing => new()
    {
        Id = "heavy_swing",
        Zones = [new EnemyAttackZone(ZoneShape.Cone(3f, 110f), ZoneAnchor.Caster)],
        WindupTicks = 42,
        ActiveTicks = 4,
        RecoveryTicks = 32,
        CooldownTicks = 90,
        Damage = 18,
        Range = SwingRange,
        Reaction = new HitReaction(8, 0.9f, 10),
    };

    private static EnemyBrainTuning Tuning() => new() { HoldDistance = 5f, Attacks = [Slam, Swing] };

    private static EnemyTuning Body() => new()
    {
        SpawnInTicks = 0,
        MaxHp = 100_000,
        Target = new TargetTuning
        {
            FlinchTicks = 14,
            Poise = new PoiseTuning { MaxPoise = MaxPoise, BrokenTicks = 150 },
            Launch = LaunchRule.WhilePoiseBroken,
        },
    };

    private static EnemySim Heavy(float distance) => new(1, Tuning(), new AttackSlots(), new Vector2(0f, distance), Body());

    private static readonly BrainPlayer[] Players = [new(100, Vector2.Zero)];

    // Steps until `done` holds, failing instead of spinning forever.
    private static void StepUntil(EnemySim sim, ref long tick, Func<bool> done, int limit = 600)
    {
        for (var i = 0; i < limit && !done(); i++) sim.Step(++tick, Players);
        if (!done()) throw new InvalidOperationException($"condition never held; brain in {sim.Brain.Phase}");
    }

    [Fact]
    public void The_data_lists_the_slam_first_with_the_shorter_range()
    {
        var brain = new EnemyBrain(1, Tuning(), new AttackSlots());
        Assert.Empty(brain.Problems);
        Assert.Equal(["heavy_slam", "heavy_swing"], brain.Tuning.Attacks.Select(a => a.Id));
        Assert.True(brain.Tuning.Attacks[0].Range < brain.Tuning.Attacks[1].Range);
        Assert.Equal(WarningColour.Orange, brain.Tuning.Attacks[0].Colour);
        Assert.Equal(WarningColour.Red, brain.Tuning.Attacks[1].Colour);
    }

    [Theory]
    [InlineData(1.0f, "heavy_slam")]
    [InlineData(SlamRange, "heavy_slam")]
    [InlineData(2.3f, "heavy_swing")]
    [InlineData(SwingRange, "heavy_swing")]
    public void It_slams_a_target_inside_the_slam_range_and_swings_at_one_beyond_it(float distance, string expected)
    {
        var sim = Heavy(distance);
        var output = sim.Step(1, Players);
        Assert.Equal(expected, output.Started?.Attack.Id);
    }

    [Fact]
    public void Walking_in_from_afar_it_swings_first_from_the_edge_of_the_swing_range()
    {
        var sim = Heavy(6f);
        var tick = 0L;
        StepUntil(sim, ref tick, () => sim.AttacksStarted > 0);
        var distance = sim.Position.Length();
        Assert.Equal("heavy_swing", sim.Brain.CurrentAttack?.Id);
        Assert.InRange(distance, SlamRange + 0.01f, SwingRange);
    }

    [Fact]
    public void Beyond_the_swing_range_it_starts_nothing_and_walks_in()
    {
        var sim = Heavy(SwingRange + 0.2f);
        var output = sim.Step(1, Players);
        Assert.Null(output.Started);
        Assert.Equal(Vector2.Zero, output.MoveTarget);
    }

    [Fact]
    public void After_a_slam_it_only_swings_until_the_slam_cooldown_is_over_then_slams_again()
    {
        var sim = Heavy(1.5f);
        var tick = 0L;
        var starts = new List<(long Tick, string Id)>();
        var slamActive = new List<long>();
        var lastPhase = sim.Brain.Phase;
        for (var i = 0; i < 1400; i++)
        {
            var output = sim.Step(++tick, Players);
            if (output.Started is { } s) starts.Add((tick, s.Attack.Id));
            if (sim.Brain.Phase == BrainPhase.Attack && lastPhase != BrainPhase.Attack && sim.Brain.CurrentAttack?.Id == "heavy_slam")
            {
                slamActive.Add(tick);
                Assert.Equal(SlamCooldown, sim.Brain.CooldownLeft(0));
            }
            lastPhase = sim.Brain.Phase;
        }

        var slams = starts.Where(s => s.Id == "heavy_slam").ToList();
        Assert.Equal("heavy_slam", starts[0].Id);
        Assert.True(slams.Count >= 3, $"slams: {string.Join(", ", slams)}");
        for (var k = 1; k < slams.Count; k++)
        {
            var between = starts.Where(s => s.Tick > slams[k - 1].Tick && s.Tick < slams[k].Tick).ToList();
            Assert.NotEmpty(between);
            Assert.All(between, s => Assert.Equal("heavy_swing", s.Id));
            // Not before the cooldown (counted from the slam's first active tick) is over...
            Assert.True(slams[k].Tick - slamActive[k - 1] >= SlamCooldown, $"slam {k} at {slams[k].Tick}, previous active {slamActive[k - 1]}");
            // ...and no later than one swing cycle after it, so the slam comes back as soon as the swing in progress ends.
            var swingCycle = Swing.WindupTicks + Swing.ActiveTicks + Swing.RecoveryTicks + 1;
            Assert.True(slams[k].Tick - slamActive[k - 1] <= SlamCooldown + swingCycle, $"slam {k} at {slams[k].Tick}, previous active {slamActive[k - 1]}");
        }
    }

    [Fact]
    public void With_the_swing_on_cooldown_and_the_slam_ready_it_walks_into_slam_range_and_slams()
    {
        var sim = Heavy(2.5f);
        var tick = 0L;
        Assert.Equal("heavy_swing", sim.Step(++tick, Players).Started?.Attack.Id);
        StepUntil(sim, ref tick, () => sim.Brain.Phase == BrainPhase.Chase);
        Assert.True(sim.Brain.CooldownLeft(1) > 0);
        Assert.Equal(0, sim.Brain.CooldownLeft(0));
        var from = sim.Position.Length();
        StepUntil(sim, ref tick, () => sim.Last.Started is not null);
        Assert.Equal("heavy_slam", sim.Last.Started!.Attack.Id);
        Assert.True(from > SlamRange, $"started the walk at {from}");
        Assert.InRange(sim.Position.Length(), SlamRange - 0.1f, SlamRange);
    }

    [Fact]
    public void A_slam_cancelled_in_its_windup_doesnt_start_its_cooldown()
    {
        var sim = Heavy(1.5f);
        var tick = 0L;
        sim.Step(++tick, Players);
        Assert.Equal("heavy_slam", sim.Brain.CurrentAttack?.Id);
        StepUntil(sim, ref tick, () => sim.Brain.WindupElapsed == 5);
        sim.Hit(tick, damage: 1, poiseDamage: MaxPoise);
        Assert.Equal(PoiseState.Broken, sim.Life.State.Poise.State);
        sim.Step(++tick, Players);
        Assert.True(sim.Last.CancelZones);
        Assert.Equal(0, sim.Brain.CooldownLeft(0));
        StepUntil(sim, ref tick, () => sim.Last.Started is not null);
        Assert.Equal("heavy_slam", sim.Last.Started!.Attack.Id);
        Assert.DoesNotContain(sim.ActivationTicks, t => t < tick);
    }

    [Fact]
    public void Armored_it_keeps_its_windup_through_basic_hits_and_launchers_until_the_hit_that_breaks_its_poise()
    {
        var sim = Heavy(2.5f);
        var tick = 0L;
        sim.Step(++tick, Players);
        Assert.Equal("heavy_swing", sim.Brain.CurrentAttack?.Id);
        StepUntil(sim, ref tick, () => sim.Brain.WindupElapsed == 3);
        Assert.False(sim.Life.State.Unflinchable);

        Assert.Equal(TargetReaction.Absorbed, sim.Hit(tick, damage: 10).Reaction);
        sim.Step(++tick, Players);
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(tick, damage: 14, kind: AttackKind.Launcher).Reaction);
        sim.Step(++tick, Players);
        Assert.Equal(TargetState.Standing, sim.Life.State.State);
        Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
        Assert.False(sim.Last.CancelZones);
        Assert.Equal(PoiseState.Armored, sim.Life.State.Poise.State);
        Assert.Equal(MaxPoise - 24, sim.Life.State.Poise.Current);

        Assert.Equal(TargetReaction.Moved, sim.Hit(tick, damage: 30).Reaction);
        Assert.Equal(TargetState.Flinch, sim.Life.State.State);
        Assert.Equal(PoiseState.Broken, sim.Life.State.Poise.State);
        sim.Step(++tick, Players);
        Assert.True(sim.Last.CancelZones);
        Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);

        Assert.Equal(TargetReaction.Moved, sim.Hit(tick, damage: 14, kind: AttackKind.Launcher).Reaction);
        Assert.Equal(TargetState.Airborne, sim.Life.State.State);
        Assert.Empty(sim.ActivationTicks);
    }

    [Fact]
    public void A_fully_armored_windup_holds_its_poise_at_one_and_reaches_its_active_ticks()
    {
        var sim = Heavy(1.5f);
        var tick = 0L;
        sim.Step(++tick, Players);
        StepUntil(sim, ref tick, () => sim.Brain.WindupElapsed == 5);
        sim.Hit(tick, damage: 1, poiseDamage: MaxPoise);
        StepUntil(sim, ref tick, () => sim.Brain.Phase == BrainPhase.Interrupted);
        StepUntil(sim, ref tick, () => sim.Brain.Phase == BrainPhase.Windup, limit: 400);
        Assert.True(sim.Brain.WindupFullyArmored);
        Assert.Equal("heavy_slam", sim.Brain.CurrentAttack?.Id);

        StepUntil(sim, ref tick, () => sim.Brain.WindupElapsed == 49);
        sim.Hit(tick, damage: 1, poiseDamage: (int)MathF.Ceiling(sim.Life.State.Poise.Current) - 5);
        sim.Step(++tick, Players);
        Assert.Equal(50, sim.Brain.WindupElapsed);
        Assert.InRange(sim.Life.State.Poise.Current, 4f, 6f);
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(tick, damage: 1, poiseDamage: 10).Reaction);
        Assert.Equal(1f, sim.Life.State.Poise.Current);
        Assert.NotEqual(PoiseState.Broken, sim.Life.State.Poise.State);

        var activations = sim.ActivationTicks.Count;
        StepUntil(sim, ref tick, () => sim.Brain.Phase == BrainPhase.Attack, limit: 20);
        Assert.Equal(activations + 1, sim.ActivationTicks.Count);
        Assert.Equal(TargetReaction.Moved, sim.Hit(tick, damage: 1, poiseDamage: 10).Reaction);
        Assert.Equal(PoiseState.Broken, sim.Life.State.Poise.State);
    }

    [Fact]
    public void A_launcher_that_breaks_its_poise_launches_it_on_that_hit()
    {
        var sim = Heavy(2.5f);
        var tick = 0L;
        sim.Step(++tick, Players);
        StepUntil(sim, ref tick, () => sim.Brain.WindupElapsed == 3);
        Assert.False(sim.Life.State.Unflinchable);
        Assert.Equal(TargetReaction.Moved, sim.Hit(tick, damage: 14, kind: AttackKind.Launcher, poiseDamage: MaxPoise).Reaction);
        Assert.Equal(TargetState.Airborne, sim.Life.State.State);
        Assert.Equal(PoiseState.Broken, sim.Life.State.Poise.State);
    }

    [Fact]
    public void Armored_hits_dont_delay_the_windup()
    {
        var plain = Heavy(2.5f);
        var hit = Heavy(2.5f);
        long plainTick = 0, hitTick = 0;
        StepUntil(plain, ref plainTick, () => plain.ActivationTicks.Count > 0);
        hit.Step(++hitTick, Players);
        for (var i = 0; i < 4; i++)
        {
            hit.Hit(hitTick, damage: 10);
            hit.Step(++hitTick, Players);
        }
        StepUntil(hit, ref hitTick, () => hit.ActivationTicks.Count > 0);
        Assert.Equal(plain.ActivationTicks[0], hit.ActivationTicks[0]);
    }
}
