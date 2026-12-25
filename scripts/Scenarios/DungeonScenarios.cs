using System;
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
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Rooms;
using Ashgate.Run;
using Ashgate.Testing;
using Ashgate.UI;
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
/// The results screen opens on the end, and its button sends the player back to the test room.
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
    private int _finalExitWatched;
    private string? _finalExitOpen;
    private readonly List<string> _exitsNotOpen = [];
    private int _resultsOpenFrame = -1;
    private int _returnPressFrame = -1;

    public override string Name => "dungeon_walkthrough";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _testRoom = ctx.Scene;
            // The final room's drops would hold the results panel back as a banner (the ground drop scenarios cover that).
            LootBench.NoDrops();
            var player = ctx.Get<PlayerController>("Player");
            player.GodMode = true;
            // 3.6 m in front of the archway's middle (2.2 m in front of its front face), facing it (south, +Z).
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
            .Check(Last, "each earlier room's exit gate was open when the next room sealed; the final room's stayed shut from its clear to the return", ctx =>
            {
                ctx.Log($"final exit watched on {_finalExitWatched} frames after the clear{(_finalExitOpen is null ? "" : $", {_finalExitOpen}")}"
                    + (_exitsNotOpen.Count > 0 ? $"; not open: {string.Join(", ", _exitsNotOpen)}" : ""));
                return _finalExitWatched > 100 && _finalExitOpen is null && _exitsNotOpen.Count == 0;
            })
            .Check(Last, "the results screen opened after the end, and its button sent the player back to the test room", ctx =>
            {
                ctx.Log($"results open on frame {_resultsOpenFrame}, button pressed on frame {_returnPressFrame}");
                var end = _runHistory.LastOrDefault(e => e.Kind == RunEventKind.Ended);
                return _resultsOpenFrame > _dungeonFrame && _returnPressFrame > _resultsOpenFrame && _backFrame > _returnPressFrame
                    && ctx.Tree.CurrentScene is { } scene && scene != _testRoom
                    && scene.SceneFilePath == DungeonBench.TestRoom && DungeonBench.PlayerIn(scene) is not null && end.Tick > 0;
            })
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
            var results = run.GetNode<RunResultsPanel>("RunResultsPanel");
            if (results.IsOpen && _resultsOpenFrame < 0)
            {
                _resultsOpenFrame = ctx.Frame;
                ctx.Screenshot("results");
            }
            // Pressed 2 s in, so the final room's exit gate is watched shut for a while after the clear.
            if (results.OffersReturn && results.OpenFrames >= 120 && _returnPressFrame < 0)
            {
                _returnPressFrame = ctx.Frame;
                results.ReturnButton.EmitSignal(BaseButton.SignalName.Pressed);
            }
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
                    if (history[i].Kind != RoomEventKind.Sealed) continue;
                    ctx.Screenshot($"{run.Rooms[r].Name}_sealed");
                    if (r > 0 && run.Rooms[r - 1].ExitGate is { } exit && exit.State != GateState.Open)
                        _exitsNotOpen.Add($"{run.Rooms[r - 1].Name} {exit.State}");
                }
            _seen[r] = history.Count;
        }
        if (!_roomEvents.Any(e => e.Room == run.Rooms.Count - 1 && e.Kind == RoomEventKind.Cleared)) return;
        _finalExitWatched++;
        var final = run.Rooms[^1];
        if (_finalExitOpen is null && final.ExitGate is { } last && (last.State != GateState.Closed || last.Progress < 1f || final.Flow.ExitGateOpen))
            _finalExitOpen = $"{last.State} {last.Progress:0.00}, flow says open {final.Flow.ExitGateOpen}, on frame {ctx.Frame}";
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
            var attacker = ctx.Get<PlayerController>("Player").AsEntityId();
            var combo = Combo(ctx);
            // An issued id: 1 is player 1's own id now, and hits on yourself never count.
            var target = Combat.Damage.EntityIdAuthority.FirstIssued + 1_000_000;
            for (var i = 0; i < 3; i++)
                combo.Counter.Register(new HitEvent(attacker, target, "scenario_hit", 1, HitOutcome.Hit, i), combo.PlayerTick);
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

