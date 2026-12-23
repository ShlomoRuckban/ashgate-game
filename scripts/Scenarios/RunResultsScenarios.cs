using System;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Run;
using Ashgate.Controls;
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
/// Helpers for the grade badge, results screen and run failed panel scenarios. They start in the dungeon: holding W from
/// frame 1 walks the player over the start trigger; the bench records the run's start, end and failure with their frames.
/// </summary>
internal sealed class ResultsBench
{
    public const int FinalRoom = 4;

    public int StartFrame { get; private set; } = -1;
    public long StartTick { get; private set; } = -1;
    public int EndFrame { get; private set; } = -1;
    public long EndTick { get; private set; } = -1;
    public int FailFrame { get; private set; } = -1;
    public long FailTick { get; private set; } = -1;

    /// <summary>The tracker's combo max for the local player when the run ended (before the late report).</summary>
    public int ComboAtEnd { get; private set; } = -1;

    public DungeonRun? Run { get; private set; }

    private readonly System.Collections.Generic.Dictionary<RunEndPanel, int> _shown = [];

    /// <summary>The scenario frame <paramref name="panel"/> was first seen open on (-1 before). Call every frame.</summary>
    public int ShownFrame(ScenarioContext ctx, RunEndPanel panel)
    {
        if (_shown.TryGetValue(panel, out var frame)) return frame;
        if (!panel.IsOpen) return -1;
        _shown[panel] = ctx.Frame;
        return ctx.Frame;
    }

    public static PlayerController Player(Node scene) => scene.GetNode<PlayerController>("Player");

    public static RunResultsPanel Results(Node scene) => scene.GetNode<RunResultsPanel>("RunResultsPanel");

    public static RunFailedPanel Failed(Node scene) => scene.GetNode<RunFailedPanel>("RunFailedPanel");

    public static GradeBadge Badge(Node scene) => scene.GetNode<GradeBadge>("GradeBadge");

    public static long Tick => (long)Engine.GetPhysicsFrames();

    public void Listen(ScenarioContext ctx)
    {
        // Drops in the final room would hold the results panel back as a banner; these scenarios time the panel itself.
        LootBench.NoDrops();
        var run = DungeonBench.Run(ctx);
        Run = run;
        var id = Player(run).GetInstanceId();
        run.RunStarted += tick => (StartFrame, StartTick) = (ctx.Frame, tick);
        run.RunEnded += tick =>
        {
            (EndFrame, EndTick) = (ctx.Frame, tick);
            ComboAtEnd = run.Run?.StatsOf(id)?.MaxCombo ?? -1;
        };
        run.RunFailed += tick => (FailFrame, FailTick) = (ctx.Frame, tick);
    }

    /// <summary>Lets go of W on the frame after the run starts (call every frame).</summary>
    public void ReleaseWalkAfterStart(ScenarioContext ctx)
    {
        if (StartFrame >= 0 && ctx.Frame == StartFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
    }

    /// <summary>Puts the player on a room's entry trigger, facing into it (-Z), so the room seals.</summary>
    public static void IntoRoom(DungeonRun run, int room)
    {
        var trigger = run.Rooms[room].GetNode<Node3D>("EntryTrigger").GlobalPosition;
        Player(run).Teleport(trigger with { Y = 0 }, 0f);
    }

    /// <summary>Kills the room's living enemies (scripted, attacker 0, so no combo). Returns how many died.</summary>
    public static int KillAll(Room room)
    {
        var killed = 0;
        foreach (var (_, enemy) in room.LiveEnemies.ToList())
            if (enemy.Kill(Tick)) killed++;
        return killed;
    }

    /// <summary>
    /// Call every frame with the final room's boss: puts the player in front of it once (<paramref name="met"/>) and takes
    /// it through its phases with scripted hits (<see cref="BossDrive"/>). True once its last phase has started (always
    /// true for an enemy that isn't a boss).
    /// </summary>
    public static bool InLastPhase(ScenarioContext ctx, Enemy enemy, ref bool met)
    {
        if (enemy.Boss is not { } core) return true;
        if (!met)
        {
            met = true;
            BossDrive.Meet(Player(ctx.Scene), enemy);
        }
        BossDrive.Step(enemy, BossDrive.LastPhase(enemy));
        return core.PhaseIndex == BossDrive.LastPhase(enemy);
    }

    /// <summary>The room's first living enemy that has finished spawning in, or null.</summary>
    public static Enemy? Standing(Room room) => room.LiveEnemies.Select(e => e.Enemy).FirstOrDefault(e => !e.IsSpawning && !e.IsDead);

    /// <summary>A scripted hitbox owned by the player (its hits count in the player's combo), off. Its damage is fixed once it is in the tree.</summary>
    public static Hitbox PlayerStrike(Node scene, string attackId, int damage = 1)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = damage, HitStopTicks = 0, StepsItself = true,
            Size = new Vector3(0.8f, 1.8f, 0.8f), Attacker = Player(scene),
        };
        scene.AddChild(hitbox);
        return hitbox;
    }

    /// <summary>Puts <paramref name="hitbox"/> on <paramref name="target"/>, live this tick only.</summary>
    public static void StrikeNow(Hitbox hitbox, Node3D target)
    {
        hitbox.GlobalPosition = target.GlobalPosition;
        hitbox.Activate(1);
    }
}

/// <summary>
/// The task's scripted run: the HUD badge shows the live grade once the run starts, and changes when the player takes damage
/// and when the clear time passes a limit (scenario grade limits: clear time S 400 to C 403 ticks, max combo S 3 to C 0,
/// damage taken S 0.1 to C 0.13 bars). When the final room is cleared the badge hides and the results screen shows, for each
/// category, the value and grade M4.6b's <see cref="GradeRules"/> give for the run's stats (clear time, combo 0, 30 damage of
/// the player's max HP, 0 revives), then the overall grade, EXP multiplier and chest count. Its button waits out its delay
/// and sends the player back to the test room, leaving the run.
/// </summary>
public sealed class RunGradeBadgeResultsScenario : Scenario
{
    private const int Last = 900;
    private const int StrikeDamage = 30;
    private const int LateLimit = 403;

    private static readonly GradeTuning Limits = new()
    {
        ClearTimeTicks = new GradeLimits(400, 401, 402, LateLimit),
        MaxCombo = new GradeLimits(3, 2, 1, 0),
        DamageTaken = new GradeLimits(0.1, 0.11, 0.12, 0.13),
    };

    private readonly ResultsBench _b = new();
    private Node? _dungeon;
    private Hitbox? _strike;
    private Grade? _beforeStart;
    private Grade? _atStart;
    private Grade? _afterHit;
    private Grade? _beforeLimit;
    private Grade? _afterLimit;
    private long _beforeLimitClear = -1;
    private long _afterLimitClear = -1;
    private int _changesAfterLimit = -1;
    private int _intoRoomFrame = -1;
    private int _kills;
    private string? _atEnd;
    private string? _rowsSeen;
    private string? _rowsExpected;
    private string? _stats;
    private bool _waitedOnDelay;
    private int _pressFrame = -1;
    private int _backFrame = -1;
    private bool _runLeft;

