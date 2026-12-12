using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Run;
using Ashgate.Controls;
#if DEBUG
using Ashgate.Dev;
#endif
using Ashgate.Dungeon;
using Ashgate.Hits;
using Ashgate.Rooms;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The greybox dungeon (<c>scenes/dungeon/Dungeon.tscn</c>): five rooms along -Z (grunts, ranged, mid-boss, heavy,
/// final boss), the player in the entrance hall at z 22 facing them, the run's start trigger at z 16.5.
/// </summary>
internal static class DungeonBench
{
    public const string TestRoom = "res://scenes/TestRoom.tscn";

    public static readonly string[] RoomNames = ["Grunts", "Ranged", "MidBoss", "Heavy", "FinalBoss"];

    public static readonly int[] BossRooms = [2, 4];

    public static DungeonRun Run(ScenarioContext ctx) => ctx.Get<DungeonRun>(".");

    public static PlayerController? PlayerIn(Node scene) => scene.GetNodeOrNull<PlayerController>("Player");

    public static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();
}

#if DEBUG
/// <summary>
/// The task's walkthrough: from the test room the player walks through the archway into the dungeon, then straight on
/// through all five rooms with god mode, the dev "kill all enemies" hook killing each wave as it appears. Each room seals
/// once and is cleared once, in order, each before the next seals. The run starts once (at the start trigger, before the
/// first room seals) and ends once, on the final room's clear; the boss rooms each report "entered" once, on their seal.
/// Then the player is back in the test room.
/// </summary>
public sealed class DungeonWalkthroughScenario : Scenario
{
    private const int Last = 2200;

    private Node? _testRoom;
    private DungeonRun? _run;
    private int _dungeonFrame = -1;
    private int _backFrame = -1;
    private int _kills;
    private int _killCalls;
    private readonly List<RunEvent> _runHistory = [];
    private readonly List<(int Room, RoomEventKind Kind, long Tick)> _roomEvents = [];
    private readonly int[] _seen = new int[5];
    private string _roomNames = "";
    private float _maxDrift;

    public override string Name => "dungeon_walkthrough";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _testRoom = ctx.Scene;
            var player = ctx.Get<PlayerController>("Player");
            player.GodMode = true;
            // 3 m in front of the archway's trigger, facing it (south, +Z).
            var archway = ctx.Get<Node3D>("DungeonArchway").GlobalPosition;
            player.Teleport(archway with { Y = 0, Z = archway.Z - 3.6f }, Mathf.Pi);
            ctx.Get<ThirdPersonCamera>("PlayerCamera").SetLook(Mathf.Pi, Mathf.DegToRad(-15));
        }, "face the archway");
        s.Press(1, InputActions.MoveForward).Screenshot(1, "archway");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "watch");
        s.Release(Last - 5, InputActions.MoveForward);

        s.Check(Last, "the archway loaded the dungeon", ctx =>
            {
                ctx.Log($"dungeon on frame {_dungeonFrame}, rooms {_roomNames}, back in the test room on frame {_backFrame}");
                return _dungeonFrame > 0;
            })
            .Check(Last, "the dungeon's rooms are the five, in order", _ => _roomNames == string.Join(",", DungeonBench.RoomNames))
            .Check(Last, "every room sealed once and was cleared once, in order", ctx =>
            {
                ctx.Log(string.Join(", ", _roomEvents.Select(e => $"{DungeonBench.RoomNames[e.Room]} {e.Kind}@{e.Tick}")));
                var expected = Enumerable.Range(0, 5).SelectMany(r => new[] { (r, RoomEventKind.Sealed), (r, RoomEventKind.Cleared) }).ToList();
                return _roomEvents.Select(e => (e.Room, e.Kind)).SequenceEqual(expected);
            })
            .Check(Last, "the run started once and ended once, on the final room's clear", ctx =>
            {
                ctx.Log($"run: {string.Join(", ", _runHistory.Select(e => $"{e.Kind}{(e.RoomIndex >= 0 ? $" {e.RoomIndex}" : "")}@{e.Tick}"))}");
                var started = _runHistory.Where(e => e.Kind == RunEventKind.Started).ToList();
                var ended = _runHistory.Where(e => e.Kind == RunEventKind.Ended).ToList();
                var firstSeal = _roomEvents.FirstOrDefault(e => e.Kind == RoomEventKind.Sealed);
                var finalClear = _roomEvents.LastOrDefault(e => e.Kind == RoomEventKind.Cleared && e.Room == 4);
                return started.Count == 1 && ended.Count == 1 && _roomEvents.Count == 10
                    && started[0].Tick < firstSeal.Tick
                    && ended[0].Tick == finalClear.Tick && ended[0].RoomIndex == 4
                    && _runHistory[^1].Kind == RunEventKind.Ended;
            })
            .Check(Last, "each boss room reported 'entered' once, on its seal", _ =>
            {
                var entered = _runHistory.Where(e => e.Kind == RunEventKind.EnteredBossRoom).ToList();
                return entered.Select(e => e.RoomIndex).SequenceEqual(DungeonBench.BossRooms)
                    && entered.All(e => _roomEvents.Any(r => r.Room == e.RoomIndex && r.Kind == RoomEventKind.Sealed && r.Tick == e.Tick));
            })
            .Check(Last, "the kill hook killed every wave", ctx =>
            {
                ctx.Log($"{_kills} enemies killed in {_killCalls} calls; widest drift off the centre line {_maxDrift:0.00} m");
                // 5 + 7 + 1 + 7 + 1 enemies in the shipped room data.
                return _kills == 21;
            })
            .Check(Last, "back in the test room after the run", ctx =>
                _backFrame > _dungeonFrame && ctx.Tree.CurrentScene is { } scene && scene != _testRoom
                && scene.SceneFilePath == DungeonBench.TestRoom && DungeonBench.PlayerIn(scene) is not null)
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var scene = ctx.Tree.CurrentScene;
        if (scene is null || !scene.IsNodeReady()) return;
        if (scene is DungeonRun run)
        {
            if (_run is null)
            {
                _run = run;
                _dungeonFrame = ctx.Frame;
                _roomNames = string.Join(",", run.Rooms.Select(r => r.Name));
                DungeonBench.PlayerIn(run)!.GodMode = true;
                run.GetNode<ThirdPersonCamera>("PlayerCamera").SetLook(0f, Mathf.DegToRad(-15));
                ctx.Screenshot("entrance");
            }
            Record(run, ctx);
            if (run.Rooms.Any(r => r.LiveEnemies.Any()))
            {
                _kills += DevCheats.KillAllEnemies(ctx.Tree);
                _killCalls++;
                Record(run, ctx);
            }
            if (DungeonBench.PlayerIn(run) is { } player) _maxDrift = Mathf.Max(_maxDrift, Mathf.Abs(player.GlobalPosition.X));
            return;
        }
        if (_run is not null && _backFrame < 0 && scene != _testRoom && scene.SceneFilePath == DungeonBench.TestRoom)
        {
            _backFrame = ctx.Frame;
            ctx.Screenshot("back_in_test_room");
        }
    }

    /// <summary>Copies the run's and the rooms' new seal and clear events (the nodes go when the scene changes).</summary>
    private void Record(DungeonRun run, ScenarioContext ctx)
    {
        for (var i = _runHistory.Count; i < run.History.Count; i++) _runHistory.Add(run.History[i]);
        for (var r = 0; r < run.Rooms.Count && r < _seen.Length; r++)
        {
            var history = run.Rooms[r].History;
            for (var i = _seen[r]; i < history.Count; i++)
                if (history[i].Kind is RoomEventKind.Sealed or RoomEventKind.Cleared)
                {
                    _roomEvents.Add((r, history[i].Kind, history[i].Tick));
                    if (history[i].Kind == RoomEventKind.Sealed) ctx.Screenshot($"{run.Rooms[r].Name}_sealed");
                }
            _seen[r] = history.Count;
        }
    }
}
#endif