/// <summary>
/// The player stack in the dungeon is wired: the player walks into the first room, and once wave 1 is in, a real left
/// click (the player turned to face the nearest grunt in reach) lands on a grunt, lowering its HP and raising the combo.
/// Then, with god mode off for one swing, a grunt's swing lands on the player's hurtbox and the player's HP drops by its damage.
/// </summary>
public sealed class DungeonFirstRoomRealHitScenario : Scenario
{
    private const int Last = 1500;
    private const float Reach = 1.8f;
    private const int TapEvery = 30;

    private readonly List<(int Frame, string Action)> _releases = [];
    private Action<HitEvent>? _listener;
    private ulong _playerId;
    private ulong _hurtboxTargetId;
    private int _waveFrame = -1;
    private int _tapFrame = -1000;
    private int _taps;
    private Enemy? _target;
    private int _hpBefore = -1;
    private int _comboBefore = -1;
    private HitEvent? _onEnemy;
    private int _onEnemyFrame = -1;
    private int _hpAfter = -1;
    private int _comboAfter = -1;
    private int _godOffFrame = -1;
    private HitEvent? _onPlayer;
    private int _onPlayerFrame = -1;
    private int _playerHpBefore = -1;
    private int _playerHpAfter = -1;

    public override string Name => "dungeon_first_room_real_hit";
    public override string ScenePath => DungeonRun.DungeonScene;

    private static PlayerController Player(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = Player(ctx);
            player.GodMode = true;
            _playerId = player.AsEntityId();
            // 0 (no target) if the player has no working hurtbox: then no hit can match.
            _hurtboxTargetId = player.GetNodeOrNull<Hurtbox>("Hurtbox")?.TargetId ?? 0;
            _listener = hit =>
            {
                if (_onEnemy is null && hit.AttackerId == _playerId && hit.Outcome == HitOutcome.Hit
                    && World.Entities.Find(hit.TargetId) is Enemy)
                {
                    _onEnemy = hit;
                    _onEnemyFrame = ctx.Frame;
                }
                if (_onPlayer is null && _godOffFrame >= 0 && hit.TargetId == _hurtboxTargetId && hit.AttackId == GruntBench.SwingId
                    && hit.Outcome == HitOutcome.Hit)
                {
                    _onPlayer = hit;
                    _onPlayerFrame = ctx.Frame;
                }
            };
            HitPipeline.Instance!.HitResolved += _listener;
        }, "god mode on, listen to resolved hits");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "fight");
        s.At(Last, _ =>
            {
                if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
            }, "stop listening")
            .Check(Last, "wave 1 came in after walking into the first room", ctx =>
            {
                ctx.Log($"wave 1 on frame {_waveFrame}; {_taps} left clicks, the first landed hit on frame {_onEnemyFrame}");
                return _waveFrame > 0;
            })
            .Check(Last, "a real left click landed on a grunt: its HP dropped and the combo went up", ctx =>
            {
                ctx.Log($"hit {_onEnemy?.AttackId} for {_onEnemy?.Damage}: grunt HP {_hpBefore} -> {_hpAfter}, combo {_comboBefore} -> {_comboAfter}");
                return _onEnemy is { } hit && _target is not null && hit.TargetId == _target.AsEntityId()
                    && _hpAfter >= 0 && _hpAfter < _hpBefore && _comboAfter > _comboBefore;
            })
            .Check(Last, "with god mode off, a grunt's swing landed on the player's hurtbox", ctx =>
            {
                ctx.Log($"god mode off on frame {_godOffFrame}, swing landed on frame {_onPlayerFrame} ({_onPlayer?.Damage} damage), god mode back {Player(ctx).GodMode}");
                return _hurtboxTargetId == _playerId && _onPlayer is not null && _onPlayerFrame > _godOffFrame && Player(ctx).GodMode;
            })
            .Check(Last, "the swing took its damage off the player's HP", ctx =>
            {
                ctx.Log($"player HP {_playerHpBefore} -> {_playerHpAfter} of {Player(ctx).Life.MaxHp}, swing {_onPlayer?.Damage} damage");
                return _onPlayer is { } hit && _playerHpBefore == Player(ctx).Life.MaxHp && _playerHpAfter >= 0
                    && _playerHpBefore - _playerHpAfter == hit.Damage && hit.Damage > 0;
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        RoomBench.SendReleases(ctx, _releases);
        var run = DungeonBench.Run(ctx);
        var room = run.Rooms[0];
        var player = Player(ctx);
        var combo = ctx.Get<ComboTracker>("ComboTracker");
        if (_waveFrame < 0)
        {
            if (!room.LiveEnemies.Any()) return;
            _waveFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveForward, false);
        }
        if (_onEnemy is null)
        {
            if (ctx.Frame - _tapFrame < TapEvery) return;
            var p = player.GlobalPosition;
            var nearest = room.LiveEnemies.Select(e => e.Enemy).Where(e => !e.IsSpawning)
                .OrderBy(e => DungeonBench.Flat(e.GlobalPosition, p)).FirstOrDefault();
            if (nearest is null || DungeonBench.Flat(nearest.GlobalPosition, p) > Reach) return;
            var to = nearest.GlobalPosition - p;
            player.Teleport(p, Mathf.Atan2(-to.X, -to.Z));
            _target = nearest;
            _hpBefore = nearest.Health.Hp;
            _comboBefore = combo.Count;
            _tapFrame = ctx.Frame;
            _taps++;
            RoomBench.TapNext(ctx, InputActions.AttackLeft, _releases);
            return;
        }
        if (_godOffFrame < 0)
        {
            // The frame after the hit resolved: read what it did, then let the next grunt swing land.
            _hpAfter = _target?.Health.Hp ?? -1;
            _comboAfter = combo.Count;
            _playerHpBefore = player.Life.Hp;
            player.GodMode = false;
            _godOffFrame = ctx.Frame;
            return;
        }
        if (_onPlayer is null || player.GodMode) return;
        // The frame after the swing resolved.
        _playerHpAfter = player.Life.Hp;
        player.GodMode = true;
    }
}