    public override string Name => "run_grade_badge_results";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _dungeon = ctx.Scene;
            _b.Listen(ctx);
            var run = DungeonBench.Run(ctx);
            run.UseGrades(Limits);
            // These tick-exact limits draw the whole-seconds warning on purpose; only a replaced value is a setup failure.
            if (!run.Grades.Equals(Limits)) ScenarioContext.Fail($"the scenario's grade limits were changed: {string.Join("; ", run.GradeProblems)}");
            ResultsBench.Player(run).GodMode = true;
            _strike = LifeBench.Strike(ctx, "scenario_results_strike", StrikeDamage);
        }, "god mode on, scenario grade limits");
        s.Press(1, InputActions.MoveForward);
        s.Check(2, "no badge before the run starts", ctx => ResultsBench.Badge(ctx.Scene) is { Shown: null, ShownText: "" });
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the badge showed the live grade from the start: A (clear S, combo C, damage S, revives S)", ctx =>
            {
                ctx.Log($"before start {_beforeStart}, at start {_atStart}, after the hit {_afterHit}, clear {_beforeLimitClear}: {_beforeLimit}, clear {_afterLimitClear}: {_afterLimit}");
                return _b.StartFrame > 0 && _beforeStart is null && _atStart == Grade.A;
            })
            .Check(Last, "a 30-damage hit (D on damage, capped at B) changed the badge to B", _ => _afterHit == Grade.B)
            .Check(Last, "the clear time passing its C limit changed the badge to C, and only these two changes happened", ctx =>
            {
                ctx.Log($"badge changes {_changesAfterLimit}");
                return _beforeLimit == Grade.B && _beforeLimitClear <= LateLimit - 3 && _afterLimit == Grade.C && _afterLimitClear > LateLimit
                    && _changesAfterLimit == 2;
            })
            .Check(Last, "the final room cleared and the run ended", ctx =>
            {
                ctx.Log($"into the final room on frame {_intoRoomFrame}, {_kills} killed, run ended on frame {_b.EndFrame} (tick {_b.EndTick}, started {_b.StartTick})");
                return _b.EndFrame > _intoRoomFrame && _intoRoomFrame > 0 && _kills >= 1;
            })
            .Check(Last, "on the end the badge hid and no panel showed yet; after the beat the results screen showed with the cursor and no gameplay input", ctx =>
            {
                ctx.Log($"at the end: {_atEnd}; shown on frame {_shownFrame}: {_atShow}");
                return _atEnd == "results False, failed False, badge hidden True"
                    && _atShow == "results True, failed False, gate True, reads keys False";
            })
            .Check(Last, "the run's stats are the scripted ones", ctx =>
            {
                ctx.Log(_stats ?? "no stats");
                return _stats is not null && _stats.StartsWith("ok", StringComparison.Ordinal);
            })
            .Check(Last, "the results screen shows the grades GradeRules gives for those stats", ctx =>
            {
                ctx.Log($"shown: {_rowsSeen}");
                ctx.Log($"expected: {_rowsExpected}");
                return _rowsSeen is not null && _rowsSeen == _rowsExpected;
            })
            .Check(Last, "the button waited out its delay; the screen stayed up until pressed, then sent the player back to the test room and out of the run", ctx =>
            {
                ctx.Log($"pressed on frame {_pressFrame} ({_pressFrame - _b.EndFrame} frames after the end), test room on frame {_backFrame}, run left {_runLeft}");
                return _waitedOnDelay && _shownFrame > 0 && _pressFrame == _shownFrame + PressAfterShown && _pressFrame - _b.EndFrame > 120
                    && _backFrame > _pressFrame && _runLeft;
            })
            .End(Last);
    }

    // The press lands well after the dungeon's old automatic return (120 ticks after the end), so a return without the button shows up.
    private const int PressAfterShown = 90;
    private int _shownFrame = -1;
    private string? _atShow;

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
        var run = (DungeonRun)scene;
        var badge = ResultsBench.Badge(run);
        var player = ResultsBench.Player(run);
        if (_b.StartFrame < 0)
        {
            _beforeStart = badge.Shown;
            return;
        }
        _b.ReleaseWalkAfterStart(ctx);
        var since = ctx.Frame - _b.StartFrame;
        var clear = ResultsBench.Tick - _b.StartTick;
        if (since == 3) _atStart = badge.Shown;
        if (since == 5)
        {
            player.GodMode = false;
            LifeBench.HitNow(_strike!, player);
        }
        if (since == 7)
        {
            player.GodMode = true;
            _afterHit = badge.Shown;
        }
        if (_beforeLimitClear < 0 && clear >= LateLimit - 8)
        {
            _beforeLimit = badge.Shown;
            _beforeLimitClear = clear;
        }
        if (_afterLimitClear < 0 && clear >= LateLimit + 6)
        {
            _afterLimit = badge.Shown;
            _afterLimitClear = clear;
            _changesAfterLimit = badge.Changes;
            ctx.Screenshot("badge");
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            _intoRoomFrame = ctx.Frame;
        }
        if (_intoRoomFrame > 0 && _b.EndFrame < 0) _kills += ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        if (_b.EndFrame < 0) return;

        var results = ResultsBench.Results(run);
        if (ctx.Frame - _b.EndFrame == 1)
            _atEnd = $"results {results.IsOpen}, failed {ResultsBench.Failed(run).IsOpen}, badge hidden {badge.Shown is null && badge.ShownText == ""}";
        _shownFrame = _b.ShownFrame(ctx, results);
        if (_shownFrame < 0) return;
        var after = ctx.Frame - _shownFrame;
        if (after == 0)
            _atShow = $"results {results.IsOpen}, failed {ResultsBench.Failed(run).IsOpen}, gate {UiInputGate.UiWantsCursor}, reads keys {LifeBench.Pi(ctx).ReadsKeys}";
        if (after == 3)
        {
            ctx.Screenshot("results");
            var stats = run.Run?.StatsOf(player.GetInstanceId());
            // Against the max HP when the hit landed (level 1); the run's EXP has raised it since.
            var damage = (double)StrikeDamage / player.Life.Tuning.MaxHp;
            _stats = stats is not null && stats.MaxCombo == 0 && Math.Abs(stats.DamageTaken - damage) < 1e-9 && stats.RevivesUsed == 0
                && run.Run!.Outcome == RunOutcome.Cleared && run.Run.EndTick == _b.EndTick
                ? $"ok: combo 0, damage {stats.DamageTaken:0.###}, revives 0, clear time {_b.EndTick - _b.StartTick}"
                : $"stats: combo {stats?.MaxCombo}, damage {stats?.DamageTaken}, revives {stats?.RevivesUsed}, outcome {run.Run?.Outcome}";
            var expected = GradeRules.Report(Limits.Sanitized(out _), new GradeInput(_b.EndTick - _b.StartTick, 0, damage, 0));
            _rowsSeen = Rows(results);
            _rowsExpected = string.Join("; ", new[] { GradeCategory.ClearTime, GradeCategory.MaxCombo, GradeCategory.DamageTaken, GradeCategory.RevivesUsed }
                    .Select(c => $"{RunResultsPanel.ValueText(c, expected.Values)} | {expected.For(c)}"))
                + $"; {RunResultsPanel.OverallText(expected.Overall)}"
                + $"; {RunResultsPanel.RewardText(expected.Reward, RunExp.Amount(Limits.Sanitized(out _).BaseExp, expected.Reward.ExpMultiplier), run.KillExpOf(player), false, false, withChests: run.Chests is null)}";
            // The literal text for three rows, so a formatter mistake can't hide behind comparing it with itself (the scripted
            // kill of the final boss gives its 100 kill EXP).
            if (results.RowText(GradeCategory.DamageTaken) != "15% of max HP | D" || results.RowText(GradeCategory.RevivesUsed) != "0 | S"
                || results.RewardLabel.Text != "EXP +270 (x0.9) + 100 from kills" || results.ChestsLabel.Text != "Reward chests (1)")
                _rowsSeen += " (literal rows differ)";
        }
        if (after == results.ButtonDelayFrames - 1)
        {
            _waitedOnDelay = results.IsOpen && results.ReturnButton.Disabled && !results.OffersReturn;
            results.ReturnButton.EmitSignal(BaseButton.SignalName.Pressed);
            _waitedOnDelay &= ctx.Tree.CurrentScene == _dungeon && results.ReturnedOnTick < 0;
        }
        if (after == PressAfterShown && results.OffersReturn)
        {
            _pressFrame = ctx.Frame;
            results.ReturnButton.EmitSignal(BaseButton.SignalName.Pressed);
        }
    }

    private static string Rows(RunResultsPanel results) =>
        string.Join("; ", new[] { GradeCategory.ClearTime, GradeCategory.MaxCombo, GradeCategory.DamageTaken, GradeCategory.RevivesUsed }
            .Select(results.RowText)) + $"; {results.OverallLabel.Text}; {results.RewardLabel.Text}";
}

