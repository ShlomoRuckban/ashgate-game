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
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the skillbar scenarios: the launcher bound to slot 3, the HUD and what it should show.</summary>
internal static class SkillbarBench
{
    public const int Slot = 3;

    public static string Key => InputActions.Skill(Slot);

    public static SkillbarHud Hud(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(SkillbarHud.Group) as SkillbarHud ?? throw new ScenarioFailure("no skillbar HUD autoload");

    public static PlayerInput Pi(ScenarioContext ctx) => AttackWatch.Pi(ctx);

    /// <summary>Puts the launch skill in <see cref="Slot"/>.</summary>
    public static void BindLauncher(ScenarioContext ctx)
    {
        var result = SkillBench.Progress(ctx).Bar.Assign(Slot, LaunchWatch.Player(ctx).LaunchSkillId);
        if (result != SkillbarResult.Done) throw new ScenarioFailure($"binding the launcher to slot {Slot}: {result}");
    }

    /// <summary>
    /// Null when the HUD's slot shows what the launcher's state says on this frame: dimmed and filled by the cooldown left
    /// while it cools down, dimmed while MP is short of its cost, lit otherwise; else what differs.
    /// </summary>
    public static string? HudMismatch(ScenarioContext ctx)
    {
        var hud = Hud(ctx);
        var launcher = SkillBench.Launcher(ctx);
        var left = LaunchWatch.Player(ctx).Motor.LauncherCooldownLeft;
        var mp = SkillBench.Mp(ctx);
        var (status, fill) = left > 0 ? (SkillSlotStatus.CoolingDown, (float)left / launcher.CooldownTicks)
            : mp < launcher.MpCost ? (SkillSlotStatus.ShortMp, 0f) : (SkillSlotStatus.Ready, 0f);
        var dimmed = status != SkillSlotStatus.Ready;
        var shown = hud.Shown(Slot);
        if (shown is { } v && v.Status == status && hud.IsDrawnDimmed(Slot) == dimmed && Mathf.Abs(hud.CooldownFillRatio(Slot) - fill) < 0.001f) return null;
        return $"frame {ctx.Frame}: cooldown {left}, MP {mp}: expected {status} (fill {fill:0.000}, dimmed {dimmed}), "
            + $"shown {shown?.Status.ToString() ?? "nothing"} (fill {hud.CooldownFillRatio(Slot):0.000}, dimmed {hud.IsDrawnDimmed(Slot)})";
    }

    /// <summary>A ground skill with no sequence and no short name in a file, sanitized.</summary>
    public static SkillData TestStrike(string id)
    {
        var strike = new SkillData
        {
            Id = id, Role = SkillRole.Normal, MpCost = 10, CooldownTicks = 120,
            Frames = new AttackData { StartupTicks = 6, ActiveTicks = 4, RecoveryTicks = 20, ChainWindow = TickWindow.None, CancelWindow = new(10, 29), CancelledBy = AttackCancels.Dodge },
            Hits = [new SkillHit { Window = new(6, 9), Damage = 5 }],
        }.Sanitized(out var problems);
        return problems.Count == 0 ? strike : throw new ScenarioFailure($"test skill: {string.Join(" | ", problems)}");
    }

    /// <summary>The class's tree data with <paramref name="id"/> added (learnable at any level, no prerequisite).</summary>
    public static SkillTreeData TreeWith(string id)
    {
        var tree = SkillCatalog.Current.TreeOf(SkillSession.DefaultClass);
        return tree with { Entries = [.. tree.Entries, new SkillTreeEntry { SkillId = id }] };
    }

    public static string Starts(AttackWatch w) => string.Join(", ", w.Starts.Select(a => $"{PlayerController.StepName(a.Step)}@{a.Frame}"));
}

/// <summary>
/// The launcher bound to slot 3 fires on key 3 with the same attack id, MP cost and cooldown as from S+LMB. The slot shows
/// the key and the skill's short name, dims with a fill for the cooldown left every frame of the cooldown, and lights
/// again on the exact frame the cooldown ends.
/// </summary>
public sealed class SkillbarKeyFiresSkillScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 460;

    private readonly LaunchWatch _w = new();
    private readonly List<string> _hudErrors = [];
    private int _keyLaunch = -1;
    private (int Mp, int Cooldown, string Skill) _byKey = (-1, -1, "");
    private int _litAgain = -1;
    private bool _dimBeforeLit;
    private int _frozen;
    private int _seqAt = -1;
    private (int Mp, int Cooldown, string Skill) _bySequence = (-1, -1, "");

