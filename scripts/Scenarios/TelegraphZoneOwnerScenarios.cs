using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Telegraphs;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// A zone's default floor is the ground under its anchor: a red circle placed on a player standing on the ledge
/// (0.75 m up) is drawn on the ledge's top and hits them; a strip cast by a caster floating 2 m up is drawn on the
/// room's floor and hits a player standing there.
/// </summary>
public sealed class ZoneAnchorOnLedgeScenario : Scenario
{
    private const int LastFrame = 120;
    private static readonly Vector3 OnLedge = new(TestRoomLayout.LedgeEdgeX - 1f, TestRoomLayout.LedgeTop + 0.05f, 0);
    private static readonly Vector3 FloatingCaster = new(0, 2f, 2f);
    private static readonly Vector3 OnFloor = new(0, 0, 5f);

    private readonly ZoneBench _bench = new();

    public override string Name => "zone_anchor_on_ledge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _bench.Start(ctx, new Vector3(TestRoomLayout.LedgeEdgeX + 2f, 0, 0), Mathf.Pi / 2);
            DodgeSetup.Player(ctx).Teleport(OnLedge);
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi / 2, Mathf.DegToRad(-35));
        }, "the player on the ledge, the caster on the floor 3 m east of them")
        .Check(5, "the player stands on the ledge", ctx =>
            DodgeSetup.Player(ctx) is var p && p.IsOnFloor() && Mathf.Abs(p.GlobalPosition.Y - TestRoomLayout.LedgeTop) < 0.05f)
        .At(6, ctx => _bench.FireZone(new TelegraphZone(ZoneShape.Circle(0.8f), WarningColour.Red, TelegraphZone.MinRedLeadTicks, 6),
            ZoneBench.PoseOf(DodgeSetup.Player(ctx))), "a red circle placed on the player")
        .Check(6, "its floor is the ledge's top and it is drawn there", _ => OnFloorAt(TestRoomLayout.LedgeTop))
        .Screenshot(20, "zone_on_ledge")
        .Check(50, "it hit the player on the ledge", ctx =>
        {
            ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => $"{h.Hit.Outcome} at feet {h.FeetY:F2}"))}");
            return _bench.Hits.Count == 1 && _bench.Hits[0].Hit.Outcome == HitOutcome.Hit;
        })
        .At(60, ctx =>
        {
            _bench.Caster!.GlobalTransform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), FloatingCaster);
            DodgeSetup.Place(ctx, OnFloor);
        }, "the caster floating 2 m up, facing the player on the floor 3 m south")
        .At(62, _ => _bench.FireZone(new TelegraphZone(ZoneShape.Rectangle(2f, 5f), WarningColour.Red, TelegraphZone.MinRedLeadTicks, 6)),
            "a red strip from the caster")
        .Check(62, "its floor is the room's floor, under the caster", _ => OnFloorAt(0f))
        .Check(110, "it hit the player on the floor", ctx =>
        {
            ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => $"{h.Hit.Outcome} at feet {h.FeetY:F2}"))}");
            return _bench.Hits.Count == 2 && _bench.Hits[1].Hit.Outcome == HitOutcome.Hit;
        })
        .At(LastFrame, _ => _bench.Stop(), "stop listening")
        .End(LastFrame);

    private bool OnFloorAt(float y)
    {
        var zone = _bench.Zone!;
        return Mathf.Abs(zone.Run!.Zone.FloorY - y) < 0.02f
            && Mathf.Abs(zone.GlobalPosition.Y - (y + TelegraphZoneNode.RedLift)) < 0.02f;
    }
}

/// <summary>
/// A pool up for 120 ticks that re-hits every 30 hits a player standing in it more than once, and no zone hit
/// stops its caster (hit-stop is for swings that connect, not for ground effects).
/// </summary>
public sealed class ZonePoolRehitsScenario : Scenario
{
    private const int LastFrame = 170;
    private static readonly Vector3 PlayerSpot = new(0, 0, 5);

    private readonly ZoneBench _bench = new();

