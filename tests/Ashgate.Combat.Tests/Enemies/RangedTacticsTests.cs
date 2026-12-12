using System.Numerics;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Tests.Enemies;

public class RangedTacticsTests
{
    private static readonly RangedTuning Distances = new() { KeepDistance = 8f, BackOffDistance = 5f, ApproachDistance = 11f };

    private static EnemyAttack Bolt(int windup = 42, int cooldown = 90) => new()
    {
        Id = "bolt",
        WindupTicks = windup,
        ActiveTicks = 1,
        RecoveryTicks = 30,
        Damage = 10,
        Range = 12f,
        CooldownTicks = cooldown,
        Projectile = new ProjectileSpec { Speed = 16f, Range = 16f, Radius = 0.3f },
    };

    private static EnemyBrainTuning Tuning(params EnemyAttack[] attacks) => new() { SlotClass = SlotClass.Ranged, Attacks = attacks };

    private static EnemySim Sim(ulong id, Vector2 at, AttackSlots slots, params EnemyAttack[] attacks) =>
        new(id, Tuning(attacks), slots, at, tactics: new RangedTactics(Distances));

    private static BrainPlayer Player(Vector2 at, bool sight = true) => new(100, at, true, sight);

    [Fact]
    public void It_walks_in_from_afar_and_stops_at_the_keep_distance()
    {
        // No attack, so it never has leave to attack: only the keeping of distance shows.
        var sim = Sim(1, new Vector2(0f, 14f), new AttackSlots());
        BrainPlayer[] players = [Player(Vector2.Zero)];
        var last = sim.Position.Length();
        var tick = 0L;
        while (true)
        {
            sim.Step(++tick, players);
            if (sim.Last.MoveTarget is null) break;
            Assert.True(sim.Position.Length() < last, $"tick {tick}: not closing in");
            last = sim.Position.Length();
            Assert.True(tick < 300, "never stopped");
        }
        var held = sim.Position.Length();
        Assert.InRange(held, Distances.KeepDistance - 0.01f, Distances.KeepDistance + RangedTactics.ArriveTolerance);
        for (var i = 0; i < 120; i++)
        {
            sim.Step(++tick, players);
            Assert.Null(sim.Last.MoveTarget);
        }
        Assert.Equal(held, sim.Position.Length(), 4);
    }

    [Fact]
    public void Between_the_back_off_and_approach_distances_it_stands()
    {
        foreach (var start in new[] { 5.5f, 8f, 10.5f })
        {
            var sim = Sim(1, new Vector2(0f, start), new AttackSlots());
            BrainPlayer[] players = [Player(Vector2.Zero)];
            for (var tick = 1L; tick <= 120; tick++)
            {
                sim.Step(tick, players);
                Assert.Equal(BrainPhase.Chase, sim.Brain.Phase);
                Assert.Null(sim.Last.MoveTarget);
            }
            Assert.Equal(start, sim.Position.Length(), 4);
        }
    }

    [Fact]
    public void It_backs_off_when_the_player_closes_in_then_holds_again()
    {
        var sim = Sim(1, new Vector2(0f, 8f), new AttackSlots());
        var tick = 0L;
        BrainPlayer[] far = [Player(Vector2.Zero)];
        for (var i = 0; i < 10; i++) sim.Step(++tick, far);
        Assert.Null(sim.Last.MoveTarget);

        // The player steps in to 3 m: it backs straight away from them until it is the keep distance away again.
        var near = new Vector2(0f, 5f);
        BrainPlayer[] players = [Player(near)];
        sim.Step(++tick, players);
        Assert.Equal(near + new Vector2(0f, 1f) * Distances.KeepDistance, sim.Last.MoveTarget);
        var last = Vector2.Distance(sim.Position, near);
        for (var i = 0; i < 300 && sim.Last.MoveTarget is not null; i++)
        {
            sim.Step(++tick, players);
            var d = Vector2.Distance(sim.Position, near);
            Assert.True(d >= last, $"tick {tick}: moved closer while backing off");
            last = d;
        }
        Assert.Null(sim.Last.MoveTarget);
        Assert.InRange(Vector2.Distance(sim.Position, near), Distances.KeepDistance - RangedTactics.ArriveTolerance, Distances.KeepDistance + 0.01f);
    }

    [Fact]
    public void Backing_off_it_keeps_going_past_the_back_off_distance_to_the_keep_distance()
    {
        var sim = Sim(1, new Vector2(0f, 4f), new AttackSlots());
        BrainPlayer[] players = [Player(Vector2.Zero)];
        var tick = 0L;
        while (sim.Position.Length() < Distances.BackOffDistance + 0.5f)
        {
            sim.Step(++tick, players);
            Assert.True(tick < 120);
        }
        // Past the back-off distance, still short of the keep distance: still backing off.
        sim.Step(++tick, players);
        Assert.NotNull(sim.Last.MoveTarget);
    }