    public override string Name => "skillbar_key_fires_skill";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            SkillbarBench.BindLauncher(ctx);
        }, "player 1 m in front of the dummy; the launcher in slot 3");
        s.Check(2, "slot 3 shows key 3 and the launcher's short name, lit; the other slots are empty", ctx =>
        {
            var hud = SkillbarBench.Hud(ctx);
            var id = LaunchWatch.Player(ctx).LaunchSkillId;
            ctx.Log($"slot 3: '{hud.ShownKey(3)}' '{hud.ShownName(3)}' {hud.Shown(3)}");
            var others = Enumerable.Range(1, Skillbar.SlotCount).Where(i => i != 3).All(i => hud.Shown(i) is { Status: SkillSlotStatus.Empty } && hud.ShownName(i) == "");
            return hud.IsShown && hud.Shown(3) is { Status: SkillSlotStatus.Ready } v && v.SkillId == id && !hud.IsDrawnDimmed(3)
                && hud.ShownKey(3) == "3" && hud.ShownName(3) == SkillCatalog.Current.ShortNameOf(id) && hud.ShownName(3).Length > 0 && others;
        });
        s.Check(Begin - 1, "full MP and the launcher ready", ctx =>
            SkillBench.Mp(ctx) == SkillBench.Progress(ctx).User.Mp.Max && LaunchWatch.Player(ctx).Motor.LauncherCooldownLeft == 0);
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "key 3 started the launcher on the tick it was seen", ctx =>
            {
                ctx.Log($"launches {string.Join(", ", _w.Launches)}; starts {SkillbarBench.Starts(_w.Attacks)}");
                return _keyLaunch == Begin + AttackWatch.InputLatency && _w.Launches.Count == 2;
            })
            .Check(Last, "from the key and from S+LMB: the same skill, MP cost and cooldown, and the same attack id on the dummy", ctx =>
            {
                var launcher = SkillBench.Launcher(ctx);
                var max = SkillBench.Progress(ctx).User.Mp.Max;
                var launchHits = _w.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher).Select(h => h.Hit.AttackId).ToList();
                ctx.Log($"key {_byKey}, sequence {_bySequence}; launcher hits {string.Join(", ", launchHits)}");
                return _byKey == _bySequence && _byKey.Mp == max - launcher.MpCost && _byKey.Cooldown == launcher.CooldownTicks && _byKey.Skill == launcher.Name
                    && launchHits.Count == 2 && launchHits[0] == launchHits[1] && launchHits[0] == LaunchWatch.Player(ctx).LauncherAttackId;
            })
            .Check(Last, "the slot dimmed with the cooldown's fill on every frame of it", ctx =>
            {
                foreach (var e in _hudErrors.Take(5)) ctx.Log(e);
                return _hudErrors.Count == 0;
            })
            .Check(Last, "the slot lit again on the exact frame the cooldown ended (its ticks plus the launch hit's hit-stop), dimmed the frame before", ctx =>
            {
                var hitStop = _w.Hits.Where(h => h.Hit.Kind == AttackKind.Launcher).Select(h => h.Hit.Reaction.HitStopTicks).FirstOrDefault(-1);
                ctx.Log($"key launch on {_keyLaunch}, lit again on {_litAgain}, frozen {_frozen} (hit-stop {hitStop}), dimmed the frame before {_dimBeforeLit}");
                return _litAgain == _keyLaunch + SkillBench.Launcher(ctx).CooldownTicks + _frozen && _frozen == hitStop && _dimBeforeLit;
            })
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var hud = SkillbarBench.Hud(ctx);
        if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, SkillbarBench.Key);
        var launched = player.LastEvents.HasFlag(MotorEvents.LauncherStarted);
        if (launched && _keyLaunch < 0)
        {
            _keyLaunch = ctx.Frame;
            _byKey = (SkillBench.Mp(ctx), player.Motor.LauncherCooldownLeft, player.Motor.Chain.Skill?.Name ?? "none");
        }
        else if (launched && _seqAt > 0 && _bySequence.Mp < 0)
        {
            _bySequence = (SkillBench.Mp(ctx), player.Motor.LauncherCooldownLeft, player.Motor.Chain.Skill?.Name ?? "none");
        }
        if (_keyLaunch > 0 && _litAgain < 0)
        {
            if (SkillbarBench.HudMismatch(ctx) is { } error) _hudErrors.Add(error);
            if (ctx.Frame == _keyLaunch + 40) ctx.Screenshot("skillbar_cooldown");
            if (player.InHitStop) _frozen++;
            if (player.Motor.LauncherCooldownLeft == 1) _dimBeforeLit = hud.IsDrawnDimmed(SkillbarBench.Slot);
            if (player.Motor.LauncherCooldownLeft == 0 && !hud.IsDrawnDimmed(SkillbarBench.Slot)) _litAgain = ctx.Frame;
        }
        if (_litAgain > 0 && _seqAt < 0 && !player.Motor.Chain.IsAttacking && LaunchWatch.Dummy(ctx).State.State == Combat.Targets.TargetState.Standing)
        {
            _seqAt = ctx.Frame;
            // From full, like the key's launch, so both report the MP left after paying.
            SkillBench.Progress(ctx).User.Mp.Set(SkillBench.Progress(ctx).User.Mp.Max);
            _w.TapLaunch(ctx);
        }
    }
}