/// <summary>
/// Running out of revives fails the run: with a 3-hit combo on a grunt in the first room, the player dies four times (the
/// fourth is "out"). On the tick after the out the run fails: the run failed panel opens over the revive panel ("No revives
/// left"), with no grade, and no results screen. Its button sends the player back to the test room. Walking through the
/// archway again starts a new run with 3 revives and the combo max back at 0.
/// </summary>
public sealed class RunFailedPanelScenario : Scenario
{
    private const int Last = 1500;
    private const int Deaths = 4;

    private readonly ResultsBench _b = new();
    private Node? _dungeon;
    private Hitbox? _kill;
    private Hitbox? _onGrunt;
    private int _comboHits;
    private int _lastComboHit = -1;
    private int _comboMaxInRun = -1;
    private bool _backInHall;
    private int _deaths;
    private int _outFrame = -1;
    private long _outTick = -1;
    private int _lastDeathFrame = -1;
    private int _hitFrame = -1;
    private string? _atFail;
    private bool _waitedOnDelay;
    private int _pressFrame = -1;
    private Node? _testRoom;
    private int _testRoomFrame = -1;
    private bool _runLeft;
    private Node? _secondDungeon;
    private int _secondStartFrame = -1;
    private string? _secondRun;

    public override string Name => "run_failed_panel";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _dungeon = ctx.Scene;
            _b.Listen(ctx);
            var player = ResultsBench.Player(ctx.Scene);
            player.GodMode = true;
            player.Died += () => { _deaths++; _lastDeathFrame = ctx.Frame; };
            player.WentOut += () => (_outFrame, _outTick) = (ctx.Frame, ResultsBench.Tick);
            _kill = LifeBench.Strike(ctx, "scenario_failed_kill", 100_000);
            _onGrunt = ResultsBench.PlayerStrike(ctx.Scene, "scenario_failed_combo");
        }, "god mode on, a killing hit and a player strike ready");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "a 3-hit combo was in the run before the deaths", ctx =>
            {
                ctx.Log($"combo hits {_comboHits}, tracker max {_comboMaxInRun}");
                return _comboHits == 3 && _comboMaxInRun == 3;
            })
            .Check(Last, "four deaths, the fourth out", ctx =>
            {
                ctx.Log($"deaths {_deaths}, out on frame {_outFrame}, last death on frame {_lastDeathFrame}");
                return _deaths == Deaths && _outFrame == _lastDeathFrame && _outFrame > 0;
            })
            .Check(Last, "the run failed on the tick after the out, stamped with the out's tick, and never ended as cleared", ctx =>
            {
                ctx.Log($"out on tick {_outTick}; failed on frame {_b.FailFrame} (tick {_b.FailTick}), ended frame {_b.EndFrame}");
                return _b.FailFrame == _outFrame + 1 && _b.EndFrame < 0 && _b.FailTick == _outTick && _outTick > 0;
            })
            .Check(Last, "after the beat the run failed panel opened over the revive panel, which hid under it, with no grade and no results screen", ctx =>
            {
                ctx.Log($"on the failure: {_beforeShow}; shown on frame {_failShownFrame}: {_atFail}");
                return _beforeShow == $"failed False, revive panel shown True, '{RevivePanel.DetailText(false, null)}'"
                    && _atFail == "failed True, results False, revive panel open True, shown False, badge hidden True, gate True, outcome Failed";
            })
            .Check(Last, "the button waited out its delay, then sent the player back to the test room and out of the run", ctx =>
            {
                ctx.Log($"pressed on frame {_pressFrame}, test room on frame {_testRoomFrame}, run left {_runLeft}");
                return _waitedOnDelay && _pressFrame > _b.FailFrame && _testRoomFrame > _pressFrame && _runLeft;
            })
            .Check(Last, "through the archway again, the next run starts with 3 revives and the combo max at 0", ctx =>
            {
                ctx.Log($"second run started on frame {_secondStartFrame}: {_secondRun}");
                return _secondRun == "new run True, revives left 3 of 3, used 0, combo max 0, tracker combo 0";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var scene = ctx.Tree.CurrentScene;
        if (scene is null || !scene.IsNodeReady()) return;
        if (scene == _dungeon)
        {
            InFirstDungeon(ctx, (DungeonRun)scene);
            return;
        }
        if (scene is DungeonRun second)
        {
            if (_secondDungeon is null) _secondDungeon = second;
            if (_secondStartFrame >= 0 || !second.Flow.Started) return;
            _secondStartFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveForward, false);
            var player = ResultsBench.Player(second);
            var stats = RunState.Current?.StatsOf(player.GetInstanceId());
            _secondRun = $"new run {RunState.Current is not null && RunState.Current == second.Run && RunState.Current != _b.Run?.Run}, "
                + $"revives left {stats?.RevivesLeft} of {RunState.Current?.RevivesPerRun}, used {stats?.RevivesUsed}, "
                + $"combo max {second.GetNode<ComboTracker>("ComboTracker").Max}, tracker combo {stats?.MaxCombo}";
            return;
        }
        if (scene.SceneFilePath != DungeonBench.TestRoom || _testRoom is not null) return;
        _testRoom = scene;
        _testRoomFrame = ctx.Frame;
        _runLeft = RunState.Current is null;
        // 3.6 m in front of the archway's middle, facing it, and walking in.
        var archway = scene.GetNode<Node3D>("DungeonArchway").GlobalPosition;
        scene.GetNode<PlayerController>("Player").Teleport(archway with { Y = 0, Z = archway.Z - 3.6f }, Mathf.Pi);
        scene.GetNode<ThirdPersonCamera>("PlayerCamera").SetLook(Mathf.Pi, Mathf.DegToRad(-15));
        ctx.SendNextFrame(InputActions.MoveForward, true);
    }

    private void InFirstDungeon(ScenarioContext ctx, DungeonRun run)
    {
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        var player = ResultsBench.Player(run);
        if (ctx.Frame == _b.StartFrame + 2) ResultsBench.IntoRoom(run, 0);
        if (_comboHits < 3)
        {
            if (ctx.Frame <= _lastComboHit + 3 || ResultsBench.Standing(run.Rooms[0]) is not { } grunt) return;
            ResultsBench.StrikeNow(_onGrunt!, grunt);
            _comboHits++;
            _lastComboHit = ctx.Frame;
            return;
        }
        if (!_backInHall)
        {
            if (ctx.Frame < _lastComboHit + 3) return;
            _comboMaxInRun = run.Run?.StatsOf(player.GetInstanceId())?.MaxCombo ?? -1;
            // Back in the entrance hall, away from the room's grunts, then god mode off for the deaths.
            player.Teleport(new Vector3(0, 0, 21), 0f);
            player.GodMode = false;
            _backInHall = true;
            return;
        }
        if (_b.FailFrame >= 0)
        {
            AfterFail(ctx, run);
            return;
        }
        if (_deaths >= Deaths) return;
        if (!player.IsLiving)
        {
            if (ctx.Frame == _lastDeathFrame + LifeBench.Panel(ctx).ButtonDelayFrames + 1 && player.Life.CanRevive) player.Revive();
            return;
        }
        if (player.IsInvulnerable || ctx.Frame <= _hitFrame + 1) return;
        LifeBench.HitNow(_kill!, player);
        _hitFrame = ctx.Frame;
    }

    private string? _beforeShow;
    private int _failShownFrame = -1;

    private void AfterFail(ScenarioContext ctx, DungeonRun run)
    {
        var failed = ResultsBench.Failed(run);
        var revive = LifeBench.Panel(ctx);
        if (ctx.Frame == _b.FailFrame + 1)
            _beforeShow = $"failed {failed.IsOpen}, revive panel shown {revive.Shown}, '{revive.DetailLabel.Text}'";
        _failShownFrame = _b.ShownFrame(ctx, failed);
        if (_failShownFrame < 0) return;
        var after = ctx.Frame - _failShownFrame;
        if (after == 1)
        {
            var badge = ResultsBench.Badge(run);
            _atFail = $"failed {failed.IsOpen}, results {ResultsBench.Results(run).IsOpen}, revive panel open {revive.IsOpen}, shown {revive.Shown}, "
                + $"badge hidden {badge.Shown is null}, gate {UiInputGate.UiWantsCursor}, outcome {run.Run?.Outcome}";
            ctx.Screenshot("run_failed");
        }
        if (after == failed.ButtonDelayFrames - 1)
        {
            _waitedOnDelay = failed.IsOpen && failed.ReturnButton.Disabled && !failed.OffersReturn;
            failed.ReturnButton.EmitSignal(BaseButton.SignalName.Pressed);
            _waitedOnDelay &= failed.ReturnedOnTick < 0;
        }
        if (after == failed.ButtonDelayFrames + 2 && failed.OffersReturn)
        {
            _pressFrame = ctx.Frame;
            failed.ReturnButton.EmitSignal(BaseButton.SignalName.Pressed);
        }
    }
}