    [Fact]
    public void Out_of_sight_it_walks_at_the_target_down_to_the_keep_distance_then_circles_them()
    {
        var sim = Sim(1, new Vector2(0f, 12f), new AttackSlots(), Bolt());
        BrainPlayer[] players = [Player(Vector2.Zero, sight: false)];
        var tick = 0L;
        while (sim.Position.Length() > Distances.KeepDistance + RangedTactics.ArriveTolerance)
        {
            sim.Step(++tick, players);
            if (sim.Position.Length() > Distances.KeepDistance + RangedTactics.ArriveTolerance) Assert.Equal(Vector2.Zero, sim.Last.MoveTarget);
            Assert.True(tick < 200, "never got to the keep distance");
        }
        // Inside the keep distance and still blind: it goes round them, neither closer nor farther than the keep distance.
        var startAngle = MathF.Atan2(sim.Position.Y, sim.Position.X);
        for (var i = 0; i < 120; i++)
        {
            sim.Step(++tick, players);
            Assert.NotNull(sim.Last.MoveTarget);
            Assert.Equal(Distances.KeepDistance / MathF.Cos(RangedTactics.BlindCircleStepRadians), sim.Last.MoveTarget!.Value.Length(), 3);
            Assert.InRange(sim.Position.Length(), Distances.KeepDistance - 0.3f, Distances.KeepDistance + RangedTactics.ArriveTolerance + 0.01f);
        }
        var turned = MathF.Abs(MathF.Atan2(sim.Position.Y, sim.Position.X) - startAngle);
        Assert.True(turned > 0.5f, $"only went {turned:0.00} rad round");
        Assert.Equal(0, sim.AttacksStarted);
    }

    [Fact]
    public void A_blind_archer_close_in_moves_out_to_the_keep_distance_while_circling()
    {
        var sim = Sim(1, new Vector2(0f, 2f), new AttackSlots(), Bolt());
        BrainPlayer[] players = [Player(Vector2.Zero, sight: false)];
        for (var tick = 1L; tick <= 200; tick++) sim.Step(tick, players);
        Assert.InRange(sim.Position.Length(), Distances.KeepDistance - 0.3f, Distances.KeepDistance + 0.3f);
    }

    [Fact]
    public void It_fires_only_with_a_clear_line()
    {
        var sim = Sim(1, new Vector2(0f, 9f), new AttackSlots(), Bolt());
        var tick = 0L;
        // Held 9 m away (it would walk in out of sight, so the position is pinned each tick).
        for (var i = 0; i < 300; i++)
        {
            sim.Position = new Vector2(0f, 9f);
            sim.Step(++tick, [Player(Vector2.Zero, sight: false)]);
        }
        Assert.Equal(0, sim.AttacksStarted);
        sim.Step(++tick, [Player(Vector2.Zero)]);
        Assert.Equal(1, sim.AttacksStarted);
        Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
    }

    [Fact]
    public void It_fires_only_with_a_free_ranged_slot()
    {
        var slots = new AttackSlots(rangedSlotsPerPlayer: 1);
        var a = Sim(1, new Vector2(-1f, 9f), slots, Bolt(cooldown: 600));
        var b = Sim(2, new Vector2(1f, 9f), slots, Bolt(cooldown: 600));
        BrainPlayer[] players = [Player(Vector2.Zero)];
        var aDone = -1L;
        var bStart = -1L;
        for (var tick = 1L; tick <= 400 && bStart < 0; tick++)
        {
            a.Step(tick, players);
            b.Step(tick, players);
            if (a.AttacksStarted == 1 && aDone < 0 && a.Brain.Phase == BrainPhase.Chase) aDone = tick;
            if (b.Brain.Phase == BrainPhase.Windup && bStart < 0) bStart = tick;
            if (a.Brain.Phase is BrainPhase.Windup or BrainPhase.Attack or BrainPhase.Recover)
            {
                Assert.NotEqual(BrainPhase.Windup, b.Brain.Phase);
                Assert.True(b.Brain.WaitingForSlot, $"tick {tick}: the second archer isn't waiting");
                Assert.Null(b.Last.MoveTarget);
            }
        }
        Assert.Equal(1, a.AttacksStarted);
        Assert.True(aDone > 0 && bStart == aDone, $"a done {aDone}, b started {bStart}");
        Assert.Equal(1, b.AttacksStarted);
    }

