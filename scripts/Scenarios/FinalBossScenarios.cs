using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Bosses;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Telegraphs;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Run;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Scripted ways to move a boss through its phases.</summary>
internal static class BossDrive
{
    /// <summary>
    /// While <paramref name="boss"/> is in a phase before <paramref name="phase"/>, a scripted hit (no attacker, no break
    /// value) takes its HP down to the next phase's threshold, once per phase: HP waits there until that phase starts.
    /// Returns the damage dealt, or null when no hit was needed.
    /// </summary>
    public static int? Step(Enemy boss, int phase)
    {
        if (boss.Boss is not { } core || boss.IsSpawning || boss.IsDead) return null;
        var next = core.PhaseIndex + 1;
        if (core.PhaseIndex >= phase || next >= core.Tuning.Phases.Count) return null;
        var damage = core.Life.Health.Hp - core.Tuning.Phases[next].ThresholdHp(core.Life.Health.MaxHp);
        if (damage <= 0) return null;
        boss.ApplyHit(new HitEvent(0, boss.GetInstanceId(), "scenario_phase_strike", damage, HitOutcome.Hit, (long)Engine.GetPhysicsFrames(),
            new HitReaction(0, 0f, 1), BreakDamage: 0));
        return damage;
    }

    /// <summary>The last phase's index.</summary>
    public static int LastPhase(Enemy boss) => boss.Boss is { } core ? core.Tuning.Phases.Count - 1 : 0;

    /// <summary>Puts the player 3 m south of the boss facing it, so the boss attacks without walking over first.</summary>
    public static void Meet(PlayerController player, Enemy boss) =>
        player.Teleport(boss.GlobalPosition with { Y = 0 } + new Vector3(0, 0, 3f), 0f);
}

/// <summary>The final boss's room and attack ids.</summary>
internal static class FinalBoss
{
    public const string RoomPath = "Rooms/FinalBoss";
    public const string KindPath = "res://config/enemies/boss.tres";
    public const string Sweep = "boss_sweep";
    public const string Lance = "boss_lance";
    public const string Quake = "boss_quake";
    public const string Ring = "boss_ring";
    public const string Triad = "boss_triad";
    public const string Eruption = "boss_eruption";

    public static BossBench Bench() => new(RoomPath);
}

/// <summary>
/// The shipped final boss loads clean in the game: the room ran its avoidability check while loading (once, with the
/// player's numbers), the boss spawned later reused it, reported no problem and kept its three phases with the data's
/// patterns. The data's body radius matches the scene's body capsule and hurtbox. Logs both bosses' check times.
/// </summary>
public sealed class BossDataCheckedScenario : Scenario
{
    private const int Last = 150;
    private readonly BossBench _b = FinalBoss.Bench();
    private BossKindData? _kind;
    private int _checksAtLoad = -1;