/// <summary>
/// The Esc menu over the results screen: Esc opens the menu over it and Esc closes it again; the results screen is still
/// open, the cursor stays shown, the camera doesn't take the mouse back, and no gameplay input passes (D, a click, a dodge).
/// </summary>
public sealed class ResultsEscMenuScenario : Scenario
{
    private const int Last = 400;

    private readonly ResultsBench _b = new();
    private int _intoRoomFrame = -1;
    private string? _menuOpen;
    private string? _menuClosed;
    private string? _noInput;
    private Vector3 _restAt;

    public override string Name => "results_esc_menu";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            ResultsBench.Player(ctx.Scene).GodMode = true;
        }, "god mode on");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the run ended with the results screen open", ctx =>
            {
                ctx.Log($"ended on frame {_b.EndFrame}");
                return _b.EndFrame > _intoRoomFrame && _intoRoomFrame > 0;
            })
            .Check(Last, "Esc opened the menu over the results screen", ctx =>
            {
                ctx.Log($"menu: {_menuOpen}");
                return _menuOpen == "menu open True, top True, results open True";
            })
            .Check(Last, "Esc closed the menu; the results screen is still open, the cursor shown, the mouse not recaptured", ctx =>
            {
                ctx.Log($"closed: {_menuClosed}");
                return _menuClosed == "menu open False, results open True, gate True, wanted Visible, look blocked True";
            })
            .Check(Last, "no gameplay input passed: D gave no move, a click and a dodge reached no buffer, the player stayed put", ctx =>
            {
                ctx.Log($"input: {_noInput}");
                return _noInput == "reads keys False, move 0, buffer 0, moved False";
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2)
        {
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            _intoRoomFrame = ctx.Frame;
        }
        if (_intoRoomFrame > 0 && _b.EndFrame < 0) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        if (_b.EndFrame < 0) return;
        var results = ResultsBench.Results(run);
        var shown = _b.ShownFrame(ctx, results);
        if (shown < 0) return;
        var after = ctx.Frame - shown;
        var menu = SystemMenuScenario.Menu(ctx);
        var cam = ctx.Get<ThirdPersonCamera>("PlayerCamera");
        var pi = LifeBench.Pi(ctx);
        switch (after)
        {
            case 3: ctx.SendNextFrame(InputActions.SystemMenu, true); break;
            case 4: ctx.SendNextFrame(InputActions.SystemMenu, false); break;
            case 6:
                _menuOpen = $"menu open {menu.IsOpen}, top {menu.IsTop}, results open {results.IsOpen}";
                ctx.Screenshot("menu_over_results");
                break;
            case 8: ctx.SendNextFrame(InputActions.SystemMenu, true); break;
            case 9: ctx.SendNextFrame(InputActions.SystemMenu, false); break;
            case 12:
                _menuClosed = $"menu open {menu.IsOpen}, results open {results.IsOpen}, gate {UiInputGate.UiWantsCursor}, "
                    + $"wanted {cam.WantedMouseMode}, look blocked {cam.LookBlocked}";
                _restAt = ResultsBench.Player(run).GlobalPosition;
                ctx.SendNextFrame(InputActions.MoveRight, true);
                break;
            case 14: ctx.SendNextFrame(InputActions.AttackLeft, true); break;
            case 15: ctx.SendNextFrame(InputActions.AttackLeft, false); break;
            case 16: ctx.SendNextFrame(InputActions.Dodge, true); break;
            case 17: ctx.SendNextFrame(InputActions.Dodge, false); break;
            case 24:
                var moved = ResultsBench.Player(run).GlobalPosition.DistanceTo(_restAt) > 0.01f;
                _noInput = $"reads keys {pi.ReadsKeys}, move {(pi.Frame.Move == System.Numerics.Vector2.Zero ? 0 : 1)}, buffer {pi.Buffer.Count}, moved {moved}";
                ctx.SendNextFrame(InputActions.MoveRight, false);
                break;
        }
    }
}