/// <summary>
/// Key 3 again during the launcher's cooldown starts nothing (no basic attack either) and pays nothing. Off cooldown with
/// MP one short of the cost, the slot dims and the key starts nothing too; the slot lights again on the frame MP regenerates
/// to the cost.
/// </summary>
public sealed class SkillbarKeyDimmedDoesNothingScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 400;

    private readonly LaunchWatch _w = new();
    private readonly List<string> _hudErrors = [];
    private int _cooldownTap = -1;
    private int _cooldownTapMp = -1;
    private int _afterCooldownTapMp = -1;
    private bool _cooldownTapSeen;
    private int _shortAt = -1;
    private bool _shortShown;
    private int _shortTap = -1;
    private int _afterShortTapMp = -1;
    private bool _shortTapSeen;
    private int _litAt = -1;

    public override string Name => "skillbar_key_dimmed_does_nothing";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            SkillbarBench.BindLauncher(ctx);
        }, "player 1 m in front of the dummy; the launcher in slot 3");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "key 3 during the cooldown reached the motor, started nothing and paid nothing", ctx =>
            {
                ctx.Log($"cooldown tap on {_cooldownTap} (seen {_cooldownTapSeen}); starts {SkillbarBench.Starts(_w.Attacks)}; MP {_cooldownTapMp} -> {_afterCooldownTapMp}");
                return _cooldownTap > 0 && _cooldownTapSeen && _afterCooldownTapMp >= _cooldownTapMp;
            })
            .Check(Last, "with MP one short, the slot showed MP short, dimmed", _ => _shortShown)
            .Check(Last, "key 3 with MP one short reached the motor, started nothing and paid nothing", ctx =>
            {
                ctx.Log($"short tap on {_shortTap} (seen {_shortTapSeen}), MP after {_afterShortTapMp} (cost {SkillBench.Launcher(ctx).MpCost})");
                return _shortTap > 0 && _shortTapSeen && _afterShortTapMp == SkillBench.Launcher(ctx).MpCost - 1;
            })
            .Check(Last, "only the first key press launched, and no basic attack started at all", ctx =>
            {
                ctx.Log($"launches {_w.Launches.Count}; starts {SkillbarBench.Starts(_w.Attacks)}");
                return _w.Launches.Count == 1 && _w.Attacks.Starts.Count == 0;
            })
            .Check(Last, "the slot dimmed exactly while cooling down or short of MP, and lit again once regen reached the cost", ctx =>
            {
                foreach (var e in _hudErrors.Take(5)) ctx.Log(e);
                ctx.Log($"MP set short on {_shortAt}, lit on {_litAt}");
                return _hudErrors.Count == 0 && _litAt > _shortTap;
            })
            .End(Last);
    }

    // On the frame a tap is seen: the key press reached gameplay and the motor used it up on that tick, so no key is left waiting.
    private static bool SeenAndUsedUp(ScenarioContext ctx)
    {
        var pi = SkillbarBench.Pi(ctx);
        return pi.Frame.Presses.Any(p => p.Kind == CommandKind.Skill)
            && !pi.Buffer.TryPeekNewest(pi.BufferTick, c => c.Kind == CommandKind.Skill, out _);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var mp = SkillBench.Progress(ctx).User.Mp;
        var cost = SkillBench.Launcher(ctx).MpCost;
        var left = player.Motor.LauncherCooldownLeft;
        if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, SkillbarBench.Key);
        if (_w.Launches.Count > 0 && _litAt < 0 && SkillbarBench.HudMismatch(ctx) is { } error) _hudErrors.Add(error);
        if (_cooldownTap < 0 && _w.Launches.Count == 1 && !player.Motor.Chain.IsAttacking && left > 20)
        {
            _cooldownTap = ctx.Frame;
            _cooldownTapMp = mp.Current;
            _w.Attacks.Tap(ctx, SkillbarBench.Key);
        }
        if (ctx.Frame == _cooldownTap + AttackWatch.InputLatency)
        {
            _afterCooldownTapMp = mp.Current;
            _cooldownTapSeen = SeenAndUsedUp(ctx);
        }
        if (_shortAt < 0 && _cooldownTap > 0 && ctx.Frame > _cooldownTap + AttackWatch.InputLatency && left == 0 && !player.Motor.Chain.IsAttacking)
        {
            _shortAt = ctx.Frame;
            // Setting MP drops the partial point, so regen needs a whole step to add the missing one.
            mp.Set(cost - 1);
            return;
        }
        if (_shortAt > 0 && ctx.Frame == _shortAt + 1)
        {
            _shortShown = SkillbarBench.Hud(ctx).Shown(SkillbarBench.Slot) is { Status: SkillSlotStatus.ShortMp, Dimmed: true }
                && SkillbarBench.Hud(ctx).IsDrawnDimmed(SkillbarBench.Slot);
            _shortTap = ctx.Frame;
            _w.Attacks.Tap(ctx, SkillbarBench.Key);
        }
        if (ctx.Frame == _shortTap + AttackWatch.InputLatency)
        {
            _afterShortTapMp = mp.Current;
            _shortTapSeen = SeenAndUsedUp(ctx);
        }
        if (_shortTap > 0 && _litAt < 0 && mp.Current >= cost) _litAt = ctx.Frame;
    }
}

/// <summary>
/// Key 3 pressed early in L1 waits and fires the launcher on the first tick of L1's skill cancel window, not before. After
/// a dodge, a key press 19 ticks old when the player is free again doesn't fire; one 18 ticks old does.
/// </summary>
public sealed class SkillbarKeyBufferScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 330;

    private readonly LaunchWatch _w = new();
    private bool _keyInL1Sent;
    private int _keyInL1Tick = -1;

    // Two rounds after the launcher is ready again: a dodge, then key 3 so it is 19 (round 0), then 18 (round 1) ticks
    // old on the first tick the player is free again.
    private int _round = -1;
    private int _tapAt = -1;
    private bool _wasDodging;
    private readonly long[] _pressTicks = [-1, -1];
    private readonly long[] _freeTicks = [-1, -1];
    private readonly int[] _freeFrames = [-1, -1];
    private readonly long[] _launchTicks = [-1, -1];

    public override string Name => "skillbar_key_buffer";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            SkillbarBench.BindLauncher(ctx);
        }, "player 1 m in front of the dummy; the launcher in slot 3");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "key 3 pressed on L1's tick 2 started the launcher on the first tick of L1's skill cancel window", ctx =>
            {
                var l1 = LaunchWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                ctx.Log($"key seen on L1 tick {_keyInL1Tick}; cancel window from {l1.CancelWindow.Start}; launches {string.Join(", ", _w.Launches)}");
                return _w.Launches.Count >= 1 && _w.Launches[0].Previous == new ChainStep(AttackButton.Left, 1)
                    && _w.Launches[0].PreviousTick + 1 == l1.CancelWindow.Start && _keyInL1Tick == AttackWatch.InputLatency
                    && l1.CancelledBy.HasFlag(AttackCancels.Skill);
            })
            .Check(Last, "after a dodge, the key press 19 ticks old on the first free tick fired nothing; one 18 ticks old fired on that tick", ctx =>
            {
                var buffer = LaunchWatch.Player(ctx).SkillInputTuning.BufferTicks;
                ctx.Log($"buffer {buffer}; presses {string.Join(", ", _pressTicks)}, first free ticks {string.Join(", ", _freeTicks)}, launches {string.Join(", ", _launchTicks)}");
                return _freeTicks[0] - _pressTicks[0] == buffer + 1 && _launchTicks[0] < 0
                    && _freeTicks[1] - _pressTicks[1] == buffer && _launchTicks[1] == _freeTicks[1] && _w.Launches.Count == 2;
            })
            .Check(Last, "no basic attack came from the key presses", _ => _w.Attacks.Starts.Count(a => a.Step == new ChainStep(AttackButton.Left, 1)) == 1)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var motor = player.Motor;
        var chain = motor.Chain;
        var pi = SkillbarBench.Pi(ctx);
        if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, InputActions.AttackLeft);
        if (!_keyInL1Sent && chain is { Step: { Button: AttackButton.Left, Step: 1 } } && chain.Tick == 0)
        {
            _keyInL1Sent = true;
            _keyInL1Tick = chain.Tick + AttackWatch.InputLatency;
            _w.Attacks.Tap(ctx, SkillbarBench.Key);
        }
        if (_round < 0 && _w.Launches.Count == 0) return;

        if (_round >= 0)
        {
            foreach (var press in pi.Frame.Presses)
                if (press.Kind == CommandKind.Skill && _pressTicks[_round] < 0) _pressTicks[_round] = press.Tick;
            if (player.LastEvents.HasFlag(MotorEvents.LauncherStarted)) _launchTicks[_round] = pi.BufferTick;
            var dodging = motor.State == MotorState.Dodging;
            // The step that ends the dodge is the first one free to start a skill.
            if (_wasDodging && !dodging && _freeTicks[_round] < 0)
            {
                _freeTicks[_round] = pi.BufferTick;
                _freeFrames[_round] = ctx.Frame;
            }
            _wasDodging = dodging;
            if (ctx.Frame == _tapAt) _w.Attacks.Tap(ctx, SkillbarBench.Key);
            if (_w.Attacks.Dodges.Count == _round + 1 && _w.Attacks.Dodges[_round].Frame == ctx.Frame)
            {
                // The dodge started on the tick this frame saw; it is free again TotalTicks later, and a tap sent now is seen InputLatency later.
                var age = player.SkillInputTuning.BufferTicks + 1 - _round;
                _tapAt = ctx.Frame + motor.Dodge.TotalTicks - age - AttackWatch.InputLatency;
            }
        }
        var roundDone = _round < 0 || (_freeFrames[_round] > 0 && ctx.Frame > _freeFrames[_round] + 10);
        if (_round < 1 && roundDone && motor.LauncherCooldownLeft == 0 && !chain.IsAttacking && motor.State == MotorState.Grounded)
        {
            _round++;
            _wasDodging = false;
            _w.Attacks.Tap(ctx, InputActions.Dodge);
        }
    }
}