    public override string Name => "boss_data_checked";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(2, ctx =>
        {
            _kind = GD.Load<BossKindData>(FinalBoss.KindPath);
            var mid = GD.Load<BossKindData>(BossBench.KindPath);
            _checksAtLoad = _kind.ChecksRun;
            ctx.Log($"checks run while loading {_checksAtLoad}: final boss {_kind.LastCheckMilliseconds:0} ms, mid-boss {mid.LastCheckMilliseconds:0} ms");
            _b.Start(ctx, godMode: true);
        }, "the rooms have loaded; player onto the final boss room's trigger");
        _b.EveryFrame(s, 3, Last, _ => { });
        s.Check(Last, "the check ran once while the room loaded, and the spawned boss reused it", ctx =>
            {
                ctx.Log($"boss spawned on frame {_b.SpawnFrame}, same kind {ReferenceEquals(_b.Boss?.Kind, _kind)}, checks {_kind!.ChecksRun}");
                return _checksAtLoad == 1 && _b.SpawnFrame > 2 && ReferenceEquals(_b.Boss!.Kind, _kind) && _kind.ChecksRun == 1;
            })
            .Check(Last, "the boss reported no problem and kept its three phases with the data's patterns", ctx =>
            {
                var core = _b.Core;
                ctx.Log($"problems: [{string.Join("; ", core.Problems)}], phases {core.Tuning.Phases.Count}");
                var data = _kind!.Phases.Select(p => p.ToPhase()).ToList();
                return core.Problems.Count == 0 && core.Tuning.Phases.Count == 3
                    && data.Zip(core.Tuning.Phases).All(t => t.First.Pattern.SequenceEqual(t.Second.Pattern));
            })
            .Check(Last, "the data's body radius matches the scene's body capsule and hurtbox", ctx =>
            {
                var boss = _b.Boss!;
                var body = boss.GetNodeOrNull<CollisionShape3D>("Collision")?.Shape as CapsuleShape3D;
                var hurt = boss.GetNodeOrNull<CollisionShape3D>("Hurtbox/Shape")?.Shape as CylinderShape3D;
                ctx.Log($"data {_kind!.BodyRadius}, capsule {body?.Radius}, hurtbox {hurt?.Radius}");
                return body is not null && hurt is not null
                    && Mathf.IsEqualApprox(body.Radius, _kind.BodyRadius) && Mathf.IsEqualApprox(hurt.Radius, _kind.BodyRadius);
            })
            .Check(Last, $"both boss rooms' walls stand {BossRoom.HalfSize} m from the middle, the size the walls test uses", ctx =>
            {
                var ok = true;
                foreach (var path in new[] { BossBench.RoomPath, FinalBoss.RoomPath })
                {
                    var distances = WallDistances(ctx.Get<Node3D>(path));
                    ctx.Log($"{path}: walls at {string.Join(", ", distances.Select(d => d.ToString("0.000")))} m (east, west, south, north)");
                    ok &= distances.All(d => Mathf.Abs(d - BossRoom.HalfSize) < 0.01f);
                }
                return ok;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }

    private const uint WorldLayer = 1u;
    // Rays run this far off the room's middle line, clear of the doorways in the north and south walls.
    private const float WallProbeOffset = 5f;

    /// <summary>Distance from the room's middle to the first world collider east, west, south and north, 1 m up.</summary>
    private static float[] WallDistances(Node3D room)
    {
        var space = room.GetWorld3D().DirectSpaceState;
        var centre = room.GlobalPosition + Vector3.Up;
        return new[] { Vector3.Right, Vector3.Left, Vector3.Back, Vector3.Forward }.Select(local =>
        {
            var dir = room.GlobalBasis * local;
            var from = centre + room.GlobalBasis * new Vector3(local.Z, 0, local.X) * WallProbeOffset;
            using var query = PhysicsRayQueryParameters3D.Create(from, from + dir * (BossRoom.HalfSize * 2), WorldLayer);
            var hit = space.IntersectRay(query);
            return hit.Count == 0 ? float.PositiveInfinity : (hit["position"].AsVector3() - from).Dot(dir);
        }).ToArray();
    }
}

/// <summary>
/// Phases change at their thresholds and one big hit skips none, with a god-mode player on the trigger. A hit far bigger
/// than the boss's HP during phase 1's first windup stops HP at phase 2's threshold; that attack still goes active, and
/// phase 2 starts with the quake after its recovery. A second such hit during phase 2's first windup stops HP at phase
/// 3's threshold, and phase 3 starts with the eruption after the quake. A third kills it in phase 3. Every zone shows for
/// exactly its windup, at least its colour's minimum lead. Screenshots: the first attack of each phase halfway through its windup.
/// </summary>
public sealed class BossPhasesNoSkipScenario : Scenario
{
    private const int Last = 900;
    private const int BigHit = 100_000;
    private const int StrikeDelay = 5;
    private readonly BossBench _b = FinalBoss.Bench();
    private readonly List<(int Frame, int Phase, int HpAfter)> _strikes = [];
    private readonly List<(int Phase, int Threshold)> _thresholds = [];
    private int _diedFrame = -1;

