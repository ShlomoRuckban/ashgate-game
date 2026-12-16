using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
#if DEBUG
using Ashgate.Dev;
#endif
using Ashgate.Dungeon;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared lookups for the skill scenarios: the player's session record and the launch skill.</summary>
internal static class SkillBench
{
    public static PlayerSkills Progress(ScenarioContext ctx) =>
        LaunchWatch.Player(ctx).SkillProgress ?? throw new ScenarioFailure("the player has no skill progress");

    public static int Mp(ScenarioContext ctx) => Progress(ctx).User.Mp.Current;

    public static ResolvedSkill Launcher(ScenarioContext ctx) =>
        LaunchWatch.Player(ctx).LaunchSkill ?? throw new ScenarioFailure("the launch skill is not learned");
}

/// <summary>The shipped skill files load without a problem, and the player built its skills from them.</summary>
public sealed class SkillDataLoadedScenario : Scenario
{
    public override string Name => "skill_data_loaded";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "the skill catalog loaded every file with no problem", ctx =>
        {
            var data = SkillCatalog.Current;
            ctx.Log($"skills: {string.Join(", ", data.Skills.Select(k => k.Id))}; problems: {string.Join(" | ", data.Problems)}");
            return data.Problems.Count == 0 && data.Skills.Any(k => k.Id == LaunchWatch.Player(ctx).LaunchSkillId);
        })
        .Check(1, "the player's skills, tree and MP built clean, with the launcher learned and a hitbox for its hit", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            ctx.Log($"player problems: {string.Join(" | ", player.SkillDataProblems)}; hitboxes {string.Join(", ", player.SkillHitboxIds)}");
            return player.SkillDataProblems.Count == 0 && !SkillBench.Progress(ctx).Problems.Any()
                && player.LauncherHitbox is not null && SkillBench.Mp(ctx) == SkillBench.Progress(ctx).User.Mp.Max;
        })
        .At(1, ctx => SkillBench.Progress(ctx).User.Mp.Set(40), "set MP to 40")
        .Check(3, "the MP bar shows the player's MP", ctx =>
        {
            var hud = LifeBench.Hud(ctx);
            var max = SkillBench.Progress(ctx).User.Mp.Max;
            ctx.Log($"MP bar {hud.ShownMp}, fill {hud.MpFillRatio:0.000}, '{hud.ShownMpText}'");
            return hud.ShownMp == (40, max) && Mathf.Abs(hud.MpFillRatio - 40f / max) < 0.001f && hud.ShownMpText == UI.HpHud.MpText(40, max);
        })
        .Screenshot(3, "mp_bar")
        .End(4);
}