/// <summary>
/// The dungeon runs on the player-life run: before the start trigger there is no run and the HP bar shows the dungeon
/// player's HP; at the start <see cref="RunState.Current"/> is the dungeon's run, tracking the player with full revives.
/// A scripted hit takes 30 HP, then sealing the mid-boss room refills it. Leaving the dungeon leaves the run.
/// </summary>
public sealed class DungeonRunStateScenario : Scenario
{
    private const int Last = 700;
    private const int StrikeDamage = 30;

    private Node? _dungeon;
    private Hitbox? _strike;
    private ulong _playerId;
    private int _startFrame = -1;
    private string? _atStart;
    private bool _trackedAtStart;
    private int _maxHp = -1;
    private int _hpAfterHit = -1;
    private int _bossFrame = -1;
    private int _bossRoom = -1;
    private int _hpAtBoss = -1;
    private int _returnFrame = -1;
    private int _backFrame = -1;
    private bool _runLeft;

    public override string Name => "dungeon_run_state";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _dungeon = ctx.Scene;
            var run = DungeonBench.Run(ctx);
            var player = DungeonBench.PlayerIn(run)!;
            player.GodMode = true;
            _playerId = player.AsEntityId();
            _strike = LifeBench.Strike(ctx, "scenario_dungeon_strike", StrikeDamage);
            run.RunStarted += _ =>
            {
                _startFrame = ctx.Frame;
                var tracker = RunState.Current;
                var stats = tracker?.StatsOf(_playerId);
                _atStart = $"run {(tracker is null ? "none" : tracker == run.Run ? "the dungeon's" : "another")}, players {tracker?.Players.Count}, "
                    + $"revives left {stats?.RevivesLeft} of {tracker?.RevivesPerRun}";
                _trackedAtStart = tracker is not null && tracker == run.Run && tracker.Players.Count == 1 && stats is not null
                    && stats.RevivesLeft == tracker.RevivesPerRun && tracker.RevivesPerRun == player.Life.Tuning.RevivesPerRun;
            };
            run.EnteredBossRoom += (room, _) =>
            {
                if (_bossFrame >= 0) return;
                _bossFrame = ctx.Frame;
                _bossRoom = run.Rooms.ToList().IndexOf(room);
                _hpAtBoss = player.Life.Hp;
            };
        }, "god mode on, watch the run");
        s.Check(2, "no run before the start trigger; the HP bar shows the dungeon player's HP from their life data", ctx =>
        {
            var player = DungeonBench.PlayerIn(DungeonBench.Run(ctx))!;
            ctx.Log($"HP bar {LifeBench.Hud(ctx).Shown}, player {player.Life.Hp} / {player.Life.MaxHp}, life data {(player.LifeData is null ? "missing" : "set")}");
            return RunState.Current is null && player.LifeData is not null && LifeBench.Hud(ctx).Shown == (player.Life.Hp, player.Life.MaxHp);
        });
        s.Press(2, InputActions.MoveForward);
        for (var f = 2; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the run started on the dungeon's run state, tracking the player with full revives", ctx =>
            {
                ctx.Log($"started on frame {_startFrame}: {_atStart}");
                return _startFrame > 2 && _trackedAtStart;
            })
            .Check(Last, "the scripted hit took its damage", ctx =>
            {
                ctx.Log($"HP after the hit {_hpAfterHit} of {_maxHp}");
                return _maxHp > StrikeDamage && _hpAfterHit == _maxHp - StrikeDamage;
            })
            .Check(Last, "sealing the mid-boss room refilled the player's HP", ctx =>
            {
                ctx.Log($"boss room {_bossRoom} entered on frame {_bossFrame}, HP {_hpAtBoss}");
                return _bossRoom == DungeonBench.BossRooms[0] && _hpAtBoss == _maxHp;
            })
            .Check(Last, "leaving the dungeon left the run", ctx =>
            {
                ctx.Log($"return called on frame {_returnFrame}, test room on frame {_backFrame}");
                return _backFrame > _returnFrame && _returnFrame > 0 && _runLeft;
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var scene = ctx.Tree.CurrentScene;
        if (scene is null || !scene.IsNodeReady()) return;
        if (scene != _dungeon)
        {
            if (_backFrame >= 0 || scene.SceneFilePath != DungeonBench.TestRoom) return;
            _backFrame = ctx.Frame;
            _runLeft = RunState.Current is null;
            return;
        }
        if (_startFrame < 0) return;
        var run = (DungeonRun)scene;
        var player = DungeonBench.PlayerIn(run)!;
        _maxHp = player.Life.MaxHp;
        if (ctx.Frame == _startFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
        if (ctx.Frame == _startFrame + 5)
        {
            player.GodMode = false;
            LifeBench.HitNow(_strike!, player);
        }
        if (ctx.Frame == _startFrame + 6)
        {
            _hpAfterHit = player.Life.Hp;
            player.GodMode = true;
            // Straight onto the mid-boss room's entry trigger, facing into the room (-Z).
            var trigger = run.Rooms[DungeonBench.BossRooms[0]].GetNode<Node3D>("EntryTrigger").GlobalPosition;
            player.Teleport(trigger with { Y = 0 }, 0f);
        }
        if (_bossFrame >= 0 && _returnFrame < 0 && ctx.Frame >= _bossFrame + 5)
        {
            _returnFrame = ctx.Frame;
            run.ReturnToTestRoom();
        }
    }
}

/// <summary>
/// A dead player doesn't start the run: killed in the entrance hall and put on the start trigger, the run stays
/// unstarted while they lie there; revived where they lie, the run starts within a few frames, tracking them.
/// </summary>
public sealed class DungeonDeadPlayerNoStartScenario : Scenario
{
    private const int KillAt = 5;
    private const int PlaceAt = 10;
    private const int ReviveAt = 100;
    private const int Last = 130;

    private Hitbox? _kill;
    private bool _deadOnTrigger;
    private bool _startedWhileDead;
    private int _startFrame = -1;
    private bool _tracked;

    public override string Name => "dungeon_dead_player_no_start";
    public override string ScenePath => DungeonRun.DungeonScene;

    private static PlayerController Player(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            Player(ctx).GodMode = false;
            _kill = LifeBench.Strike(ctx, "scenario_dungeon_kill", 100_000);
        }, "god mode off, a killing hit ready");
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var player = Player(ctx);
                var start = ctx.Get<Area3D>("RunStart");
                if (ctx.Frame == KillAt) LifeBench.HitNow(_kill!, player);
                if (ctx.Frame == PlaceAt) player.Teleport(start.GlobalPosition with { Y = 0 }, 0f);
                if (ctx.Frame == PlaceAt + 5)
                    _deadOnTrigger = !player.IsLiving && LifeBench.Panel(ctx).IsOpen && start.OverlapsBody(player);
                if (ctx.Frame > PlaceAt && ctx.Frame <= ReviveAt) _startedWhileDead |= run.Flow.Started;
                if (ctx.Frame == ReviveAt) player.Revive();
                if (ctx.Frame > ReviveAt && run.Flow.Started && _startFrame < 0)
                {
                    _startFrame = ctx.Frame;
                    _tracked = RunState.Current is { } tracker && tracker == run.Run && tracker.StatsOf(player.AsEntityId()) is not null;
                }
            }, "watch");
        s.Check(Last, "the dead player lay on the start trigger with the revive panel open", _ => _deadOnTrigger)
            .Check(Last, "the run didn't start while they were dead", _ => !_startedWhileDead)
            .Check(Last, "revived there, the run started within 5 frames and tracks them", ctx =>
            {
                ctx.Log($"revived on frame {ReviveAt}, run started on frame {_startFrame}, tracked {_tracked}");
                return _startFrame > ReviveAt && _startFrame <= ReviveAt + 5 && _tracked;
            })
            .End(Last);
    }
}

