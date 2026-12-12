using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Enemies;
using Ashgate.Rooms;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The shipped room's second wave has three grunts for two attack slots. A slot holder boxed in by walls (which the
/// navigation mesh doesn't know about) holds its slot until the slot times out, then waits for one; it is still put
/// back once it has made no progress for the room's stuck time (the shipped data: 180 ticks), counted from when it
/// first wanted to walk in the box. No other grunt is put back.
/// </summary>
public sealed class RoomEnemyStuckCrowdedWaveScenario : Scenario
{
    private const int KillWave1 = 130;
    private const int HeldBeforeBox = 60;
    private const int Last = 620;
    private readonly RoomBench _b = new();
    private readonly Dictionary<Enemy, int> _holdingSince = [];
    private readonly List<StaticBody3D> _walls = [];
    private Enemy? _boxed;
    private int _boxedAt = -1;
    private int _wantedFrom = -1;
    private int _resetAt = -1;
    private int _waitedAt = -1;
    private bool _otherReset;

    public override string Name => "room_enemy_stuck_crowded_wave";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _b.Start(ctx, RoomBench.OnTrigger);
                RoomBench.Room(ctx).EnemyReset += e =>
                {
                    if (e != _boxed) _otherReset = true;
                    else if (_resetAt < 0) _resetAt = ctx.Frame;
                };
            }, "shipped data; the player on the trigger")
            .Check(KillWave1 - 1, "setup: sealed, wave 1's two grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(KillWave1, RoomBench.KillAll, "kill wave 1");
        _b.EveryFrame(s, KillWave1 + 1, Last, ctx =>
        {
            if (_boxed is null)
            {
                BoxALongHolder(ctx);
                return;
            }
            if (_resetAt >= 0) return;
            var brain = GruntBench.Brain(_boxed);
            if (_wantedFrom < 0 && brain.Phase == BrainPhase.Chase && _boxed.State.State == TargetState.Standing) _wantedFrom = ctx.Frame;
            if (_waitedAt < 0 && brain.WaitingForSlot) _waitedAt = ctx.Frame;
        }, "box a slot holder, then watch it");
        s.Check(Last, "setup: a slot holder of wave 2's three grunts was boxed in, and its slot ran out (it waited) before it was put back", ctx =>
            {
                ctx.Log($"boxed on {_boxedAt}, waiting from {_waitedAt}, wanted to walk from {_wantedFrom}, put back on {_resetAt}");
                return _boxedAt > 0 && RoomBench.Room(ctx).Flow.WaveIndex == 1 && _waitedAt > _boxedAt && (_resetAt < 0 || _waitedAt < _resetAt);
            })
            .Check(Last, "it was put back once, within the stuck time of first wanting to walk; no other grunt was", ctx =>
            {
                var room = RoomBench.Room(ctx);
                var stuck = room.Tuning.StuckTicks;
                ctx.Log($"put back {_resetAt - _wantedFrom} frames after it first wanted to walk (stuck time {stuck}); resets {room.Resets}");
                return _resetAt > 0 && _resetAt - _wantedFrom >= stuck - 3 && _resetAt - _wantedFrom <= stuck + 30 && room.Resets == 1 && !_otherReset;
            })
            .End(Last);
    }

    /// <summary>Once a wave 2 grunt has held a slot for a while (walking at the player), boxes it in at the room's west side.</summary>
    private void BoxALongHolder(ScenarioContext ctx)
    {
        var room = RoomBench.Room(ctx);
        if (room.Flow.WaveIndex != 1) return;
        foreach (var (_, enemy) in RoomBench.Live(ctx))
        {
            if (enemy.IsSpawning || !GruntBench.Brain(enemy).HoldsSlot || GruntBench.Brain(enemy).Phase != BrainPhase.Chase)
            {
                _holdingSince.Remove(enemy);
                continue;
            }
            if (!_holdingSince.TryGetValue(enemy, out var since)) _holdingSince[enemy] = since = ctx.Frame;
            if (ctx.Frame - since < HeldBeforeBox) continue;
            _boxed = enemy;
            _boxedAt = ctx.Frame;
            var at = new Vector3(-7f, 0, 6f);
            enemy.Reposition(RoomBench.At(ctx, at));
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
                wall.GlobalRotation = room.GlobalRotation;
                _walls.Add(wall);
            }
            return;
        }
    }
}

/// <summary>
/// A grunt waiting for a slot with its back to the room's west wall, the player 2.5 m in front of it: its hold point
/// (4 m from the player, on its side) lies beyond the wall. It can't get any nearer to it, which is standing still on
/// purpose, so it is never put back as stuck. Both of the player's melee slots are taken, so it waits all along.
/// </summary>
public sealed class RoomWaitingEnemyAtWallScenario : Scenario
{
    private const int Place = 100;
    private const int Last = Place + 300;
    private readonly RoomBench _b = new();
    private Enemy? _grunt;
    private bool _waitedAll = true;
    private float _holdBeyond = -1f;