    public override string Name => "boss_phases_no_skip";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx => _b.Start(ctx, godMode: true), "god-mode player onto the final boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_b.Boss is not { } boss || _b.StandFrame < 0) return;
            var core = _b.Core;
            if (_thresholds.Count == 0)
                for (var p = 1; p < core.Tuning.Phases.Count; p++) _thresholds.Add((p, core.Tuning.Phases[p].ThresholdHp(core.Life.Health.MaxHp)));
            // The first attack of each phase: a screenshot halfway through its windup, and a big hit early in it.
            foreach (var phase in new[] { 0, 1, 2 })
            {
                var first = _b.Starts.FirstOrDefault(st => st.Phase == phase);
                if (first is null) continue;
                if (ctx.Frame == first.Frame + first.Attack.WindupTicks / 2 - 1) ctx.Screenshot($"phase{phase + 1}_{first.Id}");
                if (ctx.Frame == first.Frame + StrikeDelay && _strikes.All(x => x.Phase != phase))
                {
                    _b.Strike(BigHit, 0);
                    _strikes.Add((ctx.Frame, phase, core.Life.Health.Hp));
                }
            }
            if (_diedFrame < 0 && boss.IsDead) _diedFrame = ctx.Frame;
        });
        s.Check(Last, "phases played in order: phase 1's sweep, then phase 2 from its quake, then phase 3 from its eruption", ctx =>
            {
                ctx.Log($"starts: {_b.StartsText()}");
                var firsts = new[] { 0, 1, 2 }.Select(p => _b.Starts.FirstOrDefault(st => st.Phase == p)).ToList();
                var phases = _b.Starts.Select(st => st.Phase).ToList();
                return firsts[0] is { Id: FinalBoss.Sweep } && firsts[1] is { Id: FinalBoss.Quake } && firsts[2] is { Id: FinalBoss.Eruption }
                    && phases.SequenceEqual(phases.Order());
            })
            .Check(Last, "each big hit stopped HP at the next threshold, and the next phase waited for the attack in progress", ctx =>
            {
                ctx.Log($"thresholds {string.Join(", ", _thresholds)}; strikes {string.Join(", ", _strikes)}");
                if (_strikes.Count < 2 || _thresholds.Count != 2) return false;
                for (var p = 0; p < 2; p++)
                {
                    var current = _b.Starts.First(st => st.Phase == p);
                    var next = _b.Starts.First(st => st.Phase == p + 1);
                    var a = current.Attack;
                    ctx.Log($"phase {p + 1}: {current} struck on frame {_strikes[p].Frame} to HP {_strikes[p].HpAfter}; next {next}");
                    if (_strikes[p].HpAfter != _thresholds[p].Threshold || current.ActiveFrame <= _strikes[p].Frame
                        || next.Frame < current.Frame + a.WindupTicks + a.ActiveTicks + a.RecoveryTicks
                        || _b.Starts.IndexOf(next) != _b.Starts.IndexOf(current) + 1) return false;
                }
                return true;
            })
            .Check(Last, "the third big hit, in phase 3, killed it", ctx =>
            {
                ctx.Log($"died on frame {_diedFrame}");
                return _strikes.Count == 3 && _strikes[2].Phase == 2 && _diedFrame >= _strikes[2].Frame && _diedFrame <= _strikes[2].Frame + 1;
            })
            .Check(Last, "every zone showed for exactly its windup, at least its colour's minimum lead", ctx =>
            {
                var bad = _b.Starts.Where(st => st.ActiveFrame > 0)
                    .Where(st => st.ActiveFrame - st.Frame != st.Attack.WindupTicks || st.Attack.WindupTicks < TelegraphZone.MinLeadTicks(st.Attack.Colour)).ToList();
                ctx.Log($"{_b.Starts.Count(st => st.ActiveFrame > 0)} zones went active; off: {string.Join(" ", bad)}");
                return _b.Starts.Count(st => st.ActiveFrame > 0) >= 2 && bad.Count == 0;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Each zone of a multi-zone attack hits only inside its shape. A god-mode player is moved to a new spot before each of
/// the attack's 4 active ticks, a body just inside (0.1 m) or just outside (0.1 m) one zone's edge and clear of the
/// others, and each zone's hit claims on that tick are counted: a zone claims exactly on the ticks the player is just
/// inside it. The triad (phase 2): outside then inside the front circle, then the left one; next time (phase 3) the
/// right one, then the front again. The eruption (phase 3): outside then inside the core, inside the outer ring's inner
/// edge, outside its outer edge. Screenshot: the eruption's zones halfway through the windup.
/// </summary>
public sealed class BossMultiZoneShapesScenario : Scenario
{
    private const int Last = 1500;
    private const float Edge = 0.1f;
    private readonly BossBench _b = FinalBoss.Bench();
    private readonly List<string> _log = [];
    private readonly List<string> _bad = [];
    private readonly Dictionary<BossStart, int> _tested = [];
    private (BossStart Start, int Tick, int[] Before, int Expect)? _pending;

    public override string Name => "boss_multizone_shapes";
    public override string ScenePath => DungeonRun.DungeonScene;

    // (zone, inside?) per active tick: -1 zone = none expected. The triad's first and second appearances, then the eruption.
    private static readonly (int Zone, bool Inside)[][] TriadPlans = [[(0, false), (0, true), (1, false), (1, true)], [(2, false), (2, true), (0, false), (0, true)]];
    private static readonly (int Zone, bool Inside, bool OuterEdge)[] EruptionPlan = [(0, false, false), (0, true, false), (1, true, false), (1, false, true)];

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx => _b.Start(ctx, godMode: true), "god-mode player onto the final boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_b.Boss is not { } boss || _b.StandFrame < 0) return;
            var triads = _b.Starts.Where(st => st.Id == FinalBoss.Triad).ToList();
            // Phase 2 until its first triad has gone active and done, then phase 3.
            _b.DriveToPhase(triads.Count > 0 && triads[0].ActiveFrame > 0 && ctx.Frame > triads[0].ActiveFrame + 4 ? 2 : 1);
            ReadClaims(ctx);
            var latest = _b.Starts.LastOrDefault();
            if (latest is null || latest.Zones.Count < 2 || _tested.ContainsKey(latest)) return;
            if (latest.Id == FinalBoss.Eruption && ctx.Frame == latest.Frame + latest.Attack.WindupTicks / 2 - 1) ctx.Screenshot("eruption_zones");
            // Active ticks: the first is tick Frame + windup, so the player is placed on the frame before each.
            var firstActive = latest.Frame + latest.Attack.WindupTicks;
            var j = ctx.Frame - (firstActive - 1);
            if (j < 0 || j >= latest.Attack.ActiveTicks) return;
            var room = _b.RoomNode(ctx).GlobalPosition;
            var player = BossBench.Player(ctx);
            Vector2 spot;
            int expect;
            if (latest.Id == FinalBoss.Triad)
            {
                var plan = TriadPlans[Math.Min(triads.IndexOf(latest), TriadPlans.Length - 1)][j];
                var zone = latest.Zones[plan.Zone].Run!.Zone;
                var bossAt = new Vector2(boss.GlobalPosition.X, boss.GlobalPosition.Z);
                var outward = (ToGodot(zone.Origin) - bossAt).Normalized();
                spot = EdgeSpot(zone, ToGodot(zone.Origin), outward, plan.Inside);
                expect = plan.Inside ? plan.Zone : -1;
            }
            else
            {
                var plan = EruptionPlan[j];
                var zone = latest.Zones[plan.Zone].Run!.Zone;
                var origin = ToGodot(zone.Origin);
                // Toward the room's middle, so the outer ring's far edge stays inside the room.
                var middle = new Vector2(room.X, room.Z);
                var dir = (middle - origin).LengthSquared() < 1f ? Vector2.Up : (middle - origin).Normalized();
                // The core is left from its centre; the ring's inner edge is reached from the band's middle, its outer edge from its own middle.
                var inner = zone.Shape.InnerRadius;
                var core = latest.Zones[0].Run!.Zone.Shape.Radius;
                var from = plan.Zone == 0 ? origin : origin + dir * (plan.OuterEdge ? (inner + zone.Shape.Radius) / 2f : (core + inner) / 2f);
                spot = EdgeSpot(zone, from, dir, plan.Inside);
                expect = plan.Inside ? plan.Zone : -1;
            }
            var placed = latest.Zones.Select(z => z.Run!.Zone).ToList();
            var distances = placed.Select(z => z.SignedDistance(ToCombat(spot), PlayerController.DefaultHurtboxRadius)).ToList();
            var setupOk = distances.Select((d, k) => k == expect ? d <= -Edge / 2f : d >= Edge / 2f).All(ok => ok)
                && Mathf.Abs(spot.X - room.X) < 13.5f && Mathf.Abs(spot.Y - room.Z) < 13.5f;
            if (!setupOk) ScenarioContext.Fail($"setup: spot {spot} for {latest} tick {j} isn't where it should be (distances {string.Join(", ", distances.Select(d => d.ToString("0.00")))}, expect zone {expect})");
            player.TeleportTo(new Vector3(spot.X, 0f, spot.Y));
            _pending = (latest, j, latest.Zones.Select(z => z.ClaimsSubmitted).ToArray(), expect);
            if (j == latest.Attack.ActiveTicks - 1) _tested[latest] = triads.IndexOf(latest);
        }, "move the player through each multi-zone attack's edges");
        s.Check(Last, "the triad was tested twice (phases 2 and 3) and the eruption once", ctx =>
            {
                ctx.Log($"starts: {_b.StartsText()}; strikes {string.Join(", ", _b.StrikesToPhase)}");
                var triads = _tested.Keys.Count(st => st.Id == FinalBoss.Triad);
                var eruptions = _tested.Keys.Count(st => st.Id == FinalBoss.Eruption);
                return triads >= 2 && eruptions >= 1 && _tested.Keys.Any(st => st.Id == FinalBoss.Triad && st.Phase == 1)
                    && _tested.Keys.Any(st => st.Id == FinalBoss.Triad && st.Phase == 2) && _log.Count >= 12;
            })
            .Check(Last, "on every tested tick only the zone the player was just inside claimed, and none when just outside", ctx =>
            {
                foreach (var line in _log) ctx.Log(line);
                return _bad.Count == 0;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }

    // The claims of the tick the player was placed for, read on the next frame.
    private void ReadClaims(ScenarioContext ctx)
    {
        if (_pending is not { } p) return;
        _pending = null;
        var claimed = p.Start.Zones.Select((z, k) => z.ClaimsSubmitted - p.Before[k]).ToArray();
        var line = $"{p.Start} tick {p.Tick}: expect zone {p.Expect}, claims [{string.Join(", ", claimed)}], active [{string.Join(", ", p.Start.Zones.Select(z => z.Run?.IsActive ?? false))}]";
        _log.Add(line);
        var ok = claimed.Select((c, k) => k == p.Expect ? c == 1 : c == 0).All(x => x);
        if (!ok) _bad.Add(line);
    }

    /// <summary>The spot <see cref="Edge"/> inside or outside the zone's edge where a ray from <paramref name="from"/> along <paramref name="dir"/> first crosses it.</summary>
    private static Vector2 EdgeSpot(PlacedZone zone, Vector2 from, Vector2 dir, bool inside)
    {
        var radius = PlayerController.DefaultHurtboxRadius;
        var startsInside = zone.SignedDistance(ToCombat(from), radius) <= 0f;
        var t = 0f;
        while (t < 30f && zone.SignedDistance(ToCombat(from + dir * t), radius) <= 0f == startsInside) t += 0.005f;
        // Past the crossing the ray is on the other side; step back or on so the body is Edge inside or outside.
        var insideAfter = !startsInside;
        return from + dir * (t + (inside == insideAfter ? Edge : -Edge));
    }

    private static Vector2 ToGodot(System.Numerics.Vector2 v) => new(v.X, v.Y);

    private static System.Numerics.Vector2 ToCombat(Vector2 v) => new(v.X, v.Y);
}

/// <summary>
/// The knockdown attack floors a player standing in it: god mode off, the player is put 2.5 m in front of the boss when
/// phase 2's quake starts and stands still. The quake lands (its 30 damage) and the player is knocked down.
/// Screenshot: the player floored by the quake.
/// </summary>
public sealed class BossQuakeKnockdownScenario : Scenario
{
    private const int Last = 900;
    private readonly BossBench _b = FinalBoss.Bench();
    private BossStart? _quake;
    private int _hpBefore = -1;
    private int _hpFloored = -1;
    private int _flooredFrame = -1;

    public override string Name => "boss_quake_knockdown";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx => _b.Start(ctx, godMode: true), "god-mode player onto the final boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_b.Boss is not { } boss || _b.StandFrame < 0) return;
            _b.DriveToPhase(1);
            var player = BossBench.Player(ctx);
            if (_quake is null && _b.Starts.LastOrDefault() is { Id: FinalBoss.Quake } quake)
            {
                _quake = quake;
                // Inside the 5 m circle, facing the boss (its locked facing points at the player it targets).
                var forward = -boss.GlobalTransform.Basis.Z;
                player.Teleport(boss.GlobalPosition with { Y = 0 } + forward * 2.5f, boss.GlobalRotation.Y + Mathf.Pi);
                player.GodMode = false;
                _hpBefore = player.Life.Hp;
            }
            if (_quake is not null && _flooredFrame < 0 && player.Motor.State == MotorState.KnockedDown)
            {
                _flooredFrame = ctx.Frame;
                _hpFloored = player.Life.Hp;
                ctx.Screenshot("quake_knockdown");
            }
        });
        s.Check(Last, "the quake landed on the player standing in it and knocked them down", ctx =>
            {
                var hits = _b.PlayerHits.Where(h => h.Hit.AttackId == FinalBoss.Quake).ToList();
                ctx.Log($"quake {_quake}, hits {_b.HitsText(hits)}, floored on frame {_flooredFrame}, HP {_hpBefore} -> {_hpFloored}");
                return _quake is { ActiveFrame: > 0 } q && hits.Count >= 1 && hits[0].Hit.Outcome == HitOutcome.Hit && hits[0].Hit.Reaction.KnocksDown
                    && hits[0].Frame < q.ActiveFrame + q.Attack.ActiveTicks && _flooredFrame >= q.ActiveFrame && _flooredFrame <= hits[0].Frame + 1
                    && _hpFloored == _hpBefore - q.Attack.Damage;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Killing the final boss ends the run: the player walks past the run's start, is put on the final room's trigger, and
/// the boss is taken to phase 3 by scripted hits held at each threshold. A player hit then kills it: the room clears,
/// "run ended" fires exactly once (on the kill's tick) and the boss bar hides.
/// </summary>
public sealed class BossKillEndsRunScenario : Scenario
{
    private const int Last = 1000;
    private readonly BossBench _b = FinalBoss.Bench();
    private Hitbox? _finisher;
    private int _startFrame = -1;
    private readonly List<(int Frame, long Tick)> _ended = [];
    private int _clearedFrame = -1;
    private int _killFrame = -1;
    private int _hpBeforeKill = -1;
    private int _phaseAtKill = -1;
    private bool _barShownAfter = true;

    public override string Name => "boss_kill_ends_run";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var run = DungeonBench.Run(ctx);
            BossBench.Player(ctx).GodMode = true;
            _finisher = ResultsBench.PlayerStrike(ctx.Scene, "scenario_boss_finisher", 100_000);
            run.RunStarted += _ => _startFrame = ctx.Frame;
            run.RunEnded += tick => _ended.Add((ctx.Frame, tick));
            _b.RoomNode(ctx).FlowEvent += e =>
            {
                if (e.Kind == RoomEventKind.Cleared && _clearedFrame < 0) _clearedFrame = ctx.Frame;
            };
        }, "god mode on, watch the run and the room");
        s.Press(2, InputActions.MoveForward);
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_startFrame < 0) return;
            if (ctx.Frame == _startFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (ctx.Frame == _startFrame + 2) _b.Start(ctx, godMode: true);
            if (_b.Boss is not { } boss || _b.StandFrame < 0) return;
            if (ctx.Frame == _b.StandFrame) BossDrive.Meet(BossBench.Player(ctx), boss);
            _b.DriveToPhase(2);
            if (_killFrame < 0 && _b.Core.PhaseIndex == 2)
            {
                _hpBeforeKill = _b.Core.Life.Health.Hp;
                _phaseAtKill = _b.Core.PhaseIndex;
                ResultsBench.StrikeNow(_finisher!, boss);
                _killFrame = ctx.Frame;
            }
            if (_killFrame > 0 && ctx.Frame == _killFrame + 3) _barShownAfter = boss.GetNodeOrNull<BossBar>("BossBar")?.IsShown ?? false;
        });
        s.Check(Last, "the boss was in phase 3 at its threshold HP when the player's hit killed it", ctx =>
            {
                var threshold = _b.Core.Tuning.Phases[2].ThresholdHp(_b.Core.Life.Health.MaxHp);
                ctx.Log($"starts {_b.StartsText()}; strikes {string.Join(", ", _b.StrikesToPhase)}; killed on frame {_killFrame} in phase {_phaseAtKill + 1} at HP {_hpBeforeKill} (threshold {threshold}); dead {_b.Boss?.IsDead}");
                return _killFrame > 0 && _phaseAtKill == 2 && _hpBeforeKill == threshold && _b.Boss is { IsDead: true };
            })
            .Check(Last, "the room cleared and 'run ended' fired exactly once, on the kill", ctx =>
            {
                // Events raised during a tick carry the frame of the steps before it: the kill's hit is placed on frame K and resolves in that tick.
                ctx.Log($"cleared on frame {_clearedFrame}; run ended {string.Join(", ", _ended)}");
                return _ended.Count == 1 && _clearedFrame == _ended[0].Frame && _ended[0].Frame == _killFrame;
            })
            .Check(Last, "the boss bar hid", _ => !_barShownAfter)
            .At(Last, _ =>
            {
                _b.Stop();
                RunState.Leave();
            }, "stop listening, leave the run")
            .End(Last);
    }
}