/// <summary>
/// A dead player doesn't set off the archway: killed in the test room and put in the archway's trigger, the test room
/// stays loaded while they lie there; revived where they lie, the dungeon loads within a few frames.
/// </summary>
public sealed class ArchwayDeadPlayerStaysScenario : Scenario
{
    private const int KillAt = 5;
    private const int PlaceAt = 10;
    private const int ReviveAt = 100;
    private const int Last = 130;

    private Node? _testRoom;
    private PlayerController? _player;
    private Area3D? _trigger;
    private Hitbox? _kill;
    private bool _deadInTrigger;
    private bool _leftWhileDead;
    private int _dungeonFrame = -1;

    public override string Name => "archway_dead_player_stays";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _testRoom = ctx.Scene;
            _player = ctx.Get<PlayerController>("Player");
            _trigger = ctx.Get<Area3D>("DungeonArchway/Trigger");
            _player.GodMode = false;
            _kill = LifeBench.Strike(ctx, "scenario_archway_kill", 100_000);
        }, "god mode off, a killing hit ready");
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var scene = ctx.Tree.CurrentScene;
                if (scene != _testRoom)
                {
                    if (_dungeonFrame < 0 && scene is DungeonRun) _dungeonFrame = ctx.Frame;
                    if (ctx.Frame <= ReviveAt) _leftWhileDead = true;
                    return;
                }
                if (ctx.Frame == KillAt) LifeBench.HitNow(_kill!, _player!);
                if (ctx.Frame == PlaceAt) _player!.Teleport(_trigger!.GlobalPosition with { Y = 0 }, Mathf.Pi);
                if (ctx.Frame == PlaceAt + 5) _deadInTrigger = !_player!.IsLiving && _trigger!.OverlapsBody(_player);
                if (ctx.Frame == ReviveAt) _player!.Revive();
            }, "watch");
        s.Check(Last, "the dead player lay in the archway's trigger", _ => _deadInTrigger)
            .Check(Last, "the test room stayed loaded while they were dead", _ => !_leftWhileDead)
            .Check(Last, "revived there, the dungeon loaded within 5 frames", ctx =>
            {
                ctx.Log($"revived on frame {ReviveAt}, dungeon on frame {_dungeonFrame}");
                return _dungeonFrame > ReviveAt && _dungeonFrame <= ReviveAt + 5;
            })
            .End(Last);
    }
}