    public override string Name => "room_waiting_enemy_at_wall";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var room = RoomBench.Room(ctx);
                room.Load(RoomBench.OneWave(("grunt", "A")));
                _b.Start(ctx, RoomBench.OnTrigger);
                // Two holders that never let go fill the player's melee slots.
                var player = RoomBench.Player(ctx).GetInstanceId();
                room.Slots.Request(1, player);
                room.Slots.Request(2, player);
            }, "one grunt; the player's slots taken; the player on the trigger")
            .Check(Place - 1, "setup: sealed, the grunt stands", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 1 && !RoomBench.Live(ctx)[0].Enemy.IsSpawning)
            .At(Place, ctx =>
            {
                _grunt = RoomBench.Live(ctx)[0].Enemy;
                _grunt.Reposition(RoomBench.At(ctx, new Vector3(-9.5f, 0, -1f)));
                RoomBench.Place(ctx, new Vector3(-7f, 0, -1f), -Mathf.Pi / 2f);
            }, "the grunt against the west wall, the player in front of it");
        _b.EveryFrame(s, Place + 20, Last, ctx =>
        {
            var brain = GruntBench.Brain(_grunt!);
            _waitedAll &= brain.WaitingForSlot;
            if (GruntBench.AI(_grunt!).LastOutput.MoveTarget is { } hold)
                _holdBeyond = Mathf.Max(_holdBeyond, -9.5f - RoomBench.Room(ctx).ToLocal(new Vector3(hold.X, 0, hold.Y)).X);
        }, "watch the grunt");
        s.Check(Last, "setup: it waited for a slot all along, with its hold point beyond the wall", ctx =>
            {
                ctx.Log($"hold point up to {_holdBeyond:0.00} m beyond the grunt's spot, toward the wall");
                return _waitedAll && _holdBeyond > 1f;
            })
            .Check(Last, "it was never put back", ctx => RoomBench.Room(ctx).Resets == 0)
            .End(Last);
    }
}

/// <summary>
/// A room enemy moved to another parent (still under the room) stays alive and counted: wave 1's other grunt is
/// killed, and wave 2 doesn't start while the moved one lives.
/// </summary>
public sealed class RoomEnemyReparentedScenario : Scenario
{
    private const int Move = 130;
    private const int Last = 230;
    private readonly RoomBench _b = new();
    private Enemy? _moved;
    private int _movedId = -1;

    public override string Name => "room_enemy_reparented";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, RoomBench.OnTrigger), "the player on the trigger")
            .Check(Move - 1, "setup: sealed, wave 1's two grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Move, ctx =>
            {
                var live = RoomBench.Live(ctx);
                (_movedId, _moved) = live[0];
                _moved.Reparent(RoomBench.Room(ctx));
                live[1].Enemy.Kill(RoomBench.Tick);
            }, "move one grunt under the room itself, kill the other");
        _b.EveryFrame(s, Move, Last, _ => { }, "record");
        s.Check(Move + 1, "setup: the grunt moved and is in the tree", _ => _moved!.IsInsideTree() && _moved.GetParent() is Room)
            .Check(Last, "the moved grunt is still alive and counted; wave 2 hasn't started", ctx =>
            {
                var room = RoomBench.Room(ctx);
                ctx.Log($"events {_b.EventsText()}; alive ids {string.Join(",", room.Flow.AliveEnemies)}");
                return room.Flow.WaveIndex == 0 && room.Flow.AliveEnemies.Contains(_movedId) && room.LiveEnemies.Any(e => e.Enemy == _moved)
                       && _b.FirstFrame(RoomEventKind.WaveStarted, 1) < 0;
            })
            .End(Last);
    }
}

/// <summary>
/// Loading data again restarts the room: the enemies it spawned are removed, its resets, slots and history start over
/// and the flow is Open. Loading while the room acts on its events (from the Sealed event, raised together with the
/// first wave's start) drops the rest of them, so no enemy of the old flow spawns. The third run seals and spawns as new.
/// </summary>
public sealed class RoomLoadRestartsScenario : Scenario
{
    private const int Out = 100;
    private const int Restart = 130;
    private const int Last = 330;
    private readonly RoomBench _b = new();
    private readonly List<Enemy> _old = [];
    private AttackSlots? _oldSlots;
    private int _resetsBefore = -1;
    private bool _restartedClean;
    private int _sealedAfterRestart;
    private bool _secondLoadClean;