/// <summary>
/// A waiting key for a ready skill beats a newer key that can't fire: with the launcher cooling down in slot 3 and a ready
/// test skill in slot 4, key 4 seen on L1's tick 2 and key 3 on its tick 3 start the test skill on the first tick of L1's
/// skill cancel window; key 3 starts nothing (no L2).
/// </summary>
public sealed class SkillbarReadyKeyBeatsNewerSpentKeyScenario : Scenario
{
    private const string TestId = "warrior.test_strike";
    private const int ReadySlot = 4;
    private const int Begin = 20;
    private const int Last = 120;

    private readonly LaunchWatch _w = new();
    private int _sent;
    private int _skillFrame = -1;
    private string _skill = "";
    private ChainStep? _skillReplaced;
    private int _skillReplacedTick = -1;
    private ChainStep? _lastStep;
    private int _lastTick = -1;

    public override string Name => "skillbar_ready_key_beats_newer_spent_key";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var catalog = SkillCatalog.Current;
            var record = SkillSession.Replace(player.PlayerId, catalog.SkillsOf(SkillSession.DefaultClass).Append(SkillbarBench.TestStrike(TestId)).ToList(),
                SkillbarBench.TreeWith(TestId));
            if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
            var unlock = record.Tree.Unlock(TestId, int.MaxValue, record.Tree.PointsSpent + record.Tree.Data.PointsPerRank);
            if (unlock != SkillTreeResult.Done) throw new ScenarioFailure($"unlock: {unlock}");
            player.ReloadSkills();
            if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
            _w.Setup(ctx);
            SkillbarBench.BindLauncher(ctx);
            if (record.Bar.Assign(ReadySlot, TestId) != SkillbarResult.Done) throw new ScenarioFailure("binding the test skill to slot 4");
            if (!record.User.TryStart(player.LaunchSkill, airborne: false, wrathFull: false, out _)) throw new ScenarioFailure("starting the launcher's cooldown");
        }, "a ready test skill in slot 4, the launcher cooling down in slot 3; player 1 m in front of the dummy");
        s.Check(Begin - 1, "slot 3 cools down and slot 4 is ready", ctx =>
            SkillbarBench.Hud(ctx).Shown(3) is { Status: SkillSlotStatus.CoolingDown } && SkillbarBench.Hud(ctx).Shown(ReadySlot) is { Status: SkillSlotStatus.Ready });
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "the test skill started on the first tick of L1's skill cancel window, cutting L1 short", ctx =>
            {
                var l1 = LaunchWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                ctx.Log($"skill {_skill} on {_skillFrame}, replacing {(_skillReplaced is { } st ? PlayerController.StepName(st) : "none")} at tick {_skillReplacedTick}; starts {SkillbarBench.Starts(_w.Attacks)}");
                return _skill.StartsWith(TestId) && _skillReplaced == new ChainStep(AttackButton.Left, 1) && _skillReplacedTick + 1 == l1.CancelWindow.Start;
            })
            .Check(Last, "no L2 and no second basic attack: L1 was the only one", _ =>
                _w.Attacks.Starts.Count == 1 && _w.Attacks.Starts[0].Step == new ChainStep(AttackButton.Left, 1))
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var chain = player.Motor.Chain;
        if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, InputActions.AttackLeft);
        if (chain is { Step: { Button: AttackButton.Left, Step: 1 } } && _sent < 2 && chain.Tick == _sent)
        {
            // Seen on L1's tick 2 (key 4), then tick 3 (key 3).
            _w.Attacks.Tap(ctx, _sent == 0 ? InputActions.Skill(ReadySlot) : SkillbarBench.Key);
            _sent++;
        }
        if (_skillFrame < 0 && player.LastEvents.HasFlag(MotorEvents.SkillStarted))
        {
            _skillFrame = ctx.Frame;
            _skill = chain.Skill?.Name ?? "none";
            _skillReplaced = _lastStep;
            _skillReplacedTick = _lastTick;
        }
        _lastStep = chain.Step;
        _lastTick = chain.Tick;
    }
}

