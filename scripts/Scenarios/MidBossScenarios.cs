using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Feedback;
using Ashgate.Hits;
using Ashgate.Rooms;
using Ashgate.Telegraphs;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;
using BossCore = Ashgate.Combat.Bosses.Boss;

namespace Ashgate.Scenarios;

/// <summary>
/// One attack a boss started: the frame, the attack, the phase it started in, its zones (the first is <see cref="Run"/>),
/// and the frame they went active.
/// </summary>
internal sealed class BossStart(int frame, EnemyAttack attack, int phase, IReadOnlyList<TelegraphZoneNode> zones)
{
    public int Frame { get; } = frame;
    public EnemyAttack Attack { get; } = attack;
    public string Id => Attack.Id;
    public int Phase { get; } = phase;
    public IReadOnlyList<TelegraphZoneNode> Zones { get; } = zones;
    public TelegraphRun? Run { get; } = zones.Count > 0 ? zones[0].Run : null;
    public int ActiveFrame { get; set; } = -1;

    public override string ToString() => $"{Id}(p{Phase})@{Frame}->{ActiveFrame}";
}

/// <summary>
/// A boss in the dungeon (<c>scenes/dungeon/Dungeon.tscn</c>), the mid-boss's room by default: the player is put on the
/// boss room's entry trigger facing into the room, which seals it and spawns the boss at its "Boss" spawn point. Records
/// the boss's attack starts (with each zone's first active frame), its hits on the player and the hits it takes.
/// </summary>
internal sealed class BossBench(string roomPath = BossBench.RoomPath)
{
    public const string RoomPath = "Rooms/MidBoss";
    public const string KindPath = "res://config/enemies/midboss.tres";
    public const string Cleave = "midboss_cleave";
    public const string Thrust = "midboss_thrust";
    public const string Slam = "midboss_slam";
    public const string Ring = "midboss_ring";

    public readonly AttackWatch Keys = new();
    private Action<HitEvent>? _listener;
    private int _seenStarts;

    public Enemy? Boss { get; private set; }
    public int Frame { get; private set; }
    public int SpawnFrame { get; private set; } = -1;
    public int StandFrame { get; private set; } = -1;
    public List<BossStart> Starts { get; } = [];

    /// <summary>The boss's attacks resolved on the player, with the frame each was seen.</summary>
    public List<(int Frame, HitEvent Hit)> PlayerHits { get; } = [];

    /// <summary>Hits resolved on the boss, as the pipeline reported them.</summary>
    public List<(int Frame, HitEvent Hit)> BossHits { get; } = [];

    public static Room Room(ScenarioContext ctx) => ctx.Get<Room>(RoomPath);

    /// <summary>This bench's boss room.</summary>
    public Room RoomNode(ScenarioContext ctx) => ctx.Get<Room>(roomPath);

    public static PlayerController Player(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");

    public static EnemyAI AI(Enemy boss) => boss.GetNode<EnemyAI>("AI");

    public BossCore Core => Boss?.Boss ?? throw new ScenarioFailure("setup: the mid-boss hasn't spawned");

    /// <summary>Puts the player on the room's entry trigger facing into the room, with the camera behind them, and starts listening.</summary>
    public void Start(ScenarioContext ctx, bool godMode)
    {
        var player = Player(ctx);
        player.GodMode = godMode;
        var trigger = RoomNode(ctx).GetNode<Node3D>("EntryTrigger").GlobalPosition;
        player.Teleport(trigger with { Y = 0 }, 0f);
        PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-22));
        var playerId = player.GetInstanceId();
        _listener = hit =>
        {
            if (Boss is null || !GodotObject.IsInstanceValid(Boss)) return;
            var bossId = Boss.GetInstanceId();
            if (hit.AttackerId == bossId && hit.TargetId == playerId) PlayerHits.Add((Frame, hit));
            else if (hit.TargetId == bossId) BossHits.Add((Frame, hit));
        };
        HitPipeline.Instance!.HitResolved += _listener;
    }

    public void Stop()
    {
        if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
        _listener = null;
    }

    /// <summary>Call first on every watched frame: finds the boss, records its attack starts and zones going active, sends due key releases.</summary>
    public void Observe(ScenarioContext ctx)
    {
        Frame = ctx.Frame;
        Keys.Observe(ctx);
        Boss ??= RoomNode(ctx).SpawnedEnemies.Select(t => t.Enemy).FirstOrDefault(e => e.IsBoss);
        if (Boss is null || !GodotObject.IsInstanceValid(Boss)) return;
        if (SpawnFrame < 0) SpawnFrame = Frame;
        if (StandFrame < 0 && !Boss.IsSpawning) StandFrame = Frame;
        var ai = AI(Boss);
        if (ai.AttacksStarted > _seenStarts && ai.LastOutput.Started is { } started)
        {
            _seenStarts = ai.AttacksStarted;
            var zones = ai.Zones.Where(z => z.IsShown && z.Run is { Phase: TelegraphPhase.Lead, LeadElapsed: 1 }).ToList();
            Starts.Add(new BossStart(Frame, started.Attack, Core.PhaseIndex, zones));
        }
        foreach (var s in Starts)
            if (s.ActiveFrame < 0 && s.Run is { IsActive: true }) s.ActiveFrame = Frame;
    }

    public void EveryFrame(ScenarioScript s, int from, int to, Action<ScenarioContext> each, string label = "watch the boss")
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                Observe(ctx);
                each(ctx);
            }, label);
    }

    /// <summary>A scripted hit straight on the boss (not through the pipeline), with its own break value.</summary>
    public void Strike(int damage, int breakDamage) =>
        Boss!.ApplyHit(new HitEvent(0, Boss.GetInstanceId(), "scenario_boss_strike", damage, HitOutcome.Hit, (long)Engine.GetPhysicsFrames(),
            new HitReaction(0, 0f, 1), BreakDamage: breakDamage));

    /// <summary>
    /// Call every frame: once the boss stands, scripted hits take its HP to each next phase's threshold until phase
    /// <paramref name="phase"/> has started (a phase starts only after the one before has started an attack).
    /// </summary>
    public void DriveToPhase(int phase)
    {
        if (Boss is null || StandFrame < 0 || !GodotObject.IsInstanceValid(Boss)) return;
        if (BossDrive.Step(Boss, phase) is { } struck) StrikesToPhase.Add((Frame, struck));
    }

    /// <summary>The scripted hits <see cref="DriveToPhase"/> dealt: frame and damage.</summary>
    public List<(int Frame, int Damage)> StrikesToPhase { get; } = [];

    public string StartsText() => string.Join(" ", Starts);

    public string HitsText(IEnumerable<(int Frame, HitEvent Hit)> hits) => string.Join(", ", hits.Select(h => $"{h.Hit.AttackId}:{h.Hit.Outcome}:{h.Hit.Damage}@{h.Frame}"));
}