/// <summary>
/// S+LMB fires the launcher: it pays its MP cost and starts its cooldown on that tick. A second S+LMB inside the cooldown
/// starts nothing (no basic attack either) and pays nothing. Once the cooldown is over, an S+LMB with MP one short of the
/// cost starts nothing too.
/// </summary>
public sealed class LauncherSpendsMpScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 400;

    private readonly LaunchWatch _w = new();
    private int _launchMp = -1;
    private int _launchCooldown = -1;
    private int _cooldownTapAt = -1;
    private int _cooldownTapMp = -1;
    private int _shortTapAt = -1;
    private int _shortMp = -1;
    private int _afterShortMp = -1;
    private int _afterCooldownMp = -1;
    private bool _cooldownTapUsedUp;
    private bool _shortTapUsedUp;

    public override string Name => "launcher_spends_mp";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy");
        s.Check(Begin - 1, "full MP, the launcher ready and costing MP", ctx =>
            SkillBench.Mp(ctx) == SkillBench.Progress(ctx).User.Mp.Max && LaunchWatch.Player(ctx).Motor.LauncherCooldownLeft == 0
            && SkillBench.Launcher(ctx) is { MpCost: > 0, CooldownTicks: > 0 });
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "the launcher paid its MP cost and started its whole cooldown on the tick it started", ctx =>
            {
                var launcher = SkillBench.Launcher(ctx);
                ctx.Log($"MP {_launchMp} after the launch (cost {launcher.MpCost}), cooldown {_launchCooldown} (data {launcher.CooldownTicks})");
                return _w.Launches.Count == 1 && _launchMp == SkillBench.Progress(ctx).User.Mp.Max - launcher.MpCost
                    && _launchCooldown == launcher.CooldownTicks;
            })
            .Check(Last, "the S+LMB inside the cooldown reached gameplay, was used up and paid nothing", ctx =>
            {
                ctx.Log($"tap on {_cooldownTapAt} (seen and used up {_cooldownTapUsedUp}), MP {_cooldownTapMp} -> {_afterCooldownMp}");
                return _cooldownTapAt > 0 && _cooldownTapUsedUp && _afterCooldownMp >= _cooldownTapMp;
            })
            .Check(Last, "the S+LMB with MP one short, off cooldown, reached gameplay, was used up and paid nothing", ctx =>
            {
                ctx.Log($"short tap on {_shortTapAt} with MP {_shortMp} (seen and used up {_shortTapUsedUp}), MP after {_afterShortMp}");
                return _shortTapAt > 0 && _shortMp == SkillBench.Launcher(ctx).MpCost - 1 && _shortTapUsedUp && _afterShortMp == _shortMp;
            })
            .Check(Last, "only the first S+LMB launched, and no basic attack started at all", ctx =>
            {
                ctx.Log($"launches {_w.Launches.Count}; starts {string.Join(", ", _w.Attacks.Starts.Select(a => $"{PlayerController.StepName(a.Step)}@{a.Frame}"))}");
                return _w.Launches.Count == 1 && _w.Attacks.Starts.Count == 0;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var mp = SkillBench.Progress(ctx).User.Mp;
        if (ctx.Frame == Begin) _w.TapLaunch(ctx);
        if (_launchMp < 0 && player.LastEvents.HasFlag(MotorEvents.LauncherStarted))
        {
            _launchMp = mp.Current;
            _launchCooldown = player.Motor.LauncherCooldownLeft;
        }
        if (_cooldownTapAt < 0 && _w.Launches.Count == 1 && !player.Motor.Chain.IsAttacking && player.Motor.LauncherCooldownLeft > 10)
        {
            _cooldownTapAt = ctx.Frame;
            _cooldownTapMp = mp.Current;
            _w.TapLaunch(ctx);
        }
        if (ctx.Frame == _cooldownTapAt + AttackWatch.InputLatency)
        {
            _afterCooldownMp = mp.Current;
            _cooldownTapUsedUp = ClickSeenAndUsedUp(ctx);
        }
        if (_shortTapAt < 0 && _cooldownTapAt > 0 && ctx.Frame > _cooldownTapAt + 2 && player.Motor.LauncherCooldownLeft == 0 && !player.Motor.Chain.IsAttacking)
        {
            _shortTapAt = ctx.Frame;
            // Setting MP drops the partial point, so regen can't add one before the tap lands (2 ticks).
            mp.Set(SkillBench.Launcher(ctx).MpCost - 1);
            _shortMp = mp.Current;
            _w.TapLaunch(ctx);
        }
        if (ctx.Frame == _shortTapAt + AttackWatch.InputLatency)
        {
            _afterShortMp = mp.Current;
            _shortTapUsedUp = ClickSeenAndUsedUp(ctx);
        }
    }

    // On the frame a tap is seen: the S+LMB click reached gameplay and the motor used it up on that tick, so no click waits.
    private static bool ClickSeenAndUsedUp(ScenarioContext ctx)
    {
        var pi = AttackWatch.Pi(ctx);
        return pi.Frame.Presses.Any(p => p.Kind == CommandKind.AttackLeft)
            && !pi.Buffer.TryPeekNewest(pi.BufferTick, c => c.Kind == CommandKind.AttackLeft, out _);
    }
}

/// <summary>
/// From 0, MP regenerates to full in exactly the ticks the data rate gives (one point short a tick earlier), and a revive
/// refills it from wherever it was.
/// </summary>
public sealed class MpRegenAndReviveScenario : Scenario
{
    private const int Empty = 10;

    private readonly LifeBench _b = new();
    private Hitbox? _strike;
    private int _fullTicks = -1;
    private int _reviveMpBefore = -1;
    private int _reviveMpAfter = -1;
    private int _deathHit = -1;

