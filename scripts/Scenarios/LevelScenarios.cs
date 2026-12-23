using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared reads for the EXP and level scenarios.</summary>
internal static class LevelBench
{
    public static LevelHud Hud(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(LevelHud.Group) as LevelHud ?? throw new ScenarioFailure("no level HUD autoload");

    public static LevelTuning Levels => SkillCatalog.Current.Levels;

    public static PlayerSkills Record(PlayerController player) => SkillSession.For(player.PlayerId);

    /// <summary>The shipped player base max HP and MP, before level gains.</summary>
    public static (int Hp, int Mp) Base(PlayerController player) =>
        (player.Life.Tuning.MaxHp, Record(player).User.Mp.Tuning.MaxMp);
}

/// <summary>
/// A cleared run gives its EXP once the grade is final: the player walks into the dungeon, goes to the final room, takes the
/// boss to its last phase with scripted hits and kills it with a player finisher. The boss's kill EXP comes on the clear's
/// tick; the run's EXP (the dungeon's base EXP times the final overall grade's multiplier) comes once, two ticks after the
/// clear. The results screen shows that EXP with the multiplier, the kill EXP and the new level. The screen stays open for 300 more
/// frames without any further EXP.
/// </summary>
public sealed class RunExpOnFinalGradeScenario : Scenario
{
    private const int Last = 1100;
    private const int WaitAfterShown = 300;

    private readonly ResultsBench _b = new();
    private readonly List<(bool FromRun, int Exp, long Tick, long TotalAfter)> _grants = [];
    private Hitbox? _finisher;
    private Enemy? _boss;
    private bool _met;
    private int _finisherFrame = -1;
    private int _shownFrame = -1;
    private string? _shownText;
    private string? _expectedText;
    private long _totalAtShow = -1;
    private long _totalAtLast = -1;
    private bool _openAtLast;

