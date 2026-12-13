using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Rooms;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Shared setup for the room scenarios in <c>RoomArena</c>: the grunt room (20 x 20 m inside, doorways at room-local
/// z = +10 (entry) and -10 (exit), corridor stubs beyond them, the entry trigger 3.5 to 5.5 m inside, two pillars)
/// and the player in the entry corridor. Positions are room-local, so a turned room works the same.
/// </summary>
internal sealed class RoomBench
{
    public const string Arena = "res://scenes/scenarios/RoomArena.tscn";

    /// <summary>Room-local z of the doorways' wall centre lines.</summary>
    public const float EntryZ = 10.2f;
    public const float ExitZ = -10.2f;

    /// <summary>On the entry trigger (room-local).</summary>
    public static readonly Vector3 OnTrigger = new(0, 0, 5.5f);

    /// <summary>In the entry corridor, 2.3 m from the doorway, so walking in crosses the doorway and then the trigger.</summary>
    public static readonly Vector3 InCorridor = new(0, 0, 12.5f);

    public List<(int Frame, RoomEvent Event)> Events { get; } = [];

    public int Frame { get; private set; }

    public static Room Room(ScenarioContext ctx) => ctx.Get<Room>("Room");

    public static PlayerController Player(ScenarioContext ctx) => DodgeSetup.Player(ctx);

    public static long Tick => (long)Engine.GetPhysicsFrames();

    /// <summary>A room-local point in world space.</summary>
    public static Vector3 At(ScenarioContext ctx, Vector3 local) => Room(ctx).ToGlobal(local);

    /// <summary>The player's room-local position.</summary>
    public static Vector3 PlayerLocal(ScenarioContext ctx) => Room(ctx).ToLocal(Player(ctx).GlobalPosition);

    /// <summary>
    /// Puts the player at room-local <paramref name="local"/> facing room-local <paramref name="localYaw"/> (0: toward the
    /// exit, -Z), with the camera behind them, and starts recording the room's events.
    /// </summary>
    public void Start(ScenarioContext ctx, Vector3 local, float localYaw = 0f, bool godMode = true)
    {
        var room = Room(ctx);
        room.FlowEvent += e => Events.Add((Frame, e));
        Place(ctx, local, localYaw);
        Player(ctx).GodMode = godMode;
    }

    public static void Place(ScenarioContext ctx, Vector3 local, float localYaw = 0f)
    {
        var yaw = Room(ctx).GlobalRotation.Y + localYaw;
        Player(ctx).Teleport(At(ctx, local), yaw);
        PlayerMovementScenario.Camera(ctx).SetLook(yaw, Mathf.DegToRad(-15));
    }

    public void Observe(ScenarioContext ctx) => Frame = ctx.Frame;

    public void EveryFrame(ScenarioScript s, int from, int to, Action<ScenarioContext> each, string label = "watch")
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                Observe(ctx);
                each(ctx);
            }, label);
    }

    public int FirstFrame(RoomEventKind kind, int wave = -1)
    {
        foreach (var (frame, e) in Events)
            if (e.Kind == kind && (wave < 0 || e.WaveIndex == wave)) return frame;
        return -1;
    }

    public int Count(RoomEventKind kind) => Events.Count(e => e.Event.Kind == kind);

    public string EventsText() => string.Join(", ", Events.Select(e => $"{e.Event.Kind}{(e.Event.WaveIndex >= 0 ? e.Event.WaveIndex.ToString() : "")}@{e.Frame}"));

    /// <summary>A room data copy of <paramref name="source"/> (or new data), changed by <paramref name="change"/>.</summary>
    public static RoomResource DataWith(RoomResource? source, Action<RoomResource>? change = null)
    {
        var data = source is null ? new RoomResource() : (RoomResource)source.Duplicate(true);
        change?.Invoke(data);
        return data;
    }

    /// <summary>Room data with one wave of <paramref name="spawns"/> (kind, spawn point), sealing and spawning at once.</summary>
    public static RoomResource OneWave(params (string Kind, string Point)[] spawns) => new()
    {
        Waves = [new RoomWaveResource { Spawns = spawns.Select(s => new RoomSpawnResource { Kind = s.Kind, SpawnPoint = s.Point }).ToArray() }],
    };

    /// <summary>The room's living enemies, by room id.</summary>
    public static List<(int Id, Enemy Enemy)> Live(ScenarioContext ctx) => Room(ctx).LiveEnemies.ToList();

    /// <summary>Kills every living enemy of the room now.</summary>
    public static void KillAll(ScenarioContext ctx)
    {
        foreach (var (_, enemy) in Live(ctx)) enemy.Kill(Tick);
    }

    /// <summary>Whether a body on <paramref name="mask"/> that is <paramref name="body"/> overlaps <paramref name="gate"/>'s slab (a hair smaller, so touching its face doesn't count).</summary>
    public static bool InsideGate(Node3D body, RoomGate gate, uint mask)
    {
        using var slab = new BoxShape3D { Size = gate.Size - Vector3.One * 0.02f };
        using var query = new PhysicsShapeQueryParameters3D
        {
            Shape = slab,
            Transform = gate.SlabTransform,
            CollisionMask = mask,
            CollideWithBodies = true,
            CollideWithAreas = false,
        };
        foreach (var hit in gate.GetWorld3D().DirectSpaceState.IntersectShape(query, 16))
            if (hit["collider"].AsGodotObject() == body) return true;
        return false;
    }

    /// <summary>Taps <paramref name="action"/> for one frame, starting the frame after this one.</summary>
    public static void TapNext(ScenarioContext ctx, string action, List<(int Frame, string Action)> releases)
    {
        ctx.SendNextFrame(action, true);
        releases.Add((ctx.Frame + 1, action));
    }

    /// <summary>Sends due releases of <see cref="TapNext"/> taps.</summary>
    public static void SendReleases(ScenarioContext ctx, List<(int Frame, string Action)> releases)
    {
        for (var i = releases.Count - 1; i >= 0; i--)
        {
            if (releases[i].Frame > ctx.Frame) continue;
            ctx.SendNextFrame(releases[i].Action, false);
            releases.RemoveAt(i);
        }
    }
}

/// <summary>
/// The task's main case: the player walks in from the corridor; crossing the trigger closes the entry gate, which seals
/// the room once it is down with the player inside. Wave 1 (two grunts) spawns at its spawn points, killing it spawns
/// wave 2 (three grunts) at theirs, and killing that opens both gates. The player never leaves the room while it is
/// sealed, and the room's grunts share its attack slots.
/// </summary>
public sealed class RoomTwoWavesScenario : Scenario
{
    private const int Last = 520;
    private readonly RoomBench _b = new();
    private readonly Dictionary<int, List<(Enemy Enemy, string Name, string Kind, float Off)>> _spawned = [];
    private int _wave1KilledAt = -1;
    private int _wave2KilledAt = -1;
    private int _openAt = -1;
    private bool _gateClosedAtSeal;
    private bool _leftWhileSealed;
    private bool _slotsShared = true;