    public override string Name => "mp_regen_and_revive";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            _b.Listen(ctx);
            var tuning = SkillBench.Progress(ctx).User.Mp.Tuning;
            // One point is TicksPerSecond * 100 hundredths; the last point lands on the tick the total reaches Max points.
            var perPoint = Combat.Players.MpTuning.TicksPerSecond * 100;
            _fullTicks = (tuning.MaxMp * perPoint + tuning.RegenHundredthsPerSecond - 1) / tuning.RegenHundredthsPerSecond;
            ctx.Log($"max {tuning.MaxMp}, regen {tuning.RegenPerSecond}/s: full after {_fullTicks} ticks");
            if (tuning.RegenHundredthsPerSecond <= 0 || _fullTicks > 3000) throw new ScenarioFailure($"regen too slow for this scenario ({_fullTicks} ticks)");
        }, "player on a clear spot; work out the ticks to full");
        s.At(Empty, ctx => SkillBench.Progress(ctx).User.Mp.Set(0), "empty the MP");
        s.At(Empty + 1, ctx =>
        {
            var full = Empty + _fullTicks;
            ctx.Log($"short check on {full - 1}, full check on {full}");
        }, "plan");
        for (var f = Empty + 1; f <= Empty + 3000; f++)
        {
            var frame = f;
            s.At(frame, ctx =>
            {
                if (frame == Empty + _fullTicks - 1 && SkillBench.Mp(ctx) != SkillBench.Progress(ctx).User.Mp.Max - 1)
                    ScenarioContext.Fail($"one tick before full MP is {SkillBench.Mp(ctx)}, expected {SkillBench.Progress(ctx).User.Mp.Max - 1}");
                if (frame == Empty + _fullTicks)
                {
                    if (SkillBench.Mp(ctx) != SkillBench.Progress(ctx).User.Mp.Max)
                        ScenarioContext.Fail($"MP is {SkillBench.Mp(ctx)} after {_fullTicks} ticks, expected full");
                    _strike = LifeBench.Strike(ctx, "scenario_mp_kill", LifeBench.Player(ctx).Life.MaxHp);
                    _deathHit = frame + 2;
                }
            }, "watch the regen");
        }
        _b.EveryFrame(s, Empty + 1, Empty + 3200, ctx =>
        {
            var player = LifeBench.Player(ctx);
            if (ctx.Frame == _deathHit) LifeBench.HitNow(_strike!, player);
            if (_b.FirstDied < 0 || _reviveMpAfter >= 0 || !LifeBench.Panel(ctx).OffersRevive) return;
            var mp = SkillBench.Progress(ctx).User.Mp;
            mp.Set(10);
            _reviveMpBefore = mp.Current;
            LifeBench.PressRevive(ctx);
            _reviveMpAfter = player.IsLiving ? mp.Current : -2;
        }, "kill the player and revive with little MP");
        s.Check(Empty + 3200, "the player died and was revived; the revive refilled MP", ctx =>
            {
                ctx.Log($"died {_b.FirstDied}, revived {_b.FirstRevived}, MP {_reviveMpBefore} -> {_reviveMpAfter}");
                return _b.FirstRevived > _b.FirstDied && _b.FirstDied > 0 && _reviveMpBefore == 10
                    && _reviveMpAfter == SkillBench.Progress(ctx).User.Mp.Max;
            })
            .End(Empty + 3200);
    }
}

/// <summary>
/// Skill progress lives in the session, not the player node: with the launcher at rank 2, MP spent and the launcher's
/// cooldown running, the player walks through the archway into the dungeon. The new player there uses the same record
/// (rank 2, the cooldown still counting down from where it was), and so does the test room's player after the return.
/// </summary>
public sealed class SkillProgressSurvivesScenesScenario : Scenario
{
    private const int Last = 300;

    private PlayerSkills? _record;
    private Node? _testRoom;
    private int _cooldownLeftAtWalk = -1;
    private int _walkFrame = -1;
    private int _dungeonFrame = -1;
    private string _inDungeon = "";
    private bool _returned;
    private int _backFrame = -1;
    private string _back = "";