/// <summary>
/// The 15-tick reaction bot: every time one of the boss's zones appears, the player starts a dodge 15 ticks later (the
/// key is seen by gameplay on that tick), toward the spot 4 m away (the dodge's distance) that lies farthest outside the
/// boss's shown zones, inside the room and not through the boss's body. The camera turns to that direction first, since
/// movement is camera-relative. Zones that appear together (one attack's) get one dodge. With <paramref name="keepRunning"/>
/// it keeps running that way after the dodge until the zone it answered goes active (dodge, then step out); otherwise it
/// lets go of the key 4 frames after the dodge.
/// </summary>
internal sealed class DodgeBot(BossBench bench, bool keepRunning = false)
{
    public const int ReactionTicks = 15;

    private readonly HashSet<TelegraphRun> _seen = [];
    private readonly List<(int SendFrame, TelegraphRun Run)> _due = [];
    private readonly List<int> _releaseAt = [];
    private TelegraphRun? _runningFor;

    /// <summary>Each dodge sent: frame, the attack it answered, the direction and how far outside every zone it ends (m).</summary>
    public List<(int Frame, string Attack, Vector3 Direction, float Clearance)> Dodges { get; } = [];

    private readonly Dictionary<TelegraphRun, string> _attackOf = [];

    public void Step(ScenarioContext ctx)
    {
        if (_releaseAt.Remove(ctx.Frame)) ctx.SendNextFrame(InputActions.MoveForward, false);
        if (_runningFor is { Phase: not TelegraphPhase.Lead })
        {
            _runningFor = null;
            ctx.SendNextFrame(InputActions.MoveForward, false);
        }
        if (bench.Boss is not { } boss || !GodotObject.IsInstanceValid(boss)) return;
        var ai = BossBench.AI(boss);
        foreach (var zone in ai.Zones)
        {
            if (!zone.IsShown || zone.Run is not { Phase: TelegraphPhase.Lead } run || !_seen.Add(run)) continue;
            // Appeared LeadElapsed - 1 ticks ago; a key sent now is seen InputLatency ticks later.
            var appeared = ctx.Frame - (run.LeadElapsed - 1);
            _due.Add((appeared + ReactionTicks - AttackWatch.InputLatency, run));
            _attackOf[run] = bench.Starts.LastOrDefault(st => st.Run == run)?.Id ?? zone.AttackId ?? "?";
        }
        foreach (var (send, run) in _due.Where(d => d.SendFrame == ctx.Frame).Take(1).ToList())
        {
            var shown = ai.Zones.Where(z => z.IsShown && z.Run is not null).Select(z => z.Run!.Zone).ToList();
            var (direction, clearance) = Choose(ctx, bench.RoomNode(ctx), boss, shown);
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Atan2(-direction.X, -direction.Z), Mathf.DegToRad(-22));
            ctx.SendNextFrame(InputActions.MoveForward, true);
            bench.Keys.Tap(ctx, InputActions.Dodge);
            if (keepRunning) _runningFor = run;
            else _releaseAt.Add(ctx.Frame + 4);
            Dodges.Add((ctx.Frame, _attackOf[run], direction, clearance));
        }
        _due.RemoveAll(d => d.SendFrame <= ctx.Frame);
    }

    private static (Vector3 Direction, float Clearance) Choose(ScenarioContext ctx, Room bossRoom, Enemy boss, List<PlacedZone> zones)
    {
        var player = BossBench.Player(ctx);
        var from = player.GlobalPosition;
        var distance = player.DodgeFrames?.Distance ?? 4f;
        var room = bossRoom.GlobalPosition;
        const float half = 14f - 1.2f;
        var bossRadius = (boss.Kind as BossKindData)?.BodyRadius ?? 0.75f;
        var best = (Direction: Vector3.Back, Clearance: float.NegativeInfinity);
        for (var i = 0; i < 32; i++)
        {
            var a = i * Mathf.Tau / 32f;
            var dir = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
            var end = from + dir * distance;
            if (Mathf.Abs(end.X - room.X) > half || Mathf.Abs(end.Z - room.Z) > half) continue;
            if (SegmentDistance(from, end, boss.GlobalPosition) < bossRadius + PlayerController.DefaultHurtboxRadius + 0.05f) continue;
            var clearance = zones.Count == 0 ? float.PositiveInfinity
                : zones.Min(z => z.SignedDistance(new System.Numerics.Vector2(end.X, end.Z), PlayerController.DefaultHurtboxRadius));
            if (clearance > best.Clearance) best = (dir, clearance);
        }
        return best;
    }

    private static float SegmentDistance(Vector3 a, Vector3 b, Vector3 p)
    {
        var ab = new Vector2(b.X - a.X, b.Z - a.Z);
        var ap = new Vector2(p.X - a.X, p.Z - a.Z);
        var t = Mathf.Clamp(ap.Dot(ab) / Mathf.Max(ab.LengthSquared(), 1e-6f), 0f, 1f);
        return (ap - ab * t).Length();
    }
}