    public override string Name => "room_two_waves";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Start(ctx, RoomBench.InCorridor);
            var room = RoomBench.Room(ctx);
            room.FlowEvent += e =>
            {
                if (e.Kind == RoomEventKind.Sealed) _gateClosedAtSeal = room.EntryGate!.State == GateState.Closed;
                if (e.Kind != RoomEventKind.WaveStarted) return;
                var list = new List<(Enemy, string, string, float)>();
                foreach (var spawn in e.Spawns)
                {
                    var enemy = room.SpawnedEnemies.First(x => x.Id == spawn.EnemyId).Enemy;
                    var point = room.SpawnPointPosition(spawn.SpawnPointId)!.Value;
                    list.Add((enemy, enemy.Name, enemy.Kind?.ResourcePath ?? "", EnemySetup.FlatDistance(enemy.GlobalPosition, point)));
                    _slotsShared &= ReferenceEquals(EnemySlots.For(enemy), room.Slots);
                }
                _spawned[e.WaveIndex] = list;
            };
        }, "player in the entry corridor, facing the room")
            .Press(1, InputActions.MoveForward);
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            var room = RoomBench.Room(ctx);
            if (_b.FirstFrame(RoomEventKind.Sealed) == ctx.Frame - 1) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (room.Flow.Phase == RoomPhase.Sealed && !room.Contains(RoomBench.Player(ctx).GlobalPosition)) _leftWhileSealed = true;
            if (_b.FirstFrame(RoomEventKind.SealStarted) > 0 && ctx.Frame == _b.FirstFrame(RoomEventKind.SealStarted) + 15) ctx.Screenshot("gate_closing");
            foreach (var wave in new[] { 0, 1 })
            {
                if (!_spawned.TryGetValue(wave, out var list) || (wave == 0 ? _wave1KilledAt : _wave2KilledAt) >= 0) continue;
                if (list.Any(x => GodotObject.IsInstanceValid(x.Enemy) && x.Enemy.IsSpawning)) continue;
                var since = ctx.Frame - _b.FirstFrame(RoomEventKind.WaveStarted, wave);
                if (since == 50) ctx.Screenshot(wave == 0 ? "wave1" : "wave2");
                if (since < 60) continue;
                RoomBench.KillAll(ctx);
                if (wave == 0) _wave1KilledAt = ctx.Frame;
                else _wave2KilledAt = ctx.Frame;
            }
            if (_openAt < 0 && room.EntryGate!.State == GateState.Open && room.ExitGate!.State == GateState.Open && room.Flow.Phase == RoomPhase.Cleared)
            {
                _openAt = ctx.Frame;
                ctx.Screenshot("cleared");
            }
        }, "walk in, kill each wave once it stands");
        s.Check(Last, "the room sealed once, with the entry gate down, after the player crossed the trigger", ctx =>
            {
                ctx.Log($"events {_b.EventsText()}");
                var started = _b.FirstFrame(RoomEventKind.SealStarted);
                var sealedAt = _b.FirstFrame(RoomEventKind.Sealed);
                return started > 0 && sealedAt > started && _b.Count(RoomEventKind.SealStarted) == 1 && _b.Count(RoomEventKind.Sealed) == 1
                       && _b.Count(RoomEventKind.SealCancelled) == 0 && _gateClosedAtSeal;
            })
            .Check(Last, "wave 1 spawned two grunts at their spawn points, and wave 2 three at theirs", ctx =>
            {
                foreach (var (wave, list) in _spawned)
                    ctx.Log($"wave {wave}: {string.Join(", ", list.Select(x => $"{x.Name} {x.Off:0.000} m off"))}");
                return _spawned.TryGetValue(0, out var w1) && w1.Count == 2 && _spawned.TryGetValue(1, out var w2) && w2.Count == 3
                       && w1.Concat(w2).All(x => x.Off <= Enemy.CoincidentNudge + 0.01f && x.Kind == "res://config/enemies/grunt.tres");
            })
            .Check(Last, "wave 2 started only after every wave 1 grunt died, and the room cleared when wave 2 died", ctx =>
            {
                var w2 = _b.FirstFrame(RoomEventKind.WaveStarted, 1);
                var cleared = _b.FirstFrame(RoomEventKind.Cleared);
                ctx.Log($"wave 1 killed on {_wave1KilledAt}, wave 2 started {w2}, killed {_wave2KilledAt}, cleared {cleared}, gates open {_openAt}");
                return _wave1KilledAt > 0 && w2 > _wave1KilledAt && _wave2KilledAt > w2 && cleared == _wave2KilledAt && _b.Count(RoomEventKind.Cleared) == 1;
            })
            .Check(Last, "clearing opened both gates", _ => _openAt > _wave2KilledAt)
            .Check(Last, "the player never left the room while it was sealed", _ => !_leftWhileSealed)
            .Check(Last, "the room's grunts share the room's attack slots", _ => _slotsShared && _spawned.Count == 2)
            .End(Last);
    }
}

/// <summary>
/// In a sealed room (one standing enemy that never moves keeps it sealed), the player tries to get out past each gate:
/// running into it, a dodge into it, a holstered sprint into it, and a 5 m knockback in 4 ticks into it. They stay
/// inside the room and never inside a gate's slab.
/// </summary>
public sealed class RoomSealedNoEscapeScenario : Scenario
{
    private const int Run = 40;
    private const int Dodge = 120;
    private const int Sprint = 200;
    private const int Knock = 320;
    private const int ExitRun = 380;
    private const int Last = 440;
    private readonly RoomBench _b = new();
    private Hitbox? _knocker;
    private string? _escaped;
    private float _closestToEntry = float.MaxValue;
    private float _closestToExit = float.MaxValue;
    private int _knockHits;
    private float _sprintPeak;

