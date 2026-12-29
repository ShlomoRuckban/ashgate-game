using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Run;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Items;
using Ashgate.Rooms;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.World;
using Godot;

namespace Ashgate.Dungeon;

/// <summary>
/// A dungeon run in the game, driving the engine-free <see cref="DungeonRunFlow"/>: the dungeon's rooms are the
/// <see cref="Room"/> children of "Rooms", in order (the last one is the final room). The run starts when a living
/// player overlaps the start trigger ("RunStart"): every player's combo max is reset and a new <see cref="RunState"/>
/// run starts (revives counted per run). A boss room (<see cref="BossRooms"/>) reports "entered" on its seal and
/// refills every player (<see cref="PlayerController.EnterBossRoom"/>), and clearing the final room ends the run. While
/// the run goes, every player's combo max goes into the run's tracker each tick. The run fails, for good, on the tick after
/// the tracker says every player is out, so a final clear on the last out's own tick still counts as a clear. The
/// results and run failed panels' buttons call <see cref="ReturnToTestRoom"/>; with <see cref="ReturnWhenEnded"/> on, the
/// player goes back on their own after <see cref="ReturnDelayTicks"/>. Leaving the dungeon in any way leaves the run.
/// EXP: every enemy that dies in a room while the run is running gives its kind's EXP to every player in the run, at once;
/// a cleared run gives each player its EXP (<see cref="RunExp"/>) once the grade is final, two ticks after the clear.
/// Reward chests: a cleared run's chests (<see cref="Chests"/>, rolled from <see cref="LootSeed"/> and the dungeon's chest table)
/// are claimed into each player's pending chests (<see cref="LootSession"/>) once the grade is final, or when the scene goes
/// before that; a failed run, or a dungeon with no chest table, gives none.
/// </summary>
public partial class DungeonRun : Node3D
{
    public const string DungeonScene = "res://scenes/dungeon/Dungeon.tscn";

    /// <summary>The rooms' parent; its <see cref="Room"/> children, in order, are the run's rooms.</summary>
    [Export] public NodePath RoomsPath { get; set; } = "Rooms";

    /// <summary>The rooms (under <see cref="RoomsPath"/>) that hold a boss.</summary>
    [Export] public NodePath[] BossRooms { get; set; } = [];

    /// <summary>The area a living player crosses to start the run.</summary>
    [Export] public NodePath StartTriggerPath { get; set; } = "RunStart";

    /// <summary>Whether the player is sent back on their own after the run ends (a results screen may take this over).</summary>
    [Export] public bool ReturnWhenEnded { get; set; } = true;

    /// <summary>World ticks from the run's end to the return.</summary>
    [Export(PropertyHint.Range, "0,3600,1,suffix:ticks")] public int ReturnDelayTicks { get; set; } = 120;

    [Export(PropertyHint.File, "*.tscn")] public string ReturnScene { get; set; } = "res://scenes/TestRoom.tscn";

    /// <summary>The dungeon's grade limits and rewards; the <see cref="GradeTuning"/> defaults without it.</summary>
    [Export] public GradeData? GradeData { get; set; }

    /// <summary>What each of the dungeon's reward chests holds (<c>config/loot/</c>, checked by <c>ItemLibrary</c>; a session override wins, <see cref="LootSession.ChestTableOf"/>). None, or a refused one: no chests.</summary>
    [Export] public Items.DropTableData? ChestTable { get; set; }