/// <summary>
/// A newer key that can't fire doesn't use up an older key waiting for its skill: during the launcher (fired from key 3),
/// key 4 for a ready test skill the launcher can't cancel into is seen on the launcher's tick 20, and key 3 (now cooling
/// down) on its tick 22. Key 3 starts nothing (no L1 in the launcher's chain window), and key 4 fires the test skill on
/// the tick the launcher has run out.
/// </summary>
public sealed class SkillbarSpentKeyKeepsWaitingKeyScenario : Scenario
{
    private const string TestId = "warrior.test_strike";
    private const int ReadySlot = 4;
    private const int Begin = 20;
    private const int Last = 140;
    private const int ReadyTick = 20;
    private const int SpentTick = 22;

    private readonly LaunchWatch _w = new();
    private bool _readySent;
    private bool _spentSent;
    private readonly List<(int Frame, string Skill, int LauncherTick)> _skills = [];
    private int _lastLauncherTick = -1;

    public override string Name => "skillbar_spent_key_keeps_waiting_key";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var record = SkillSession.Replace(player.PlayerId,
                SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass).Append(SkillbarBench.TestStrike(TestId)).ToList(), SkillbarBench.TreeWith(TestId));
            if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
            var unlock = record.Tree.Unlock(TestId, int.MaxValue, record.Tree.PointsSpent + record.Tree.Data.PointsPerRank);
            if (unlock != SkillTreeResult.Done) throw new ScenarioFailure($"unlock: {unlock}");
            player.ReloadSkills();
            if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
            if (player.LaunchSkill?.Data.CancelInto.Contains(TestId) != false) throw new ScenarioFailure("the launcher must not cancel into the test skill");
            // Facing away from the dummy, so no hit-stop shifts the launcher's ticks.
            _w.Setup(ctx, LaunchWatch.Start, Mathf.Pi);
            SkillbarBench.BindLauncher(ctx);
            if (record.Bar.Assign(ReadySlot, TestId) != SkillbarResult.Done) throw new ScenarioFailure("binding the test skill to slot 4");
        }, "the launcher in slot 3, a ready test skill in slot 4 the launcher can't cancel into; player facing away from the dummy");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "both keys were sent inside the launcher's chain window, and key 3 started no basic attack", ctx =>
            {
                var launcher = SkillBench.Launcher(ctx);
                ctx.Log($"launches {string.Join(", ", _w.Launches)}; starts {SkillbarBench.Starts(_w.Attacks)}; skills {string.Join(", ", _skills)}; hits {_w.Hits.Count}; "
                    + $"chain window {launcher.Frames.ChainWindow.Start}-{launcher.Frames.ChainWindow.End}");
                return _readySent && _spentSent && launcher.Frames.ChainWindow.Contains(SpentTick) && _w.Launches.Count == 1 && _w.Hits.Count == 0
                    && _w.Attacks.Starts.Count == 0;
            })
            .Check(Last, "key 4 fired the test skill on the tick the launcher ran out", ctx =>
                _skills.Count == 2 && _skills[1].Skill == TestId && _skills[1].LauncherTick + 1 == SkillBench.Launcher(ctx).Frames.TotalTicks)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        var chain = player.Motor.Chain;
        if (ctx.Frame == Begin) _w.Attacks.Tap(ctx, SkillbarBench.Key);
        if (player.LastEvents.HasFlag(MotorEvents.SkillStarted)) _skills.Add((ctx.Frame, chain.Skill?.Data.Id ?? "none", _lastLauncherTick));
        _lastLauncherTick = chain.IsLauncher ? chain.Tick : -1;
        if (!chain.IsLauncher) return;
        if (!_readySent && chain.Tick == ReadyTick - AttackWatch.InputLatency)
        {
            _readySent = true;
            _w.Attacks.Tap(ctx, InputActions.Skill(ReadySlot));
        }
        else if (!_spentSent && chain.Tick == SpentTick - AttackWatch.InputLatency)
        {
            _spentSent = true;
            _w.Attacks.Tap(ctx, SkillbarBench.Key);
        }
    }
}

/// <summary>
/// Key 3 tapped on the first floored tick of a knockdown fires nothing: not while floored, not after the get-up. A fresh
/// press after the get-up fires the launcher.
/// </summary>
public sealed class SkillbarKeyOnKnockdownScenario : Scenario
{
    private const int HitAt = 20;
    private const int Last = 300;

    private readonly ReactionSetup.HitLog _log = new();
    private readonly AttackWatch _w = new();
    private Hitbox? _strike;
    private int _reactionTickWhenSeen = -2;
    private bool _pressSeenFloored;
    private int _upFrame = -1;
    private int _freshTap = -1;
    private readonly List<(int Frame, string What)> _starts = [];
    private int _mpBeforeFresh = -1;
    private int _mpAtLaunch = -1;