    public override string Name => "room_sealed_no_escape";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                RoomBench.Room(ctx).Load(RoomBench.OneWave(("basic", "A")));
                _b.Start(ctx, RoomBench.OnTrigger, godMode: false);
            }, "one still enemy; the player on the trigger")
            .Check(Run - 1, "setup: the room is sealed with the player inside", ctx => RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed);
        // Facing the entry gate (room-local +Z) from 2 m: run into it.
        s.At(Run, ctx => RoomBench.Place(ctx, new Vector3(0, 0, 8f), Mathf.Pi), "2 m from the entry gate, facing it")
            .Press(Run + 1, InputActions.MoveForward).Release(Dodge - 10, InputActions.MoveForward);
        // A dodge into it from 2 m.
        s.At(Dodge, ctx => RoomBench.Place(ctx, new Vector3(0, 0, 8f), Mathf.Pi), "2 m from the entry gate again")
            .Press(Dodge + 1, InputActions.MoveForward).Tap(Dodge + 2, InputActions.Dodge).Release(Dodge + 40, InputActions.MoveForward);
        // A holstered sprint from 8 m.
        s.At(Sprint, ctx => RoomBench.Place(ctx, new Vector3(0, 0, 2f), Mathf.Pi), "8 m from the entry gate")
            .Tap(Sprint + 2, InputActions.Holster)
            .Check(Sprint + 6, "setup: holstered", ctx => RoomBench.Player(ctx).Motor.Holstered)
            .Press(Sprint + 6, InputActions.MoveForward).Release(Sprint + 90, InputActions.MoveForward);

        // A big knockback from a scripted enemy hit just in front of them, pushing them into the gate.
        s.At(Knock, ctx =>
            {
                RoomBench.Place(ctx, new Vector3(0, 0, 9.3f), 0f);
                _knocker = new Hitbox
                {
                    Name = "Knocker", AttackId = "room_knock", Damage = 1, Team = Team.Enemies, KnockbackDistance = 5f, KnockbackTicks = 4,
                    Size = new Vector3(1.2f, 1.8f, 1.2f), StepsItself = true,
                };
                ctx.Scene.AddChild(_knocker);
                _knocker.GlobalPosition = RoomBench.At(ctx, new Vector3(0, 0, 8.3f));
                HitPipeline.Instance!.HitResolved += hit =>
                {
                    if (hit.AttackId == "room_knock" && hit.Outcome == HitOutcome.Hit) _knockHits++;
                };
            }, "the player 0.7 m from the gate, an enemy hitbox 1 m into the room")
            .At(Knock + 2, ctx =>
            {
                _knocker!.GlobalPosition = RoomBench.At(ctx, new Vector3(0, 0, 8.6f));
                _knocker.Activate(1);
            }, "knock them toward the gate");
        // Running into the exit gate.
        s.At(ExitRun, ctx => RoomBench.Place(ctx, new Vector3(0, 0, -8f), 0f), "2 m from the exit gate, facing it")
            .Press(ExitRun + 1, InputActions.MoveForward).Release(Last - 5, InputActions.MoveForward);
        _b.EveryFrame(s, Run, Last, ctx =>
        {
            var room = RoomBench.Room(ctx);
            var player = RoomBench.Player(ctx);
            var local = RoomBench.PlayerLocal(ctx);
            _closestToEntry = Mathf.Min(_closestToEntry, RoomBench.EntryZ - local.Z);
            _closestToExit = Mathf.Min(_closestToExit, local.Z - RoomBench.ExitZ);
            if (_escaped is null && !room.Contains(player.GlobalPosition)) _escaped = $"outside the room at {local} on frame {ctx.Frame}";
            if (_escaped is null && (RoomBench.InsideGate(player, room.EntryGate!, 2) || RoomBench.InsideGate(player, room.ExitGate!, 2)))
                _escaped = $"inside a gate at {local} on frame {ctx.Frame}";
            if (ctx.Frame > Sprint && ctx.Frame < Knock) _sprintPeak = Mathf.Max(_sprintPeak, player.Velocity.Length());
            if (ctx.Frame == Sprint + 60) ctx.Screenshot("sprint_into_gate");
        }, "watch the player");
        s.Check(Last, "the player stayed in the room and never inside a gate", ctx =>
            {
                ctx.Log($"closest to the entry gate's centre line {_closestToEntry:0.000} m, to the exit's {_closestToExit:0.000} m, knock hits {_knockHits}");
                if (_escaped is not null) ctx.Log(_escaped);
                return _escaped is null;
            })
            .Check(Last, "setup: every attempt reached its gate, the sprint ran faster than a run, and the knockback landed", ctx =>
            {
                ctx.Log($"sprint peak {_sprintPeak:0.00} m/s");
                return _closestToEntry < 0.6f && _closestToExit < 0.6f && _knockHits == 1 && _sprintPeak > RoomBench.Player(ctx).RunSpeed + 1f;
            })
            .End(Last);
    }
}

/// <summary>
/// In a sealed room, the player stands on an enemy's head right in front of the entry gate and jumps toward it again
/// and again, holding W: they never get over or past the gate.
/// </summary>
public sealed class RoomSealedHeadJumpScenario : Scenario
{
    private const int Climb = 90;
    private const int Last = 210;
    private readonly RoomBench _b = new();
    private string? _escaped;
    private float _peak = float.MinValue;
    private float _closest = float.MaxValue;

    public override string Name => "room_sealed_head_jump";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                RoomBench.Room(ctx).Load(RoomBench.OneWave(("basic", "A")));
                _b.Start(ctx, RoomBench.OnTrigger);
            }, "one still enemy; the player on the trigger")
            .Check(Climb - 1, "setup: the room is sealed and its enemy stands", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx) is [{ Enemy.IsSpawning: false }])
            .At(Climb, ctx =>
            {
                var enemy = RoomBench.Live(ctx)[0].Enemy;
                enemy.Reposition(RoomBench.At(ctx, new Vector3(0, 0, 9.4f)));
                RoomBench.Place(ctx, new Vector3(0, 1.95f, 9.4f), Mathf.Pi);
            }, "the enemy against the gate, the player on its head facing the gate")
            .Press(Climb + 1, InputActions.MoveForward);
        for (var f = Climb + 1; f < Last - 5; f += 2) s.Tap(f, InputActions.Jump);
        s.Release(Last - 5, InputActions.MoveForward);
        _b.EveryFrame(s, Climb + 1, Last, ctx =>
        {
            var room = RoomBench.Room(ctx);
            var player = RoomBench.Player(ctx);
            var local = RoomBench.PlayerLocal(ctx);
            _peak = Mathf.Max(_peak, local.Y);
            _closest = Mathf.Min(_closest, RoomBench.EntryZ - local.Z);
            if (_escaped is null && (!room.Contains(player.GlobalPosition) || local.Z > RoomBench.EntryZ - 0.2f))
                _escaped = $"got out to {local} on frame {ctx.Frame}";
            if (ctx.Frame == Climb + 3) ctx.Screenshot("on_head");
        }, "watch the player");
        s.Check(Last, "the player never got over or past the gate", ctx =>
            {
                ctx.Log($"peak feet height {_peak:0.00} m, closest to the gate's centre line {_closest:0.000} m");
                if (_escaped is not null) ctx.Log(_escaped);
                return _escaped is null;
            })
            .Check(Last, "setup: they started on the head, higher than a floor jump reaches", _ => _peak > 1.7f)
            .End(Last);
    }
}

/// <summary>
/// In a sealed room, enemies knocked hard (5 m in 4 ticks) into each gate stay in the room: never outside its bounds,
/// never inside a gate, and the room never had to put one back.
/// </summary>
public sealed class RoomEnemiesStayInScenario : Scenario
{
    private const int Knock = 130;
    private const int Last = 200;
    private readonly RoomBench _b = new();
    private readonly List<Hitbox> _hitboxes = [];
    private string? _escaped;
    private int _hits;