    private readonly List<Room> _rooms = [];
    private readonly List<RunEvent> _events = [];
    private readonly List<RunEvent> _history = [];
    private readonly List<string> _problems = [];
    private readonly List<(Room Room, Action<RoomEvent> Handler)> _hooks = [];
    private readonly List<(Room Room, Action<Enemy, long> Handler)> _killHooks = [];
    // Keyed by session record (PlayerController.PlayerId), where the EXP goes; the run knows each player by the same id.
    private readonly Dictionary<long, int> _levelAtStart = [];
    private readonly Dictionary<long, int> _killExp = [];
    private readonly Dictionary<long, int> _runExpPaid = [];
    private RunExp? _runExp;
    private RunChests? _chests;
    // Run player (its entity id, which is its PlayerId) to PlayerId, taken when the run starts.
    private readonly Dictionary<ulong, long> _roster = [];
    private DungeonRunFlow _flow = new(new DungeonRunData());
    private Area3D? _start;
    private long _returnTick = -1;
    private bool _returning;
    private RunTracker? _run;
    private GradeTuning _grades = new();
    private readonly List<string> _gradeProblems = [];

    /// <summary>The dungeon run in the current scene, if any.</summary>
    public static DungeonRun? Current { get; private set; }

    /// <summary>
    /// Set before the scene enters the tree when it is a networked dungeon's (<see cref="Ashgate.Online.WorldEntry.EnterDungeon"/>): the
    /// server decides the run, so here no run starts, its rooms stay quiet (<see cref="Room.Quiet"/>: no seal, no enemies), and
    /// nothing is granted (EXP, chests) until the server runs the dungeon's rooms (M8.6c).
    /// </summary>
    public bool Online { get; set; }

    public DungeonRunFlow Flow => _flow;

    public IReadOnlyList<Room> Rooms => _rooms;

    /// <summary>Every run event so far, in order.</summary>
    public IReadOnlyList<RunEvent> History => _history;

    /// <summary>Problems found reading the dungeon (each also pushed as a warning).</summary>
    public IReadOnlyList<string> Problems => _problems;

    /// <summary>The <see cref="RunState"/> run this dungeon started, or null before the start.</summary>
    public RunTracker? Run => _run;

    /// <summary>
    /// The run's loot seed (<see cref="Ashgate.Combat.Items.ItemSession.StartRun"/>: the one set for the next run, or drawn from
    /// the global RNG when the run starts), or null before the start. The run's ground drops roll from it.
    /// </summary>
    public ulong? LootSeed { get; private set; }

    /// <summary>
    /// The cleared run's reward chests, made on the clear with the roster from the run's start; null before the clear, for a
    /// failed run, or when the dungeon has no chest table.
    /// </summary>
    public RunChests? Chests => _chests;

    /// <summary>The world tick the chests were claimed on (-1 before).</summary>
    public long ChestsClaimedOnTick { get; private set; } = -1;

    /// <summary>The dungeon's grade rules (from <see cref="GradeData"/>, sanitized).</summary>
    public GradeTuning Grades => _grades;

    /// <summary>Problems found sanitizing <see cref="GradeData"/> (each also pushed as a warning).</summary>
    public IReadOnlyList<string> GradeProblems => _gradeProblems;

    /// <summary>Raised on the world tick the run starts, after the combo reset and <see cref="RunState.Start(SceneTree, long)"/>.</summary>
    public event Action<long>? RunStarted;

    /// <summary>Raised on the world tick the run ends (the final room cleared), after the tracker records the clear.</summary>
    public event Action<long>? RunEnded;

    /// <summary>
    /// Raised on the tick after every player went out, with the tick the last one did; also on a final clear the tracker
    /// refuses because the run had already failed. Every player is immune to hits from either end on.
    /// </summary>
    public event Action<long>? RunFailed;

    /// <summary>Raised when a player gets EXP from the run: the player, the amount, whether it is the run's EXP (else a kill's) and the world tick.</summary>
    public event Action<PlayerController, int, bool, long>? ExpGranted;

    /// <summary>The run's EXP <paramref name="player"/> got once the grade was final, or null before (or with no clear).</summary>
    public int? RunExpOf(PlayerController player) => _runExpPaid.TryGetValue(player.PlayerId, out var exp) ? exp : null;

    /// <summary>The kill EXP <paramref name="player"/> got in this run so far.</summary>
    public int KillExpOf(PlayerController player) => _killExp.GetValueOrDefault(player.PlayerId);