    public override string Name => "skill_progress_survives_scenes";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _testRoom = ctx.Scene;
            var player = LaunchWatch.Player(ctx);
            _record = SkillBench.Progress(ctx);
            var tree = _record.Tree;
            if (tree.RankUp(player.LaunchSkillId, 99, tree.PointsSpent + tree.Data.PointsPerRank) != SkillTreeResult.Done)
                throw new ScenarioFailure("could not raise the launcher to rank 2");
            _record.User.Mp.Set(40);
            var launcher = _record.Find(player.LaunchSkillId)!;
            _record.User.Cooldowns.Start(launcher.Id, launcher.CooldownTicks);
            var archway = ctx.Get<Node3D>("DungeonArchway").GlobalPosition;
            player.Teleport(archway with { Y = 0, Z = archway.Z - 3.6f }, Mathf.Pi);
            ctx.Get<ThirdPersonCamera>("PlayerCamera").SetLook(Mathf.Pi, Mathf.DegToRad(-15));
        }, "rank 2, 40 MP, the launcher on cooldown; face the archway");
        s.At(1, ctx =>
        {
            _walkFrame = ctx.Frame;
            _cooldownLeftAtWalk = _record!.User.Cooldowns.TicksLeft(LaunchWatch.Player(ctx).LaunchSkillId);
        }, "note the cooldown");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "watch");
        s.Check(Last, "the dungeon's player used the same record: rank 2, the cooldown counting on", ctx =>
            {
                ctx.Log($"walk on {_walkFrame} with cooldown {_cooldownLeftAtWalk}; dungeon on {_dungeonFrame}: {_inDungeon}");
                return _dungeonFrame > 0 && _inDungeon == "same";
            })
            .Check(Last, "back in the test room the player used the same record, still rank 2", ctx =>
            {
                ctx.Log($"back on {_backFrame}: {_back}");
                return _backFrame > _dungeonFrame && _back == "same";
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var scene = ctx.Tree.CurrentScene;
        if (scene is null || !scene.IsNodeReady() || DungeonBench.PlayerIn(scene) is not { } player || player.SkillProgress is null) return;
        var id = player.LaunchSkillId;
        if (scene is DungeonRun && _dungeonFrame < 0)
        {
            _dungeonFrame = ctx.Frame;
            var left = player.SkillProgress.User.Cooldowns.TicksLeft(id);
            var elapsed = ctx.Frame - _walkFrame;
            _inDungeon = !ReferenceEquals(player.SkillProgress, _record) ? "another record"
                : player.SkillProgress.Tree.Find(id)?.Rank != 2 ? $"rank {player.SkillProgress.Tree.Find(id)?.Rank}"
                : left <= 0 || left > _cooldownLeftAtWalk || left < _cooldownLeftAtWalk - elapsed ? $"cooldown {left} after {elapsed} frames"
                : player.LaunchSkill?.Rank != 2 ? "the controller didn't resolve rank 2"
                : "same";
            ctx.Log($"dungeon: MP {player.SkillProgress.User.Mp.Current}, cooldown {left}");
            ctx.Screenshot("dungeon");
            return;
        }
        if (scene is DungeonRun again && !_returned && ctx.Frame >= _dungeonFrame + 5)
        {
            _returned = true;
            again.ReturnToTestRoom();
            return;
        }
        if (_returned && _backFrame < 0 && scene != _testRoom && scene.SceneFilePath == DungeonBench.TestRoom)
        {
            _backFrame = ctx.Frame;
            _back = !ReferenceEquals(player.SkillProgress, _record) ? "another record"
                : player.SkillProgress.Tree.Find(id)?.Rank != 2 || player.LaunchSkill?.Rank != 2 ? "not rank 2"
                : "same";
        }
    }
}