    public override string Name => "room_enemies_stay_in";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                RoomBench.Room(ctx).Load(RoomBench.OneWave(("basic", "A"), ("basic", "B")));
                _b.Start(ctx, RoomBench.OnTrigger);
                HitPipeline.Instance!.HitResolved += hit =>
                {
                    if (hit.AttackId.StartsWith("room_shove") && hit.Outcome == HitOutcome.Hit) _hits++;
                };
            }, "two still enemies; the player on the trigger")
            .Check(Knock - 5, "setup: sealed, both enemies stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Knock - 4, ctx =>
            {
                RoomBench.Place(ctx, new Vector3(5, 0, 0), 0f);
                var live = RoomBench.Live(ctx);
                live[0].Enemy.Reposition(RoomBench.At(ctx, new Vector3(0, 0, 9.3f)));
                live[1].Enemy.Reposition(RoomBench.At(ctx, new Vector3(0, 0, -9.3f)));
                foreach (var (name, z) in new[] { ("room_shove_entry", 8.3f), ("room_shove_exit", -8.3f) })
                {
                    var hitbox = new Hitbox
                    {
                        Name = name, AttackId = name, Damage = 1, Team = Team.Players, KnockbackDistance = 5f, KnockbackTicks = 4,
                        Size = new Vector3(1.2f, 1.8f, 1.2f), StepsItself = true,
                    };
                    ctx.Scene.AddChild(hitbox);
                    hitbox.GlobalPosition = RoomBench.At(ctx, new Vector3(0, 0, z));
                    _hitboxes.Add(hitbox);
                }
            }, "an enemy against each gate, a shove hitbox on the room side of each")
            .At(Knock, ctx =>
            {
                _hitboxes[0].GlobalPosition = RoomBench.At(ctx, new Vector3(0, 0, 8.7f));
                _hitboxes[1].GlobalPosition = RoomBench.At(ctx, new Vector3(0, 0, -8.7f));
                foreach (var h in _hitboxes) h.Activate(1);
            }, "shove both into their gates");
        _b.EveryFrame(s, Knock - 3, Last, ctx =>
        {
            var room = RoomBench.Room(ctx);
            foreach (var (_, enemy) in RoomBench.Live(ctx))
            {
                if (_escaped is not null) break;
                if (!room.Contains(enemy.GlobalPosition)) _escaped = $"{enemy.Name} outside at {room.ToLocal(enemy.GlobalPosition)} on frame {ctx.Frame}";
                else if (RoomBench.InsideGate(enemy, room.EntryGate!, Enemy.EnemiesLayer) || RoomBench.InsideGate(enemy, room.ExitGate!, Enemy.EnemiesLayer))
                    _escaped = $"{enemy.Name} inside a gate on frame {ctx.Frame}";
            }
        }, "watch the enemies");
        s.Check(Last, "both enemies stayed in the room, and none was put back", ctx =>
            {
                if (_escaped is not null) ctx.Log(_escaped);
                return _escaped is null && RoomBench.Room(ctx).Resets == 0;
            })
            .Check(Last, "setup: both shoves landed", _ => _hits == 2)
            .End(Last);
    }
}

/// <summary>
/// A player dodging back out through the entry gate as it closes, tried with the dodge started 0 to 24 ticks after the
/// seal began (until one ends sealed). Each try ends either outside with the gate closed behind them (the room is not sealed, and it reopens and
/// seals when they re-enter) or inside with the room sealed; the player is never inside the gate's slab.
/// </summary>
public sealed class DodgeOutDuringGateCloseScenario : Scenario
{
    private const int Last = 2200;
    private static readonly int[] Delays = [0, 1, 2, 3, 4, 5, 6, 8, 12, 18, 24];
    private readonly RoomBench _b = new();
    private readonly List<(int Frame, string Action)> _releases = [];
    private readonly List<string> _outcomes = [];
    private int _try;
    private int _step;
    private int _stepFrame = 1;
    private int _sealStartedSeen;
    private string? _insideGate;
    private string? _badOutcome;

    public override string Name => "dodge_out_during_gate_close";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, new Vector3(0, 0, 8f)), "the player 2 m before the trigger, facing into the room");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            RoomBench.SendReleases(ctx, _releases);
            var room = RoomBench.Room(ctx);
            var player = RoomBench.Player(ctx);
            if (_insideGate is null && RoomBench.InsideGate(player, room.EntryGate!, 2))
                _insideGate = $"try {_try}: inside the entry gate at {RoomBench.PlayerLocal(ctx)} on frame {ctx.Frame}, gate {room.EntryGate!.State} {room.EntryGate.Progress:0.000}";
            if (_try >= Delays.Length) return;
            var since = ctx.Frame - _stepFrame;
            switch (_step)
            {
                case 0: // walk in until the seal starts
                    if (since == 0) ctx.SendNextFrame(InputActions.MoveForward, true);
                    if (_b.Count(RoomEventKind.SealStarted) > _sealStartedSeen)
                    {
                        _cancelsAtSeal = _b.Count(RoomEventKind.SealCancelled);
                        Next(ctx);
                    }
                    else if (since > 200) ContextFail($"try {_try}: the seal never started");
                    break;
                case 1: // wait out the try's delay, then dodge back
                    if (since == 0) ctx.SendNextFrame(InputActions.MoveForward, false);
                    if (since < Delays[_try]) break;
                    ctx.SendNextFrame(InputActions.MoveBack, true);
                    RoomBench.TapNext(ctx, InputActions.Dodge, _releases);
                    if (since == Delays[_try] && _try == 0) ctx.Screenshot("dodge_back");
                    Next(ctx);
                    break;
                case 2: // keep walking back for 80 frames
                    if (since >= 80)
                    {
                        ctx.SendNextFrame(InputActions.MoveBack, false);
                        Next(ctx);
                    }
                    break;
                case 3: // wait for the outcome
                    if (room.Flow.Phase == RoomPhase.Sealed)
                    {
                        var inside = room.Contains(player.GlobalPosition);
                        _outcomes.Add($"try {_try} (delay {Delays[_try]}): inside, sealed, gate yielded {room.EntryGate!.TicksYielded - _yieldedBefore} ticks");
                        if (!inside || room.EntryGate!.State != GateState.Closed) _badOutcome = $"try {_try}: sealed but the player is at {RoomBench.PlayerLocal(ctx)}";
                        // Sealed for good: no more tries.
                        _try = Delays.Length;
                        return;
                    }
                    if (_b.Count(RoomEventKind.SealCancelled) > _cancelsAtSeal && room.EntryGate!.State == GateState.Open)
                    {
                        var local = RoomBench.PlayerLocal(ctx);
                        _outcomes.Add($"try {_try} (delay {Delays[_try]}): outside at z {local.Z:0.00}, the room open again, gate yielded {room.EntryGate.TicksYielded - _yieldedBefore} ticks");
                        _yieldedBefore = room.EntryGate.TicksYielded;
                        if (room.Contains(player.GlobalPosition) || local.Z < RoomBench.EntryZ) _badOutcome = $"try {_try}: the seal was cancelled with the player at {local}";
                        if (room.Flow.Phase != RoomPhase.Open) _badOutcome = $"try {_try}: cancelled but the room is {room.Flow.Phase}";
                        _try++;
                        _sealStartedSeen = _b.Count(RoomEventKind.SealStarted);
                        RoomBench.Place(ctx, new Vector3(0, 0, 8f));
                        _step = 0;
                        _stepFrame = ctx.Frame + 1;
                    }
                    else if (since > 300) ContextFail($"try {_try}: no outcome 300 frames after the dodge; player at {RoomBench.PlayerLocal(ctx)}, room {room.Flow.Phase}, gate {room.EntryGate!.State} {room.EntryGate.Progress:0.00}, events {_b.EventsText()}");
                    break;
            }
        }, "dodge back out as the gate closes");
        s.Check(Last, "every try ended outside with the room open, or inside with the room sealed", ctx =>
            {
                ctx.Log(string.Join("; ", _outcomes));
                if (_badOutcome is not null) ctx.Log(_badOutcome);
                return _badOutcome is null && _try >= Delays.Length;
            })
            .Check(Last, "the player was never inside the gate's slab", ctx =>
            {
                if (_insideGate is not null) ctx.Log(_insideGate);
                return _insideGate is null;
            })
            .Check(Last, "setup: an early dodge got out, and re-entering sealed the room", _ =>
                _outcomes.Any(o => o.Contains("outside")) && _outcomes.LastOrDefault()?.Contains("sealed") == true)
            .End(Last);
    }

    private int _cancelsAtSeal;
    private int _yieldedBefore;

    private void Next(ScenarioContext ctx)
    {
        _step++;
        _stepFrame = ctx.Frame + 1;
    }

    private static void ContextFail(string why) => ScenarioContext.Fail(why);
}