    public override string Name => "room_load_restarts";
    public override string ScenePath => RoomBench.Arena;

    private static RoomResource Data() => RoomBench.OneWave(("grunt", "A"), ("grunt", "B"));

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                RoomBench.Room(ctx).Load(Data());
                _b.Start(ctx, RoomBench.OnTrigger);
            }, "one wave of two grunts, spawning on the seal; the player on the trigger")
            .Check(Out - 1, "setup: sealed, both grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Out, ctx => RoomBench.Live(ctx)[0].Enemy.Reposition(RoomBench.At(ctx, new Vector3(0, 0, 14f))), "send a grunt out of the room, to count a reset")
            .At(Restart, ctx =>
            {
                var room = RoomBench.Room(ctx);
                _resetsBefore = room.Resets;
                _old.AddRange(room.SpawnedEnemies.Select(e => e.Enemy));
                _oldSlots = room.Slots;
                room.Load(Data());
                _restartedClean = room.Resets == 0 && !room.SpawnedEnemies.Any() && !room.LiveEnemies.Any() && room.History.Count == 0
                                  && room.Flow.Phase == RoomPhase.Open && !ReferenceEquals(_oldSlots, room.Slots)
                                  && room.EntryGate!.State == GateState.Open && _old.All(e => e.IsQueuedForDeletion());
                room.FlowEvent += e =>
                {
                    if (e.Kind != RoomEventKind.Sealed || ++_sealedAfterRestart != 1) return;
                    room.Load(Data());
                    _secondLoadClean = !room.SpawnedEnemies.Any() && room.Flow.Phase == RoomPhase.Open;
                };
            }, "load the data again; on the next seal, load it once more");
        _b.EveryFrame(s, Restart, Last, _ => { }, "record");
        s.Check(Restart + 1, "setup: a reset was counted before the restart", _ => _resetsBefore == 1)
            .Check(Restart + 1, "the restart removed the old enemies and started resets, slots, history and the flow over", _ => _restartedClean)
            .Check(Restart + 2, "the old enemies are gone", _ => _old.All(e => !GodotObject.IsInstanceValid(e)))
            .Check(Last, "loading from the Sealed event dropped the old flow's wave start", ctx =>
            {
                ctx.Log($"events {_b.EventsText()}; second load clean {_secondLoadClean}");
                return _sealedAfterRestart >= 2 && _secondLoadClean && _b.Events.Count(e => e.Event.Kind == RoomEventKind.WaveStarted && e.Frame > Restart) == 1;
            })
            .Check(Last, "the third run sealed and spawned its wave as new", ctx =>
            {
                var room = RoomBench.Room(ctx);
                var live = RoomBench.Live(ctx);
                ctx.Log($"phase {room.Flow.Phase}, wave {room.Flow.WaveIndex}, live {live.Count}, resets {room.Resets}");
                return room.Flow.Phase == RoomPhase.Sealed && room.Flow.WaveIndex == 0 && live.Count == 2 && live.All(e => !_old.Contains(e.Enemy)) && room.Resets == 0;
            })
            .End(Last);
    }
}

/// <summary>
/// A handler of <see cref="Room.EnemyReset"/> may restart the room: both of wave 1's grunts leave the room on the same
/// tick, the first reset's handler calls <c>Load</c>, and the room starts over with no error and no second reset raised.
/// </summary>
public sealed class RoomLoadFromResetHandlerScenario : Scenario
{
    private const int Out = 100;
    private const int Last = 160;
    private readonly RoomBench _b = new();
    private int _resetsSeen;
    private bool _loadedClean;

    public override string Name => "room_load_from_reset_handler";
    public override string ScenePath => RoomBench.Arena;

    private static RoomResource Data() => RoomBench.OneWave(("grunt", "A"), ("grunt", "B"));

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var room = RoomBench.Room(ctx);
                room.Load(Data());
                _b.Start(ctx, RoomBench.OnTrigger);
                room.EnemyReset += _ =>
                {
                    if (++_resetsSeen != 1) return;
                    room.Load(Data());
                    _loadedClean = !room.SpawnedEnemies.Any() && room.Flow.Phase == RoomPhase.Open;
                };
            }, "one wave of two grunts; a reset handler that restarts the room; the player on the trigger")
            .Check(Out - 1, "setup: sealed, both grunts stand", ctx =>
                RoomBench.Room(ctx).Flow.Phase == RoomPhase.Sealed && RoomBench.Live(ctx).Count == 2 && RoomBench.Live(ctx).All(e => !e.Enemy.IsSpawning))
            .At(Out, ctx =>
            {
                var live = RoomBench.Live(ctx);
                live[0].Enemy.Reposition(RoomBench.At(ctx, new Vector3(-1f, 0, 14f)));
                live[1].Enemy.Reposition(RoomBench.At(ctx, new Vector3(1f, 0, 14f)));
            }, "send both grunts out of the room on one tick");
        s.Check(Last, "the first reset restarted the room, and no reset was raised after it", ctx =>
            {
                ctx.Log($"resets seen {_resetsSeen}, loaded clean {_loadedClean}, resets now {RoomBench.Room(ctx).Resets}");
                return _resetsSeen == 1 && _loadedClean;
            })
            .End(Last);
    }
}