    /// <summary><paramref name="player"/>'s level when the run started, or null (not in the run).</summary>
    public int? LevelAtStart(PlayerController player) => _levelAtStart.TryGetValue(player.PlayerId, out var level) ? level : null;

    /// <summary>Raised on the world tick a boss room first seals with the player inside.</summary>
    public event Action<Room, long>? EnteredBossRoom;

    public override void _EnterTree() => Current = this;

    public override void _ExitTree()
    {
        // Leaving before the grade is final still hands the chests over: nothing in this run can change the grade any more.
        if (_run is { Outcome: RunOutcome.Cleared } run) ClaimChests(Math.Max(WorldClock.Tick, run.EndTick + 2));
        if (Current == this) Current = null;
        if (_run is not null && RunState.Current == _run) RunState.Leave();
        if (LootSeed is { } seed && LootSession.Current.RunSeed == seed) LootSession.Current.EndRun();
        foreach (var (room, handler) in _hooks)
            if (IsInstanceValid(room)) room.FlowEvent -= handler;
        _hooks.Clear();
        foreach (var (room, handler) in _killHooks)
            if (IsInstanceValid(room)) room.EnemyKilled -= handler;
        _killHooks.Clear();
    }

    public override void _Ready()
    {
        _problems.Clear();
        if (GetNodeOrNull(RoomsPath) is { } parent)
            _rooms.AddRange(parent.GetChildren().OfType<Room>());
        else
            _problems.Add($"no rooms node at '{RoomsPath}'");
        var bosses = new List<int>();
        foreach (var path in BossRooms ?? [])
        {
            var index = GetNodeOrNull(path) is Room room ? _rooms.IndexOf(room) : -1;
            if (index < 0) _problems.Add($"boss room '{path}' is not one of the dungeon's rooms");
            else bosses.Add(index);
        }
        var data = new DungeonRunData { RoomCount = _rooms.Count, BossRooms = bosses }.Sanitized(out var dataProblems);
        _problems.AddRange(dataProblems);
        _flow = new DungeonRunFlow(data);
        _start = GetNodeOrNull<Area3D>(StartTriggerPath);
        if (_start is null) _problems.Add($"no start trigger at '{StartTriggerPath}'; the run can't start");
        foreach (var p in _problems) GD.PushWarning($"[dungeon] {Name}: {p}");
        UseGrades(GradeData?.ToTuning() ?? new GradeTuning());
        if (GradeData is null) GD.PushWarning($"[dungeon] {Name}: no grade data; using the default grade limits");

        if (Online)
        {
            foreach (var room in _rooms) room.Quiet = true;
            return;
        }
        for (var i = 0; i < _rooms.Count; i++)
        {
            var index = i;
            Action<RoomEvent> handler = e => OnRoomEvent(index, e);
            _rooms[i].FlowEvent += handler;
            _hooks.Add((_rooms[i], handler));
            Action<Enemy, long> killed = OnEnemyKilled;
            _rooms[i].EnemyKilled += killed;
            _killHooks.Add((_rooms[i], killed));
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Online) return;
        var tick = WorldClock.Tick;
        if (_start is not null && !_flow.Started)
            foreach (var body in _start.GetOverlappingBodies())
                if (body is PlayerController player) _flow.PlayerPassedStart(player.IsLiving, tick, _events);
        RecordCombos(tick);
        // Judged only once the last out's tick is over: a final clear on that tick wins the tie, whatever ran first.
        if (_run is { Outcome: RunOutcome.Failed } && _flow.Running && tick > _run.EndTick) _flow.RunFailed(_run.EndTick, _events);
        Handle();
        ClaimRunExp(tick);
        ClaimChests(tick);
        if (_returnTick >= 0 && tick >= _returnTick && ReturnWhenEnded) ReturnToTestRoom();
    }