/// <summary>
/// Enemies killed while still spawning in count as dead: killing wave 1 during its spawn-in starts wave 2, and killing
/// wave 2 during its spawn-in clears the room and opens both gates.
/// </summary>
public sealed class RoomKillDuringSpawnInScenario : Scenario
{
    private const int Last = 260;
    private readonly RoomBench _b = new();
    private readonly List<string> _kills = [];
    private bool _allWhileSpawning = true;

    public override string Name => "room_kill_during_spawn_in";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, RoomBench.OnTrigger), "the player on the trigger");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            var live = RoomBench.Live(ctx);
            if (live.Count == 0) return;
            // Two frames into the spawn-in, so it is clearly still rising.
            if (live.Any(e => e.Enemy.State.Tick < 2)) return;
            foreach (var (id, enemy) in live)
            {
                _allWhileSpawning &= enemy.IsSpawning;
                _kills.Add($"{id}@{ctx.Frame}{(enemy.IsSpawning ? " spawning" : "")}");
                enemy.Kill(RoomBench.Tick);
            }
        }, "kill each wave while it spawns in");
        s.Check(Last, "both waves were killed while spawning in, and the room cleared with both gates open", ctx =>
            {
                ctx.Log($"kills {string.Join(", ", _kills)}; events {_b.EventsText()}");
                var room = RoomBench.Room(ctx);
                return _kills.Count == 5 && _allWhileSpawning && _b.Count(RoomEventKind.WaveStarted) == 2 && room.Flow.Phase == RoomPhase.Cleared
                       && room.EntryGate!.State == GateState.Open && room.ExitGate!.State == GateState.Open;
            })
            .End(Last);
    }
}

/// <summary>
/// A living enemy freed without dying (as a scene change or a stray free does) counts as dead, so the room can't stall:
/// one wave 1 grunt is freed alive and the other killed, and wave 2 still starts.
/// </summary>
public sealed class RoomEnemyFreedAliveScenario : Scenario
{
    private const int Free = 130;
    private const int Last = 200;
    private readonly RoomBench _b = new();

    public override string Name => "room_enemy_freed_alive";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, RoomBench.OnTrigger), "the player on the trigger")
            .Check(Free - 1, "setup: sealed, wave 1's two grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Free, ctx =>
            {
                var live = RoomBench.Live(ctx);
                live[0].Enemy.QueueFree();
                live[1].Enemy.Kill(RoomBench.Tick);
            }, "free one grunt alive, kill the other");
        _b.EveryFrame(s, Free, Last, _ => { }, "record");
        s.Check(Last, "wave 2 started", ctx =>
            {
                ctx.Log($"events {_b.EventsText()}");
                return _b.FirstFrame(RoomEventKind.WaveStarted, 1) > Free && RoomBench.Room(ctx).Flow.WaveIndex == 1;
            })
            .End(Last);
    }
}

/// <summary>
/// A living grunt teleported out of the sealed room (into the entry corridor, past the closed gate) is back at its spawn
/// point within the room's out-of-bounds time: the same node with the same room id, and the room still counts every
/// living enemy (its live ids match its live enemy nodes).
/// </summary>
public sealed class RoomEnemyOutOfBoundsScenario : Scenario
{
    private const int Out = 130;
    private const int Last = 200;
    private readonly RoomBench _b = new();
    private Enemy? _grunt;
    private int _id = -1;
    private int _backAt = -1;
    private Vector3 _home;

    public override string Name => "room_enemy_out_of_bounds";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, RoomBench.OnTrigger), "the player on the trigger")
            .Check(Out - 1, "setup: sealed, wave 1's two grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Out, ctx =>
            {
                var room = RoomBench.Room(ctx);
                (_id, _grunt) = RoomBench.Live(ctx)[0];
                _home = room.SpawnPointPosition("A")!.Value;
                _grunt.Reposition(RoomBench.At(ctx, new Vector3(0, 0, 14f)));
            }, "teleport a grunt into the entry corridor");
        _b.EveryFrame(s, Out + 1, Last, ctx =>
        {
            if (_backAt < 0 && RoomBench.Room(ctx).Resets > 0) _backAt = ctx.Frame;
        }, "watch for the reset");
        s.Check(Last, "it was back at its spawn point within the out-of-bounds time, as the same node and id", ctx =>
            {
                var room = RoomBench.Room(ctx);
                var limit = room.Tuning.OutOfBoundsTicks + 1;
                var live = RoomBench.Live(ctx);
                ctx.Log($"put back {_backAt - Out} frames after leaving (limit {limit}); resets {room.Resets}");
                return _backAt > Out && _backAt - Out <= limit && room.Resets == 1 && GodotObject.IsInstanceValid(_grunt)
                       && room.IdOf(_grunt!) == _id && live.Any(e => e.Id == _id && e.Enemy == _grunt) && room.Contains(_grunt!.GlobalPosition);
            })
            .Check(Out + 20, "right after the reset it stood at its spawn point (or clear of the player)", ctx =>
                EnemySetup.FlatDistance(_grunt!.GlobalPosition, _home) < 0.3f || EnemySetup.FlatDistance(_grunt.GlobalPosition, RoomBench.Player(ctx).GlobalPosition) >= RoomBench.Room(ctx).Tuning.SpawnClearance - 0.01f)
            .Check(Last, "the room's live ids match its live enemy nodes", ctx =>
            {
                var room = RoomBench.Room(ctx);
                var nodes = room.GetNode("Enemies").GetChildren().OfType<Enemy>().Count(e => !e.IsDead);
                ctx.Log($"alive ids {room.Flow.AliveEnemies.Count}, live nodes {nodes}");
                return room.Flow.AliveEnemies.Count == nodes && nodes == 2 && room.Flow.Phase == RoomPhase.Sealed;
            })
            .End(Last);
    }
}