#if DEBUG
/// <summary>
/// The console's <c>learn</c> raises the launcher's rank while it runs, with a test copy of the launcher whose rank 2 has
/// its own damage, MP cost and cooldown: the running launcher keeps its use snapshot (its hit deals rank 1's damage and
/// its cooldown keeps counting down from rank 1's), the next launcher deals rank 2's damage, pays rank 2's MP and starts
/// rank 2's cooldown, and the hitbox is never swapped.
/// </summary>
public sealed class LearnWhileLauncherRunsScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 700;
    private const int Rank2Damage = 20;
    private const int Rank2Mp = 15;
    private const int Rank2Cooldown = 100;
    private const int CooldownLook = 30;

    private readonly LaunchWatch _w = new();
    private string _attackId = "";
    private int _rank1Damage = -1;
    private Hitbox? _box;
    private string _ids = "";
    private int _learnFrame = -1;
    private string _learnResult = "";
    private int _cooldownAtLearn = -1;
    private int _cooldownAfterLearn = -1;
    private int _mpAtLearn = -1;
    private int _mpAfterLearn = -1;
    private string _boxAfterLearn = "";
    private int _cooldownLater = -1;
    private int _rank1Cooldown = -1;
    private int _secondAt = -1;
    private string _secondSkill = "";
    private int _secondMp = -1;
    private int _secondCooldown = -1;

    public override string Name => "learn_while_launcher_runs";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var skills = SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass)
                .Select(k => k.Id == player.LaunchSkillId
                    ? k with { Ranks = [new SkillRank { HitDamage = [Rank2Damage], MpCost = Rank2Mp, CooldownTicks = Rank2Cooldown }] }
                    : k)
                .ToList();
            var record = SkillSession.Replace(player.PlayerId, skills);
            if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
            player.ReloadSkills();
            if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
            _w.Setup(ctx);
        }, "a launcher with its own rank 2 numbers; player 1 m in front of the dummy");
        s.Check(Begin - 1, "the launcher is rank 1 with its own hitbox", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            _attackId = player.LauncherAttackId;
            var rank1 = SkillBench.Launcher(ctx);
            _rank1Damage = rank1.Hits[0].Hit.Damage;
            _rank1Cooldown = rank1.CooldownTicks;
            _box = player.SkillHitboxOf(_attackId);
            _ids = string.Join(",", player.SkillHitboxIds.OrderBy(i => i));
            ctx.Log($"rank 1: damage {_rank1Damage}, MP {rank1.MpCost}, cooldown {_rank1Cooldown}; hitboxes {_ids}");
            return rank1.Rank == 1 && _box is not null && _rank1Damage > 0 && _rank1Damage != Rank2Damage
                && rank1.MpCost != Rank2Mp && _rank1Cooldown - CooldownLook > Rank2Cooldown;
        });
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "learn raised the launcher to rank 2 during its startup", ctx =>
            {
                ctx.Log($"learn on {_learnFrame}: {_learnResult}");
                return _learnFrame > 0 && SkillBench.Progress(ctx).Tree.Find(LaunchWatch.Player(ctx).LaunchSkillId)?.Rank == 2;
            })
            .Check(Last, "the running launcher's hit dealt rank 1's damage", ctx =>
            {
                ctx.Log($"hits: {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Damage}@{h.Hit.Tick}"))}");
                return _w.Hits.Count >= 1 && _w.Hits[0].Hit.AttackId == _attackId && _w.Hits[0].Hit.Damage == _rank1Damage;
            })
            .Check(Last, "the cooldown and MP went on as they were", ctx =>
            {
                ctx.Log($"cooldown {_cooldownAtLearn} -> {_cooldownAfterLearn}, {_cooldownLater} after {CooldownLook} frames; MP {_mpAtLearn} -> {_mpAfterLearn}");
                // Hit-stop may hold the countdown, never speed it up; a restart from rank 2's cooldown would be below rank 1's minus 30.
                return _cooldownAtLearn == _rank1Cooldown && _cooldownAfterLearn == _cooldownAtLearn - 1 && _mpAfterLearn >= _mpAtLearn
                    && _cooldownLater >= _rank1Cooldown - CooldownLook && _cooldownLater < _rank1Cooldown;
            })
            .Check(Last, "the launcher kept the same hitbox and attack id through the rank change", ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                ctx.Log($"after learn: {_boxAfterLearn}; now id {player.LauncherAttackId}");
                return _boxAfterLearn == "same" && ReferenceEquals(player.SkillHitboxOf(_attackId), _box)
                    && string.Join(",", player.SkillHitboxIds.OrderBy(i => i)) == _ids && player.LauncherAttackId == _attackId;
            })
            .Check(Last, "the next launcher was rank 2: rank 2's damage, MP and cooldown", ctx =>
            {
                var max = SkillBench.Progress(ctx).User.Mp.Max;
                ctx.Log($"second launch tapped on {_secondAt} with full MP {max}, ran {_secondSkill}: MP {_secondMp}, cooldown {_secondCooldown}");
                return _w.Launches.Count == 2 && LaunchWatch.Player(ctx).LaunchSkill is { Rank: 2 } now && _secondSkill == now.Name
                    && _w.Hits.Count >= 2 && _w.Hits[^1].Hit.AttackId == _attackId && _w.Hits[^1].Hit.Damage == Rank2Damage
                    && _secondMp == max - Rank2Mp && _secondCooldown == Rank2Cooldown;
            })
            .Check(Last, "forget puts the basic-set launcher back at rank 1 with its point refunded, and learn 1 charges nothing", ctx =>
            {
                var console = ctx.Tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
                var id = LaunchWatch.Player(ctx).LaunchSkillId;
                var tree = SkillBench.Progress(ctx).Tree;
                var forget = console.Submit($"forget {id}");
                var afterForget = (tree.Find(id)?.Rank, tree.PointsSpent);
                var learn = console.Submit($"learn {id} 1");
                ctx.Log($"forget: {forget.Message} -> rank/points {afterForget}; learn 1: {learn.Message} -> rank {tree.Find(id)?.Rank}, points {tree.PointsSpent}");
                return forget.Ok && afterForget == (1, 0) && learn.Ok && tree.Find(id)?.Rank == 1 && tree.PointsSpent == 0;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var progress = SkillBench.Progress(ctx);
        if (ctx.Frame == Begin) _w.TapLaunch(ctx);
        if (ctx.Frame == _learnFrame + 1)
        {
            _cooldownAfterLearn = player.Motor.LauncherCooldownLeft;
            _mpAfterLearn = progress.User.Mp.Current;
            _boxAfterLearn = ReferenceEquals(player.SkillHitboxOf(_attackId), _box) ? "same" : "swapped";
        }
        if (_learnFrame > 0 && ctx.Frame == _learnFrame + CooldownLook) _cooldownLater = player.Motor.LauncherCooldownLeft;
        if (_learnFrame < 0 && player.LastEvents.HasFlag(MotorEvents.LauncherStarted))
        {
            _learnFrame = ctx.Frame;
            _cooldownAtLearn = player.Motor.LauncherCooldownLeft;
            _mpAtLearn = progress.User.Mp.Current;
            var console = ctx.Tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
            var result = console.Submit($"learn {player.LaunchSkillId} 2");
            _learnResult = $"{(result.Ok ? "ok" : "error")}: {result.Message}";
            if (!result.Ok) ScenarioContext.Fail($"learn failed: {result.Message}");
        }
        if (_secondAt < 0 && _w.Launches.Count == 1 && player.Motor.CanLaunch && !player.Motor.Chain.IsAttacking
            && LaunchWatch.Dummy(ctx).State.State == Combat.Targets.TargetState.Standing)
        {
            _secondAt = ctx.Frame;
            // Full MP: regen stops at the max, so the start frame shows exactly what the launch paid.
            progress.User.Mp.Refill();
            _w.TapLaunch(ctx);
        }
        if (_w.Launches.Count == 2 && _secondSkill == "")
        {
            _secondSkill = player.Motor.Chain.Skill?.Name ?? "none";
            _secondMp = progress.User.Mp.Current;
            _secondCooldown = player.Motor.LauncherCooldownLeft;
        }
    }
}
#endif