    /// <summary>
    /// The scene's run players (<see cref="Entities.RunPlayers"/>), one node per session record, so two nodes sharing a
    /// <see cref="PlayerController.PlayerId"/> never get EXP or chests twice: the second one is left out (and warned about).
    /// </summary>
    public IEnumerable<PlayerController> Players() => Entities.RunPlayers(GetTree());

    /// <summary>Gives <paramref name="player"/> <paramref name="exp"/> in their session record and applies the level's gains at once.</summary>
    private void Grant(PlayerController player, int exp, bool fromRun, long tick)
    {
        if (exp <= 0) return;
        SkillSession.For(player.PlayerId).Level.AddExp(exp);
        if (!fromRun) _killExp[player.PlayerId] = _killExp.GetValueOrDefault(player.PlayerId) + exp;
        player.ApplyLevelGains();
        ExpGranted?.Invoke(player, exp, fromRun, tick);
    }

    private void OnEnemyKilled(Enemy enemy, long tick)
    {
        foreach (var player in Players())
            Grant(player, RunExp.ForKill(_run, player.EntityId, enemy.KillExp, tick), false, tick);
    }

    /// <summary>Each player's run EXP, once the grade is final; <see cref="RunExp"/> pays each player once.</summary>
    private void ClaimRunExp(long tick)
    {
        if (_runExp is null || _run is null || !_run.IsGradeFinal(tick)) return;
        foreach (var player in Players())
        {
            var id = player.EntityId;
            if (_runExp.HasClaimed(id)) continue;
            var exp = _runExp.Claim(id, tick);
            if (!_runExp.HasClaimed(id)) continue;
            _runExpPaid[player.PlayerId] = exp;
            Grant(player, exp, true, tick);
        }
    }

    /// <summary>
    /// Every roster player's chests into their pending chests, once, when the grade is final on <paramref name="tick"/>
    /// (<see cref="RunChests.ClaimAll"/>), so a player who left the scene still gets theirs while their record is held; this
    /// claims once, so a server player saved and gone by then gets none.
    /// </summary>
    private void ClaimChests(long tick)
    {
        if (_chests is null || ChestsClaimedOnTick >= 0 || _run is null || !_run.IsGradeFinal(tick)) return;
        _chests.ClaimAll(tick, LootSession.Current.LoadedPendingChestsFor);
        ChestsClaimedOnTick = tick;
    }

    /// <summary>The cleared run's chests, or null when the dungeon has no chest table (or the roster is empty).</summary>
    private RunChests? MakeChests(RunTracker run)
    {
        if (LootSeed is not { } seed || _roster.Count == 0 || LootSession.ChestTableOf(ChestTable) is not { } table) return null;
        return new RunChests(run, _grades, table, LootSession.Current.Catalog, seed, _roster);
    }

    /// <summary>Swaps the grade rules (sanitized; problems are reported as warnings). Scenarios use it for small limits.</summary>
    public void UseGrades(GradeTuning tuning)
    {
        _grades = tuning.Sanitized(out var problems);
        _gradeProblems.Clear();
        _gradeProblems.AddRange(problems);
        foreach (var p in problems) GD.PushWarning($"[dungeon] {Name}: grades: {p}");
    }

    /// <summary>The grade <paramref name="player"/> would get if the run ended now (the HUD badge), or null outside a running run.</summary>
    public GradeReport? LiveGrade(PlayerController player) =>
        _run?.LiveGrade(player.EntityId, WorldClock.Tick, _grades);

    /// <summary><paramref name="player"/>'s grades for the cleared run, or null unless the run was cleared.</summary>
    public GradeReport? FinalGrade(PlayerController player) => _run?.FinalGrade(player.EntityId, _grades);

    private void MakePlayersImmune()
    {
        foreach (var node in GetTree().GetNodesInGroup(PlayerController.Group))
            if (node is PlayerController player) player.ImmuneAfterRun = true;
    }