/// <summary>
/// A grunt boxed in by walls while it chases the player (it wants to walk but can't get anywhere) is put back at its
/// spawn point once it has made no progress for the room's stuck time; the other grunt, free to walk, is never put back.
/// </summary>
public sealed class RoomEnemyStuckScenario : Scenario
{
    private const int StuckTicks = 90;
    private const int Box = 120;
    private const int Last = 300;
    private readonly RoomBench _b = new();
    private Enemy? _boxed;
    private Enemy? _free;
    private int _resetAt = -1;
    private int _wantedFrom = -1;
    private float _resetOff = -1f;
    private readonly List<StaticBody3D> _walls = [];

    public override string Name => "room_enemy_stuck";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var room = RoomBench.Room(ctx);
                room.Load(RoomBench.DataWith(room.Data, d => d.StuckTicks = StuckTicks));
                _b.Start(ctx, RoomBench.OnTrigger);
                room.EnemyReset += e =>
                {
                    if (_resetAt < 0 && e == _boxed)
                    {
                        _resetAt = ctx.Frame;
                        _resetOff = Mathf.Min(EnemySetup.FlatDistance(e.GlobalPosition, room.SpawnPointPosition("A")!.Value),
                            EnemySetup.FlatDistance(e.GlobalPosition, room.SpawnPointPosition("B")!.Value));
                    }
                    if (e == _free) ContextFail("the free grunt was put back");
                };
            }, "stuck time 90 ticks; the player on the trigger")
            .Check(Box - 1, "setup: sealed, both grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Box, ctx =>
            {
                var live = RoomBench.Live(ctx);
                _boxed = live[0].Enemy;
                _free = live[1].Enemy;
                var at = new Vector3(-7f, 0, 6f);
                _boxed.Reposition(RoomBench.At(ctx, at));
                // A 1.6 m box of walls around it, which the navigation mesh doesn't know about.
                foreach (var (offset, size) in new[]
                         {
                             (new Vector3(0, 1, -0.9f), new Vector3(2f, 2f, 0.2f)), (new Vector3(0, 1, 0.9f), new Vector3(2f, 2f, 0.2f)),
                             (new Vector3(-0.9f, 1, 0), new Vector3(0.2f, 2f, 2f)), (new Vector3(0.9f, 1, 0), new Vector3(0.2f, 2f, 2f)),
                         })
                {
                    var wall = new StaticBody3D { Name = $"Box{_walls.Count}", CollisionLayer = 1, CollisionMask = 0 };
                    wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
                    ctx.Scene.AddChild(wall);
                    wall.GlobalPosition = RoomBench.At(ctx, at + offset);
                    wall.GlobalRotation = RoomBench.Room(ctx).GlobalRotation;
                    _walls.Add(wall);
                }
            }, "box one grunt in at the room's west side");
        _b.EveryFrame(s, Box + 1, Last, ctx =>
        {
            if (_resetAt >= 0 || _boxed is null) return;
            var brain = GruntBench.Brain(_boxed);
            if (_wantedFrom < 0 && brain.Phase == BrainPhase.Chase && !brain.WaitingForSlot && _boxed.State.State == TargetState.Standing) _wantedFrom = ctx.Frame;
        }, "watch the boxed grunt");
        s.Check(Last, "the boxed grunt was put back at its spawn point after the stuck time", ctx =>
            {
                var room = RoomBench.Room(ctx);
                ctx.Log($"wanted to walk from frame {_wantedFrom}, put back on {_resetAt} ({_resetAt - _wantedFrom} frames), resets {room.Resets}, put {_resetOff:0.000} m from its spawn point");
                return _wantedFrom > 0 && _resetAt - _wantedFrom >= StuckTicks - 3 && _resetAt - _wantedFrom <= StuckTicks + 30 && room.Resets == 1
                       && _resetOff >= 0f && _resetOff <= Enemy.CoincidentNudge + 0.01f;
            })
            .End(Last);
    }

    private static void ContextFail(string why) => ScenarioContext.Fail(why);
}

/// <summary>
/// The player standing on a wave's spawn point when the wave spawns: that grunt appears at least the room's spawn
/// clearance away from them, inside the room, while the other grunt appears on its own point.
/// </summary>
public sealed class RoomSpawnClearOfPlayerScenario : Scenario
{
    private const int Last = 160;
    private readonly RoomBench _b = new();
    private float _distance = -1f;
    private float _otherOff = -1f;
    private bool _inside;
    private bool _playerOnA;

    public override string Name => "room_spawn_clear_of_player";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Start(ctx, RoomBench.OnTrigger);
            var room = RoomBench.Room(ctx);
            room.FlowEvent += e =>
            {
                if (e.Kind == RoomEventKind.SealStarted)
                {
                    // Once the gate starts closing, stand on spawn point A.
                    var a = room.SpawnPointPosition("A")!.Value;
                    RoomBench.Player(ctx).Teleport(a, room.GlobalRotation.Y);
                }
                if (e.Kind != RoomEventKind.WaveStarted || e.WaveIndex != 0) return;
                _playerOnA = EnemySetup.FlatDistance(RoomBench.Player(ctx).GlobalPosition, room.SpawnPointPosition("A")!.Value) < 0.05f;
                foreach (var spawn in e.Spawns)
                {
                    var enemy = room.SpawnedEnemies.First(x => x.Id == spawn.EnemyId).Enemy;
                    if (spawn.SpawnPointId == "A")
                    {
                        _distance = EnemySetup.FlatDistance(enemy.GlobalPosition, RoomBench.Player(ctx).GlobalPosition);
                        _inside = room.Contains(enemy.GlobalPosition);
                    }
                    else
                    {
                        _otherOff = EnemySetup.FlatDistance(enemy.GlobalPosition, room.SpawnPointPosition(spawn.SpawnPointId)!.Value);
                    }
                }
            };
        }, "the player on the trigger, then on spawn point A");
        s.Screenshot(Last - 40, "spawned_clear");
        s.Check(Last, "the grunt for A spawned clear of the player, inside the room; B's on its point", ctx =>
            {
                var clearance = RoomBench.Room(ctx).Tuning.SpawnClearance;
                ctx.Log($"A's grunt {_distance:0.000} m from the player (clearance {clearance}), B's {_otherOff:0.000} m off its point");
                return _distance >= clearance - 0.01f && _inside && _otherOff >= 0f && _otherOff <= Enemy.CoincidentNudge + 0.01f;
            })
            .Check(Last, "setup: the player stood on A when the wave spawned", _ => _playerOnA)
            .End(Last);
    }
}

/// <summary>A room with no waves is a corridor: the player walks from the entry corridor through it and out of the exit; it never seals and both gates stay open.</summary>
public sealed class RoomCorridorNeverSealsScenario : Scenario
{
    private const int Last = 330;
    private readonly RoomBench _b = new();
    private bool _gatesStayedOpen = true;
    private float _farthest = float.MaxValue;