    public override string Name => "zone_pool_rehits";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _bench.Start(ctx, new Vector3(0, 0, 2), Mathf.Pi);
            DodgeSetup.Place(ctx, PlayerSpot);
        }, "a caster north of the player")
        .At(4, ctx => _bench.FireZone(
            new TelegraphZone(ZoneShape.Circle(3f), WarningColour.Red, TelegraphZone.MinRedLeadTicks, 120) { RehitTicks = 30 },
            ZoneBench.PoseOf(DodgeSetup.Player(ctx))), "a wide red pool on the player, up 120 ticks, re-hitting every 30")
        .Check(160, "it hit more than once, and no hit stopped the caster", ctx =>
        {
            ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => $"{h.Hit.Outcome} tick {h.Hit.Tick} stops {h.Hit.StopsAttacker}"))}; "
                + $"activations {_bench.Zone!.ActivationsOpened}");
            return _bench.Hits.Count(h => h.Hit.Outcome.Lands()) > 1 && _bench.Hits.All(h => !h.Hit.StopsAttacker);
        })
        .Check(160, "the pool is gone and its activation closed", _ => !_bench.Zone!.IsShown && _bench.Zone.ActivationId < 0)
        .At(LastFrame, _ => _bench.Stop(), "stop listening")
        .End(LastFrame);
}

/// <summary>
/// The zone's owner API with a stand-in caster: a zone whose caster is interrupted during its lead disappears and
/// never hits; one interrupted on its first active tick still hits; a caster freed during the lead ends its zone.
/// A self-stepping zone ignores steps from outside.
/// </summary>
public sealed class ZoneCasterInterruptedScenario : Scenario
{
    private const int LastFrame = 200;
    private static readonly Vector3 PlayerSpot = new(0, 0, 5);
    private static readonly TelegraphZone OnPlayer = new(ZoneShape.Circle(1.2f), WarningColour.Red, TelegraphZone.MinRedLeadTicks, 6);

    private readonly ZoneBench _bench = new();
    private int _openBaseline = -1;
    private bool _leadCancelled;
    private bool _activeCancelRefused;
    private float _fillBeforeOuterSteps;
    private Node3D? _standIn;
    private int _hitsBeforeFree = -1;

    public override string Name => "zone_caster_interrupted";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _bench.Start(ctx, new Vector3(0, 0, 2), Mathf.Pi);
                DodgeSetup.Place(ctx, PlayerSpot);
            }, "a caster north of the player")
            .At(2, ctx =>
            {
                _openBaseline = HitPipeline.Instance!.OpenActivations;
                _bench.FireZone(OnPlayer, ZoneBench.PoseOf(DodgeSetup.Player(ctx)));
            }, "a red circle on the player")
            .At(10, _ =>
            {
                _fillBeforeOuterSteps = _bench.Zone!.Run!.Fill;
                for (var i = 0; i < 5; i++) _bench.Zone.Step();
            }, "five outside steps on the self-stepping zone")
            .Check(10, "they were ignored", _ => _bench.Zone!.Run!.Fill == _fillBeforeOuterSteps)
            .At(12, _ =>
            {
                if (_bench.Zone!.Run!.Phase != TelegraphPhase.Lead) ScenarioContext.Fail("setup: the zone isn't in its lead");
                _leadCancelled = _bench.Zone.CasterInterrupted();
            }, "the caster is interrupted mid-lead")
            .Check(13, "the zone ended and is gone", _ => _leadCancelled && !_bench.Zone!.IsShown && !ZoneBench.Drawn(_bench.Zone))
            .Check(50, "it never hit or opened an activation", _ =>
                _bench.Hits.Count == 0 && _bench.Zone!.ActivationsOpened == 0 && HitPipeline.Instance!.OpenActivations == _openBaseline)
            .At(60, ctx => _bench.FireZone(OnPlayer, ZoneBench.PoseOf(DodgeSetup.Player(ctx))), "the same zone again");
        for (var f = 61; f <= 100; f++)
            s.At(f, _ =>
            {
                if (_activeCancelRefused || !_bench.Zone!.IsLive) return;
                _activeCancelRefused = !_bench.Zone.CasterInterrupted();
            }, "interrupt the caster on the zone's first live tick");
        s.Check(110, "the active zone ran its ticks out and hit once", ctx =>
            {
                ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => h.Hit.Outcome))}");
                return _activeCancelRefused && _bench.Hits.Count == 1 && _bench.Hits[0].Hit.Outcome == HitOutcome.Hit;
            })
            .At(120, ctx =>
            {
                _standIn = new Node3D { Name = "StandInCaster" };
                ctx.Scene.AddChild(_standIn);
                _standIn.GlobalTransform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), new Vector3(0, 0, 2));
                _hitsBeforeFree = DodgeSetup.Player(ctx).HitsTaken;
                _bench.FireZone(OnPlayer, ZoneBench.PoseOf(DodgeSetup.Player(ctx)), caster: _standIn);
            }, "a stand-in caster casts the zone on the player")
            .At(130, _ =>
            {
                if (_bench.Zone!.Run!.Phase != TelegraphPhase.Lead) ScenarioContext.Fail("setup: the zone isn't in its lead");
                _standIn!.Free();
                _standIn = null;
            }, "the stand-in is freed mid-lead")
            .Check(131, "its zone ended", _ => !_bench.Zone!.IsShown)
            .Check(180, "it never hit", ctx =>
                DodgeSetup.Player(ctx).HitsTaken == _hitsBeforeFree && HitPipeline.Instance!.OpenActivations == _openBaseline)
            .At(LastFrame, _ => _bench.Stop(), "stop listening")
            .End(LastFrame);
    }
}