    public override string Name => "skillbar_key_on_knockdown";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            _strike = ReactionSetup.EnemyStrike(ctx, "scenario_skillbar_knockdown", ReactionSetup.OpenSpot, new Vector3(0, 0, -1f), hitStop: 0, knocksDown: true);
            _log.Start(ctx, _strike);
            SkillbarBench.BindLauncher(ctx);
        }, "player in the open with a knocks-down enemy hitbox on them; the launcher in slot 3");
        s.At(HitAt, _ => _strike!.Activate(1), "the knocks-down hit");
        s.At(HitAt + 1, ctx =>
        {
            var motor = DodgeSetup.Player(ctx).Motor;
            if (motor.State != MotorState.KnockedDown) throw new ScenarioFailure($"not floored after the hit: {motor.State}");
            _reactionTickWhenSeen = motor.ReactionTick;
        }, "floored by the hit, before any floored step");
        s.Tap(HitAt + 1, SkillbarBench.Key);
        s.Check(HitAt + 2, "key 3 reached gameplay on the first floored tick", ctx =>
        {
            var motor = DodgeSetup.Player(ctx).Motor;
            _pressSeenFloored = SkillbarBench.Pi(ctx).Frame.Presses.Any(p => p is { Kind: CommandKind.Skill, Slot: SkillbarBench.Slot });
            ctx.Log($"reaction tick when floored was seen: {_reactionTickWhenSeen}, now {motor.ReactionTick} ({motor.State})");
            return _pressSeenFloored && motor.State == MotorState.KnockedDown && motor.ReactionTick == _reactionTickWhenSeen + 1;
        });
        AttackWatch.EveryFrame(s, _w, HitAt + 1, Last, Watch);
        s.Check(Last, "no skill or attack started from the floored press, through the get-up", ctx =>
            {
                ctx.Log($"up on {_upFrame}, fresh tap on {_freshTap}; starts {string.Join(", ", _starts)}");
                return _upFrame > 0 && _freshTap > _upFrame && _starts.All(st => st.Frame > _freshTap);
            })
            .Check(Last, "a fresh press after the get-up fired the launcher on the tick it was seen and paid its cost", ctx =>
                _starts.Count == 1 && _starts[0] == (_freshTap + AttackWatch.InputLatency, "launcher")
                && _mpAtLaunch == _mpBeforeFresh - SkillBench.Launcher(ctx).MpCost)
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var events = player.LastEvents;
        if (events.HasFlag(MotorEvents.LauncherStarted))
        {
            _starts.Add((ctx.Frame, "launcher"));
            _mpAtLaunch = SkillBench.Mp(ctx);
        }
        else if (events.HasFlag(MotorEvents.AttackStarted)) _starts.Add((ctx.Frame, "attack"));
        if (_upFrame < 0 && ctx.Frame > HitAt + 2 && player.Motor.State == MotorState.Grounded) _upFrame = ctx.Frame;
        if (_upFrame > 0 && _freshTap < 0 && ctx.Frame == _upFrame + 30)
        {
            _freshTap = ctx.Frame;
            _mpBeforeFresh = SkillBench.Mp(ctx);
            _w.Tap(ctx, SkillbarBench.Key);
        }
    }
}

/// <summary>Records the player's skill and attack starts frame by frame, for the input gate scenarios.</summary>
internal sealed class StartLog
{
    public List<(int Frame, string What)> Starts { get; } = [];

    public void Watch(ScenarioScript s, int from, int to) =>
        Enumerable.Range(from, to - from + 1).ToList().ForEach(f => s.At(f, ctx =>
        {
            var events = LaunchWatch.Player(ctx).LastEvents;
            if (events.HasFlag(MotorEvents.SkillStarted)) Starts.Add((ctx.Frame, "skill"));
            else if (events.HasFlag(MotorEvents.AttackStarted)) Starts.Add((ctx.Frame, "attack"));
        }, "record starts"));

    public override string ToString() => string.Join(", ", Starts);
}

/// <summary>
/// Key 3 pressed on the tick the system menu opens fires nothing, nor does a press while it is open, also after it closes.
/// A press after it closed fires the launcher.
/// </summary>
public sealed class SkillbarKeyUnderMenuScenario : Scenario
{
    private const int OpenAt = 20;
    private const int CloseAt = 28;
    private const int FreshAt = 60;
    private const int Last = 70;

    private readonly StartLog _log = new();

    public override string Name => "skillbar_key_under_menu";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            SkillbarBench.BindLauncher(ctx);
        }, "player in the open; the launcher in slot 3")
            .Tap(OpenAt, InputActions.SystemMenu)
            .Tap(OpenAt, SkillbarBench.Key)
            .Check(OpenAt + 1, "the menu opened and input is off", ctx => SystemMenu.IsOpenIn(ctx.Tree) && !SkillbarBench.Pi(ctx).ReadsKeys)
            .Tap(OpenAt + 4, SkillbarBench.Key)
            .Tap(CloseAt, InputActions.SystemMenu)
            .Check(CloseAt + 1, "the menu closed and input is back", ctx => !SystemMenu.IsOpenIn(ctx.Tree) && SkillbarBench.Pi(ctx).ReadsKeys)
            .Tap(FreshAt, SkillbarBench.Key);
        _log.Watch(s, OpenAt, Last);
        s.Check(Last, "nothing started from the presses on the opening tick and under the menu; the press after it fired the launcher", ctx =>
            {
                ctx.Log($"starts {_log}; MP {SkillBench.Mp(ctx)}");
                return _log.Starts.Count == 1 && _log.Starts[0] == (FreshAt + 1, "skill") && LaunchWatch.Player(ctx).Motor.Chain.IsLauncher;
            })
            .End(Last);
    }
}

#if DEBUG
/// <summary>
/// Key 3 pressed on the tick the dev console opens fires nothing, nor does a press while it is open, also after it closes.
/// A press after it closed fires the launcher. Debug builds only, like the console.
/// </summary>
public sealed class SkillbarKeyUnderConsoleScenario : Scenario
{
    private const int OpenAt = 20;
    private const int CloseAt = 28;
    private const int FreshAt = 60;
    private const int Last = 70;

    private readonly StartLog _log = new();

    public override string Name => "skillbar_key_under_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            SkillbarBench.BindLauncher(ctx);
        }, "player in the open; the launcher in slot 3")
            .Tap(OpenAt, DevConsole.ToggleAction)
            .Tap(OpenAt, SkillbarBench.Key)
            .Check(OpenAt + 1, "the console opened and input is off", ctx => Console(ctx).IsOpen && !SkillbarBench.Pi(ctx).ReadsKeys)
            .Tap(OpenAt + 4, SkillbarBench.Key)
            .Tap(CloseAt, DevConsole.ToggleAction)
            .Check(CloseAt + 1, "the console closed and input is back", ctx => !Console(ctx).IsOpen && SkillbarBench.Pi(ctx).ReadsKeys)
            .Tap(FreshAt, SkillbarBench.Key);
        _log.Watch(s, OpenAt, Last);
        s.Check(Last, "nothing started from the presses on the opening tick and under the console; the press after it fired the launcher", ctx =>
            {
                ctx.Log($"starts {_log}; MP {SkillBench.Mp(ctx)}");
                return _log.Starts.Count == 1 && _log.Starts[0] == (FreshAt + 1, "skill") && LaunchWatch.Player(ctx).Motor.Chain.IsLauncher;
            })
            .End(Last);
    }

    private static DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<DevConsole>("DevTools/DevConsole");
}