    public override string Name => "room_corridor_never_seals";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                RoomBench.Room(ctx).Load(new RoomResource());
                _b.Start(ctx, RoomBench.InCorridor);
            }, "a room with no waves; the player in the entry corridor")
            .Press(1, InputActions.MoveForward).Release(Last - 10, InputActions.MoveForward);
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            var room = RoomBench.Room(ctx);
            _gatesStayedOpen &= room.EntryGate!.State == GateState.Open && room.ExitGate!.State == GateState.Open;
            _farthest = Mathf.Min(_farthest, RoomBench.PlayerLocal(ctx).Z);
        }, "walk through");
        s.Check(Last, "it never sealed, both gates stayed open, and the player walked out of the exit", ctx =>
            {
                var room = RoomBench.Room(ctx);
                ctx.Log($"events {_b.EventsText()}; farthest z {_farthest:0.00}");
                return room.Flow.IsCorridor && room.Flow.Phase == RoomPhase.Open && _b.Events.Count == 0 && _gatesStayedOpen && _farthest < RoomBench.ExitZ - 1.5f;
            })
            .End(Last);
    }
}

/// <summary>
/// The camera stays clear of the gates: walking in until the entry gate closes behind the player, standing 1 m in front
/// of the exit gate facing it, beside a gate facing along the wall, and with the player's back to the closed entry gate,
/// the camera's arm is never pulled in below the length that hides the player, and the player is shown. Behind a closed
/// gate the camera sits in the corridor and sees the player through it (the gate is see-through). The camera never
/// leaves the walls, lintels and ceilings around the room and its corridors: from the player's head to the camera
/// nothing but a gate is in the way. Walls still pull it in: with the player's back to a side wall the arm is short.
/// </summary>
public sealed class RoomCameraClearOfGateScenario : Scenario
{
    private const int Facing = 150;
    private const int Beside = 200;
    private const int BackToGate = 250;
    private const int BackToWall = 300;
    private const int Settle = 30;
    private const int Last = 340;

    /// <summary>Room-local: 0.85 m in front of the entry gate's inner face (z 10.05), and as far from the east wall's (x 10).</summary>
    private static readonly Vector3 GateBackSpot = new(0, 0, 9.2f);
    private static readonly Vector3 WallBackSpot = new(9.15f, 0, 0);

    private readonly RoomBench _b = new();
    private float _shortestArm = float.MaxValue;
    private string _shortestWhere = "";
    private string _blockedAt = "";
    private int _closedAt = -1;
    private float _gateArm = -1f;
    private bool _shownAtGate;
    private float _cameraZAtGate;
    private float _wallArm = -1f;
    private bool _gateClosedAtBack;

    public override string Name => "room_camera_clear_of_gate";
    public override string ScenePath => RoomBench.Arena;

    private static bool Settling(int frame, int placed) => frame >= placed && frame < placed + 20;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                // The first wave waits long enough that no grunt pushes the player around while the camera is measured.
                var room = RoomBench.Room(ctx);
                room.Load(RoomBench.DataWith(room.Data, d => d.Waves[0].DelayTicks = RoomData.MaxDelayTicks));
                _b.Start(ctx, RoomBench.InCorridor);
            }, "the first wave held back; the player in the entry corridor")
            .Press(1, InputActions.MoveForward);
        s.Check(Facing - 1, "setup: the player stopped just past the trigger, so the gate closed behind them", ctx => RoomBench.PlayerLocal(ctx).Z > 4f)
            .At(Facing, ctx => RoomBench.Place(ctx, new Vector3(0, 0, -9f), 0f), "1 m in front of the exit gate, facing it")
            .At(Beside, ctx => RoomBench.Place(ctx, new Vector3(2.2f, 0, -9.4f), Mathf.Pi / 2f), "beside the exit gate, facing along the wall")
            .At(BackToGate, ctx =>
            {
                _gateClosedAtBack = RoomBench.Room(ctx).EntryGate!.State == GateState.Closed;
                RoomBench.Place(ctx, GateBackSpot, 0f);
            }, "back to the closed entry gate, facing into the room")
            .At(BackToWall, ctx => RoomBench.Place(ctx, WallBackSpot, Mathf.Pi / 2f), "back to the east wall at the same distance")
            .At(BackToGate + Settle, ctx =>
            {
                var camera = PlayerMovementScenario.Camera(ctx);
                _gateArm = camera.ArmLength;
                _shownAtGate = RoomBench.Player(ctx).GetNodeOrNull<Node3D>("Character") is { Visible: true };
                _cameraZAtGate = RoomBench.Room(ctx).ToLocal(camera.Camera!.GlobalPosition).Z;
            }, "record the camera at the gate")
            .At(BackToWall + Settle, ctx => _wallArm = PlayerMovementScenario.Camera(ctx).ArmLength, "record the arm at the wall")
            .Screenshot(BackToGate + Settle, "back_to_gate");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            var room = RoomBench.Room(ctx);
            var camera = PlayerMovementScenario.Camera(ctx);
            if (_b.FirstFrame(RoomEventKind.SealStarted) == ctx.Frame - 1) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (_closedAt < 0 && room.EntryGate!.State == GateState.Closed) _closedAt = ctx.Frame;
            var started = _b.FirstFrame(RoomEventKind.SealStarted);
            // Measured from the seal on, after each placement settles; from BackToWall on a wall is meant to pull it in.
            var measuring = started > 0 && ctx.Frame < BackToWall
                            && !Settling(ctx.Frame, Facing) && !Settling(ctx.Frame, Beside) && !Settling(ctx.Frame, BackToGate);
            if (measuring && camera.ArmLength < _shortestArm)
            {
                _shortestArm = camera.ArmLength;
                _shortestWhere = $"frame {ctx.Frame} at {RoomBench.PlayerLocal(ctx)}";
            }
            // The rig follows a teleported player over a few frames, so the frames after each placement aren't checked.
            var placing = Settling(ctx.Frame, Facing) || Settling(ctx.Frame, Beside) || Settling(ctx.Frame, BackToGate) || Settling(ctx.Frame, BackToWall);
            if (!placing && _blockedAt.Length == 0 && camera.Camera is { } cam && NotAGateBetween(ctx, camera, cam.GlobalPosition) is { } blocker)
                _blockedAt = $"frame {ctx.Frame}: {blocker} between the player's head and the camera at {room.ToLocal(cam.GlobalPosition)}";
            if (_closedAt > 0 && ctx.Frame == _closedAt + 10) ctx.Screenshot("gate_closed_behind");
            if (ctx.Frame == Facing + 30) ctx.Screenshot("facing_exit_gate");
        }, "watch the camera");
        s.Check(Last, "the arm was never pulled in far enough to hide the player, gates included", ctx =>
            {
                var camera = PlayerMovementScenario.Camera(ctx);
                ctx.Log($"shortest arm {_shortestArm:0.00} m ({_shortestWhere}); hidden below {camera.HideTargetBelowArm} m");
                return _shortestArm >= camera.HideTargetBelowArm;
            })
            .Check(Last, "the camera never left the room's and corridors' walls, lintels and ceilings", ctx =>
            {
                if (_blockedAt.Length > 0) ctx.Log(_blockedAt);
                return _closedAt > 0 && _blockedAt.Length == 0;
            })
            .Check(Last, "setup: the entry gate was closed when the player backed up to it", _ => _gateClosedAtBack)
            .Check(Last, "with the player's back to the closed gate the camera sits behind it, the arm long and the player shown", ctx =>
            {
                var camera = PlayerMovementScenario.Camera(ctx);
                ctx.Log($"arm with back to gate {_gateArm:0.00} m (hidden below {camera.HideTargetBelowArm} m), player shown {_shownAtGate}, camera at room z {_cameraZAtGate:0.00} (gate at {RoomBench.EntryZ})");
                return _gateArm >= camera.HideTargetBelowArm && _shownAtGate && _cameraZAtGate > RoomBench.EntryZ;
            })
            .Check(Last, "walls still pull the camera in: back to a side wall the arm is short", ctx =>
            {
                var camera = PlayerMovementScenario.Camera(ctx);
                ctx.Log($"arm with back to the wall {_wallArm:0.00} m (full {camera.Distance:0.00} m)");
                return _wallArm > 0f && _wallArm < camera.Distance - 0.5f;
            })
            .End(Last);
    }

    /// <summary>The name of a world body other than a gate on the line from the player's head to <paramref name="at"/>, or null.</summary>
    private static string? NotAGateBetween(ScenarioContext ctx, ThirdPersonCamera camera, Vector3 at)
    {
        var head = RoomBench.Player(ctx).GlobalPosition + Vector3.Up * camera.PivotHeight;
        using var query = PhysicsRayQueryParameters3D.Create(head, at, camera.CollisionMask, ThirdPersonCamera.SeeThrough);
        var hit = camera.GetWorld3D().DirectSpaceState.IntersectRay(query);
        return hit.Count == 0 ? null : (hit["collider"].AsGodotObject() as Node)?.Name ?? "a body";
    }
}

