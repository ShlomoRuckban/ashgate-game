using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

public class EnemyBrainTests
{
    private const int Windup = 30;
    private const int Active = 4;
    private const int Recovery = 20;
    private const int Tail = 8;

    private static EnemyAttack Swing(string id = "grunt_swing", int cooldown = 0, float range = 1.5f, ZoneAnchor anchor = ZoneAnchor.Caster) => new()
    {
        Id = id,
        Zones = [new EnemyAttackZone(ZoneShape.Rectangle(1.6f, 1.4f) with { Offset = new Vector2(0f, 0.3f) }, anchor)],
        WindupTicks = Windup,
        ActiveTicks = Active,
        RecoveryTicks = Recovery,
        Damage = 10,
        Range = range,
        CooldownTicks = cooldown,
    };

    private static EnemyBrainTuning Tuning(params EnemyAttack[] attacks) => new()
    {
        RetargetTicks = 30,
        UninterruptibleTailTicks = Tail,
        HoldDistance = 4f,
        Attacks = attacks.Length == 0 ? [Swing()] : attacks,
    };

    private static BrainPlayer Player(float x, float z, ulong id = 100, bool living = true, bool sight = true) => new(id, new Vector2(x, z), living, sight);

    // Steps the sim until its brain is in the given phase; returns the world tick it got there on.
    private static long RunUntil(EnemySim sim, ref long tick, IReadOnlyList<BrainPlayer> players, BrainPhase phase, int limit = 1000)
    {
        for (var i = 0; i < limit; i++)
        {
            sim.Step(++tick, players);
            if (sim.Brain.Phase == phase) return tick;
        }
        throw new InvalidOperationException($"never reached {phase}; stuck in {sim.Brain.Phase}");
    }

    // Steps the sim until `done` holds, failing instead of spinning forever.
    private static void StepUntil(EnemySim sim, ref long tick, IReadOnlyList<BrainPlayer> players, Func<bool> done, int limit = 200)
    {
        for (var i = 0; i < limit && !done(); i++) sim.Step(++tick, players);
        if (!done()) throw new InvalidOperationException($"condition never held; brain in {sim.Brain.Phase}");
    }

    [Fact]
    public void It_chases_until_in_range_then_winds_up_attacks_and_recovers()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 8f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        var lastDistance = float.MaxValue;
        while (true)
        {
            sim.Step(++tick, players);
            if (sim.Brain.Phase == BrainPhase.Windup) break;
            Assert.Equal(BrainPhase.Chase, sim.Brain.Phase);
            Assert.Equal(new Vector2(0f, 0f), sim.Last.MoveTarget);
            var distance = sim.Position.Length();
            Assert.True(distance < lastDistance, $"tick {tick}: not closing in ({distance})");
            lastDistance = distance;
            Assert.True(tick < 1000);
        }
        var windupStart = tick;
        Assert.True(Vector2.Distance(sim.Position, players[0].Position) <= 1.5f + 1e-4f);
        Assert.NotNull(sim.Last.Started);
        Assert.Null(sim.Last.MoveTarget);