/// <summary>
/// The finishing blow's combo counts: in the final room the boss is taken to its last phase by scripted hits (no
/// attacker, so no combo), then the player lands 59 one-damage hits on it and a 60th that kills it and so ends the run.
/// The results screen shows max combo 60 and grade S (the shipped limit), although the finishing hit's combo may reach
/// the run's tracker on the tick after the clear.
/// </summary>
public sealed class ResultsLastHitComboScenario : Scenario
{
    private const int Last = 1000;
    private const int Hits = 60;

    private readonly ResultsBench _b = new();
    private Hitbox? _strike;
    private Hitbox? _finisher;
    private Enemy? _target;
    private int _hits;
    private int _hitFrame = -1;
    private int _lastHitFrame = -1;
    private string? _shown;
    private bool _met;

    public override string Name => "results_last_hit_combo";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            ResultsBench.Player(ctx.Scene).GodMode = true;
            _strike = ResultsBench.PlayerStrike(ctx.Scene, "scenario_results_combo");
            // The resolver caps a hit at the HP left, so this one kills whatever is left.
            _finisher = ResultsBench.PlayerStrike(ctx.Scene, "scenario_results_finisher", 100_000);
        }, "god mode on, the player's strikes ready");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the shipped grade data loaded clean", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                ctx.Log($"grade data {(run.GradeData is null ? "missing" : "set")}, problems {run.GradeProblems.Count}");
                return run.GradeData is not null && run.GradeProblems.Count == 0 && run.Grades.MaxCombo.S == 60;
            })
            .Check(Last, "the 60th hit killed the last enemy and ended the run on its tick", ctx =>
            {
                ctx.Log($"{_hits} hits, last on frame {_lastHitFrame}; run ended on frame {_b.EndFrame}, the tracker's combo then {_b.ComboAtEnd}");
                return _hits == Hits && _b.EndFrame == _lastHitFrame && _target is { IsDead: true };
            })
            .Check(Last, "the results screen shows max combo 60, grade S", ctx =>
            {
                ctx.Log($"shown: {_shown}");
                return _shown == "60 | S, tracker 60";
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2) ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        if (_b.EndFrame >= 0)
        {
            var shown = _b.ShownFrame(ctx, ResultsBench.Results(run));
            if (shown < 0 || ctx.Frame != shown + 3) return;
            var tracker = run.Run?.StatsOf(ResultsBench.Player(run).GetInstanceId())?.MaxCombo;
            _shown = $"{ResultsBench.Results(run).RowText(GradeCategory.MaxCombo)}, tracker {tracker}";
            return;
        }
        if (_hits >= Hits || ctx.Frame <= _hitFrame + 1) return;
        _target ??= ResultsBench.Standing(run.Rooms[ResultsBench.FinalRoom]);
        if (_target is null || _target.IsDead) return;
        // The boss holds its HP at each phase's threshold, so it is taken to its last phase first (scripted, no combo).
        if (!ResultsBench.InLastPhase(ctx, _target, ref _met)) return;
        ResultsBench.StrikeNow(_hits == Hits - 1 ? _finisher! : _strike!, _target);
        _hits++;
        _hitFrame = ctx.Frame;
        if (_hits == Hits) _lastHitFrame = ctx.Frame;
    }
}

/// <summary>
/// A clear on the same tick as the last player's out counts as a clear (working assumption 15). With every revive already
/// used (recorded in the run's tracker), the player's out and the final room's last enemy dying land on one tick, the out
/// first: a scripted landed hit kills the player before the hit pipeline runs, which then resolves the player's finisher on
/// the boss, taken to its last phase first by scripted hits. The finisher's combo (1) still counts, though the player went out on that tick. The run ends as cleared: the results screen opens with the player's grades (3 revives used), the run failed panel
/// never opens, and the revive panel under it says "No revives left". The boss's kill EXP counts though the player went out
/// on that tick, and the clear's EXP is paid too.
/// </summary>
public sealed class ResultsClearOnLastOutTickScenario : Scenario
{
    private const int Last = 800;

    private readonly ResultsBench _b = new();
    private Enemy? _boss;
    private Hitbox? _finisher;
    private int _strikeFrame = -1;
    private int _outFrame = -1;
    private long _outTick = -1;
    private bool _outBeforeEnd;
    private bool _failedEverOpen;
    private string? _atEnd;
    private bool _met;