/// <summary>
/// A use sets its hitbox up from its snapshot: with a test copy of the launcher whose rank 2 milestone offers a 1.5 times
/// hitbox, raised to rank 2 with that pick, the player stands where only the bigger box reaches the dummy. The launcher's
/// physics box, while live, has the snapshot's size and centre, and its hit lands. After a reset clears the pick, the
/// next launcher's live box is back at the data's size and, from the same spot, misses.
/// </summary>
public sealed class SkillUseSetsHitboxShapeScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 420;
    private const string WideId = "wide";
    private const float Gap = 2.05f;

    private static readonly Vector3 At = new(0, 0, -3f + Gap);

    private readonly LaunchWatch _w = new();
    private Vector3 _definitionSize;
    private Vector3 _definitionCentre;
    private Vector3 _useSize;
    private Vector3 _useCentre;
    private string _live = "";
    private int _resetAt = -1;
    private int _secondAt = -1;
    private string _secondLive = "";

    public override string Name => "skill_use_sets_hitbox_shape";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static Vector3 ToGodot(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var skills = SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass)
                .Select(k => k.Id == player.LaunchSkillId
                    ? k with
                    {
                        Ranks = [],
                        Milestones = [new SkillMilestone { Rank = 2, Options = [new() { Id = WideId, HitboxScale = 1.5f }, new() { Id = "narrow", HitboxScale = 0.8f }] }],
                    }
                    : k)
                .ToList();
            var record = SkillSession.Replace(player.PlayerId, skills);
            if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
            var up = record.Tree.RankUp(player.LaunchSkillId, 99, 99);
            var pick = record.Tree.Pick(player.LaunchSkillId, WideId);
            if (up != SkillTreeResult.Done || pick != SkillTreeResult.Done) throw new ScenarioFailure($"rank up {up}, pick {pick}");
            player.ReloadSkills();
            if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
            _w.Setup(ctx, At);
        }, $"a launcher at rank 2 with a 1.5 times hitbox pick; player {Gap} m in front of the dummy");
        s.Check(Begin - 1, "the snapshot's box is bigger than the data's", ctx =>
        {
            var launcher = SkillBench.Launcher(ctx);
            var hit = launcher.Hits[0].Hit;
            _definitionSize = ToGodot(launcher.Data.Hits[0].HitboxSize);
            _definitionCentre = ToGodot(launcher.Data.Hits[0].HitboxOffset);
            _useSize = ToGodot(hit.HitboxSize);
            _useCentre = ToGodot(hit.HitboxOffset);
            ctx.Log($"{launcher.Name}: data size {_definitionSize}, use size {_useSize}, use centre {_useCentre}");
            return launcher.Modifiers.Contains(WideId) && _useSize.X > _definitionSize.X * 1.4f;
        });
        LaunchWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            if (ctx.Frame == Begin) _w.TapLaunch(ctx);
            if (_resetAt < 0 && _w.Launches.Count == 1 && player.Motor.CanLaunch && !player.Motor.Chain.IsAttacking
                && LaunchWatch.Dummy(ctx).State.State == Combat.Targets.TargetState.Standing)
            {
                var reset = SkillBench.Progress(ctx).Tree.Reset(false, out _);
                if (reset != SkillTreeResult.Done) ScenarioContext.Fail($"reset: {reset}");
                _resetAt = ctx.Frame;
                // The launcher's lunge moved the player in; back to the same spot.
                player.Teleport(At, 0f);
                return;
            }
            if (_resetAt > 0 && _secondAt < 0 && ctx.Frame >= _resetAt + 5)
            {
                _secondAt = ctx.Frame;
                _w.TapLaunch(ctx);
            }
            if (player.SkillHitboxOf(player.LauncherAttackId) is not { IsActive: true } box) return;
            var shape = box.GetNodeOrNull<CollisionShape3D>("Shape") ?? throw new ScenarioFailure("the launcher hitbox has no Shape node");
            var size = (shape.Shape as BoxShape3D)?.Size ?? Vector3.Zero;
            if (_live == "")
            {
                _live = size.IsEqualApprox(_useSize) && shape.Position.IsEqualApprox(_useCentre) ? "matches" : $"size {size}, centre {shape.Position}";
                ctx.Log($"first live on {ctx.Frame}: {_live}");
            }
            else if (_secondAt > 0 && _secondLive == "")
            {
                _secondLive = size.IsEqualApprox(_definitionSize) && shape.Position.IsEqualApprox(_definitionCentre) ? "matches" : $"size {size}, centre {shape.Position}";
                ctx.Log($"second live on {ctx.Frame}: {_secondLive}");
            }
        });
        s.Check(Last, "the first launcher's live box had the snapshot's size and centre and hit the dummy", ctx =>
            {
                ctx.Log($"hits: {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId}@{h.Hit.Tick}"))}; dummy at {LaunchWatch.Dummy(ctx).GlobalPosition}");
                return _live == "matches" && _w.Hits.Count >= 1 && _w.Hits[0].Hit.AttackId == LaunchWatch.Player(ctx).LauncherAttackId;
            })
            .Check(Last, "after the reset the second launcher's live box was the data's and missed from the same spot", ctx =>
            {
                ctx.Log($"reset on {_resetAt}, second launch on {_secondAt}, launches {_w.Launches.Count}");
                return _w.Launches.Count == 2 && _secondLive == "matches" && _w.Hits.Count == 1
                    && SkillBench.Launcher(ctx) is { Rank: 1, Modifiers.Count: 0 };
            })
            .End(Last);
    }
}