/// <summary>
/// One final boss attack against the 15-tick reaction bot (<see cref="DodgeBot"/>, which keeps running after its dodge
/// until the zone goes active): the bot answers every attack, the given attack goes active at least twice, and no boss
/// attack lands a hit on the player (HP stays full). Later phases are reached by scripted hits
/// to each threshold once the boss stands.
/// </summary>
public abstract class BossBotScenario : Scenario
{
    private readonly BossBench _b = FinalBoss.Bench();
    private DodgeBot? _bot;

    protected abstract string AttackId { get; }
    protected virtual int Phase => 0;
    protected virtual int Last => 1300;

    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        _bot = new DodgeBot(_b, keepRunning: true);
        s.At(1, ctx => _b.Start(ctx, godMode: false), "player onto the final boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            _b.DriveToPhase(Phase);
            _bot.Step(ctx);
        }, "the bot answers every zone");
        s.Check(Last, $"{AttackId} went active at least twice and no boss attack landed a hit on the bot", ctx =>
            {
                var mine = _b.Starts.Where(st => st.Id == AttackId).ToList();
                var landed = _b.PlayerHits.Where(h => h.Hit.Outcome.Lands()).ToList();
                var life = BossBench.Player(ctx).Life;
                ctx.Log($"starts: {_b.StartsText()}");
                ctx.Log($"dodges: {string.Join(", ", _bot.Dodges.Select(d => $"{d.Attack}@{d.Frame}:{d.Clearance:0.00}m"))}");
                ctx.Log($"boss hits on the player: {_b.HitsText(_b.PlayerHits)}; player HP {life.Hp} / {life.MaxHp}");
                return mine.Count(st => st.ActiveFrame > 0) >= 2 && landed.Count == 0 && life.Hp == life.MaxHp
                    && _bot.Dodges.Count(d => d.Attack == AttackId) >= 2;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

public sealed class BossBotSweepScenario : BossBotScenario
{
    public override string Name => "boss_bot_sweep";
    protected override string AttackId => FinalBoss.Sweep;
}

public sealed class BossBotLanceScenario : BossBotScenario
{
    public override string Name => "boss_bot_lance";
    protected override string AttackId => FinalBoss.Lance;
}

public sealed class BossBotRingScenario : BossBotScenario
{
    public override string Name => "boss_bot_ring";
    protected override string AttackId => FinalBoss.Ring;
}

public sealed class BossBotQuakeScenario : BossBotScenario
{
    public override string Name => "boss_bot_quake";
    protected override string AttackId => FinalBoss.Quake;
    protected override int Phase => 1;
    protected override int Last => 1600;
}

public sealed class BossBotTriadScenario : BossBotScenario
{
    public override string Name => "boss_bot_triad";
    protected override string AttackId => FinalBoss.Triad;
    protected override int Phase => 1;
    protected override int Last => 1600;
}

public sealed class BossBotEruptionScenario : BossBotScenario
{
    public override string Name => "boss_bot_eruption";
    protected override string AttackId => FinalBoss.Eruption;
    protected override int Phase => 2;
    protected override int Last => 1900;
}