/// <summary>The entrance hall leaves room behind the player: the camera's arm is at its full length from the first frames.</summary>
public sealed class DungeonEntranceCameraClearScenario : Scenario
{
    private float _shortest = float.MaxValue;
    private float _target;

    public override string Name => "dungeon_entrance_camera_clear";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        for (var f = 1; f <= 30; f++)
            s.At(f, ctx =>
            {
                var rig = ctx.Get<ThirdPersonCamera>("PlayerCamera");
                _shortest = Mathf.Min(_shortest, rig.ArmLength);
                _target = rig.ZoomTarget;
            }, "watch the arm");
        s.Check(30, "the arm never pulled in", ctx =>
            {
                ctx.Log($"shortest arm {_shortest:0.00} m, zoom target {_target:0.00} m");
                return _target > 0f && _shortest >= _target - 0.05f;
            })
            .End(30);
    }
}

/// <summary>
/// Pins the archway's margin. Walking straight in from 12.6 m (facing south, in the opening's middle), a player who
/// comes to rest at z 13.9 is still in the test room 30 frames later. Walking on, the dungeon loads after the player
/// passes 13.9 and no later than 2 frames after they reach z 14.2.
/// </summary>
public sealed class ArchwayRecessThresholdScenario : Scenario
{
    private const int Last = 240;
    private const float StayZ = 13.9f;
    private const float LoadZ = 14.2f;