/// <summary>
/// Every spawn point of every room in the dungeon is reachable on the room's navigation mesh from the room's entry
/// trigger: the spot under it is on the mesh, and a path from the trigger ends on it without leaving the room.
/// </summary>
public sealed class DungeonSpawnsReachableScenario : Scenario
{
    /// <summary>How far (flat) the mesh's closest point, and the path's end, may be from a spawn point.</summary>
    private const float Reach = 0.25f;

    private readonly List<string> _problems = [];
    private int _checked;

    public override string Name => "dungeon_spawns_reachable";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.Check(5, "the navigation map is synced", ctx =>
                NavigationServer3D.MapGetIterationId(DungeonBench.Run(ctx).GetWorld3D().NavigationMap) > 0)
            .At(5, ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var map = run.GetWorld3D().NavigationMap;
                foreach (var room in run.Rooms)
                {
                    var trigger = room.GetNode<Node3D>("EntryTrigger").GlobalPosition with { Y = room.GlobalPosition.Y };
                    var from = NavigationServer3D.MapGetClosestPoint(map, trigger);
                    if (DungeonBench.Flat(from, trigger) > Reach) _problems.Add($"{room.Name}: the entry trigger is off the mesh");
                    foreach (var id in room.SpawnPointIds().OrderBy(i => i))
                    {
                        _checked++;
                        var to = room.SpawnPointPosition(id)!.Value;
                        var onMesh = NavigationServer3D.MapGetClosestPoint(map, to);
                        var path = NavigationServer3D.MapGetPath(map, from, to, true);
                        var why = DungeonBench.Flat(onMesh, to) > Reach ? $"off the mesh ({DungeonBench.Flat(onMesh, to):0.00} m)"
                            : path.Length == 0 ? "no path"
                            : DungeonBench.Flat(path[^1], to) > Reach ? $"the path ends {DungeonBench.Flat(path[^1], to):0.00} m short"
                            : path.Any(p => !room.Contains(p + Vector3.Up * 0.5f)) ? "the path leaves the room"
                            : null;
                        if (why is not null) _problems.Add($"{room.Name} spawn point {id}: {why}");
                    }
                }
            }, "path from each entry trigger to each spawn point")
            .Check(5, "every spawn point is reachable from its room's entry trigger", ctx =>
            {
                foreach (var p in _problems) ctx.Log(p);
                ctx.Log($"{_checked} spawn points in {DungeonBench.Run(ctx).Rooms.Count} rooms");
                return _checked > 0 && DungeonBench.Run(ctx).Rooms.Count == 5 && _problems.Count == 0;
            })
            .End(5);
    }
}