    public override string Name => "run_exp_on_final_grade";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            var run = DungeonBench.Run(ctx);
            var player = ResultsBench.Player(run);
            player.GodMode = true;
            run.ExpGranted += (p, exp, fromRun, tick) => _grants.Add((fromRun, exp, tick, LevelBench.Record(p).Level.TotalExp));
            _finisher = ResultsBench.PlayerStrike(ctx.Scene, "scenario_exp_finisher", 100_000);
            if (LevelBench.Record(player).Level.TotalExp != 0) ScenarioContext.Fail("the player doesn't start at level 1 with no EXP");
        }, "god mode on, level 1, the player's finisher ready");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the finisher killed the boss and ended the run", ctx =>
            {
                ctx.Log($"finisher on frame {_finisherFrame}, run ended on frame {_b.EndFrame} (tick {_b.EndTick})");
                return _finisherFrame > 0 && _b.EndFrame == _finisherFrame && _boss is { IsDead: true };
            })
            .Check(Last, "the boss's kill EXP came on the clear's tick", ctx =>
            {
                ctx.Log($"grants: {string.Join("; ", _grants.Select(g => $"{(g.FromRun ? "run" : "kill")} {g.Exp} on tick {g.Tick}, total {g.TotalAfter}"))}");
                var kills = _grants.Where(g => !g.FromRun).ToList();
                return kills.Count == 1 && kills[0].Tick == _b.EndTick && kills[0].Exp == _boss!.KillExp && _boss.KillExp > 0;
            })
            .Check(Last, "the run's EXP came once, two ticks after the clear: base EXP times the final grade's multiplier", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var grade = run.FinalGrade(ResultsBench.Player(run));
                var expected = grade is null ? -1 : RunExp.Amount(run.Grades.BaseExp, grade.Reward.ExpMultiplier);
                var runs = _grants.Where(g => g.FromRun).ToList();
                ctx.Log($"overall {grade?.Overall}, base {run.Grades.BaseExp} x {grade?.Reward.ExpMultiplier} = {expected}; run grants {runs.Count}");
                return runs.Count == 1 && runs[0].Tick == _b.EndTick + 2 && runs[0].Exp == expected && expected > 0
                    && run.RunExpOf(ResultsBench.Player(run)) == expected;
            })
            .Check(Last, "the level holds exactly the kill and run EXP", ctx =>
            {
                ctx.Log($"total EXP at the end {_totalAtLast}, granted {_grants.Sum(g => g.Exp)}");
                return _totalAtLast == _grants.Sum(g => (long)g.Exp) && _grants.Count == 2;
            })
            .Check(Last, "the results screen shows the run's EXP with the multiplier and the new level", ctx =>
            {
                ctx.Log($"shown '{_shownText}', expected '{_expectedText}'");
                return _shownText is not null && _shownText == _expectedText;
            })
            .Check(Last, $"{WaitAfterShown} frames later the screen is still open and no more EXP came", ctx =>
            {
                ctx.Log($"open {_openAtLast}; total at show {_totalAtShow}, at the end {_totalAtLast}");
                return _openAtLast && _totalAtShow == _totalAtLast && _shownFrame > 0;
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        var player = ResultsBench.Player(run);
        if (ctx.Frame == _b.StartFrame + 2) ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        if (_b.EndFrame >= 0)
        {
            var results = ResultsBench.Results(run);
            _shownFrame = _b.ShownFrame(ctx, results);
            if (_shownFrame < 0) return;
            if (ctx.Frame == _shownFrame + 3)
            {
                ctx.Screenshot("results_exp");
                var level = LevelBench.Record(player).Level;
                _totalAtShow = level.TotalExp;
                _shownText = $"{results.RewardLabel.Text} | {results.LevelLabel.Text}";
                var grade = run.FinalGrade(player);
                _expectedText = grade is null
                    ? "no grade"
                    : $"{RunResultsPanel.RewardText(grade.Reward, RunExp.Amount(run.Grades.BaseExp, grade.Reward.ExpMultiplier), _boss!.KillExp, false, false, withChests: run.Chests is null)} | {RunResultsPanel.LevelText(level.Level, 1)}";
                // The kill EXP named literally, so the line can't drop it and still match a text built the same way.
                if (!results.RewardLabel.Text.Contains($"+ {_boss!.KillExp} from kills")) _shownText += " (kill EXP not named)";
            }
            if (ctx.Frame == _shownFrame + WaitAfterShown || ctx.Frame == Last)
            {
                _totalAtLast = LevelBench.Record(player).Level.TotalExp;
                _openAtLast = results.IsOpen;
            }
            return;
        }
        if (_finisherFrame >= 0) return;
        _boss ??= ResultsBench.Standing(run.Rooms[ResultsBench.FinalRoom]);
        if (_boss is null || _boss.IsDead) return;
        // The boss holds its HP at each phase's threshold, so it is taken to its last phase first (scripted, no kill).
        if (!ResultsBench.InLastPhase(ctx, _boss, ref _met)) return;
        ResultsBench.StrikeNow(_finisher!, _boss);
        _finisherFrame = ctx.Frame;
    }
}

/// <summary>
/// Kill EXP: in a run, the player is 5 EXP short of level 2 with MP at 50 when a grunt dies to a player strike. On the kill
/// the grunt's EXP is in at once: level 2, max HP and MP raised by level 2's gains from the level data, HP and MP raised by
/// the same amounts. The HUD shows the new level, the level-up notice and the raised HP and MP.
/// </summary>
public sealed class KillExpLevelUpScenario : Scenario
{
    private const int Last = 600;
    private const int MpBefore = 50;

    private readonly ResultsBench _b = new();
    private Hitbox? _strike;
    private Enemy? _grunt;
    private int _strikeFrame = -1;
    private int _killFrame = -1;
    private string? _atKill;
    private string? _expectedAtKill;
    private string? _hudAfter;
    private string? _expectedHud;