    /// <summary>
    /// W is let go this far before <see cref="StayZ"/>: the release reaches gameplay two ticks later and the player then
    /// slows to a stop, so letting go at 13.9 itself would carry them past it.
    /// </summary>
    private const float ReleaseLead = 0.36f;

    private int _releaseFrame = -1;
    private int _restFrame = -1;
    private float _restZ = float.NaN;
    private int _walkOnFrame = -1;
    private int _reachedLoadZ = -1;
    private int _loadFrame = -1;
    private float _zBeforeLoad = float.NaN;
    private float _lastZ;

    public override string Name => "archway_recess_threshold";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = ctx.Get<PlayerController>("Player");
            player.GodMode = true;
            player.Teleport(new Vector3(-7.5f, 0, 12.6f), Mathf.Pi);
            ctx.Get<ThirdPersonCamera>("PlayerCamera").SetLook(Mathf.Pi, Mathf.DegToRad(-15));
        }, "in front of the archway, facing it");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "walk in");
        s.Check(Last, "a player at rest at z 13.9 stays in the test room for 30 frames", ctx =>
            {
                ctx.Log($"W let go on frame {_releaseFrame}, at rest on frame {_restFrame} at z {_restZ:0.000}; walked on from frame {_walkOnFrame}");
                return _restFrame > 0 && Mathf.Abs(_restZ - StayZ) < 0.01f && _walkOnFrame >= _restFrame + 30
                    && (_loadFrame < 0 || _loadFrame > _walkOnFrame);
            })
            .Check(Last, "walking on, the dungeon loads past z 13.9 and within 2 frames of reaching z 14.2", ctx =>
            {
                ctx.Log($"loaded on frame {_loadFrame}, the player last seen at z {_zBeforeLoad:0.000}; z 14.2 reached on frame {_reachedLoadZ}");
                return _loadFrame > _walkOnFrame && _zBeforeLoad > StayZ
                    && (_reachedLoadZ < 0 || _loadFrame - _reachedLoadZ <= 2)
                    && ctx.Tree.CurrentScene?.SceneFilePath == DungeonRun.DungeonScene;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        if (_loadFrame >= 0) return;
        if (ctx.Tree.CurrentScene != ctx.Scene)
        {
            _loadFrame = ctx.Frame;
            _zBeforeLoad = _lastZ;
            return;
        }
        var player = ctx.Get<PlayerController>("Player");
        var z = player.GlobalPosition.Z;
        _lastZ = z;
        if (_releaseFrame < 0 && z >= StayZ - ReleaseLead)
        {
            _releaseFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveForward, false);
        }
        else if (_releaseFrame > 0 && _restFrame < 0 && ctx.Frame > _releaseFrame + 2 && player.Velocity.LengthSquared() < 1e-6f)
        {
            _restFrame = ctx.Frame;
            _restZ = z;
        }
        else if (_restFrame > 0 && _walkOnFrame < 0 && ctx.Frame >= _restFrame + 30)
        {
            _walkOnFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveForward, true);
        }
        if (_walkOnFrame > 0 && _reachedLoadZ < 0 && z >= LoadZ) _reachedLoadZ = ctx.Frame;
    }
}