    public override string Name => "results_clear_on_last_out_tick";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            var player = ResultsBench.Player(ctx.Scene);
            player.GodMode = true;
            player.WentOut += () =>
            {
                (_outFrame, _outTick) = (ctx.Frame, ResultsBench.Tick);
                _outBeforeEnd = _b.EndFrame < 0;
            };
            _finisher = ResultsBench.PlayerStrike(ctx.Scene, "scenario_tie_finisher", 100_000);
        }, "god mode on, the player's finisher ready");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the out and the final clear came on one tick, the out first", ctx =>
            {
                ctx.Log($"strikes on frame {_strikeFrame}; out on frame {_outFrame} (tick {_outTick}, before the end {_outBeforeEnd}); "
                    + $"run ended on frame {_b.EndFrame} (tick {_b.EndTick}), failed on frame {_b.FailFrame}");
                return _outTick > 0 && _outTick == _b.EndTick && _outFrame == _strikeFrame && _b.EndFrame == _strikeFrame && _outBeforeEnd;
            })
            .Check(Last, "the run counts as cleared: the results screen opened and the run failed panel never did", ctx =>
            {
                ctx.Log($"at the end: {_atEnd}");
                return _b.FailFrame < 0 && !_failedEverOpen
                    && _atEnd == $"results True, report True, revives row '3 | C', combo row '1 | D', tracker combo 1, outcome Cleared, life Out, revive panel open True, shown False, '{RevivePanel.DetailText(false, null)}'";
            })
            .Check(Last, "the boss's kill EXP counted though the player went out on its tick, and the clear's EXP was paid", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var player = ResultsBench.Player(run);
                var total = Skills.SkillSession.For(player.PlayerId).Level.TotalExp;
                ctx.Log($"total EXP {total}, boss kill EXP {_boss?.KillExp}, kills {run.KillExpOf(player)}, run EXP {run.RunExpOf(player)}");
                return _boss is { KillExp: > 0 } boss && run.RunExpOf(player) is > 0 and var paid
                    && run.KillExpOf(player) == boss.KillExp && total == boss.KillExp + paid;
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        _failedEverOpen |= ResultsBench.Failed(run).IsOpen;
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        var player = ResultsBench.Player(run);
        if (ctx.Frame == _b.StartFrame + 2)
        {
            // Every revive used up: three deaths and revives recorded straight into the run.
            var id = player.GetInstanceId();
            for (var i = 0; i < run.Run!.RevivesPerRun; i++)
                if (!run.Run.RecordDied(id, ResultsBench.Tick) || !run.Run.RecordRevive(id, ResultsBench.Tick))
                    ScenarioContext.Fail("the run refused a scripted death or revive");
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        }
        if (_strikeFrame < 0 && ctx.Frame > _b.StartFrame + 2 && ResultsBench.Standing(run.Rooms[ResultsBench.FinalRoom]) is { } boss
            && ResultsBench.InLastPhase(ctx, boss, ref _met))
        {
            _boss = boss;
            player.GodMode = false;
            player.ApplyHit(new HitEvent(0, player.GetInstanceId(), "scenario_tie_kill", player.Life.Hp, HitOutcome.Hit, ResultsBench.Tick, new HitReaction(0, 0f, 1)));
            ResultsBench.StrikeNow(_finisher!, boss);
            _strikeFrame = ctx.Frame;
        }
        if (_b.EndFrame >= 0 && _b.ShownFrame(ctx, ResultsBench.Results(run)) is var shown && shown >= 0 && ctx.Frame == shown + 3)
        {
            var results = ResultsBench.Results(run);
            var revive = LifeBench.Panel(ctx);
            _atEnd = $"results {results.IsOpen}, report {results.Report is not null}, revives row '{results.RowText(GradeCategory.RevivesUsed)}', "
                + $"combo row '{results.RowText(GradeCategory.MaxCombo)}', tracker combo {run.Run?.StatsOf(player.GetInstanceId())?.MaxCombo}, "
                + $"outcome {run.Run?.Outcome}, life {player.Life.State}, revive panel open {revive.IsOpen}, shown {revive.Shown}, '{revive.DetailLabel.Text}'";
            ctx.Screenshot("results_while_out");
        }
    }
}

/// <summary>
/// The results screen waits a beat after the clear, so the killing blow's feedback plays first: it shows exactly
/// <see cref="RunEndPanel.ShowDelayTicks"/> (90) world ticks after the run ends. Until then it is hidden, it doesn't hold the
/// input gate and gameplay still reads keys. Its button's delay counts from when it shows: disabled for
/// <see cref="RunEndPanel.ButtonDelayFrames"/> (60) ticks, then it can be pressed.
/// </summary>
public sealed class ResultsAfterBeatScenario : Scenario
{
    private const int Last = 500;

    private readonly ResultsBench _b = new();
    private int _intoRoomFrame = -1;
    private string? _duringBeat;
    private bool _shownEarly;
    private bool _gateEarly;
    private bool _keysBlockedEarly;
    private long _firstSeenTick = -1;
    private long _firstOfferTick = -1;
    private bool _offeredEarly;

    public override string Name => "results_after_beat";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            ResultsBench.Player(ctx.Scene).GodMode = true;
        }, "god mode on");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the run ended", ctx =>
            {
                ctx.Log($"ended on frame {_b.EndFrame}, tick {_b.EndTick}");
                return _b.EndFrame > _intoRoomFrame && _intoRoomFrame > 0;
            })
            .Check(Last, "during the beat the results screen was hidden, the gate free and gameplay reading keys", ctx =>
            {
                ctx.Log($"during the beat: {_duringBeat}; shown early {_shownEarly}, gate early {_gateEarly}, keys blocked early {_keysBlockedEarly}");
                return _duringBeat == "results open False, shown at tick due True" && !_shownEarly && !_gateEarly && !_keysBlockedEarly;
            })
            .Check(Last, "it showed on the 90th tick after the end", ctx =>
            {
                var results = ResultsBench.Results(ctx.Scene);
                ctx.Log($"due on tick {results.ShowAtTick}, shown on tick {results.ShownOnTick}, first seen open on tick {_firstSeenTick} (end tick {_b.EndTick}, beat {results.ShowDelayTicks})");
                return results.ShowDelayTicks == 90 && results.ShownOnTick == _b.EndTick + 90 && _firstSeenTick == results.ShownOnTick + 1;
            })
            .Check(Last, "the button's delay counted from the show", ctx =>
            {
                var results = ResultsBench.Results(ctx.Scene);
                ctx.Log($"button first offered on tick {_firstOfferTick} (shown on tick {results.ShownOnTick}, delay {results.ButtonDelayFrames}), offered early {_offeredEarly}");
                return !_offeredEarly && _firstOfferTick == results.ShownOnTick + results.ButtonDelayFrames + 1;
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2)
        {
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            _intoRoomFrame = ctx.Frame;
        }
        if (_intoRoomFrame > 0 && _b.EndFrame < 0) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        if (_b.EndFrame < 0) return;
        var results = ResultsBench.Results(run);
        var tick = ResultsBench.Tick;
        if (ctx.Frame == _b.EndFrame + 1)
            _duringBeat = $"results open {results.IsOpen}, shown at tick due {results.ShowAtTick == _b.EndTick + 90}";
        if (tick <= _b.EndTick + 90)
        {
            _shownEarly |= results.IsOpen || results.Visible && results.ShownOnTick >= 0;
            _gateEarly |= UiInputGate.IsOpenBy(results) || UiInputGate.IsHeld;
            _keysBlockedEarly |= !LifeBench.Pi(ctx).ReadsKeys;
        }
        if (results.IsOpen && _firstSeenTick < 0)
        {
            _firstSeenTick = tick;
            ctx.Screenshot("results_after_beat");
        }
        if (_firstSeenTick < 0) return;
        if (results.OffersReturn && _firstOfferTick < 0) _firstOfferTick = tick;
        if (_firstOfferTick < 0 && results.OpenFrames < results.ButtonDelayFrames) _offeredEarly |= results.OffersReturn;
    }
}

/// <summary>
/// Hits still in flight when the run ends can't hurt the player: in the final room an enemy bolt is fired at the player
/// (god mode off), and the last enemy dies while the bolt is in the air. The bolt reaches the player after the clear and
/// takes no HP; the player stays alive and the revive panel never opens.
/// </summary>
public sealed class NoDamageAfterClearScenario : Scenario
{
    private const int Last = 400;
    private const float ShotDistance = 8f;