/// <summary>
/// The console's <c>bind</c> and <c>unbind</c>: an unknown skill, an unlearned one and a bad slot are refused; binding a
/// learned skill shows it on the HUD (a skill with no short name in its file shows a name made from its id); binding it
/// to another slot moves it; <c>unbind</c> empties a slot.
/// </summary>
public sealed class SkillbarConsoleBindScenario : Scenario
{
    private const string TestId = "warrior.test_strike";

    private readonly List<string> _results = [];

    public override string Name => "skillbar_console_bind";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var skills = SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass).Append(SkillbarBench.TestStrike(TestId)).ToList();
            var record = SkillSession.Replace(player.PlayerId, skills, SkillbarBench.TreeWith(TestId));
            if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
            player.ReloadSkills();
            if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
        }, "add an unlearned test skill without a short name to the player's tree")
        .Check(2, "bind refuses an unlearned skill, an unknown skill and slots 0 and 10", ctx =>
        {
            var refused = new[] { $"bind 3 {TestId}", "bind 3 warrior.nothing", $"bind 0 {Launcher(ctx)}", $"bind 10 {Launcher(ctx)}", "bind 3" }
                .Select(line => Submit(ctx, line)).ToList();
            return refused.All(r => !r.Ok) && refused[0].Message.Contains("not learned") && Enumerable.Range(1, 9).All(i => Bar(ctx).SkillAt(i) is null);
        })
        .Check(2, "bind puts the launcher in slot 3; after learn, the test skill in slot 5", ctx =>
            Submit(ctx, $"bind 3 {Launcher(ctx)}").Ok && Submit(ctx, $"learn {TestId}").Ok && Submit(ctx, $"bind 5 {TestId}").Ok
            && Bar(ctx).SkillAt(3) == Launcher(ctx) && Bar(ctx).SkillAt(5) == TestId)
        .Check(4, "the HUD shows both, the test skill under a name made from its id", ctx =>
        {
            var hud = SkillbarBench.Hud(ctx);
            ctx.Log($"slot 3 '{hud.ShownName(3)}' ({hud.ShownNameLines(3)} lines), slot 5 '{hud.ShownName(5)}' ({hud.ShownNameLines(5)} lines, {hud.Shown(5)})");
            return hud.Shown(3)?.SkillId == Launcher(ctx) && hud.Shown(5) is { Status: SkillSlotStatus.Ready, SkillId: TestId }
                && hud.ShownName(5) == "Test strike" && hud.ShownNameLines(5) == 2 && hud.ShownNameLines(3) == 1
                && hud.ShownName(3) == SkillCatalog.Current.ShortNameOf(Launcher(ctx));
        })
        .Check(4, "binding the launcher to slot 5 moves it there; the test skill leaves the bar", ctx =>
            Submit(ctx, $"bind 5 {Launcher(ctx)}").Ok && Bar(ctx).SkillAt(3) is null && Bar(ctx).SkillAt(5) == Launcher(ctx) && Bar(ctx).SlotOf(TestId) == 0)
        .Check(6, "the HUD shows slot 3 empty and the launcher in slot 5", ctx =>
        {
            var hud = SkillbarBench.Hud(ctx);
            return hud.Shown(3) is { Status: SkillSlotStatus.Empty } && hud.ShownName(3) == "" && hud.Shown(5)?.SkillId == Launcher(ctx);
        })
        .Check(6, "unbind empties slot 5; again says it was empty; a bad slot is refused", ctx =>
        {
            var first = Submit(ctx, "unbind 5");
            var again = Submit(ctx, "unbind 5");
            var bad = Submit(ctx, "unbind 0");
            return first.Ok && again.Ok && again.Message.Contains("already") && !bad.Ok && Bar(ctx).SkillAt(5) is null;
        })
        .Check(8, "the HUD shows every slot empty", ctx =>
            Enumerable.Range(1, Skillbar.SlotCount).All(i => SkillbarBench.Hud(ctx).Shown(i) is { Status: SkillSlotStatus.Empty }))
        .Check(8, "log", ctx =>
        {
            foreach (var r in _results) ctx.Log(r);
            return true;
        })
        .End(9);

    private static string Launcher(ScenarioContext ctx) => LaunchWatch.Player(ctx).LaunchSkillId;

    private static Skillbar Bar(ScenarioContext ctx) => SkillBench.Progress(ctx).Bar;

    private Combat.Commands.CommandResult Submit(ScenarioContext ctx, string line)
    {
        var console = ctx.Tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
        var result = console.Submit(line);
        _results.Add($"{line} -> {(result.Ok ? "ok" : "error")}: {result.Message}");
        return result;
    }
}
#endif