        var phases = new List<BrainPhase>();
        for (var i = 0; i < Windup - 1 + Active + Recovery; i++)
        {
            sim.Step(++tick, players);
            phases.Add(sim.Brain.Phase);
        }
        Assert.Equal(Windup - 1, phases.Count(p => p == BrainPhase.Windup));
        Assert.Equal(Active, phases.Count(p => p == BrainPhase.Attack));
        Assert.Equal(Recovery, phases.Count(p => p == BrainPhase.Recover));
        Assert.Equal([windupStart + Windup], sim.ActivationTicks);
        sim.Step(++tick, players);
        Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
        Assert.Equal(2, sim.AttacksStarted);
    }

    [Fact]
    public void The_attack_phase_starts_on_the_zones_first_active_tick_even_through_hit_stop()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        var start = RunUntil(sim, ref tick, players, BrainPhase.Windup);
        for (var i = 0; i < 10; i++) sim.Step(++tick, players);
        sim.Life.State.Frozen = true;
        for (var i = 0; i < 6; i++)
        {
            sim.Step(++tick, players);
            Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
        }
        sim.Life.State.Frozen = false;
        var attack = RunUntil(sim, ref tick, players, BrainPhase.Attack);
        Assert.Equal(start + Windup + 6, attack);
        Assert.Equal([attack], sim.ActivationTicks);
    }

    [Fact]
    public void A_flinch_before_the_tail_cancels_the_windup_so_its_zone_ends_and_no_hit_comes()
    {
        var slots = new AttackSlots();
        var sim = new EnemySim(1, Tuning(), slots, new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        StepUntil(sim, ref tick, players, () => sim.Brain.WindupElapsed >= Windup - Tail);
        Assert.False(sim.Life.State.Unflinchable);

        var result = sim.Hit(tick);
        Assert.Equal(TargetReaction.Moved, result.Reaction);
        Assert.Equal(TargetState.Flinch, sim.Life.State.State);
        var output = sim.Step(++tick, players);
        Assert.True(output.CancelZones);
        Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);
        Assert.False(slots.HoldsAny(1));
        Assert.All(sim.Runs, r => Assert.Equal(TelegraphPhase.Done, r.Phase));

        for (var i = 0; i < 60 && sim.Brain.Phase != BrainPhase.Windup; i++)
        {
            sim.Step(++tick, players);
            Assert.NotEqual(BrainPhase.Attack, sim.Brain.Phase);
        }
        Assert.Empty(sim.ActivationTicks);
    }

    [Fact]
    public void A_hit_in_the_tail_deals_damage_but_does_not_cancel_the_attack()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        var start = RunUntil(sim, ref tick, players, BrainPhase.Windup);
        StepUntil(sim, ref tick, players, () => sim.Brain.WindupElapsed >= Windup - Tail + 1);
        Assert.True(sim.Brain.InUninterruptibleTail);
        Assert.True(sim.Life.State.Unflinchable);

        var hp = sim.Life.HpLeft;
        var result = sim.Hit(tick, damage: 25);
        Assert.Equal(hp - 25, sim.Life.HpLeft);
        Assert.Equal(TargetReaction.Absorbed, result.Reaction);
        Assert.Equal(TargetState.Standing, sim.Life.State.State);

        var attack = RunUntil(sim, ref tick, players, BrainPhase.Attack);
        Assert.Equal(start + Windup, attack);
        Assert.Equal([attack], sim.ActivationTicks);
    }

    [Theory]
    [InlineData(8, Windup - 8, true)]
    [InlineData(8, Windup - 7, false)]
    [InlineData(8, Windup, false)]
    [InlineData(0, Windup, true)]
    [InlineData(12, Windup - 12, true)]
    [InlineData(12, Windup - 11, false)]
    [InlineData(60, 1, false)]
    public void The_uninterruptible_tail_is_the_last_data_ticks_of_the_windup(int tail, int hitOnWindupTick, bool cancels)
    {
        var sim = new EnemySim(1, Tuning() with { UninterruptibleTailTicks = tail }, new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        StepUntil(sim, ref tick, players, () => sim.Brain.WindupElapsed >= hitOnWindupTick);
        sim.Hit(tick);
        sim.Step(++tick, players);
        if (cancels) Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);
        else Assert.NotEqual(BrainPhase.Interrupted, sim.Brain.Phase);
    }

    [Fact]
    public void It_targets_the_nearest_living_player_and_rechecks_every_retarget_interval()
    {
        // No attacks, so it never holds a slot (a slot holder never switches).
        var sim = new EnemySim(1, Tuning() with { Attacks = [] }, new AttackSlots(), new Vector2(0f, 0f));
        var near = Player(0f, 6f, 100);
        var far = Player(0f, -9f, 200);
        var tick = 0L;
        sim.Step(++tick, [near, far]);
        Assert.Equal(100UL, sim.Brain.TargetId);
        sim.Position = Vector2.Zero;

        // Closer, but not by the 1 m margin: it stays.
        var slightly = far with { Position = new Vector2(0f, -5.5f) };
        for (var i = 0; i < 60; i++)
        {
            sim.Step(++tick, [near, slightly]);
            Assert.Equal(100UL, sim.Brain.TargetId);
            sim.Position = Vector2.Zero;
        }

        // Checks ran on ticks 1, 31 and 61. The other player comes closer by more than the margin, but the check waits for tick 91.
        Assert.Equal(61, tick);
        var closer = far with { Position = new Vector2(0f, -2f) };
        for (var i = 1; i < 30; i++)
        {
            sim.Step(++tick, [near, closer]);
            Assert.Equal(100UL, sim.Brain.TargetId);
            sim.Position = Vector2.Zero;
        }
        sim.Step(++tick, [near, closer]);
        Assert.Equal(200UL, sim.Brain.TargetId);
    }

    [Fact]
    public void A_player_whose_living_flag_is_false_is_never_targeted()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 0f));
        var outPlayer = Player(0f, 1f, 100, living: false);
        var living = Player(0f, 10f, 200);
        var tick = 0L;
        for (var i = 0; i < 200; i++)
        {
            sim.Step(++tick, [outPlayer, living]);
            Assert.Equal(200UL, sim.Brain.TargetId);
            Assert.True(sim.Last.Started is null || sim.Last.Started.TargetId == 200UL);
        }

        var alone = new EnemySim(2, Tuning(), new AttackSlots(), new Vector2(0f, 0f));
        for (var i = 0; i < 100; i++)
        {
            alone.Step(++tick, [outPlayer]);
            Assert.Null(alone.Brain.TargetId);
            Assert.Equal(BrainPhase.Idle, alone.Brain.Phase);
            Assert.Null(alone.Last.MoveTarget);
            Assert.Null(alone.Last.Started);
        }
    }

    [Fact]
    public void A_target_that_stops_living_is_dropped_at_once()
    {
        var sim = new EnemySim(1, Tuning() with { RetargetTicks = 600, Attacks = [Swing(range: 0.1f)] }, new AttackSlots(), new Vector2(0f, 0f));
        var a = Player(0f, 3f, 100);
        var b = Player(0f, -8f, 200);
        var tick = 0L;
        sim.Step(++tick, [a, b]);
        Assert.Equal(100UL, sim.Brain.TargetId);
        sim.Step(++tick, [a with { Living = false }, b]);
        Assert.Equal(200UL, sim.Brain.TargetId);
    }

    [Fact]
    public void The_facing_and_zones_do_not_change_after_the_windup_starts_whatever_the_target_does()
    {
        var tuning = Tuning(Swing(), Swing("placed", anchor: ZoneAnchor.Target) with { Range = 1.5f });
        var sim = new EnemySim(1, tuning with { Attacks = [tuning.Attacks[0] with { Zones = [.. tuning.Attacks[0].Zones, new EnemyAttackZone(ZoneShape.Circle(1.5f), ZoneAnchor.Target)] }] },
            new AttackSlots(), new Vector2(0f, 1f));
        var player = Player(0.3f, 0f);
        var tick = 0L;
        RunUntil(sim, ref tick, [player], BrainPhase.Windup);
        var start = sim.Brain.CurrentStart!;
        var lockedYaw = start.CasterPose.Yaw;
        Assert.Equal(MoveMath.YawOf(player.Position - new Vector2(0f, 1f)), lockedYaw, 4);
        Assert.Equal(new BodyPose(player.Position, lockedYaw), start.Zones[1].Anchor);
        var placed = sim.Runs.Select(r => r.Zone).ToList();

        // The player circles behind the enemy through the windup and the attack.
        for (var i = 1; i <= Windup + Active; i++)
        {
            var angle = i * 0.2f;
            var moved = player with { Position = new Vector2(MathF.Sin(angle) * 3f, 1f + MathF.Cos(angle) * 3f) };
            sim.Step(++tick, [moved]);
            Assert.Equal(lockedYaw, sim.Last.Facing);
            Assert.Null(sim.Last.MoveTarget);
            Assert.Same(start, sim.Brain.CurrentStart);
            Assert.Equal(placed, sim.Runs.Select(r => r.Zone).ToList());
            Assert.Equal(new Vector2(0f, 1f), sim.Position);
        }
    }

    [Fact]
    public void It_does_not_swing_without_line_of_sight()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 1f));
        var tick = 0L;
        for (var i = 0; i < 100; i++)
        {
            sim.Step(++tick, [Player(0f, 0f, sight: false)]);
            Assert.NotEqual(BrainPhase.Windup, sim.Brain.Phase);
        }
        sim.Step(++tick, [Player(0f, 0f)]);
        Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
    }

    [Fact]
    public void The_cooldown_runs_from_the_first_active_tick()
    {
        // A hold distance inside the reach, so waiting out the cooldown doesn't walk it out of range.
        var sim = new EnemySim(1, Tuning(Swing(cooldown: 50)) with { HoldDistance = 1f }, new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        var first = RunUntil(sim, ref tick, players, BrainPhase.Windup);
        var attack = RunUntil(sim, ref tick, players, BrainPhase.Attack);
        Assert.Equal(50, sim.Brain.CooldownLeft(0));
        var chase = RunUntil(sim, ref tick, players, BrainPhase.Chase);
        Assert.Equal(first + Windup + Active + Recovery, chase);
        Assert.Equal(50 - Active - Recovery, sim.Brain.CooldownLeft(0));
        var second = RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.Equal(attack + 50, second);
    }

    [Fact]
    public void An_interrupt_after_the_first_active_tick_does_not_skip_the_cooldown()
    {
        var sim = new EnemySim(1, Tuning(Swing(cooldown: 120)) with { HoldDistance = 1f }, new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        var attack = RunUntil(sim, ref tick, players, BrainPhase.Attack);
        RunUntil(sim, ref tick, players, BrainPhase.Recover);
        sim.Hit(tick);
        sim.Step(++tick, players);
        Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);
        Assert.Equal(attack + 120 - tick, sim.Brain.CooldownLeft(0));
        var next = RunUntil(sim, ref tick, players, BrainPhase.Windup, limit: 400);
        Assert.True(next >= attack + 120, $"windup again on tick {next}, before the cooldown ends on {attack + 120}");
    }

    [Fact]
    public void Brain_mash_reaches_active()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var reached = false;
        var cancelled = 0;
        for (var tick = 0L; tick < 300 && !reached; tick++)
        {
            if (sim.Life.State.Tick % 14 == 0) sim.Hit(tick);
            if (sim.Step(tick, players).CancelZones) cancelled++;
            reached = sim.Brain.Phase == BrainPhase.Attack;
        }
        Assert.True(reached, "a hit every 14 ticks kept the grunt from ever reaching its active ticks");
        Assert.True(cancelled >= 1, "the mash never cancelled a windup, so the test proves nothing");
        Assert.True(sim.Brain.CurrentStart is not null);
    }

    [Fact]
    public void A_cancelled_windup_makes_only_the_next_windup_fully_uninterruptible()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.False(sim.Brain.WindupFullyArmored);
        sim.Hit(tick);
        sim.Step(++tick, players);
        Assert.Equal(BrainPhase.Interrupted, sim.Brain.Phase);

        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.True(sim.Brain.WindupFullyArmored);
        Assert.True(sim.Last.Uninterruptible);
        var hp = sim.Life.HpLeft;
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(tick).Reaction);
        Assert.Equal(hp - 5, sim.Life.HpLeft);
        RunUntil(sim, ref tick, players, BrainPhase.Attack);

        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.False(sim.Brain.WindupFullyArmored);
        Assert.False(sim.Last.Uninterruptible);
    }

    [Fact]
    public void Hits_in_the_tail_hold_poise_at_one_so_the_attack_lands_and_the_next_hit_after_it_goes_live_breaks_it()
    {
        var heavy = new EnemyTuning { SpawnInTicks = 0, Target = new TargetTuning { Poise = new PoiseTuning { MaxPoise = 50 } } };
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 1f), heavy);
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        StepUntil(sim, ref tick, players, () => sim.Brain.InUninterruptibleTail);
        Assert.True(sim.Life.State.Unflinchable);
        Assert.True(sim.Life.State.HoldsPoise);

        Assert.Equal(TargetReaction.Absorbed, sim.Hit(tick, poiseDamage: 30).Reaction);
        Assert.Equal(TargetReaction.Absorbed, sim.Hit(tick, poiseDamage: 30).Reaction);
        Assert.Equal(TargetState.Standing, sim.Life.State.State);
        Assert.Equal(PoiseState.Armored, sim.Life.State.Poise.State);
        Assert.Equal(1f, sim.Life.State.Poise.Current);

        RunUntil(sim, ref tick, players, BrainPhase.Attack);
        Assert.False(sim.Last.CancelZones);
        Assert.Single(sim.ActivationTicks);
        Assert.False(sim.Life.State.HoldsPoise);
        Assert.Equal(TargetReaction.Moved, sim.Hit(tick, poiseDamage: 1).Reaction);
        Assert.Equal(TargetState.Flinch, sim.Life.State.State);
        Assert.Equal(PoiseState.Broken, sim.Life.State.Poise.State);
    }

    public enum LastTickInterrupt { PoiseBreakWithNoTail, FlinchWithNoTail, Death, GaugeBroken, LaunchWithGaugeOpen }

    [Theory]
    [InlineData(LastTickInterrupt.PoiseBreakWithNoTail)]
    [InlineData(LastTickInterrupt.FlinchWithNoTail)]
    [InlineData(LastTickInterrupt.Death)]
    [InlineData(LastTickInterrupt.GaugeBroken)]
    [InlineData(LastTickInterrupt.LaunchWithGaugeOpen)]
    public void An_interrupt_on_the_last_windup_tick_cancels_the_zone_before_it_hits(LastTickInterrupt kind)
    {
        var body = new EnemyTuning
        {
            SpawnInTicks = 0,
            MaxHp = 10,
            Target = new TargetTuning
            {
                Poise = new PoiseTuning { MaxPoise = kind == LastTickInterrupt.PoiseBreakWithNoTail ? 50 : 0 },
                Launch = kind == LastTickInterrupt.LaunchWithGaugeOpen ? LaunchRule.WhileGaugeBroken : LaunchRule.Always,
            },
        };
        var tail = kind is LastTickInterrupt.FlinchWithNoTail or LastTickInterrupt.PoiseBreakWithNoTail ? 0 : Tail;
        var sim = new EnemySim(1, Tuning() with { UninterruptibleTailTicks = tail }, new AttackSlots(), new Vector2(0f, 1f), body);
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        StepUntil(sim, ref tick, players, () => sim.Brain.WindupElapsed >= Windup);
        Assert.Equal(Windup, sim.Brain.WindupElapsed);
        Assert.Equal(tail > 0, sim.Life.State.Unflinchable);

        switch (kind)
        {
            case LastTickInterrupt.PoiseBreakWithNoTail:
                sim.Hit(tick, damage: 1, poiseDamage: 60);
                Assert.Equal(TargetState.Flinch, sim.Life.State.State);
                break;
            case LastTickInterrupt.FlinchWithNoTail:
                sim.Hit(tick, damage: 1);
                Assert.Equal(TargetState.Flinch, sim.Life.State.State);
                break;
            case LastTickInterrupt.Death:
                Assert.True(sim.Hit(tick, damage: 10).Killed);
                break;
            case LastTickInterrupt.GaugeBroken:
                sim.Life.State.GaugeBroken = true;
                break;
            case LastTickInterrupt.LaunchWithGaugeOpen:
                sim.Life.State.GaugeBroken = true;
                sim.Hit(tick, damage: 1, kind: AttackKind.Launcher);
                Assert.Equal(TargetState.Airborne, sim.Life.State.State);
                break;
        }

        Assert.True(sim.Step(++tick, players).CancelZones);
        Assert.NotEqual(BrainPhase.Attack, sim.Brain.Phase);
        Assert.All(sim.Runs, r => Assert.Equal(TelegraphPhase.Done, r.Phase));
        for (var i = 0; i < 20; i++) sim.Step(++tick, players);
        Assert.Empty(sim.ActivationTicks);
    }

    [Fact]
    public void A_broken_gauge_interrupts_like_broken_poise()
    {
        var slots = new AttackSlots();
        var brain = new EnemyBrain(1, Tuning(), slots);
        var input = new EnemyBrainInput(new BodyPose(new Vector2(0f, 1f), 0f), TargetState.Standing, false, true, [Player(0f, 0f)]);
        brain.Step(input);
        Assert.Equal(BrainPhase.Windup, brain.Phase);
        Assert.True(brain.Step(input with { GaugeBroken = true }).CancelZones);
        Assert.Equal(BrainPhase.Interrupted, brain.Phase);
        Assert.False(slots.HoldsAny(1));

        var body = new TargetStateMachine(new TargetTuning()) { GaugeBroken = true };
        Assert.True(EnemyBrainInput.From(body, default, []).GaugeBroken);
    }

    [Fact]
    public void It_tries_its_attacks_in_order_and_uses_the_first_ready_one_in_range()
    {
        var sim = new EnemySim(1, Tuning(Swing("long_cooldown", cooldown: 400), Swing("short", cooldown: 0)), new AttackSlots(), new Vector2(0f, 1f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.Equal("long_cooldown", sim.Brain.CurrentAttack!.Id);
        RunUntil(sim, ref tick, players, BrainPhase.Recover);
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.Equal("short", sim.Brain.CurrentAttack!.Id);
        Assert.NotNull(sim.Last.Started);
    }

    [Fact]
    public void A_spawning_enemy_does_nothing_and_takes_no_slot()
    {
        var slots = new AttackSlots();
        var sim = new EnemySim(1, Tuning(), slots, new Vector2(0f, 1f), new EnemyTuning { SpawnInTicks = 45 });
        var tick = 0L;
        for (var i = 0; i < 45; i++)
        {
            sim.Step(++tick, [Player(0f, 0f)]);
            Assert.Equal(BrainPhase.Idle, sim.Brain.Phase);
            Assert.Null(sim.Last.MoveTarget);
            Assert.False(slots.HoldsAny(1));
        }
        sim.Step(++tick, [Player(0f, 0f)]);
        Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
    }

    [Fact]
    public void Death_is_final_cancels_the_windup_and_gives_the_slot_back()
    {
        var slots = new AttackSlots();
        var sim = new EnemySim(1, Tuning(), slots, new Vector2(0f, 1f), new EnemyTuning { SpawnInTicks = 0, MaxHp = 10 });
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(sim, ref tick, players, BrainPhase.Windup);
        Assert.True(slots.HoldsAny(1));
        sim.Life.State.Frozen = true;
        Assert.True(sim.Hit(tick, damage: 10).Killed);
        var output = sim.Step(++tick, players);
        Assert.True(output.CancelZones);
        Assert.Equal(BrainPhase.Dead, sim.Brain.Phase);
        Assert.False(slots.HoldsAny(1));
        sim.Life.State.Frozen = false;
        for (var i = 0; i < 100; i++)
        {
            var o = sim.Step(++tick, players);
            Assert.Equal(BrainPhase.Dead, sim.Brain.Phase);
            Assert.False(o.CancelZones);
            Assert.Null(o.MoveTarget);
            Assert.Null(o.Started);
        }
        Assert.Empty(sim.ActivationTicks);
    }

    [Fact]
    public void An_enemy_without_a_slot_keeps_the_hold_distance()
    {
        var slots = new AttackSlots(1);
        slots.Request(99, 100);
        var sim = new EnemySim(1, Tuning(), slots, new Vector2(0f, 10f));
        var tick = 0L;
        for (var i = 0; i < 200; i++) sim.Step(++tick, [Player(0f, 0f)]);
        Assert.Equal(4f, sim.Position.Length(), 3);
        Assert.Equal(BrainPhase.Chase, sim.Brain.Phase);
        Assert.Equal(new[] { 1UL }, slots.Waiting(100));

        sim.Position = new Vector2(0f, 1f);
        sim.Step(++tick, [Player(0f, 0f)]);
        Assert.Equal(new Vector2(0f, 4f), sim.Last.MoveTarget);
    }

    [Fact]
    public void A_slot_held_too_long_without_an_attack_is_given_back_to_the_next_in_line()
    {
        var slots = new AttackSlots(1);
        var blocked = new EnemySim(1, Tuning() with { SlotTimeoutTicks = 50 }, slots, new Vector2(0f, 1f));
        var waiting = new EnemySim(2, Tuning(), slots, new Vector2(1f, 0f));
        var tick = 0L;
        blocked.Step(++tick, [Player(0f, 0f, sight: false)]);
        Assert.True(slots.HoldsAny(1));
        for (var i = 0; i < 50; i++)
        {
            waiting.Step(++tick, [Player(0f, 0f)]);
            waiting.Position = new Vector2(1f, 0f);
            blocked.Step(tick, [Player(0f, 0f, sight: false)]);
        }
        Assert.False(slots.HoldsAny(1));
        Assert.True(slots.HoldsAny(2));
    }

    public enum Interrupt
    {
        Flinch,
        Stagger,
        Launch,
        Knockdown,
        GettingUp,
        Broken,
        Death,
    }

    // The brain alone: the body states each interrupt leaves, fed straight in.
    [Theory]
    [InlineData(Interrupt.Flinch)]
    [InlineData(Interrupt.Stagger)]
    [InlineData(Interrupt.Launch)]
    [InlineData(Interrupt.Knockdown)]
    [InlineData(Interrupt.GettingUp)]
    [InlineData(Interrupt.Broken)]
    [InlineData(Interrupt.Death)]
    public void A_slot_is_given_back_on_each_interrupt_and_the_waiting_enemy_takes_it(Interrupt cause)
    {
        var slots = new AttackSlots();
        var a = new EnemyBrain(1, Tuning(), slots);
        var b = new EnemyBrain(2, Tuning(), slots);
        var c = new EnemyBrain(3, Tuning(), slots);
        BrainPlayer[] players = [Player(0f, 0f, 100)];
        EnemyBrainInput At(float x, float z, TargetState state = TargetState.Standing, bool broken = false, IReadOnlyList<BrainPlayer>? who = null) =>
            new(new BodyPose(new Vector2(x, z), 0f), state, broken, true, who ?? players);

        a.Step(At(0f, 1f));
        b.Step(At(1f, 0f));
        c.Step(At(-1f, 0f));
        Assert.Equal(new[] { 1UL, 2UL }, slots.Holders(100));
        Assert.Equal(new[] { 3UL }, slots.Waiting(100));
        Assert.Equal(BrainPhase.Windup, a.Phase);
        Assert.Equal(BrainPhase.Chase, c.Phase);

        var input = cause switch
        {
            Interrupt.Flinch => At(0f, 1f, TargetState.Flinch),
            Interrupt.Stagger => At(0f, 1f, TargetState.Staggered),
            Interrupt.Launch => At(0f, 1f, TargetState.Airborne),
            Interrupt.Knockdown => At(0f, 1f, TargetState.Downed),
            Interrupt.GettingUp => At(0f, 1f, TargetState.GettingUp),
            Interrupt.Broken => At(0f, 1f, broken: true),
            _ => At(0f, 1f, TargetState.Dead),
        };
        var output = a.Step(input);
        Assert.True(output.CancelZones);
        Assert.DoesNotContain(1UL, slots.Holders(100));
        Assert.Equal(new[] { 2UL, 3UL }, slots.Holders(100));
        c.Step(At(-1f, 0f));
        Assert.Equal(BrainPhase.Windup, c.Phase);
    }

    [Fact]
    public void A_retarget_gives_the_slot_back_and_the_waiting_enemy_takes_it()
    {
        var slots = new AttackSlots(1);
        var a = new EnemyBrain(1, Tuning(), slots);
        var c = new EnemyBrain(3, Tuning(), slots);
        var first = Player(0f, 0f, 100);
        EnemyBrainInput At(Vector2 at, params BrainPlayer[] who) => new(new BodyPose(at, 0f), TargetState.Standing, false, true, who);

        // A holds the slot while still walking in; C waits on the same player.
        a.Step(At(new Vector2(0f, 10f), first));
        c.Step(At(new Vector2(6f, 0f), first));
        Assert.True(slots.Holds(1, 100));
        Assert.Equal(new[] { 3UL }, slots.Waiting(100));

        // A much nearer player doesn't make a slot holder switch.
        var nearer = Player(0f, 9f, 200);
        for (var i = 0; i < 90; i++) a.Step(At(new Vector2(0f, 10f), first, nearer));
        Assert.Equal(100UL, a.TargetId);
        Assert.True(slots.Holds(1, 100));

        // Its target stops living: it switches at once and the slot goes to C.
        a.Step(At(new Vector2(0f, 10f), first with { Living = false }, nearer));
        Assert.Equal(200UL, a.TargetId);
        Assert.Equal(new[] { 3UL }, slots.Holders(100));
        Assert.False(slots.Holds(1, 100));
    }

    [Fact]
    public void A_waiting_enemy_switches_to_a_player_closer_by_the_margin_and_leaves_the_line()
    {
        var slots = new AttackSlots(1);
        slots.Request(99, 100);
        var a = new EnemyBrain(1, Tuning(), slots);
        EnemyBrainInput At(params BrainPlayer[] who) => new(new BodyPose(new Vector2(0f, 10f), 0f), TargetState.Standing, false, true, who);
        a.Step(At(Player(0f, 0f, 100)));
        Assert.True(slots.IsWaiting(1));
        // Not in reach of the free-slot switch (6 m), but closer by more than the margin.
        for (var i = 0; i < 30 && a.TargetId == 100UL; i++) a.Step(At(Player(0f, 0f, 100), Player(0f, 17f, 200)));
        Assert.Equal(200UL, a.TargetId);
        Assert.Empty(slots.Waiting(100));
    }

    [Fact]
    public void Two_players_at_nearly_the_same_distance_swapping_do_not_stop_it_attacking()
    {
        var sim = new EnemySim(1, Tuning(), new AttackSlots(), new Vector2(0f, 0f));
        var a = Player(0f, 3.0f, 100);
        var b = Player(0f, -3.1f, 200);
        var started = false;
        var switches = 0;
        ulong? last = null;
        for (var tick = 1L; tick <= 600 && !started; tick++)
        {
            var swapped = (tick / 30) % 2 == 1;
            BrainPlayer[] players = swapped
                ? [a with { Position = new Vector2(0f, -3.1f) }, b with { Position = new Vector2(0f, 3.0f) }]
                : [a, b];
            sim.Step(tick, players);
            if (last is not null && sim.Brain.TargetId != last) switches++;
            last = sim.Brain.TargetId;
            started = sim.Last.Started is not null;
        }
        Assert.True(started, $"never attacked; switched target {switches} times");
    }

    [Fact]
    public void A_waiting_enemy_takes_a_free_slot_on_another_player_within_reach()
    {
        var slots = new AttackSlots(1);
        slots.Request(99, 100);
        var a = new EnemyBrain(1, Tuning(), slots);
        var p1 = Player(0f, 0f, 100);
        var p2 = Player(4f, 0f, 200);
        EnemyBrainInput At(Vector2 at, params BrainPlayer[] who) => new(new BodyPose(at, 0f), TargetState.Standing, false, true, who);

        a.Step(At(new Vector2(0f, 3f), p1, p2));
        Assert.Equal(200UL, a.TargetId);
        Assert.True(slots.Holds(1, 200));
        Assert.Empty(slots.Waiting(100));

        // Beyond the switch distance, or when that player's slot is taken, it keeps waiting.
        var far = new EnemyBrain(2, Tuning(), slots);
        far.Step(At(new Vector2(0f, 3f), p1, p2 with { Position = new Vector2(20f, 0f) }));
        Assert.Equal(100UL, far.TargetId);
        Assert.True(slots.IsWaiting(2));
        var taken = new EnemyBrain(3, Tuning(), slots);
        taken.Step(At(new Vector2(0f, 3f), p1, p2));
        Assert.Equal(100UL, taken.TargetId);
        Assert.Equal(new[] { 2UL, 3UL }, slots.Waiting(100));
    }

    [Fact]
    public void Reset_ends_the_attack_gives_the_slot_back_and_reports_the_zones()
    {
        var slots = new AttackSlots();
        var brain = new EnemyBrain(1, Tuning(), slots);
        var input = new EnemyBrainInput(new BodyPose(new Vector2(0f, 1f), 0f), TargetState.Standing, false, true, [Player(0f, 0f)]);
        brain.Step(input);
        Assert.Equal(BrainPhase.Windup, brain.Phase);
        Assert.True(brain.Reset());
        Assert.Equal(BrainPhase.Idle, brain.Phase);
        Assert.Null(brain.CurrentStart);
        Assert.False(slots.HoldsAny(1));
        Assert.False(brain.Reset());
        brain.Step(input);
        Assert.Equal(BrainPhase.Windup, brain.Phase);
        Assert.False(brain.WindupFullyArmored);

        brain.Step(input with { State = TargetState.Dead });
        Assert.False(brain.Reset());
        Assert.Equal(BrainPhase.Dead, brain.Phase);
    }

    [Fact]
    public void A_boss_uses_no_slot_and_ranged_enemies_have_their_own()
    {
        var slots = new AttackSlots(1, rangedSlotsPerPlayer: 1);
        slots.Request(98, 100);
        var boss = new EnemyBrain(1, Tuning() with { SlotClass = SlotClass.None }, slots);
        var ranged = new EnemyBrain(2, Tuning() with { SlotClass = SlotClass.Ranged }, slots);
        var input = new EnemyBrainInput(new BodyPose(new Vector2(0f, 1f), 0f), TargetState.Standing, false, true, [Player(0f, 0f)]);
        boss.Step(input);
        ranged.Step(input);
        Assert.Equal(BrainPhase.Windup, boss.Phase);
        Assert.Equal(BrainPhase.Windup, ranged.Phase);
        Assert.False(slots.HoldsAny(1));
        Assert.Equal(new[] { 2UL }, slots.Holders(100, SlotClass.Ranged));
        Assert.Equal(new[] { 98UL }, slots.Holders(100));
    }

    [Fact]
    public void Tactics_choose_the_attack_and_the_walk()
    {
        var brain = new EnemyBrain(1, Tuning(Swing("a"), Swing("b")), new AttackSlots(), new SecondAttackFromAfar());
        var input = new EnemyBrainInput(new BodyPose(new Vector2(0f, 8f), 0f), TargetState.Standing, false, true, [Player(0f, 0f)]);
        var output = brain.Step(input);
        Assert.Equal("b", brain.CurrentAttack!.Id);
        Assert.Equal("b", output.Started!.Attack.Id);

        var walker = new EnemyBrain(2, Tuning() with { Attacks = [] }, new AttackSlots(), new SecondAttackFromAfar());
        Assert.Equal(new Vector2(5f, 5f), walker.Step(input).MoveTarget);
    }

    private sealed class SecondAttackFromAfar : IEnemyTactics
    {
        public int ChooseAttack(in TacticsContext context) => 1;

        public Vector2? MoveTarget(in TacticsContext context) => new Vector2(5f, 5f);
    }

    [Fact]
    public void Tactics_cannot_write_the_brains_cooldowns()
    {
        var tactics = new CooldownWriter();
        var brain = new EnemyBrain(1, Tuning(Swing("a", cooldown: 100)), new AttackSlots(), tactics);
        var input = new EnemyBrainInput(new BodyPose(new Vector2(0f, 8f), 0f), TargetState.Standing, false, true, [Player(0f, 0f)]);
        brain.Step(input);
        Assert.True(tactics.Called);
        Assert.False(tactics.WasArray);
        Assert.Equal(0, brain.CooldownLeft(0));
    }

    private sealed class CooldownWriter : IEnemyTactics
    {
        public bool Called { get; private set; }

        public bool WasArray { get; private set; }

        public int ChooseAttack(in TacticsContext context) => -1;

        public Vector2? MoveTarget(in TacticsContext context)
        {
            Called = true;
            if (context.CooldownLeft is int[] raw)
            {
                WasArray = true;
                raw[0] = 999;
            }
            return null;
        }
    }

    [Fact]
    public void A_target_with_a_non_finite_position_is_dropped_for_a_usable_player()
    {
        var brain = new EnemyBrain(1, Tuning() with { Attacks = [] }, new AttackSlots());
        EnemyBrainInput At(params BrainPlayer[] players) => new(new BodyPose(new Vector2(0f, 0f), 0f), TargetState.Standing, false, true, players);
        brain.Step(At(Player(0f, 5f, 100), Player(0f, -9f, 200)));
        Assert.Equal(100UL, brain.TargetId);

        var output = brain.Step(At(Player(float.NaN, 5f, 100), Player(0f, -9f, 200)));
        Assert.Equal(200UL, brain.TargetId);
        Assert.True(output.MoveTarget is { } m && float.IsFinite(m.X) && float.IsFinite(m.Y), $"move target {output.MoveTarget}");

        var alone = brain.Step(At(Player(float.NaN, 5f, 200)));
        Assert.Null(alone.MoveTarget);
        Assert.Equal(BrainPhase.Idle, brain.Phase);
    }

    [Fact]
    public void Losing_its_only_target_gives_the_slot_back()
    {
        var slots = new AttackSlots(1);
        var a = new EnemyBrain(1, Tuning(), slots);
        var player = Player(0f, 0f, 100);
        EnemyBrainInput At(BrainPlayer p) => new(new BodyPose(new Vector2(0f, 10f), 0f), TargetState.Standing, false, true, [p]);
        a.Step(At(player));
        Assert.True(slots.Holds(1, 100));
        a.Step(At(player with { Living = false }));
        Assert.Equal(BrainPhase.Idle, a.Phase);
        Assert.Null(a.TargetId);
        Assert.Empty(slots.Holders(100));
        Assert.Empty(slots.Waiting(100));
    }

    // The same releases through a real body: a hit's flinch, a launch, broken poise and a killing blow.
    [Theory]
    [InlineData(Interrupt.Flinch)]
    [InlineData(Interrupt.Launch)]
    [InlineData(Interrupt.Broken)]
    [InlineData(Interrupt.Death)]
    public void A_real_hit_gives_the_slot_back(Interrupt cause)
    {
        var slots = new AttackSlots(1);
        var body = cause switch
        {
            Interrupt.Broken => new EnemyTuning { SpawnInTicks = 0, Target = new TargetTuning { FlinchTicks = 0, Poise = new PoiseTuning { MaxPoise = 20 } } },
            Interrupt.Death => new EnemyTuning { SpawnInTicks = 0, MaxHp = 5 },
            _ => new EnemyTuning { SpawnInTicks = 0 },
        };
        var a = new EnemySim(1, Tuning(), slots, new Vector2(0f, 1f), body);
        var c = new EnemySim(3, Tuning(), slots, new Vector2(1f, 0f));
        BrainPlayer[] players = [Player(0f, 0f)];
        var tick = 0L;
        RunUntil(a, ref tick, players, BrainPhase.Windup);
        c.Step(tick, players);
        Assert.Equal(new[] { 3UL }, slots.Waiting(100));

        switch (cause)
        {
            case Interrupt.Launch:
                a.Hit(tick, kind: AttackKind.Launcher);
                Assert.Equal(TargetState.Airborne, a.Life.State.State);
                break;
            case Interrupt.Broken:
                a.Hit(tick, damage: 5, poiseDamage: 20);
                Assert.Equal(TargetState.Standing, a.Life.State.State);
                Assert.Equal(PoiseState.Broken, a.Life.State.Poise.State);
                break;
            default:
                a.Hit(tick);
                break;
        }
        a.Step(++tick, players);
        Assert.Equal(cause == Interrupt.Death ? BrainPhase.Dead : BrainPhase.Interrupted, a.Brain.Phase);
        Assert.Equal(new[] { 3UL }, slots.Holders(100));
        c.Step(tick, players);
        Assert.Equal(BrainPhase.Windup, c.Brain.Phase);
        Assert.Empty(a.ActivationTicks);
    }

    [Fact]
    public void A_third_enemy_waits_until_a_slot_frees()
    {
        var slots = new AttackSlots();
        BrainPlayer[] players = [Player(0f, 0f)];
        var sims = new[]
        {
            new EnemySim(1, Tuning(), slots, new Vector2(0f, 1f)),
            new EnemySim(2, Tuning(), slots, new Vector2(1f, 0f)),
            new EnemySim(3, Tuning(), slots, new Vector2(-1f, 0f)),
        };
        var tick = 0L;
        var thirdStarted = -1L;
        var thirdSlot = -1L;
        for (var i = 0; i < 200 && thirdStarted < 0; i++)
        {
            tick++;
            foreach (var s in sims) s.Step(tick, players);
            if (thirdSlot < 0 && slots.Holds(3, 100)) thirdSlot = tick;
            if (sims[2].Last.Started is not null) thirdStarted = tick;
            else Assert.Equal(BrainPhase.Chase, sims[2].Brain.Phase);
            Assert.True(slots.Holders(100).Count <= 2);
        }
        // The first two start on tick 1 and give their slots back on the tick their recovery ends. The third
        // waited at the hold distance, so it walks back into reach first.
        Assert.Equal(1 + Windup + Active + Recovery, thirdSlot);
        var walkBack = (int)MathF.Ceiling((4f - 1.5f) / EnemySim.WalkPerTick) + 1;
        Assert.InRange(thirdStarted, thirdSlot + 1, thirdSlot + walkBack);
    }

    [Fact]
    public void Four_enemies_on_one_player_each_attack_within_ten_seconds_and_never_more_than_two_at_once()
    {
        var slots = new AttackSlots();
        BrainPlayer[] players = [Player(0f, 0f)];
        var sims = new List<EnemySim>();
        for (var i = 0; i < 4; i++)
        {
            var angle = i * MathF.PI / 2f;
            sims.Add(new EnemySim((ulong)(i + 1), Tuning(Swing(cooldown: 30)), slots, new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * 8f));
        }
        for (var tick = 1L; tick <= 600; tick++)
        {
            foreach (var s in sims) s.Step(tick, players);
            var swinging = sims.Count(s => s.Brain.Phase is BrainPhase.Windup or BrainPhase.Attack);
            Assert.True(swinging <= 2, $"tick {tick}: {swinging} enemies winding up or attacking");
        }
        Assert.All(sims, s => Assert.True(s.AttacksStarted >= 1 && s.ActivationTicks.Count >= 1, $"enemy {s.Brain.Id} never attacked"));
    }

    [Fact]
    public void Leaving_gives_the_slot_back()
    {
        var slots = new AttackSlots(1);
        var a = new EnemyBrain(1, Tuning(), slots);
        a.Step(new EnemyBrainInput(new BodyPose(new Vector2(0f, 1f), 0f), TargetState.Standing, false, true, [Player(0f, 0f)]));
        Assert.True(a.HoldsSlot);
        a.Leave();
        Assert.False(a.HoldsSlot);
    }
}