    /// <summary>
    /// Every player's combo max into the run. Read before this tick's hits, so it holds the hits up to the tick before; the
    /// tracker takes a report on the tick after a clear, so the finishing blow's combo still counts.
    /// </summary>
    private void RecordCombos(long tick)
    {
        if (_run is null) return;
        foreach (var node in GetTree().GetNodesInGroup(ComboTracker.Group))
            if (node is ComboTracker combo) _run.RecordMaxCombo(combo.Counter.OwnerId, combo.Max, tick);
    }

    /// <summary>Leaves the dungeon for <see cref="ReturnScene"/> (once).</summary>
    public void ReturnToTestRoom()
    {
        if (_returning) return;
        _returning = true;
        var err = SceneCache.ChangeTo(GetTree(), ReturnScene);
        if (err != Error.Ok) GD.PushError($"[dungeon] {Name}: could not load {ReturnScene}: {err}");
    }

    private void OnRoomEvent(int room, RoomEvent e)
    {
        switch (e.Kind)
        {
            case RoomEventKind.Sealed:
                _flow.RoomSealed(room, e.Tick, _events);
                break;
            case RoomEventKind.Cleared:
                _flow.RoomCleared(room, e.Tick, _events);
                break;
            default:
                return;
        }
        Handle();
    }

    private void Handle()
    {
        if (_events.Count == 0) return;
        // Copied first: a handler may cause more events.
        var batch = _events.ToArray();
        _events.Clear();
        foreach (var e in batch)
        {
            _history.Add(e);
            switch (e.Kind)
            {
                case RunEventKind.Started:
                    foreach (var node in GetTree().GetNodesInGroup(ComboTracker.Group))
                        if (node is ComboTracker combo) combo.Counter.ResetRun();
                    // The run's loot generator first, so RunState.Started listeners already see it.
                    LootSeed = LootSession.Current.StartRun();
                    _run = RunState.Start(GetTree(), e.Tick);
                    _runExp = null;
                    _chests = null;
                    ChestsClaimedOnTick = -1;
                    _roster.Clear();
                    if (_run is not null)
                        foreach (var player in Players())
                            if (player.PlayerId >= 1 && _run.StatsOf(player.EntityId) is not null) _roster[player.EntityId] = player.PlayerId;
                    _levelAtStart.Clear();
                    _killExp.Clear();
                    _runExpPaid.Clear();
                    foreach (var player in Players()) _levelAtStart[player.PlayerId] = SkillSession.For(player.PlayerId).Level.Level;
                    RunStarted?.Invoke(e.Tick);
                    break;
                case RunEventKind.EnteredBossRoom:
                    foreach (var node in GetTree().GetNodesInGroup(PlayerController.Group))
                        if (node is PlayerController player) player.EnterBossRoom();
                    EnteredBossRoom?.Invoke(_rooms[e.RoomIndex], e.Tick);
                    break;
                case RunEventKind.Ended:
                    RecordCombos(e.Tick);
                    MakePlayersImmune();
                    // The tracker owns the outcome: a clear it refuses (the run already failed earlier) is a failure.
                    if (_run is not null && !_run.RecordCleared(e.Tick) && _run.Outcome == RunOutcome.Failed)
                    {
                        _returnTick = _run.EndTick + ReturnDelayTicks;
                        RunFailed?.Invoke(_run.EndTick);
                        break;
                    }
                    _returnTick = e.Tick + ReturnDelayTicks;
                    // The grades as they are at the clear; claimed once final (ClaimRunExp).
                    if (_run is not null)
                    {
                        _runExp = new RunExp(_run, _grades);
                        _chests = MakeChests(_run);
                    }
                    RunEnded?.Invoke(e.Tick);
                    break;
                case RunEventKind.Failed:
                    MakePlayersImmune();
                    _returnTick = e.Tick + ReturnDelayTicks;
                    RunFailed?.Invoke(e.Tick);
                    break;
            }
        }
    }
}