    public override string Name => "kill_exp_level_up";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Listen(ctx);
            var run = DungeonBench.Run(ctx);
            ResultsBench.Player(run).GodMode = true;
            _strike = ResultsBench.PlayerStrike(ctx.Scene, "scenario_kill_exp", 100_000);
            run.Rooms[0].EnemyKilled += (enemy, _) => OnKilled(ctx, enemy);
        }, "god mode on, the player's strike ready");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "a player strike killed a grunt during the run", ctx =>
            {
                ctx.Log($"strike on frame {_strikeFrame}, killed on frame {_killFrame}, run started frame {_b.StartFrame}");
                return _killFrame == _strikeFrame && _killFrame > _b.StartFrame && _b.StartFrame > 0 && _grunt is { IsDead: true };
            })
            .Check(Last, "on the kill the grunt's EXP was in: level 2, max HP and MP raised by the level data, HP and MP by the same", ctx =>
            {
                ctx.Log($"at the kill: {_atKill}");
                ctx.Log($"expected:    {_expectedAtKill}");
                return _atKill is not null && _atKill == _expectedAtKill;
            })
            .Check(Last, "the HUD shows level 2, the level-up notice and the raised HP and MP", ctx =>
            {
                ctx.Log($"HUD: {_hudAfter}");
                ctx.Log($"expected: {_expectedHud}");
                return _hudAfter is not null && _hudAfter == _expectedHud;
            })
            .End(Last);
    }

    private void OnKilled(ScenarioContext ctx, Enemy enemy)
    {
        if (enemy != _grunt || _killFrame >= 0) return;
        _killFrame = ctx.Frame;
        var player = ResultsBench.Player(DungeonBench.Run(ctx));
        var record = LevelBench.Record(player);
        var (hp, mp) = LevelBench.Base(player);
        var levels = LevelBench.Levels;
        _atKill = $"level {record.Level.Level}, EXP {record.Level.Exp}, HP {player.Life.Hp}/{player.Life.MaxHp}, MP {record.User.Mp.Current}/{record.User.Mp.Max}";
        _expectedAtKill = $"level 2, EXP 0, HP {hp + levels.MaxHpBonusAt(2)}/{hp + levels.MaxHpBonusAt(2)}, "
            + $"MP {MpBefore + levels.MaxMpBonusAt(2)}/{mp + levels.MaxMpBonusAt(2)}";
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_b.StartFrame < 0) return;
        _b.ReleaseWalkAfterStart(ctx);
        var player = ResultsBench.Player(run);
        if (ctx.Frame == _b.StartFrame + 2) ResultsBench.IntoRoom(run, 0);
        if (_killFrame >= 0)
        {
            if (ctx.Frame != _killFrame + 2) return;
            ctx.Screenshot("level_up");
            var hud = LevelBench.Hud(ctx);
            var hp = LifeBench.Hud(ctx);
            _hudAfter = $"{hud.ShownLevelText} | {hud.NoticeShown} | {hp.ShownText} | {hp.ShownMpText}";
            var level = LevelBench.Record(player);
            _expectedHud = $"{LevelHud.LevelText(2)} | {LevelHud.NoticeText(2)} | {HpHud.Text(player.Life.MaxHp, player.Life.MaxHp)} | "
                + HpHud.MpText(level.User.Mp.Current, level.User.Mp.Max);
            return;
        }
        if (_strikeFrame >= 0) return;
        var grunt = ResultsBench.Standing(run.Rooms[0]);
        if (grunt is null) return;
        _grunt = grunt;
        var record = LevelBench.Record(player);
        record.Level.SetLevel(1, record.Level.ExpToNext - grunt.KillExp);
        record.User.Mp.Set(MpBefore);
        if (grunt.KillExp <= 0 || record.Level.Level != 1) ScenarioContext.Fail($"setup: grunt EXP {grunt.KillExp}, level {record.Level.Level}");
        ResultsBench.StrikeNow(_strike!, grunt);
        _strikeFrame = ctx.Frame;
    }
}

#if DEBUG
/// <summary>
/// The debug console's level commands: <c>exp</c> with EXP that crosses two levels raises the level twice and gives two
/// points (the HUD shows level 3 and one level-up notice); <c>learn</c> past the earned points says what it owes; <c>level 10</c>
/// then gives the points for level 10 in the skill window and max HP and MP from the level data, HP and MP full.
/// </summary>
public sealed class LevelConsoleScenario : Scenario
{
    private string? _afterExp;
    private string? _hudAfterExp;
    private int _noticesBefore;
    private int _noticesAfterExp;
    private string _learnMessage = "";
    private string? _afterLevel;
    private string? _expectedAfterLevel;