/// <summary>
/// S+LMB and key 3 (the launcher's slot) on the same tick fire the launcher once, and no basic attack follows, also not
/// within 30 ticks after it ends.
/// </summary>
public sealed class SequenceThenSameSkillKeyScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 160;

    private readonly LaunchWatch _w = new();
    private int _endFrame = -1;

    public override string Name => "sequence_then_same_skill_key";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            SkillbarBench.BindLauncher(ctx);
        }, "player 1 m in front of the dummy; the launcher in slot 3");
        LaunchWatch.EveryFrame(s, _w, Begin, Last, ctx =>
        {
            if (ctx.Frame == Begin)
            {
                _w.TapLaunch(ctx);
                _w.Attacks.Tap(ctx, SkillbarBench.Key);
            }
            var player = LaunchWatch.Player(ctx);
            if (_endFrame < 0 && _w.Launches.Count == 1 && !player.Motor.Chain.IsLauncher) _endFrame = ctx.Frame;
        });
        s.Check(Last, "one launcher on the tick S+LMB and key 3 were seen; no basic attack within 30 ticks after it ended", ctx =>
            {
                ctx.Log($"launches {string.Join(", ", _w.Launches)}, launcher ended on {_endFrame}; starts {SkillbarBench.Starts(_w.Attacks)}");
                return _w.Launches.Count == 1 && _w.Launches[0].Frame == Begin + AttackWatch.InputLatency && _endFrame > 0 && Last >= _endFrame + 30
                    && _w.Attacks.Starts.Count == 0;
            })
            .End(Last);
    }
}

/// <summary>
/// The window can't shrink below the minimum size from the project settings (1152x648). At that size and at 1280x720, no
/// skillbar slot overlaps the HP and MP block or the dodge overlay's bars and labels, checked mid-dodge and mid-attack when
/// the overlay's labels have text.
/// </summary>
public sealed class SkillbarLayoutScenario : Scenario
{
    private static readonly Vector2I Wide = new(1280, 720);

    private readonly List<string> _overlaps = [];
    private Vector2I _before;

    public override string Name => "skillbar_layout";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            SparringSetup.Quiet(ctx);
            _before = ctx.Tree.Root.Size;
        }, "player in the open");
        s.Check(1, "the window's minimum size is 1152x648, from the project settings", ctx =>
        {
            var min = ctx.Tree.Root.MinSize;
            ctx.Log($"minimum {min}, setting {ProjectSettings.GetSetting(Main.MinWindowSizeSetting)}, window {_before}");
            return min == new Vector2I(1152, 648) && min == Main.MinWindowSize()
                && ProjectSettings.GetSetting(Main.MinWindowSizeSetting).VariantType == Variant.Type.Vector2I;
        });
        // A headless run's window may be tiny; size it by hand for each layout.
        Layout(s, 2, new Vector2I(1152, 648), "1152x648");
        Layout(s, 102, Wide, "1280x720");
        s.Check(201, "no slot overlaps the HP and MP block or the dodge overlay", ctx =>
            {
                foreach (var o in _overlaps.Take(8)) ctx.Log(o);
                return _overlaps.Count == 0;
            })
            .At(201, ctx => ctx.Tree.Root.Size = _before, "put the window size back")
            .End(202);
    }

    private void Layout(ScenarioScript s, int from, Vector2I size, string what) => s
        .At(from, ctx => ctx.Tree.Root.Size = size, $"the window at {what}")
        .Check(from + 2, $"the window is {what}", ctx => ctx.Tree.Root.GetVisibleRect().Size == (Vector2)size)
        .Tap(from + 3, InputActions.Dodge)
        .At(from + 8, ctx => Collect(ctx, $"{what}, mid-dodge"), $"compare the rects mid-dodge at {what}")
        .Tap(from + 40, InputActions.AttackLeft)
        .At(from + 44, ctx => Collect(ctx, $"{what}, mid-attack"), $"compare the rects mid-attack at {what}");

    private void Collect(ScenarioContext ctx, string when)
    {
        var bar = SkillbarBench.Hud(ctx);
        if (!bar.IsShown) throw new ScenarioFailure("the skillbar isn't shown");
        var hp = LifeBench.Hud(ctx).ScreenRects().Select(r => ("HP/MP", r));
        var overlay = ctx.Get<DodgeOverlay>("DodgeOverlay").ScreenRects().Select(r => ("overlay", r));
        var others = hp.Concat(overlay).Where(o => o.r.Size.X > 0 && o.r.Size.Y > 0).ToList();
        if (others.Count < 7) throw new ScenarioFailure($"only {others.Count} rects to compare");
        for (var slot = 1; slot <= Skillbar.SlotCount; slot++)
        {
            var rect = bar.SlotRect(slot);
            foreach (var (what, other) in others)
                if (rect.Intersects(other)) _overlaps.Add($"{when}: slot {slot} {rect} overlaps {what} {other}");
        }
    }
}

/// <summary>
/// Slot 3's key label follows its binding at runtime: a mouse button shows a short label, no binding shows a dash, and the
/// default key comes back with the default bindings.
/// </summary>
public sealed class SkillbarKeyLabelsScenario : Scenario
{
    public override string Name => "skillbar_key_labels";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(2, "slot 3 shows its default key", ctx => SkillbarBench.Hud(ctx).ShownKey(3) == "3")
        .At(3, _ =>
        {
            InputMap.ActionEraseEvents(InputActions.Skill(3));
            InputMap.ActionAddEvent(InputActions.Skill(3), new InputEventMouseButton { ButtonIndex = MouseButton.Xbutton1 });
        }, "bind skill 3 to mouse button 4 only")
        .Check(14, "slot 3 shows the mouse button; slot 2 still its key", ctx =>
        {
            ctx.Log($"slot 3 '{SkillbarBench.Hud(ctx).ShownKey(3)}', slot 2 '{SkillbarBench.Hud(ctx).ShownKey(2)}'");
            return SkillbarBench.Hud(ctx).ShownKey(3) == SkillbarHud.MouseText(MouseButton.Xbutton1) && SkillbarBench.Hud(ctx).ShownKey(2) == "2";
        })
        .At(15, _ => InputMap.ActionEraseEvents(InputActions.Skill(3)), "unbind skill 3")
        .Check(26, "slot 3 shows the unbound dash", ctx => SkillbarBench.Hud(ctx).ShownKey(3) == SkillbarHud.UnboundKey)
        .At(27, ctx => InputBindings.Apply(InputBindings.LoadDefaults(out var _)), "restore the default bindings")
        .Check(38, "slot 3 shows its default key again", ctx => SkillbarBench.Hud(ctx).ShownKey(3) == "3")
        .End(39);
}