/// <summary>
/// In a room turned 70° in the world, its grunts still face where they attack: on the tick before each windup they face
/// within 15° of the locked aim (they turn by the world yaw), and the windup snaps them to exactly the zone's facing.
/// A swing lands on the player.
/// </summary>
public sealed class GruntTurnedRoomScenario : Scenario
{
    private const int Last = 400;
    private static readonly float RoomYaw = Mathf.DegToRad(70f);
    private readonly RoomBench _b = new();
    private readonly Dictionary<Enemy, float> _yawBefore = [];
    private readonly List<string> _starts = [];
    private float _worstSnap;
    private float _worstApproach;
    private int _swingHits;
    private int _firstStart = -1;

    public override string Name => "grunt_turned_room";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var room = RoomBench.Room(ctx);
            room.Rotation = new Vector3(0, RoomYaw, 0);
            _b.Start(ctx, RoomBench.OnTrigger, godMode: false);
            room.FlowEvent += e =>
            {
                if (e.Kind != RoomEventKind.WaveStarted) return;
                foreach (var spawn in e.Spawns)
                {
                    var grunt = room.SpawnedEnemies.First(x => x.Id == spawn.EnemyId).Enemy;
                    GruntBench.AI(grunt).AttackStarted += start =>
                    {
                        if (_firstStart < 0) _firstStart = _b.Frame;
                        var snap = Mathf.Abs(Mathf.AngleDifference(grunt.GlobalRotation.Y, start.CasterPose.Yaw));
                        var before = _yawBefore.TryGetValue(grunt, out var y) ? Mathf.Abs(Mathf.AngleDifference(y, start.CasterPose.Yaw)) : Mathf.Pi;
                        _worstSnap = Mathf.Max(_worstSnap, snap);
                        _worstApproach = Mathf.Max(_worstApproach, before);
                        _starts.Add($"{grunt.Name}: before {Mathf.RadToDeg(before):0.0}°, after {Mathf.RadToDeg(snap):0.00}°");
                    };
                }
            };
            HitPipeline.Instance!.HitResolved += hit =>
            {
                if (hit.AttackId == GruntBench.SwingId && hit.TargetId == RoomBench.Player(ctx).GetInstanceId() && hit.Outcome == HitOutcome.Hit) _swingHits++;
            };
        }, "turn the room 70°, the player just inside the trigger");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            // The step runs before this tick's AI: the yaw now is the yaw the brain sees when it starts a windup.
            foreach (var (_, grunt) in RoomBench.Live(ctx)) _yawBefore[grunt] = grunt.GlobalRotation.Y;
            if (_firstStart > 0 && ctx.Frame == _firstStart + 18) ctx.Screenshot("turned_room_windup");
        }, "remember each grunt's yaw");
        s.Check(Last, "each windup started facing the aim and snapped exactly to the zone's facing", ctx =>
            {
                ctx.Log(string.Join("; ", _starts));
                return _starts.Count >= 2 && _worstSnap < 0.01f && _worstApproach < Mathf.DegToRad(15f);
            })
            .Check(Last, "a swing landed on the player", _ => _swingHits >= 1)
            .End(Last);
    }
}

/// <summary>
/// Every shipped room scene (<c>scenes/rooms/</c>) has room data that sanitizes with no problem against the enemy kinds
/// and its own spawn points, and every room data file (<c>config/rooms/</c>) is used by a room scene.
/// </summary>
public sealed class RoomDataCleanScenario : Scenario
{
    private readonly List<string> _problems = [];
    private readonly HashSet<string> _used = [];
    private readonly List<string> _files = [];
    private int _rooms;

    public override string Name => "room_data_clean";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            foreach (var file in DirAccess.GetFilesAt("res://scenes/rooms").Where(f => f.EndsWith(".tscn")))
            {
                var path = $"res://scenes/rooms/{file}";
                if (GD.Load<PackedScene>(path)?.Instantiate() is not Room room)
                {
                    _problems.Add($"{path}: the root is not a Room");
                    continue;
                }
                _rooms++;
                if (room.Data is null) _problems.Add($"{path}: no room data");
                else
                {
                    _used.Add(room.Data.ResourcePath);
                    var data = room.Data.ToRoomData().Sanitized(EnemyCatalog.Kinds, room.SpawnPointIds(), out var dataProblems);
                    var tuning = room.Data.ToTuning().Sanitized(out var tuningProblems);
                    var slotProblems = tuning.SlotTimeoutProblems(Room.SlotTimeouts(data));
                    _problems.AddRange(dataProblems.Concat(tuningProblems).Concat(slotProblems).Select(p => $"{path}: {p}"));
                }
                room.Free();
            }
            _files.AddRange(DirAccess.GetFilesAt("res://config/rooms").Where(f => f.EndsWith(".tres")).Select(f => $"res://config/rooms/{f}"));
        }, "load every room scene");
        s.Check(1, "every room's data is clean", ctx =>
            {
                foreach (var p in _problems) ctx.Log(p);
                return _rooms > 0 && _problems.Count == 0;
            })
            .Check(1, "every room data file is used by a room scene", ctx =>
            {
                var unused = _files.Where(f => !_used.Contains(f)).ToList();
                foreach (var f in unused) ctx.Log($"unused: {f}");
                return _files.Count > 0 && unused.Count == 0;
            })
            .End(1);
    }
}