    public override string Name => "level_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            _noticesBefore = LevelBench.Hud(ctx).Notices;
            var result = Console(ctx).Submit("exp 260");
            ctx.Log($"'exp 260' -> {result.Message}");
            var level = SkillBench.Progress(ctx).Level;
            _afterExp = $"ok {result.Ok}, level {level.Level}, EXP {level.Exp}, points {level.SkillPointsEarned}";
        }, "exp 260 (100 to level 2, 150 to level 3, 10 left over)")
        .Check(1, "the level rose twice, 10 EXP over, two points earned", ctx =>
        {
            ctx.Log(_afterExp ?? "");
            return _afterExp == "ok True, level 3, EXP 10, points 2";
        })
        .At(3, ctx =>
        {
            var hud = LevelBench.Hud(ctx);
            _noticesAfterExp = hud.Notices;
            _hudAfterExp = $"{hud.ShownLevelText} | {hud.ShownExpText} | {hud.NoticeShown}";
        }, "read the level HUD")
        .Check(3, "the HUD shows level 3 with its EXP bar text, and one level-up notice", ctx =>
        {
            ctx.Log($"{_hudAfterExp}; notices {_noticesBefore} -> {_noticesAfterExp}");
            return _hudAfterExp == $"{LevelHud.LevelText(3)} | {LevelHud.ExpText(10, LevelBench.Levels.ExpToReach(4))} | {LevelHud.NoticeText(3)}"
                && _noticesAfterExp == _noticesBefore + 1;
        })
        .Screenshot(3, "level_up_notice")
        .At(4, ctx =>
        {
            SkillBench.Progress(ctx).Level.SetLevel(1, 0);
            var result = Console(ctx).Submit("learn warrior.launcher 2");
            _learnMessage = result.Message;
            ctx.Log($"'learn warrior.launcher 2' at level 1 -> {result.Message}");
        }, "back to level 1, then learn the launcher's rank 2 (1 point, none earned)")
        .Check(4, "learn says it spent a point the level hasn't earned", _ =>
            _learnMessage.Contains("1 skill point spent past what level 1 earned"))
        .At(5, ctx => ctx.Log($"'level 10' -> {Console(ctx).Submit("level 10").Message}"), "level 10")
        .Tap(6, InputActions.Skills)
        .At(8, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            var record = SkillBench.Progress(ctx);
            var (hp, mp) = LevelBench.Base(player);
            var levels = LevelBench.Levels;
            var hud = LifeBench.Hud(ctx);
            _afterLevel = $"{SkillWindowBench.Window(ctx).PointsLabel.Text} | HP {player.Life.Hp}/{player.Life.MaxHp} | MP {record.User.Mp.Current}/{record.User.Mp.Max} | {hud.ShownText} | {hud.ShownMpText}";
            int maxHp = hp + levels.MaxHpBonusAt(10), maxMp = mp + levels.MaxMpBonusAt(10);
            // The launcher's rank 2 point counts against the 9 earned.
            _expectedAfterLevel = $"Level 10 · Skill points: {levels.SkillPointsAt(10) - 1} | HP {maxHp}/{maxHp} | MP {maxMp}/{maxMp} | {HpHud.Text(maxHp, maxHp)} | {HpHud.MpText(maxMp, maxMp)}";
        }, "read the window and the player")
        .Check(8, "the skill window shows level 10's points; max HP and MP match the level data, both full", ctx =>
        {
            ctx.Log($"seen:     {_afterLevel}");
            ctx.Log($"expected: {_expectedAfterLevel}");
            return _afterLevel == _expectedAfterLevel && SkillWindowBench.Window(ctx).IsOpen;
        })
        .Screenshot(8, "level_10_window")
        .Check(9, "the reward line says EXP max only when the run started at the cap; reaching it shows the gain and (max level)", ctx =>
        {
            var reward = new Combat.Run.GradeReward(1.5, 3);
            var capped = RunResultsPanel.RewardText(reward, 450, 100, RunResultsPanel.CappedAtStart(LevelTuning.LevelCap, true), true);
            var reached = RunResultsPanel.RewardText(reward, 450, 100, RunResultsPanel.CappedAtStart(LevelTuning.LevelCap - 1, true), true);
            var below = RunResultsPanel.RewardText(reward, 450, 100, RunResultsPanel.CappedAtStart(3, false), false);
            ctx.Log($"{capped} | {reached} | {below}");
            return capped == $"{LevelHud.MaxText}   Reward chests: 3"
                && reached == "EXP +450 (x1.5) + 100 from kills (max level)   Reward chests: 3"
                && below == "EXP +450 (x1.5) + 100 from kills   Reward chests: 3";
        })
        .End(10);

    internal static Dev.DevConsole Console(ScenarioContext ctx) =>
        ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
}