/// <summary>
/// A long press under hit-stop: with a test long-press skill on A+LMB learned, the player holds A and LMB in front of the
/// dummy. L1's hit lands (hit-stop holds the player's clock), and the long press still fires on L1's own tick 17, so in
/// world ticks it starts 17 plus the frozen ticks after L1.
/// </summary>
public sealed class LongPressUnderHitStopScenario : Scenario
{
    private const string SwingId = "warrior.test_swing";
    private const int Hold = 20;
    private const int Last = 120;

    private readonly AttackWatch _w = new();
    private int _l1Frame = -1;
    private int _swingFrame = -1;
    private int _frozen;
    private ChainStep? _stepBefore;
    private int _tickBefore = -1;
    private ChainStep? _lastStep;
    private int _lastTick = -1;
    private int _longPressTicks = -1;

    public override string Name => "long_press_under_hit_stop";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = AttackWatch.Player(ctx);
            var catalog = SkillCatalog.Current;
            var swing = new SkillData
            {
                Id = SwingId, Role = SkillRole.BasicSet, Sequence = InputSequence.Parse("A+L"), LongPress = true, MpCost = 10, CooldownTicks = 240,
                Frames = new AttackData
                {
                    StartupTicks = 6, ActiveTicks = 4, RecoveryTicks = 20, ChainWindow = TickWindow.None, CancelWindow = new(10, 29),
                    CancelledBy = AttackCancels.Dodge, Damage = 0,
                },
                Hits = [new SkillHit { Window = new(6, 9), Damage = 5 }],
            }.Sanitized(out var problems);
            if (problems.Count > 0) throw new ScenarioFailure($"test skill: {string.Join(" | ", problems)}");
            var skills = catalog.SkillsOf(SkillSession.DefaultClass).Append(swing).ToList();
            var tree = catalog.TreeOf(SkillSession.DefaultClass);
            tree = tree with { Entries = [.. tree.Entries, new SkillTreeEntry { SkillId = SwingId }] };
            var record = SkillSession.Replace(player.PlayerId, skills, tree);
            if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
            player.ReloadSkills();
            if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
            _longPressTicks = player.SkillInputTuning.LongPressTicks;
            _w.Setup(ctx);
            SparringSetup.Quiet(ctx);
        }, "learn a test long-press skill on A+LMB; player in front of the dummy");
        s.Check(Hold - 1, "the test skill is learned with a hitbox", ctx =>
            AttackWatch.Player(ctx).SkillHitboxIds.Any(i => i.StartsWith(SwingId)) && SkillBench.Progress(ctx).Tree.IsLearned(SwingId));
        s.Press(Hold, InputActions.MoveLeft).Press(Hold, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Hold, Last, Watch);
        s.Release(Last - 2, InputActions.AttackLeft).Release(Last - 2, InputActions.MoveLeft);
        s.Check(Last, "L1 started on the press and its hit landed on the dummy with hit-stop", ctx =>
            {
                ctx.Log($"L1 on {_l1Frame}; hits {string.Join(", ", _w.Hits.Select(h => $"{h.AttackId} stop {h.Reaction.HitStopTicks}@{h.Tick}"))}; frozen {_frozen}");
                return _l1Frame == Hold + 1 && _w.Hits.Count >= 1 && _w.Hits[0] is { Outcome: HitOutcome.Hit, Reaction.HitStopTicks: > 0 } && _frozen > 0;
            })
            .Check(Last, "the long press fired on L1's tick LongPressTicks - 1, that many ticks plus L1's hit-stop after L1 in world ticks", ctx =>
            {
                var hitStop = _w.Hits.Count > 0 ? _w.Hits[0].Reaction.HitStopTicks : -1;
                ctx.Log($"swing on {_swingFrame}, replacing {(_stepBefore is { } st ? PlayerController.StepName(st) : "none")} at tick {_tickBefore}; long press {_longPressTicks}, hit-stop {hitStop}");
                return _swingFrame > 0 && _stepBefore == new ChainStep(AttackButton.Left, 1) && _tickBefore == _longPressTicks - 2
                    && _frozen == hitStop && _swingFrame - _l1Frame == _longPressTicks - 1 + hitStop;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = AttackWatch.Player(ctx);
        var chain = player.Motor.Chain;
        if (_l1Frame < 0 && player.LastEvents.HasFlag(MotorEvents.AttackStarted) && chain.Step == new ChainStep(AttackButton.Left, 1)) _l1Frame = ctx.Frame;
        if (_l1Frame >= 0 && _swingFrame < 0 && player.InHitStop) _frozen++;
        if (_swingFrame < 0 && player.LastEvents.HasFlag(MotorEvents.SkillStarted) && chain.Skill?.Data.Id == SwingId)
        {
            _swingFrame = ctx.Frame;
            _stepBefore = _lastStep;
            _tickBefore = _lastTick;
        }
        _lastStep = chain.Step;
        _lastTick = chain.Tick;
    }
}