/// <summary>
/// Starting a run resets the combo counter's max: with a 3-hit max from before, walking from the entrance past the
/// run's start trigger starts the run, and on that tick the max is 0.
/// </summary>
public sealed class DungeonRunResetsComboScenario : Scenario
{
    private const int Last = 120;

    private int _startFrame = -1;
    private int _maxBeforeStart = -1;
    private int _maxAtStart = -1;

    public override string Name => "dungeon_run_resets_combo";
    public override string ScenePath => DungeonRun.DungeonScene;

    private static ComboTracker Combo(ScenarioContext ctx) => ctx.Get<ComboTracker>("ComboTracker");

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var attacker = ctx.Get<PlayerController>("Player").GetInstanceId();
            var combo = Combo(ctx);
            for (var i = 0; i < 3; i++)
                combo.Counter.Register(new HitEvent(attacker, 1, "scenario_hit", 1, HitOutcome.Hit, i), combo.PlayerTick);
        }, "land three hits");
        s.Check(1, "the combo max is 3 before the run", ctx => Combo(ctx).Max == 3 && !DungeonBench.Run(ctx).Flow.Started);
        s.Press(2, InputActions.MoveForward);
        for (var f = 2; f <= Last; f++)
            s.At(f, ctx =>
            {
                var started = DungeonBench.Run(ctx).Flow.Started;
                if (!started) _maxBeforeStart = Combo(ctx).Max;
                else if (_startFrame < 0)
                {
                    _startFrame = ctx.Frame;
                    _maxAtStart = Combo(ctx).Max;
                }
            }, "watch the start");
        s.Release(Last - 5, InputActions.MoveForward)
            .Check(Last, "the run started at the start trigger and reset the max", ctx =>
            {
                ctx.Log($"started on frame {_startFrame}; max {_maxBeforeStart} before, {_maxAtStart} at the start");
                var run = DungeonBench.Run(ctx);
                return _startFrame > 2 && _maxBeforeStart == 3 && _maxAtStart == 0
                    && run.History.Count(e => e.Kind == RunEventKind.Started) == 1;
            })
            .End(Last);
    }
}