    [Fact]
    public void Two_grunts_and_two_archers_never_have_more_than_three_attacking_one_player()
    {
        // Default slots: melee 2, ranged 1.
        var slots = new AttackSlots();
        var swing = new EnemyAttack
        {
            Id = "swing",
            Zones = [new EnemyAttackZone(ZoneShape.Rectangle(1.4f, 1.6f))],
            WindupTicks = 36,
            ActiveTicks = 4,
            RecoveryTicks = 24,
            Range = 1.6f,
            CooldownTicks = 60,
        };
        EnemySim[] grunts =
        [
            new(1, new EnemyBrainTuning { Attacks = [swing] }, slots, new Vector2(-0.7f, 1f)),
            new(2, new EnemyBrainTuning { Attacks = [swing] }, slots, new Vector2(0.7f, 1f)),
        ];
        EnemySim[] archers = [Sim(3, new Vector2(-1f, 9f), slots, Bolt()), Sim(4, new Vector2(1f, 9f), slots, Bolt())];
        BrainPlayer[] players = [Player(Vector2.Zero)];
        static bool Attacking(EnemySim e) => e.Brain.Phase is BrainPhase.Windup or BrainPhase.Attack;
        var most = 0;
        for (var tick = 1L; tick <= 600; tick++)
        {
            foreach (var e in grunts.Concat(archers))
            {
                // The grunts are held in reach (the sim's walk isn't the point here).
                if (e.Brain.Id <= 2) e.Position = e.Brain.Id == 1 ? new Vector2(-0.7f, 1f) : new Vector2(0.7f, 1f);
                e.Step(tick, players);
            }
            var now = grunts.Count(Attacking) + archers.Count(Attacking);
            Assert.True(archers.Count(Attacking) <= 1, $"tick {tick}: two archers attacking");
            most = Math.Max(most, now);
        }
        Assert.Equal(3, most);
        Assert.All(grunts.Concat(archers), e => Assert.True(e.AttacksStarted >= 1, $"enemy {e.Brain.Id} never attacked"));
    }

    [Fact]
    public void It_fires_close_in_when_it_has_a_slot()
    {
        // A player standing at 3 m doesn't stop it shooting: backing off is for when it can't attack.
        var sim = Sim(1, new Vector2(0f, 3f), new AttackSlots(), Bolt());
        sim.Step(1, [Player(Vector2.Zero)]);
        Assert.Equal(BrainPhase.Windup, sim.Brain.Phase);
    }

    [Fact]
    public void Its_projectile_line_warns_for_the_whole_windup_and_never_hits()
    {
        var sim = Sim(1, new Vector2(0f, 9f), new AttackSlots(), Bolt());
        BrainPlayer[] players = [Player(Vector2.Zero)];
        var tick = 0L;
        sim.Step(++tick, players);
        Assert.NotNull(sim.Last.Started);
        var start = sim.Last.Started!;
        var line = start.Zones.Single().Zone;
        Assert.True(line.WarningOnly);
        Assert.Equal(ZoneShapeKind.Rectangle, line.Shape.Kind);
        Assert.Equal(16f, line.Shape.Length);
        Assert.Equal(0.6f, line.Shape.Width, 4);
        var run = sim.Runs.Single();
        var activeAt = -1L;
        for (var i = 0; i < 200; i++)
        {
            sim.Step(++tick, players);
            if (activeAt < 0 && run.IsActive)
            {
                activeAt = tick;
                Assert.Equal(BrainPhase.Attack, sim.Brain.Phase);
            }
        }
        Assert.Equal(1 + start.Attack.WindupTicks, activeAt);
        Assert.Empty(sim.ActivationTicks);
    }

    [Fact]
    public void Tuning_is_sanitized()
    {
        var clean = new RangedTuning { KeepDistance = -1f, BackOffDistance = 40f, ApproachDistance = 3f }.Sanitized(out var problems);
        var defaults = new RangedTuning();
        Assert.Equal(defaults.KeepDistance, clean.KeepDistance);
        Assert.Equal(defaults.BackOffDistance, clean.BackOffDistance);
        Assert.Equal(defaults.KeepDistance, clean.ApproachDistance);
        Assert.Equal(3, problems.Count);

        var crossed = new RangedTuning { KeepDistance = 6f, BackOffDistance = 7f, ApproachDistance = 9f }.Sanitized(out var crossedProblems);
        Assert.Equal(6f, crossed.BackOffDistance);
        Assert.Single(crossedProblems);

        Distances.Sanitized(out var none);
        Assert.Empty(none);
    }
}