/// <summary>
/// The console's level-down resets the skills like the skill window's reset (M5.4a working assumption 8): at level 5 a test
/// skill is learned and put in slot 4 and the launcher raised to rank 2; <c>level 1</c> unlearns the test skill, puts the
/// launcher back at rank 1, refunds every point (0 spent, level 1's 0 available) and empties slot 4, and the reply says so.
/// During a dungeon run the level-down is refused and nothing changes.
/// </summary>
public sealed class LevelDownResetsSkillsScenario : Scenario
{
    private readonly List<string> _replies = [];
    private string? _before;
    private string? _inRun;
    private string? _after;
    private string? _branch;

    public override string Name => "level_down_resets_skills";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            SkillWindowBench.AddTestSkill(ctx, level: 5);
            Submit(ctx, $"learn {SkillWindowBench.TestId}");
            Submit(ctx, $"bind 4 {SkillWindowBench.TestId}");
            Submit(ctx, "learn warrior.launcher 2");
            _before = State(ctx);
        }, "level 5: learn the test skill, bind it to slot 4, launcher to rank 2")
        .Check(1, "set up: the test skill learned in slot 4, launcher rank 2, 2 points spent", ctx =>
        {
            ctx.Log(_before ?? "");
            return _before == $"level 5, {SkillWindowBench.TestId} True, launcher 2, spent 2, available 2, slot 4 {SkillWindowBench.TestId}";
        })
        .At(2, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            Run.RunState.Start(ResultsBench.Tick, [player.GetInstanceId()], 3);
            var ok = Submit(ctx, "level 1");
            _inRun = $"ok {ok}, {State(ctx)}";
            Run.RunState.Leave();
        }, "a scripted run going: level 1")
        .Check(2, "during a run the level-down is refused and nothing changes", ctx =>
        {
            ctx.Log(_inRun ?? "");
            return _inRun == $"ok False, {_before}";
        })
        .At(3, ctx =>
        {
            var ok = Submit(ctx, "level 1");
            _after = $"ok {ok}, {State(ctx)}";
        }, "outside a run: level 1")
        .Check(3, "level 1 reset the skills: the test skill unlearned and off slot 4, launcher rank 1, every point back", ctx =>
        {
            ctx.Log(_after ?? "");
            return _after == "ok True, level 1, warrior.test_cleave False, launcher 1, spent 0, available 0, slot 4 empty"
                && _replies[^1].Contains("Skills reset") && _replies[^1].Contains(SkillWindowBench.TestId);
        })
        .At(4, ctx =>
        {
            var tree = SkillBench.Progress(ctx).Tree;
            Submit(ctx, "level 12");
            var chose = tree.ChooseBranch(Ashgate.Combat.Skills.SkillSection.BranchA, 12);
            Submit(ctx, "level 10");
            var at10 = tree.Branch;
            Submit(ctx, "level 9");
            _branch = $"chose {chose}, level 10 {at10}, level 9 {tree.Branch?.ToString() ?? "none"}";
        }, "level 12, choose branch A, then level 10 and level 9")
        .Check(4, "the branch is kept at level 10 and cleared at level 9", ctx =>
        {
            ctx.Log(_branch ?? "");
            return _branch == "chose Done, level 10 BranchA, level 9 none"
                && !_replies[^2].Contains("Advanced branch cleared") && _replies[^1].Contains("Advanced branch cleared");
        })
        .End(5);

    private bool Submit(ScenarioContext ctx, string line)
    {
        var result = LevelConsoleScenario.Console(ctx).Submit(line);
        _replies.Add(result.Message);
        ctx.Log($"'{line}' -> {(result.Ok ? "ok" : "error")}: {result.Message}");
        return result.Ok;
    }

    private static string State(ScenarioContext ctx)
    {
        var p = SkillBench.Progress(ctx);
        return $"level {p.Level.Level}, {SkillWindowBench.TestId} {p.Tree.IsLearned(SkillWindowBench.TestId)}, launcher {p.Tree.Find("warrior.launcher")?.Rank}, "
            + $"spent {p.Tree.PointsSpent}, available {p.Tree.AvailablePoints(p.Level.SkillPointsEarned)}, slot 4 {p.Bar.SkillAt(4) ?? "empty"}";
    }
}
#endif