/// <summary>
/// A spawn point with another body standing on it (a body on the enemies layer, 0.6 m in radius, on spawn point A):
/// the enemy spawned there appears beside it, its own body (whatever its size) clear of the other's, not inside it.
/// </summary>
public abstract class RoomSpawnClearOfBodiesBase : Scenario
{
    private const float BlockerRadius = 0.6f;
    private const int Last = 160;
    private readonly RoomBench _b = new();
    private Vector3 _blockerAt;
    private float _gap = float.MinValue;

    /// <summary>The kind spawned on A.</summary>
    protected abstract string Kind { get; }

    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var room = RoomBench.Room(ctx);
            room.Load(RoomBench.OneWave((Kind, "A"), ("grunt", "B")));
            _b.Start(ctx, RoomBench.OnTrigger);
            _blockerAt = room.SpawnPointPosition("A")!.Value;
            var blocker = new StaticBody3D { Name = "Blocker", CollisionLayer = 1u << 4, CollisionMask = 0 };
            blocker.AddChild(new CollisionShape3D { Shape = new CylinderShape3D { Radius = BlockerRadius, Height = 2f }, Position = Vector3.Up });
            ctx.Scene.AddChild(blocker);
            blocker.GlobalPosition = _blockerAt;
            room.FlowEvent += e =>
            {
                if (e.Kind != RoomEventKind.WaveStarted || e.WaveIndex != 0) return;
                var spawn = e.Spawns.First(x => x.SpawnPointId == "A");
                var enemy = room.SpawnedEnemies.First(x => x.Id == spawn.EnemyId).Enemy;
                var radius = enemy.GetNode<CollisionShape3D>("Collision").Shape is CapsuleShape3D capsule ? capsule.Radius : 0f;
                _gap = EnemySetup.FlatDistance(enemy.GlobalPosition, _blockerAt) - BlockerRadius - radius;
            };
        }, "a body on spawn point A; the player on the trigger");
        s.Check(Last, "the enemy for A spawned with its body clear of the other body", ctx =>
            {
                ctx.Log($"gap between the {Kind}'s body and the other body {_gap:0.000} m");
                return _gap >= 0f && _gap < 1f;
            })
            .End(Last);
    }
}

public sealed class RoomSpawnClearOfBodiesScenario : RoomSpawnClearOfBodiesBase
{
    public override string Name => "room_spawn_clear_of_bodies";
    protected override string Kind => "grunt";
}

/// <summary>The heavy's body is 0.6 m in radius: its spot is kept clear by its own size.</summary>
public sealed class RoomSpawnHeavyClearOfBodiesScenario : RoomSpawnClearOfBodiesBase
{
    public override string Name => "room_spawn_heavy_clear_of_bodies";
    protected override string Kind => "heavy";
}

/// <summary>Two gates made from one mesh resource with different sizes: each shows a slab of its own size.</summary>
public sealed class RoomGateMeshesOwnSizeScenario : Scenario
{
    private readonly List<RoomGate> _gates = [];

    public override string Name => "room_gate_meshes_own_size";
    public override string ScenePath => RoomBench.Arena;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var shared = new BoxMesh();
            foreach (var (size, x) in new[] { (new Vector3(3.2f, 4f, 0.3f), 30f), (new Vector3(5f, 6f, 0.5f), 40f) })
            {
                var gate = new RoomGate { Name = $"Gate{_gates.Count}", Size = size, Position = new Vector3(x, 0, 30f) };
                gate.AddChild(new MeshInstance3D { Name = "Mesh", Mesh = shared });
                ctx.Scene.AddChild(gate);
                _gates.Add(gate);
            }
        }, "two gates sharing one box mesh, 3.2 x 4 and 5 x 6 m")
        .Check(1, "each gate's mesh has its own size", ctx =>
        {
            var sizes = _gates.Select(g => g.GetNode<MeshInstance3D>("Mesh").Mesh is BoxMesh box ? box.Size : Vector3.Zero).ToList();
            ctx.Log($"mesh sizes {string.Join(", ", sizes)}");
            return _gates.Zip(sizes).All(p => p.First.Size.IsEqualApprox(p.Second));
        })
        .End(2);
}