/// <summary>
/// The shipped mid-boss loads clean in the game: the room ran its avoidability check while loading (once, with the
/// player's numbers), the boss spawned later reused that result (the check didn't run again), reported no problem and
/// kept both phases with the data's patterns. The data's body radius (used by the check) matches the scene's body
/// capsule and hurtbox, so the two can't drift apart.
/// </summary>
public sealed class MidBossDataCheckedScenario : Scenario
{
    private const int Last = 150;
    private readonly BossBench _b = new();
    private BossKindData? _kind;
    private int _checksAtLoad = -1;

    public override string Name => "midboss_data_checked";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(2, ctx =>
        {
            _kind = GD.Load<BossKindData>(BossBench.KindPath);
            _checksAtLoad = _kind.ChecksRun;
            ctx.Log($"checks run while loading {_checksAtLoad}, {_kind.LastCheckMilliseconds:0} ms");
            _b.Start(ctx, godMode: true);
        }, "the room has loaded; player onto the mid-boss room's trigger");
        _b.EveryFrame(s, 3, Last, _ => { });
        s.Check(Last, "the check ran once while the room loaded, and the spawned boss reused it", ctx =>
            {
                ctx.Log($"boss spawned on frame {_b.SpawnFrame}, same kind {ReferenceEquals(_b.Boss?.Kind, _kind)}, checks {_kind!.ChecksRun}");
                return _checksAtLoad == 1 && _b.SpawnFrame > 2 && ReferenceEquals(_b.Boss!.Kind, _kind) && _kind.ChecksRun == 1;
            })
            .Check(Last, "the boss reported no problem and kept both phases with the data's patterns", ctx =>
            {
                var core = _b.Core;
                ctx.Log($"problems: [{string.Join("; ", core.Problems)}], phases {core.Tuning.Phases.Count}");
                var data = _kind!.Phases.Select(p => p.ToPhase()).ToList();
                return core.Problems.Count == 0 && core.Tuning.Phases.Count == 2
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
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The pattern and the phase change, with a god-mode player standing on the trigger. Phase 1 plays cleave, thrust, slam
/// in order and loops. During the second thrust's windup a scripted hit takes HP past the phase 2 threshold: HP stops at
/// the threshold, the thrust still lands its active ticks, and phase 2 starts after its recovery with the slam, then
/// ring and cleave. A pipeline hit while HP is held at the threshold is reported with 0 damage (the HP it took) and
/// leaves the break gauge alone; its damage number shows 0. Every zone shows for exactly its windup, at least its colour's minimum lead.
/// Screenshots: the first cleave's zone and phase 2's ring halfway through their windups.
/// </summary>
public sealed class MidBossPatternPhasesScenario : Scenario
{
    private const int Last = 1500;
    private const int FloorHitDamage = 30;
    private readonly BossBench _b = new();
    private Hitbox? _hitbox;
    private int _struckAt = -1;
    private int _hpAfterStrike = -1;
    private int _thresholdHp = -1;
    private int _floorHitAt = -1;
    private (int Hp, int Gauge, int DamageTaken) _beforeFloorHit;
    private (int Hp, int Gauge, int DamageTaken) _afterFloorHit;
    private bool _floorZeroShown;

    public override string Name => "midboss_pattern_phases";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx =>
        {
            _b.Start(ctx, godMode: true);
            _hitbox = GruntBench.ScriptedHitbox(ctx, "scenario_floor_hit", FloorHitDamage);
        }, "god-mode player onto the mid-boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            // ctx.Screenshot takes its picture on the next frame.
            if (_b.Starts.Count == 1 && ctx.Frame == _b.Starts[0].Frame + _b.Starts[0].Attack.WindupTicks / 2 - 1) ctx.Screenshot("phase1_cleave_zone");
            if (_b.Starts.Count == 7 && _b.Starts[6].Id == BossBench.Ring && ctx.Frame == _b.Starts[6].Frame + _b.Starts[6].Attack.WindupTicks / 2 - 1)
                ctx.Screenshot("phase2_ring_zone");
            if (_struckAt < 0 && _b.Starts.Count == 5 && ctx.Frame == _b.Starts[4].Frame + 5)
            {
                var core = _b.Core;
                _thresholdHp = core.Tuning.Phases[1].ThresholdHp(core.Life.Health.MaxHp);
                _b.Strike(core.Life.Health.Hp - _thresholdHp + 100, 0);
                _struckAt = ctx.Frame;
                _hpAfterStrike = core.Life.Health.Hp;
            }
            if (_struckAt > 0 && ctx.Frame == _struckAt + 2)
            {
                var core = _b.Core;
                _beforeFloorHit = (core.Life.Health.Hp, core.Gauge.Current, _b.Boss!.DamageTaken);
                GruntBench.HitNow(_hitbox!, _b.Boss);
                _floorHitAt = ctx.Frame;
            }
            if (_floorHitAt > 0 && ctx.Frame == _floorHitAt + 1)
            {
                var core = _b.Core;
                _afterFloorHit = (core.Life.Health.Hp, core.Gauge.Current, _b.Boss!.DamageTaken);
                _floorZeroShown = ctx.Tree.GetNodesInGroup(DamageNumber.Group).OfType<DamageNumber>()
                    .Any(n => n.TargetId == _b.Boss.GetInstanceId() && n.Damage == 0);
            }
        });
        s.Check(Last, "phase 1 played cleave, thrust, slam, cleave, thrust in order", ctx =>
            {
                ctx.Log($"starts: {_b.StartsText()}");
                string[] want = [BossBench.Cleave, BossBench.Thrust, BossBench.Slam, BossBench.Cleave, BossBench.Thrust];
                return _b.Starts.Count >= 5 && _b.Starts.Take(5).Select(st => st.Id).SequenceEqual(want) && _b.Starts.Take(5).All(st => st.Phase == 0);
            })
            .Check(Last, "HP stopped at the threshold and phase 2 waited for the thrust in progress to land and recover", ctx =>
            {
                var thrust = _b.Starts[4];
                var next = _b.Starts.Count > 5 ? _b.Starts[5] : null;
                var a = thrust.Attack;
                ctx.Log($"struck on frame {_struckAt}, HP {_hpAfterStrike} (threshold {_thresholdHp}); thrust {thrust}, next {next}, "
                    + $"its windup + active + recovery {a.WindupTicks + a.ActiveTicks + a.RecoveryTicks}");
                return _struckAt > thrust.Frame && _struckAt < thrust.Frame + a.WindupTicks && _hpAfterStrike == _thresholdHp
                    && thrust.ActiveFrame > _struckAt && next is { Id: BossBench.Slam, Phase: 1 }
                    && next.Frame >= thrust.Frame + a.WindupTicks + a.ActiveTicks + a.RecoveryTicks;
            })
            .Check(Last, "phase 2 plays slam, ring, cleave in order", ctx =>
            {
                string[] want = [BossBench.Slam, BossBench.Ring, BossBench.Cleave];
                var phase2 = _b.Starts.Skip(5).Take(3).ToList();
                return phase2.Count == 3 && phase2.Select(st => st.Id).SequenceEqual(want) && phase2.All(st => st.Phase == 1);
            })
            .Check(Last, "a hit while HP is held at the threshold is reported with the 0 HP it took, and leaves the gauge alone", ctx =>
            {
                var floor = _b.BossHits.Where(h => h.Hit.AttackId == "scenario_floor_hit").ToList();
                ctx.Log($"floor hit on frame {_floorHitAt}: before {_beforeFloorHit}, after {_afterFloorHit}, events {_b.HitsText(floor)}");
                return floor.Count == 1 && floor[0].Hit.Outcome == HitOutcome.Hit && floor[0].Hit.Damage == 0
                    && _afterFloorHit.Hp == _beforeFloorHit.Hp && _afterFloorHit.Hp == _thresholdHp
                    && _afterFloorHit.DamageTaken == _beforeFloorHit.DamageTaken && _afterFloorHit.Gauge == _beforeFloorHit.Gauge;
            })
            .Check(Last, "the floor-held hit showed a 0 over the boss, so the player knows to stop", _ => _floorZeroShown)
            .Check(Last, "every zone showed for exactly its windup, at least its colour's minimum lead", ctx =>
            {
                var bad = _b.Starts.Where(st => st.ActiveFrame > 0)
                    .Where(st => st.ActiveFrame - st.Frame != st.Attack.WindupTicks || st.Attack.WindupTicks < TelegraphZone.MinLeadTicks(st.Attack.Colour)).ToList();
                ctx.Log($"{_b.Starts.Count(st => st.ActiveFrame > 0)} zones went active; off: {string.Join(" ", bad)}");
                return _b.Starts.Count(st => st.ActiveFrame > 0) >= 8 && bad.Count == 0;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The break gauge, with a god-mode player. Before the break, basic hits and a launcher land and lower the gauge by their
/// damage but never flinch, stagger or launch it. A heavy hit early in a windup empties the rest: the windup is cancelled
/// (its zone never hits), it staggers for the boss stagger length, starts no attack while broken, and a launcher during
/// the broken time launches it. It lands, gets up, and only once it stands is the gauge full again; its next attack
/// comes after that. Screenshot: the broken tell, 60 frames into the break.
/// </summary>
public sealed class MidBossBreakScenario : Scenario
{
    private const int Last = 1100;
    private const int ChipDamage = 5;
    private const int BreakHitDamage = 200;
    private int _heavyAt = -1;
    private BossStart? _windupAtBreak;
    private string? _timeOverState;
    private readonly BossBench _b = new();
    private Hitbox? _chip;
    private Hitbox? _launcher;
    private Hitbox? _heavy;
    private int _chipFrom = -1;
    private int _gaugeBeforeChips = -1;
    private int _gaugeAfterChips = -1;
    private string? _movedByChips;
    private int _breakFrame = -1;
    private int _staggerFrames;
    private bool _staggerCounting = true;
    private int _launchAt = -1;
    private int _airborneAt = -1;
    private int _standingAgainAt = -1;
    private int _refilledAt = -1;
    private TargetState _stateAtRefill;
    private int _startsAtBreak = -1;
    private int _startsAtRefill = -1;

    public override string Name => "midboss_break";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx =>
        {
            _b.Start(ctx, godMode: true);
            _chip = GruntBench.ScriptedHitbox(ctx, "scenario_chip", ChipDamage);
            _launcher = GruntBench.ScriptedHitbox(ctx, "scenario_launcher", ChipDamage, AttackKind.Launcher);
            _heavy = GruntBench.ScriptedHitbox(ctx, "scenario_heavy", BreakHitDamage);
        }, "god-mode player onto the trigger; scripted hitboxes");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_b.Boss is not { } boss || _b.StandFrame < 0) return;
            var core = _b.Core;
            var state = core.Life.State.State;
            if (_chipFrom < 0)
            {
                _chipFrom = ctx.Frame + 1;
                _gaugeBeforeChips = core.Gauge.Current;
            }
            var t = ctx.Frame - _chipFrom;
            // Ten basic chips, then a launcher, all before the break.
            if (t >= 0 && t < 60 && t % 6 == 0) GruntBench.HitNow(_chip!, boss);
            if (t == 62) GruntBench.HitNow(_launcher!, boss);
            if (t >= 0 && t <= 75 && state is not (TargetState.Standing) && _movedByChips is null) _movedByChips = $"frame {ctx.Frame}: {state}";
            if (t == 75) _gaugeAfterChips = core.Gauge.Current;
            // One heavy hit, early in the first windup after the chips, empties the rest of the gauge.
            if (t > 75 && _heavyAt < 0 && _b.Starts.LastOrDefault() is { } windup && windup.Frame > _chipFrom + 75 && ctx.Frame == windup.Frame + 3)
            {
                GruntBench.HitNow(_heavy!, boss);
                _heavyAt = ctx.Frame;
                _windupAtBreak = windup;
            }
            if (_breakFrame < 0 && core.Gauge.IsBroken)
            {
                _breakFrame = ctx.Frame;
                _startsAtBreak = _b.Starts.Count;
            }
            if (_breakFrame < 0) return;
            if (ctx.Frame == _breakFrame + 60) ctx.Screenshot("broken_tell");
            if (_staggerCounting && state == TargetState.Staggered) _staggerFrames++;
            else if (ctx.Frame > _breakFrame) _staggerCounting = false;
            // Late in the broken time, so it is still in the air or down when that time runs out.
            if (_launchAt < 0 && ctx.Frame == _breakFrame + core.Gauge.BrokenTicks - 12 && core.Gauge.BrokenTimeRunning)
            {
                GruntBench.HitNow(_launcher!, boss);
                _launchAt = ctx.Frame;
            }
            if (_launchAt > 0 && _timeOverState is null && !core.Gauge.BrokenTimeRunning) _timeOverState = $"{state}, broken {core.Gauge.IsBroken}";
            if (_launchAt > 0 && _airborneAt < 0 && state == TargetState.Airborne) _airborneAt = ctx.Frame;
            if (_airborneAt > 0 && _standingAgainAt < 0 && state == TargetState.Standing) _standingAgainAt = ctx.Frame;
            if (_refilledAt < 0 && !core.Gauge.IsBroken)
            {
                _refilledAt = ctx.Frame;
                _stateAtRefill = state;
                _startsAtRefill = _b.Starts.Count;
            }
        });
        s.Check(Last, "basic hits and a launcher before the break lowered the gauge by their damage but never moved it", ctx =>
            {
                ctx.Log($"gauge {_gaugeBeforeChips} -> {_gaugeAfterChips}, moved: {_movedByChips ?? "never"}");
                return _chipFrom > 0 && _movedByChips is null && _gaugeAfterChips == _gaugeBeforeChips - 11 * ChipDamage;
            })
            .Check(Last, "emptying the gauge in a windup broke it: the windup's zone never hit, and it staggered for the boss stagger length", ctx =>
            {
                var stagger = _b.Core.Tuning.StaggerTicks;
                ctx.Log($"heavy hit on frame {_heavyAt} in {_windupAtBreak}, broken on frame {_breakFrame}, staggered {_staggerFrames} frames (boss stagger {stagger}), "
                    + $"windups cancelled {BossBench.AI(_b.Boss!).WindupsCancelled}");
                // A hit placed on frame N resolves on the next tick, seen on frame N + 1.
                return _breakFrame > 0 && _breakFrame == _heavyAt + 1 && _windupAtBreak is { ActiveFrame: -1 }
                    && BossBench.AI(_b.Boss!).WindupsCancelled == 1 && _staggerFrames == stagger;
            })
            .Check(Last, "a launcher during the broken time launched it", ctx =>
            {
                ctx.Log($"launcher on frame {_launchAt}, airborne on frame {_airborneAt}");
                return _launchAt > 0 && _airborneAt > _launchAt && _airborneAt <= _launchAt + 2;
            })
            .Check(Last, "the gauge refilled only once it stood again, and it started no attack while broken", ctx =>
            {
                var next = _b.Starts.Skip(_startsAtRefill).FirstOrDefault();
                ctx.Log($"broken time over: {_timeOverState}; standing again on frame {_standingAgainAt}, refilled on frame {_refilledAt} "
                    + $"({_stateAtRefill}, gauge {_b.Core.Gauge.Current}), starts at break {_startsAtBreak}, at refill {_startsAtRefill}, next start {next}");
                // The broken time ran out while it was off its feet; the gauge waited for it to stand. The gauge steps before
                // the body each tick (from the AI), so it sees the body standing on the next tick.
                return _timeOverState is { } over && !over.StartsWith(nameof(TargetState.Standing)) && over.EndsWith("True")
                    && _refilledAt > _airborneAt && _refilledAt == _standingAgainAt + 1 && _stateAtRefill == TargetState.Standing
                    && _b.Core.Gauge.Current == _b.Core.Gauge.Max && _startsAtRefill == _startsAtBreak && next is not null && next.Frame >= _refilledAt;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// A guard pressed 3 ticks before the boss's first cleave lands is a perfect guard: the boss staggers for its boss stagger
/// length (not an enemy's) and its break gauge drops by the perfect-guard chunk.
/// </summary>
public sealed class MidBossPerfectGuardScenario : Scenario
{
    private const int Last = 540;
    private readonly BossBench _b = new();
    private int _sentAt = -1;
    private int _gaugeBefore = -1;
    private int _staggeredAt = -1;
    private int _staggerFrames;
    private int _gaugeAfter = -1;

    public override string Name => "midboss_perfect_guard";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx => _b.Start(ctx, godMode: false), "player onto the trigger, facing into the room");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_b.Starts.Count == 0) return;
            var first = _b.Starts[0];
            if (_sentAt < 0 && first.Run is { Phase: TelegraphPhase.Lead } run && run.Data.LeadTicks - run.LeadElapsed == 5)
            {
                _sentAt = ctx.Frame;
                _gaugeBefore = _b.Core.Gauge.Current;
                ctx.SendNextFrame(InputActions.Guard, true);
            }
            var state = _b.Core.Life.State.State;
            if (_staggeredAt < 0 && state == TargetState.Staggered)
            {
                _staggeredAt = ctx.Frame;
                _gaugeAfter = _b.Core.Gauge.Current;
            }
            if (_staggeredAt > 0 && state == TargetState.Staggered && _staggerFrames == ctx.Frame - _staggeredAt) _staggerFrames++;
        });
        s.Check(Last, "the first attack was a cleave and was perfect-guarded; the boss staggered right after", ctx =>
            {
                ctx.Log($"first start {_b.Starts.FirstOrDefault()}, guard sent {_sentAt}, hits {_b.HitsText(_b.PlayerHits)}, staggered {_staggeredAt}");
                return _b.Starts.Count > 0 && _b.Starts[0].Id == BossBench.Cleave && _b.PlayerHits.Count >= 1
                    && _b.PlayerHits[0].Hit.Outcome == HitOutcome.PerfectGuard && _staggeredAt > 0 && _staggeredAt <= _b.PlayerHits[0].Frame + 1;
            })
            .Check(Last, "it staggered for the boss stagger length and the gauge dropped by the perfect-guard chunk", ctx =>
            {
                var tuning = _b.Core.Tuning;
                ctx.Log($"staggered {_staggerFrames} frames (boss {tuning.StaggerTicks}, enemy default {new TargetTuning().StaggerTicks}), "
                    + $"gauge {_gaugeBefore} -> {_gaugeAfter} (chunk {tuning.PerfectGuardBreak})");
                return _staggerFrames == tuning.StaggerTicks && tuning.StaggerTicks < new TargetTuning().StaggerTicks
                    && _gaugeAfter == _gaugeBefore - tuning.PerfectGuardBreak;
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The mid-boss room in a run: the player walks past the start trigger, takes a scripted hit, and is put on the mid-boss
/// room's trigger. Its seal refills the player's HP. The boss spawns and the boss bar shows its name, HP and gauge, and
/// follows a hit; when the boss dies the bar hides, the room clears and its exit gate opens. Screenshot: the bar after the hit.
/// </summary>
public sealed class MidBossRoomBarScenario : Scenario
{
    private const int Last = 520;
    private const int StrikeDamage = 30;
    private const int BossStrike = 100;
    private const int BossStrikeBreak = 50;
    private readonly BossBench _b = new();
    private Hitbox? _strike;
    private int _startFrame = -1;
    private int _hpAfterStrike = -1;
    private int _hpAtSeal = -1;
    private int _mpAtSeal = -1;
    private int _sealFrame = -1;
    private bool _barBeforeSpawn;
    private string? _barAtStand;
    private string? _barAfterHit;
    private int _hitAt = -1;
    private int _killAt = -1;
    private bool _shownAfterKill = true;
    private int _clearedFrame = -1;
    private GateState _exitAtEnd;

    public override string Name => "midboss_room_bar";
    public override string ScenePath => DungeonRun.DungeonScene;

    private static BossBar? Bar(Enemy? boss) => boss is not null && GodotObject.IsInstanceValid(boss) ? boss.GetNodeOrNull<BossBar>("BossBar") : null;

    private static string Show(BossBar? bar) => bar is null ? "none" : $"{(bar.IsShown ? "shown" : "hidden")} '{bar.ShownName}' HP {bar.ShownHp} gauge {bar.ShownGauge}";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var run = DungeonBench.Run(ctx);
            var player = BossBench.Player(ctx);
            player.GodMode = true;
            _strike = LifeBench.Strike(ctx, "scenario_midboss_room_strike", StrikeDamage);
            run.RunStarted += _ => _startFrame = ctx.Frame;
            run.EnteredBossRoom += (_, _) =>
            {
                if (_sealFrame >= 0) return;
                _sealFrame = ctx.Frame;
                _hpAtSeal = player.Life.Hp;
                _mpAtSeal = player.SkillProgress?.User.Mp.Current ?? -1;
            };
            BossBench.Room(ctx).FlowEvent += e =>
            {
                if (e.Kind == RoomEventKind.Cleared && _clearedFrame < 0) _clearedFrame = ctx.Frame;
            };
        }, "god mode on, watch the run and the room");
        s.Press(2, InputActions.MoveForward);
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var player = BossBench.Player(ctx);
            if (_startFrame < 0) return;
            if (ctx.Frame == _startFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (ctx.Frame == _startFrame + 5)
            {
                player.GodMode = false;
                LifeBench.HitNow(_strike!, player);
                player.SkillProgress!.User.Mp.Set(10);
            }
            if (ctx.Frame == _startFrame + 6)
            {
                _hpAfterStrike = player.Life.Hp;
                _barBeforeSpawn = ctx.Tree.Root.FindChildren("BossBar", "", true, false).Count > 0;
                _b.Start(ctx, godMode: true);
            }
            var boss = _b.Boss;
            if (boss is null || _b.StandFrame < 0) return;
            if (ctx.Frame == _b.StandFrame + 3) _barAtStand = Show(Bar(boss));
            if (ctx.Frame == _b.StandFrame + 5)
            {
                _b.Strike(BossStrike, BossStrikeBreak);
                _hitAt = ctx.Frame;
            }
            if (ctx.Frame == _hitAt + 3)
            {
                _barAfterHit = Show(Bar(boss));
                ctx.Screenshot("boss_bar");
            }
            if (ctx.Frame == _hitAt + 10)
            {
                _killAt = ctx.Frame;
                boss.Kill((long)Engine.GetPhysicsFrames());
            }
            if (_killAt > 0 && ctx.Frame == _killAt + 2) _shownAfterKill = Bar(boss)?.IsShown ?? false;
            if (ctx.Frame == Last) _exitAtEnd = BossBench.Room(ctx).ExitGate!.State;
        });
        s.Check(Last, "sealing the mid-boss room refilled the player's HP", ctx =>
            {
                var max = BossBench.Player(ctx).Life.MaxHp;
                ctx.Log($"run started {_startFrame}, HP after the hit {_hpAfterStrike}, sealed {_sealFrame} with HP {_hpAtSeal} of {max}");
                return _hpAfterStrike == max - StrikeDamage && _sealFrame > 0 && _hpAtSeal == max;
            })
            .Check(Last, "sealing the mid-boss room refilled the player's MP from 10", ctx =>
            {
                ctx.Log($"MP at the seal {_mpAtSeal}");
                return _sealFrame > 0 && _mpAtSeal == BossBench.Player(ctx).SkillProgress!.User.Mp.Max;
            })
            .Check(Last, "no boss bar before the boss; at its spawn the bar shows its name, full HP and full gauge", ctx =>
            {
                var core = _b.Core;
                ctx.Log($"bar before spawn {_barBeforeSpawn}; at stand: {_barAtStand}");
                var kind = (BossKindData)_b.Boss!.Kind!;
                var want = $"shown '{kind.DisplayName}' HP ({core.Life.Health.MaxHp}, {core.Life.Health.MaxHp}) gauge ({core.Gauge.Max}, {core.Gauge.Max}, False)";
                return !_barBeforeSpawn && _barAtStand == want && kind.DisplayName.Length > 0;
            })
            .Check(Last, "the bar followed a hit's damage and break value", ctx =>
            {
                var core = _b.Core;
                ctx.Log($"after the hit: {_barAfterHit}");
                var max = core.Life.Health.MaxHp;
                return _barAfterHit == $"shown '{((BossKindData)_b.Boss!.Kind!).DisplayName}' HP ({max - BossStrike}, {max}) gauge ({core.Gauge.Max - BossStrikeBreak}, {core.Gauge.Max}, False)";
            })
            .Check(Last, "when the boss died the bar hid, the room cleared and its exit gate opened", ctx =>
            {
                ctx.Log($"killed {_killAt}, bar shown after {_shownAfterKill}, cleared {_clearedFrame}, exit {_exitAtEnd}");
                return _killAt > 0 && !_shownAfterKill && _clearedFrame >= _killAt && _exitAtEnd == GateState.Open;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// A player hugging the boss who is committed to a full light chain still gets out of the cleave: L3 starts on the frame
/// the cleave's zone appears, and a dodge pressed for L3's first dodge-cancel tick takes no cleave hit. A first chain in
/// the recovery after the first cleave measures how long L1-L2-L3 takes on the boss (hit-stop included); the second
/// chain is timed from that to the second cleave, whose start follows from the slam's start and the pattern.
/// </summary>
public sealed class MidBossL3CommitCleaveScenario : Scenario
{
    private const int Last = 700;
    private const float HugGap = 0.2f;
    private readonly BossBench _b = new();
    private bool _placed;
    private int _probeTap = -1;
    private int _chainTaken = -1;
    private int _realTap = -1;
    private int _predictedCleave = -1;
    private int _l3Start = -1;
    private int _dodgeSent = -1;
    private readonly HashSet<int> _chainedFrom = [];

    public override string Name => "midboss_l3_commit_cleave";
    public override string ScenePath => DungeonRun.DungeonScene;

    private List<AttackWatch.Started> Lights(int from) => _b.Keys.Starts.Where(st => st.Frame >= from && st.Step.Button == AttackButton.Left).ToList();

    public override void Build(ScenarioScript s)
    {
        s.At(1, ctx => _b.Start(ctx, godMode: true), "god-mode player onto the mid-boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var player = BossBench.Player(ctx);
            var chain = player.Motor.Chain;
            if (_b.Boss is not { } boss || _b.StandFrame < 0) return;
            var bossRadius = ((BossKindData)boss.Kind!).BodyRadius;
            if (!_placed)
            {
                // Right in front of the boss's body, facing it (yaw 0 faces -z).
                _placed = true;
                player.Teleport(boss.GlobalPosition with { Y = 0 } + new Vector3(0, 0, bossRadius + PlayerController.DefaultHurtboxRadius + HugGap), 0f);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-22));
            }
            // Chain on: each light attack's next click goes in on its first observed chain-window frame.
            if (chain.Step is { Button: AttackButton.Left } step && step.Step < 3 && chain.InChainWindow && _chainedFrom.Add(_b.Keys.Starts.Count))
                _b.Keys.Tap(ctx, InputActions.AttackLeft);
            // The probe chain, in the first cleave's recovery.
            if (_probeTap < 0 && _b.Starts.Count == 1 && _b.Starts[0].ActiveFrame > 0 && ctx.Frame == _b.Starts[0].ActiveFrame + 6)
            {
                _probeTap = ctx.Frame;
                _b.Keys.Tap(ctx, InputActions.AttackLeft);
            }
            if (_probeTap > 0 && _chainTaken < 0 && Lights(_probeTap).FirstOrDefault(st => st.Step.Step == 3) is { Frame: > 0 } probeL3)
                _chainTaken = probeL3.Frame - _probeTap;
            // The second cleave starts the slam's cycle plus its wait after the slam starts.
            if (_predictedCleave < 0 && _b.Starts.Count == 3 && _b.Starts[2].Id == BossBench.Slam)
            {
                var slam = _b.Starts[2];
                var wait = _b.Core.Tuning.Phases[0].Pattern[2].WaitTicks;
                _predictedCleave = slam.Frame + slam.Attack.WindupTicks + slam.Attack.ActiveTicks + slam.Attack.RecoveryTicks + wait;
            }
            if (_realTap < 0 && _chainTaken > 0 && _predictedCleave > 0 && ctx.Frame == _predictedCleave - _chainTaken)
            {
                _realTap = ctx.Frame;
                player.GodMode = false;
                _b.Keys.Tap(ctx, InputActions.AttackLeft);
            }
            if (_realTap > 0 && _l3Start < 0 && Lights(_realTap).FirstOrDefault(st => st.Step.Step == 3) is { Frame: > 0 } l3) _l3Start = l3.Frame;
            // The dodge reaches gameplay InputLatency chain ticks after it is sent: on L3's first dodge-cancel tick.
            if (_l3Start > 0 && _dodgeSent < 0 && chain.Step is { Button: AttackButton.Left, Step: 3 } && chain.Attack is { } l3Data
                && chain.Tick == l3Data.CancelWindow.Start - AttackWatch.InputLatency)
            {
                _dodgeSent = ctx.Frame;
                _b.Keys.Tap(ctx, InputActions.Dodge);
            }
        });
        s.Check(Last, "setup: L3 started on the frame the second cleave's zone appeared, and the dodge went in on L3's first cancel tick", ctx =>
            {
                var cleave = _b.Starts.Count > 3 ? _b.Starts[3] : null;
                var dodge = _b.Keys.Dodges.FirstOrDefault(d => d.Frame > _realTap);
                ctx.Log($"starts: {_b.StartsText()}; chain took {_chainTaken} frames, predicted cleave {_predictedCleave}, real tap {_realTap}, "
                    + $"L3 {_l3Start}, dodge sent {_dodgeSent}, started {dodge}");
                var cancelStart = BossBench.Player(ctx).Motor.Chain.Tuning.Left[2].CancelWindow.Start;
                return cleave is { Id: BossBench.Cleave } && cleave.Frame == _predictedCleave && _l3Start == cleave.Frame
                    && dodge.Attack is { Button: AttackButton.Left, Step: 3 } && dodge.AttackTick == cancelStart - 1;
            })
            .Check(Last, "the cleave went active and landed no hit on the player", ctx =>
            {
                var cleave = _b.Starts[3];
                var hits = _b.PlayerHits.Where(h => h.Frame >= cleave.Frame && h.Hit.AttackId == BossBench.Cleave).ToList();
                ctx.Log($"cleave {cleave}, its hits on the player: {_b.HitsText(hits)}");
                return cleave.ActiveFrame > 0 && hits.All(h => !h.Hit.Outcome.Lands());
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// One boss attack against the 15-tick reaction bot (<see cref="DodgeBot"/>): the bot answers every zone, and the given
/// attack goes active at least twice and lands no hit on the player. Phase 2 attacks get a scripted hit to the phase 2
/// threshold once the boss stands.
/// </summary>
public abstract class MidBossBotScenario : Scenario
{
    private readonly BossBench _b = new();
    private DodgeBot? _bot;
    private bool _toPhase2Done;

    protected abstract string AttackId { get; }
    protected virtual bool NeedsPhase2 => false;
    protected virtual int Last => 1300;

    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        _bot = new DodgeBot(_b);
        s.At(1, ctx => _b.Start(ctx, godMode: false), "player onto the mid-boss room's trigger");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (NeedsPhase2 && !_toPhase2Done && _b.StandFrame > 0)
            {
                _toPhase2Done = true;
                var core = _b.Core;
                _b.Strike(core.Life.Health.Hp - core.Tuning.Phases[1].ThresholdHp(core.Life.Health.MaxHp), 0);
            }
            _bot.Step(ctx);
        }, "the bot answers every zone");
        s.Check(Last, $"{AttackId} went active at least twice and landed no hit on the bot", ctx =>
        {
            var mine = _b.Starts.Where(st => st.Id == AttackId).ToList();
            var landed = _b.PlayerHits.Where(h => h.Hit.Outcome.Lands()).ToList();
            ctx.Log($"starts: {_b.StartsText()}");
            ctx.Log($"dodges: {string.Join(", ", _bot.Dodges.Select(d => $"{d.Attack}@{d.Frame}:{d.Clearance:0.00}m"))}");
            ctx.Log($"boss hits on the player: {_b.HitsText(_b.PlayerHits)}; player HP {BossBench.Player(ctx).Life.Hp}");
            return mine.Count(st => st.ActiveFrame > 0) >= 2 && landed.All(h => h.Hit.AttackId != AttackId)
                && _bot.Dodges.Count(d => d.Attack == AttackId) >= 2;
        })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

public sealed class MidBossBotCleaveScenario : MidBossBotScenario
{
    public override string Name => "midboss_bot_cleave";
    protected override string AttackId => BossBench.Cleave;
}

public sealed class MidBossBotThrustScenario : MidBossBotScenario
{
    public override string Name => "midboss_bot_thrust";
    protected override string AttackId => BossBench.Thrust;
}

public sealed class MidBossBotSlamScenario : MidBossBotScenario
{
    public override string Name => "midboss_bot_slam";
    protected override string AttackId => BossBench.Slam;
}

public sealed class MidBossBotRingScenario : MidBossBotScenario
{
    public override string Name => "midboss_bot_ring";
    protected override string AttackId => BossBench.Ring;
    protected override bool NeedsPhase2 => true;
    protected override int Last => 1700;
}