    private readonly ResultsBench _b = new();
    private ProjectileNode? _bolt;
    private int _fireFrame = -1;
    private int _killFrame = -1;
    private int _boltEndFrame = -1;
    private int _hpAtFire = -1;
    private readonly System.Collections.Generic.List<string> _playerHits = [];
    private bool _reviveOpened;
    private int _immuneAtEnd = -1;

    public override string Name => "no_damage_after_clear";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            var player = ResultsBench.Player(ctx.Scene);
            player.GodMode = true;
            DungeonBench.Run(ctx).RunEnded += _ => _immuneAtEnd = player.ImmuneAfterRun ? 1 : 0;
            var id = player.GetInstanceId();
            HitPipeline.Instance!.HitResolved += hit =>
            {
                if (hit.TargetId == id && hit.AttackId == RangedBench.BoltId) _playerHits.Add($"{hit.Outcome}@{ctx.Frame}");
            };
        }, "god mode on, watch the bolt's hits on the player");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the bolt was fired, the last enemy died while it flew, and the run ended then", ctx =>
            {
                ctx.Log($"fired on frame {_fireFrame}, enemy killed and run ended on frame {_killFrame} / {_b.EndFrame}, bolt ended on frame {_boltEndFrame}");
                return _fireFrame > 0 && _killFrame > _fireFrame && _b.EndFrame == _killFrame && _boltEndFrame > _killFrame;
            })
            .Check(Last, "the players were made immune on the end", _ => _immuneAtEnd == 1)
            .Check(Last, "the bolt reached the player after the clear and took nothing; the player is alive, no revive panel", ctx =>
            {
                var player = ResultsBench.Player(ctx.Scene);
                // The run's EXP can raise the level after the shot: max HP and HP rise by the same bonus, so that is taken off.
                var hp = player.Life.Hp - player.Life.MaxHpBonus;
                ctx.Log($"bolt hits on the player: {string.Join(", ", _playerHits)}; HP {player.Life.Hp} less level bonus {player.Life.MaxHpBonus} = {hp} (at the shot {_hpAtFire}), living {player.IsLiving}, revive panel opened {_reviveOpened}");
                return _playerHits.Count == 1 && !_playerHits[0].StartsWith(nameof(HitOutcome.Hit) + "@", StringComparison.Ordinal)
                    && hp == _hpAtFire && player.IsLiving && !_reviveOpened;
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        _reviveOpened |= LifeBench.Panel(ctx).IsOpen;
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        var player = ResultsBench.Player(run);
        if (ctx.Frame == _b.StartFrame + 2) ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        var room = run.Rooms[ResultsBench.FinalRoom];
        if (_fireFrame < 0)
        {
            if (ctx.Frame < _b.StartFrame + 4 || ResultsBench.Standing(room) is not { } boss) return;
            // A bolt from 8 m north of the player, aimed straight at them (+Z), cast by the room's last enemy.
            var attack = GD.Load<EnemyKindData>("res://config/enemies/ranged.tres").ToBrainTuning().Attacks[0];
            var at = player.GlobalPosition;
            var aim = new BodyPose(new System.Numerics.Vector2(at.X, at.Z - ShotDistance), Mathf.Pi);
            _bolt = ProjectileNode.Fire(run, attack, boss, Team.Enemies, aim, 0f);
            if (_bolt is null) ScenarioContext.Fail("the bolt didn't fire");
            _bolt.Ended += _ => _boltEndFrame = ctx.Frame;
            _hpAtFire = player.Life.Hp;
            player.GodMode = false;
            _fireFrame = ctx.Frame;
            return;
        }
        if (_killFrame < 0 && ctx.Frame == _fireFrame + 3)
        {
            if (_boltEndFrame >= 0) ScenarioContext.Fail("the bolt ended before the kill");
            ResultsBench.KillAll(room);
            _killFrame = ctx.Frame;
        }
    }
}

/// <summary>
/// The run's tracker owns the outcome: when it already failed (every player out, recorded straight into it a tick earlier)
/// and the final room is cleared after that, the clear is refused and the run counts as failed: the run failed panel
/// shows, the results screen never does. The failed run gives no EXP, not even for the kill that came after the failure.
/// </summary>
public sealed class RunClearAfterFailureFailsScenario : Scenario
{
    private const int Last = 300;

    private readonly ResultsBench _b = new();
    private int _scriptFrame = -1;
    private bool _resultsEverOpen;
    private int _failedShown = -1;
    private int _grants;

    public override string Name => "run_clear_after_failure_fails";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            DungeonBench.Run(ctx).ExpGranted += (_, _, _, _) => _grants++;
            ResultsBench.Player(ctx.Scene).GodMode = true;
        }, "god mode on");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the tracker failed a tick before the final clear, and the flow cleared", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                ctx.Log($"scripted on frame {_scriptFrame}; tracker {run.Run?.Outcome} ending tick {run.Run?.EndTick}; flow ended {run.Flow.Ended} on tick {run.Flow.EndTick}, failed {run.Flow.Failed}");
                return _scriptFrame > 0 && run.Run is { Outcome: RunOutcome.Failed } tracker && run.Flow.Ended && run.Flow.EndTick == tracker.EndTick + 1;
            })
            .Check(Last, "the refused clear raised the failure: the run failed panel showed and the results screen never opened", ctx =>
            {
                ctx.Log($"ended frame {_b.EndFrame}, failed frame {_b.FailFrame} (tick {_b.FailTick}), failed panel shown on frame {_failedShown}, results ever open {_resultsEverOpen}");
                return _b.EndFrame < 0 && _b.FailFrame == _scriptFrame && _failedShown > 0 && !_resultsEverOpen;
            })
            .Check(Last, "the failed run gave no EXP: none for the run and none for the kill after the failure", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var player = ResultsBench.Player(run);
                var total = Skills.SkillSession.For(player.PlayerId).Level.TotalExp;
                ctx.Log($"grants {_grants}, total EXP {total}, run EXP {run.RunExpOf(player)?.ToString() ?? "none"}");
                return _grants == 0 && total == 0 && run.RunExpOf(player) is null;
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        _resultsEverOpen |= ResultsBench.Results(run).IsOpen;
        _failedShown = _b.ShownFrame(ctx, ResultsBench.Failed(run));
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2) ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        if (_scriptFrame >= 0 || ResultsBench.Standing(run.Rooms[ResultsBench.FinalRoom]) is null) return;
        // Every revive used and the player out, stamped on the tick before; then the final room's enemy dies on this tick.
        var tracker = run.Run!;
        var id = ResultsBench.Player(run).GetInstanceId();
        var before = ResultsBench.Tick - 1;
        for (var i = 0; i < tracker.RevivesPerRun; i++)
            if (!tracker.RecordDied(id, before) || !tracker.RecordRevive(id, before)) ScenarioContext.Fail("the run refused a scripted death or revive");
        if (!tracker.RecordDied(id, before) || tracker.Outcome != RunOutcome.Failed) ScenarioContext.Fail("the scripted out didn't fail the run");
        ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        _scriptFrame = ctx.Frame;
    }
}