/// <summary>
/// Brushing past the dungeon archway doesn't load the dungeon. First the player runs east along the south wall, 1.2 m off
/// it (where the first archway's trigger reached), and dodges: the recess's west side wall stops them at x -10.05, before
/// the opening. Then they run past the archway's front, dodging in front of the opening. The scene stays the test room.
/// </summary>
public sealed class ArchwayWallBrushStaysScenario : Scenario
{
    private const int Last = 200;

    private Vector3 _archway;
    private float _alongWallMaxX = float.MinValue;
    private float _pastFrontX = float.MinValue;

    public override string Name => "archway_wall_brush_stays";
    public override string ScenePath => DungeonBench.TestRoom;

    private static void Place(ScenarioContext ctx, Vector3 at)
    {
        // Facing east (+X), the camera behind.
        ctx.Get<PlayerController>("Player").Teleport(at, -Mathf.Pi / 2);
        ctx.Get<ThirdPersonCamera>("PlayerCamera").SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-15));
    }

    public override void Build(ScenarioScript s)
    {
        for (var f = 0; f <= Last; f++)
            s.At(f, ctx =>
            {
                if (ctx.Tree.CurrentScene != ctx.Scene) ScenarioContext.Fail($"frame {ctx.Frame}: the scene changed to {ctx.Tree.CurrentScene?.SceneFilePath}");
                var x = ctx.Get<PlayerController>("Player").GlobalPosition.X;
                if (ctx.Frame is >= 2 and <= 75) _alongWallMaxX = Mathf.Max(_alongWallMaxX, x);
                else if (ctx.Frame > 81) _pastFrontX = Mathf.Max(_pastFrontX, x);
            }, "still the test room");
        s.At(0, ctx =>
            {
                ctx.Get<PlayerController>("Player").GodMode = true;
                _archway = ctx.Get<Node3D>("DungeonArchway").GlobalPosition;
                // 1.2 m off the south wall, 5.5 m west of the archway's middle.
                Place(ctx, new Vector3(_archway.X - 5.5f, 0, TestRoomLayout.SouthWallFace - 1.2f));
            }, "along the wall, west of the archway")
            .Press(1, InputActions.MoveForward).Tap(35, InputActions.Dodge).Release(70, InputActions.MoveForward)
            .At(80, ctx => Place(ctx, new Vector3(_archway.X - 5.5f, 0, _archway.Z - 1.9f)), "in front of the archway, west of it")
            .Press(81, InputActions.MoveForward).Tap(112, InputActions.Dodge).Release(190, InputActions.MoveForward)
            .Check(Last, "the player ran along the wall up to the recess's side wall, then past the archway's front", ctx =>
            {
                ctx.Log($"archway x {_archway.X:0.00}; along the wall up to x {_alongWallMaxX:0.00}, past the front up to x {_pastFrontX:0.00}");
                return _alongWallMaxX > _archway.X - 2.8f && _pastFrontX > _archway.X + 3f;
            })
            .End(Last);
    }
}