/// <summary>
/// A players' zone over a spawning enemy and over a dead one gives no hit event (an enemy spawning in is passed
/// over; a dead one's hurtbox is off, so no claim is even made), while the same zone over a standing enemy hits it.
/// </summary>
public sealed class ZoneOverSpawningAndDeadEnemiesScenario : Scenario
{
    private const int LastFrame = 80;
    private static readonly TelegraphZone Over = new(ZoneShape.Circle(0.9f), WarningColour.Red, TelegraphZone.MinRedLeadTicks, 6);

    private readonly List<(Enemy Enemy, TelegraphZoneNode Zone, List<HitEvent> Hits)> _cases = [];
    private Node3D? _caster;

    public override string Name => "zone_over_spawning_and_dead_enemies";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0, 0, -4f));
            _caster = new Node3D { Name = "PlayersCaster" };
            ctx.Scene.AddChild(_caster);
            _caster.GlobalPosition = EnemySetup.Spot + new Vector3(0, 0, -3f);
            Add(ctx, EnemySetup.Spawn(ctx, EnemySetup.Spot + new Vector3(-3f, 0, 0), "Spawning", e => e.SpawnInTicks = 300));
            Add(ctx, EnemySetup.Spawn(ctx, EnemySetup.Spot, "Dead", e => e.SpawnInTicks = 0));
            Add(ctx, EnemySetup.Spawn(ctx, EnemySetup.Spot + new Vector3(3f, 0, 0), "Standing", e => e.SpawnInTicks = 0));
        }, "three enemies in a row: spawning in, about to die, standing")
        .At(3, ctx =>
        {
            if (!_cases[1].Enemy.Kill((long)Engine.GetPhysicsFrames())) ScenarioContext.Fail("setup: the kill didn't take");
            foreach (var (enemy, zone, hits) in _cases)
            {
                hits.Clear();
                var spec = new AttackSpec($"zone_over_{enemy.Name.ToString().ToLowerInvariant()}", 10);
                if (!zone.Start(Over, spec, _caster!, Team.Players, ZoneBench.PoseOf(enemy)))
                    ScenarioContext.Fail($"setup: the zone over {enemy.Name} didn't start");
            }
        }, "the middle one killed, then a players' red circle placed on each")
        .Check(60, "the zones went live and ended", _ => _cases.All(c => !c.Zone.IsShown && c.Zone.ActivationsOpened == 1))
        .Check(60, "no event on the spawning or the dead enemy; the standing one was hit", ctx =>
        {
            foreach (var (enemy, zone, hits) in _cases)
                ctx.Log($"{enemy.Name}: spawning {enemy.IsSpawning}, dead {enemy.IsDead}, claims {zone.ClaimsSubmitted}, events {hits.Count}");
            return _cases[0].Enemy.IsSpawning && _cases[0].Hits.Count == 0
                && _cases[1].Enemy.IsDead && _cases[1].Hits.Count == 0 && _cases[1].Zone.ClaimsSubmitted == 0
                && _cases[2].Hits.Count == 1 && _cases[2].Hits[0].Outcome == HitOutcome.Hit;
        })
        .At(LastFrame, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
        .End(LastFrame);

    private void Add(ScenarioContext ctx, Enemy enemy)
    {
        if (_cases.Count == 0) HitPipeline.Instance!.HitResolved += OnHit;
        _cases.Add((enemy, ZoneBench.NewZone(ctx), []));
    }

    private void OnHit(HitEvent hit)
    {
        foreach (var c in _cases)
            if (hit.TargetId == c.Enemy.GetInstanceId()) c.Hits.Add(hit);
    }
}