/// <summary>
/// The run ends with the Esc menu open: the menu keeps the top, and the results screen opens under it after the beat. Esc
/// closes the menu; the results screen is still open and the gate still held.
/// </summary>
public sealed class ResultsUnderOpenMenuScenario : Scenario
{
    private const int Last = 400;

    private readonly ResultsBench _b = new();
    private int _menuFrame = -1;
    private string? _underMenu;
    private string? _afterEsc;
    private int _shown = -1;

    public override string Name => "results_under_open_menu";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            ResultsBench.Player(ctx.Scene).GodMode = true;
        }, "god mode on");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the menu was open when the run ended", ctx =>
            {
                ctx.Log($"menu opened on frame {_menuFrame}, run ended on frame {_b.EndFrame}");
                return _menuFrame > 0 && _b.EndFrame > _menuFrame;
            })
            .Check(Last, "the results screen opened under the menu, which kept the top", ctx =>
            {
                ctx.Log($"results shown on frame {_shown}: {_underMenu}");
                return _underMenu == "menu open True, top True, results open True, top False";
            })
            .Check(Last, "Esc closed the menu; the results screen is still open and the gate held", ctx =>
            {
                ctx.Log($"after Esc: {_afterEsc}");
                return _afterEsc == "menu open False, results open True, gate held True";
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        var menu = SystemMenuScenario.Menu(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2)
        {
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            ctx.SendNextFrame(InputActions.SystemMenu, true);
        }
        if (ctx.Frame == _b.StartFrame + 3) ctx.SendNextFrame(InputActions.SystemMenu, false);
        if (_menuFrame < 0 && menu.IsOpen) _menuFrame = ctx.Frame;
        if (_menuFrame > 0 && _b.EndFrame < 0) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        if (_b.EndFrame < 0) return;
        var results = ResultsBench.Results(run);
        _shown = _b.ShownFrame(ctx, results);
        if (_shown < 0) return;
        var after = ctx.Frame - _shown;
        if (after == 1)
        {
            _underMenu = $"menu open {menu.IsOpen}, top {menu.IsTop}, results open {results.IsOpen}, top {results.IsTop}";
            ctx.Screenshot("results_under_menu");
            ctx.SendNextFrame(InputActions.SystemMenu, true);
        }
        if (after == 2) ctx.SendNextFrame(InputActions.SystemMenu, false);
        if (after == 5) _afterEsc = $"menu open {menu.IsOpen}, results open {results.IsOpen}, gate held {GateWatch.Held(ctx, 1)}";
    }
}

#if DEBUG
/// <summary>
/// The run ends with the dev console open: the console keeps the top and its focus, and the results screen opens under it
/// after the beat. Esc closes the console (and doesn't open the menu); the results screen is still open and the gate held.
/// </summary>
public sealed class ResultsUnderOpenConsoleScenario : Scenario
{
    private const int Last = 400;

    private readonly ResultsBench _b = new();
    private int _consoleFrame = -1;
    private string? _underConsole;
    private string? _afterEsc;
    private int _shown = -1;

    public override string Name => "results_under_open_console";
    public override string ScenePath => DungeonRun.DungeonScene;

    private static Dev.DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<Dev.DevConsole>("DevTools/DevConsole");

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            ResultsBench.Player(ctx.Scene).GodMode = true;
        }, "god mode on");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the console was open when the run ended", ctx =>
            {
                ctx.Log($"console opened on frame {_consoleFrame}, run ended on frame {_b.EndFrame}");
                return _consoleFrame > 0 && _b.EndFrame > _consoleFrame;
            })
            .Check(Last, "the results screen opened under the console, which kept the top and its focus", ctx =>
            {
                ctx.Log($"results shown on frame {_shown}: {_underConsole}");
                return _underConsole == "console open True, top True, focus True, results open True, top False";
            })
            .Check(Last, "Esc closed the console and didn't open the menu; the results screen is still open and the gate held", ctx =>
            {
                ctx.Log($"after Esc: {_afterEsc}");
                return _afterEsc == "console open False, menu open False, results open True, gate held True";
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        var console = Console(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        if (ctx.Frame == _b.StartFrame + 2)
        {
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            ctx.SendNextFrame(Dev.DevConsole.ToggleAction, true);
        }
        if (ctx.Frame == _b.StartFrame + 3) ctx.SendNextFrame(Dev.DevConsole.ToggleAction, false);
        if (_consoleFrame < 0 && console.IsOpen) _consoleFrame = ctx.Frame;
        if (_consoleFrame > 0 && _b.EndFrame < 0) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        if (_b.EndFrame < 0) return;
        var results = ResultsBench.Results(run);
        _shown = _b.ShownFrame(ctx, results);
        if (_shown < 0) return;
        var after = ctx.Frame - _shown;
        if (after == 1)
        {
            _underConsole = $"console open {console.IsOpen}, top {console.IsTop}, focus {console.InputField.HasFocus()}, results open {results.IsOpen}, top {results.IsTop}";
            SystemMenuScenario.Escape(true);
        }
        if (after == 2) SystemMenuScenario.Escape(false);
        if (after == 5)
            _afterEsc = $"console open {console.IsOpen}, menu open {SystemMenuScenario.Menu(ctx).IsOpen}, results open {results.IsOpen}, gate held {GateWatch.Held(ctx, 1)}";
    }
}
#endif

/// <summary>
/// Shown values round toward the worse grade, so a value never reads as a better grade than it got: with the shipped limits
/// (clear time S up to 18000 ticks, damage taken S up to 0.5 bars), 18000 ticks show 5:00 (S) and 18001 show 5:01 (A); half a
/// bar shows 50% (S, also when the sum of fractions lands a rounding error past it) and 0.5001 bars show 51% (A).
/// </summary>
public sealed class ResultsValueRoundingScenario : Scenario
{
    public override string Name => "results_value_rounding";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s) => s.Check(1, "values round toward the worse grade", ctx =>
    {
        var limits = DungeonBench.Run(ctx).Grades;
        string Row(long ticks, double damage, GradeCategory c)
        {
            var values = new GradeInput(ticks, 0, damage, 0);
            return $"{RunResultsPanel.ValueText(c, values)} {GradeRules.CategoryGrade(limits, c, c == GradeCategory.ClearTime ? ticks : damage)}";
        }
        var sumOfFractions = 0.0;
        for (var i = 0; i < 50; i++) sumOfFractions += 0.01;
        var shown = string.Join(", ",
            Row(18_000, 0, GradeCategory.ClearTime), Row(18_001, 0, GradeCategory.ClearTime), Row(17_940, 0, GradeCategory.ClearTime),
            Row(0, 0.5, GradeCategory.DamageTaken), Row(0, sumOfFractions, GradeCategory.DamageTaken), Row(0, 0.5001, GradeCategory.DamageTaken),
            Row(0, 0.15, GradeCategory.DamageTaken));
        ctx.Log(shown);
        return shown == "5:00 S, 5:01 A, 4:59 S, 50% of max HP S, 50% of max HP S, 51% of max HP A, 15% of max HP S";
    }).End(1);
}
