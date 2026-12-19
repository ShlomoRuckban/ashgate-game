using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The Warrior's shipped basic set as the scenarios use it: ids, data from the game's own catalog, and the S+RMB press.</summary>
internal static class BaseSkills
{
    public const string BlastId = "warrior.shield_blast";
    public const string SwingId = "warrior.side_swing";

    public static SkillData Data(string id) =>
        SkillCatalog.Current.Skills.SingleOrDefault(s => s.Id == id) ?? throw new ScenarioFailure($"no shipped skill '{id}'");

    /// <summary>S and RMB go down together on the next frame: gameplay sees S+RMB on one tick.</summary>
    public static void PressBlast(ScenarioContext ctx)
    {
        ctx.SendNextFrame(InputActions.MoveBack, true);
        ctx.SendNextFrame(InputActions.AttackRight, true);
    }

    /// <summary>The player's hits on the dummy with <paramref name="attackId"/>.</summary>
    public static List<HitEvent> HitsOf(List<HitEvent> hits, string attackId) => hits.Where(h => h.AttackId == attackId).ToList();
}

/// <summary>
/// S+RMB in front of the dummy, S held through the whole skill: the shield blast starts on the tick it is seen, pays its MP
/// and starts its cooldown, steps 0.6 m back over its first 10 ticks without turning, and its one hit lands on the dummy with
/// its data damage.
/// </summary>
public abstract class ShieldBlastOnDummyScenario : Scenario
{
    /// <summary>How far in front of the dummy's centre the player starts, metres.</summary>
    protected abstract float Distance { get; }

    /// <summary>Also check the dash's end (the dummy's body doesn't block it from this distance).</summary>
    protected abstract bool ChecksDashEnd { get; }

    private const int Press = 10;
    private const int Last = 120;

    private readonly List<HitEvent> _hits = [];
    private int _startFrame = -1;
    private Vector3 _before;
    private Vector3 _afterBack;
    private Vector3 _end;
    private float _startYaw;
    private bool _turned;
    private int _mpAtStart = -1;
    private int _cooldownAtStart = -1;
    private bool _shot;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                new LaunchWatch().Setup(ctx, new Vector3(0, 0, -3f + Distance));
                var player = LaunchWatch.Player(ctx);
                LaunchWatch.Dummy(ctx).HitReceived += hit =>
                {
                    if (hit.AttackerId == player.GetInstanceId()) _hits.Add(hit);
                };
            }, "player in front of the dummy")
            .Press(Press, InputActions.MoveBack)
            .Tap(Press, InputActions.AttackRight);
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "watch the blast");
        s.Check(Last, "the blast started on the S+RMB tick, paid 10 MP and started its 480-tick cooldown", ctx =>
            {
                ctx.Log($"start frame {_startFrame}, MP {_mpAtStart}, cooldown {_cooldownAtStart}");
                return _startFrame == Press + 1 && _mpAtStart == SkillBench.Progress(ctx).User.Mp.Max - 10 && _cooldownAtStart == 480;
            })
            .Check(Last, "the blast's one hit landed on the dummy for 12", ctx =>
            {
                ctx.Log($"hits: {string.Join(", ", _hits.Select(h => $"{h.AttackId} {h.Outcome} {h.Damage}"))}");
                return _hits.Count == 1 && _hits[0] is { AttackId: "warrior.shield_blast.h1", Outcome: HitOutcome.Hit, Damage: 12 };
            })
            .Check(Last, "it stepped 0.6 m straight back over ticks 0-9 (and, when checked, ended 0.4 m forward after the 1 m dash) and never turned", ctx =>
            {
                var back = _afterBack.Z - _before.Z;
                var end = _end.Z - _before.Z;
                ctx.Log($"back {back:0.000} m (x {_afterBack.X - _before.X:0.000}), end {end:0.000} m, turned {_turned}");
                return Mathf.Abs(back - 0.6f) < 0.02f && Mathf.Abs(_afterBack.X - _before.X) < 0.02f && !_turned
                    && (!ChecksDashEnd || Mathf.Abs(end + 0.4f) < 0.02f);
            })
            .Release(Last - 1, InputActions.MoveBack)
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        if (_startFrame < 0)
        {
            if (player.Motor.Chain.Skill?.Id != BaseSkills.BlastId)
            {
                _before = player.GlobalPosition;
                _startYaw = player.Motor.Yaw;
                return;
            }
            _startFrame = ctx.Frame;
            _mpAtStart = SkillBench.Mp(ctx);
            _cooldownAtStart = SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(BaseSkills.BlastId);
        }
        // The start frame already shows tick 0's move, so ticks 0-9 are done nine frames later.
        if (ctx.Frame == _startFrame + 9) _afterBack = player.GlobalPosition;
        var running = player.Motor.Chain.Skill?.Id == BaseSkills.BlastId;
        // S stays held after the skill and walks the player back, so the end is where the skill ended.
        if (running) _end = player.GlobalPosition;
        if (running) _turned |= Mathf.Abs(Mathf.AngleDifference(player.Motor.Yaw, _startYaw)) > 0.001f;
        if (!_shot && _hits.Count > 0)
        {
            _shot = true;
            ctx.Screenshot("shield_blast_hit");
        }
    }
}

/// <summary>The shield blast 1 m in front of the dummy.</summary>
public sealed class ShieldBlastHitsDummyScenario : ShieldBlastOnDummyScenario
{
    public override string Name => "shield_blast_hits_dummy";
    protected override float Distance => 1f;
    protected override bool ChecksDashEnd => false;
}

/// <summary>
/// The shield blast from the grunt's swing range (1.6 m, <c>config/enemies/grunt.tres</c>): after the back step the dash still
/// carries the hit onto the dummy, exactly once, and ends 0.4 m forward of the start.
/// </summary>
public sealed class ShieldBlastReachesGruntRangeScenario : ShieldBlastOnDummyScenario
{
    public override string Name => "shield_blast_reaches_grunt_range";
    protected override float Distance => 1.6f;
    protected override bool ChecksDashEnd => true;
}

/// <summary>The shield blast (S+RMB, S held to the end) meets the sparring post's swing during its back step.</summary>
public abstract class ShieldBlastPostScenario : SkillGuardPostScenario
{
    protected override string SkillId => BaseSkills.BlastId;

    protected override (int Perfect, int GuardEnd) Windows
    {
        get
        {
            var blast = BaseSkills.Data(BaseSkills.BlastId);
            return (blast.PerfectGuardTicks, blast.GuardWindow.End);
        }
    }

    // The basic set is learned from level 1.
    protected override void SetUpSkill(ScenarioContext ctx) { }

    protected override void FireSkill(ScenarioContext ctx) => BaseSkills.PressBlast(ctx);

    // RMB comes up; S stays held through the skill (released when the scenario ends).
    protected override void ReleaseSkill(ScenarioContext ctx) => ctx.SendNextFrame(InputActions.AttackRight, false);
}

/// <summary>The red swing touches about 3 ticks after the blast started, inside its perfect-guard window: a perfect guard, the post staggers.</summary>
public sealed class ShieldBlastPerfectsRedScenario : ShieldBlastPostScenario
{
    public override string Name => "shield_blast_perfects_red";
    protected override WarningColour Colour => WarningColour.Red;
    protected override int KeyAtTicksLeft => 5;
    protected override bool TouchInPerfectWindow => true;
    protected override bool ExpectPerfect => true;
}

/// <summary>The red swing touches about 6 ticks after the start, after the perfect window, with S still held: blocked, no damage.</summary>
public sealed class ShieldBlastBlocksRedScenario : ShieldBlastPostScenario
{
    public override string Name => "shield_blast_blocks_red";
    protected override WarningColour Colour => WarningColour.Red;
    protected override int KeyAtTicksLeft => 8;
    protected override bool TouchInPerfectWindow => false;
    protected override bool ExpectPerfect => false;
}

/// <summary>The orange swing touches during the back step after the perfect window: blocked, not a guard break.</summary>
public sealed class ShieldBlastBlocksOrangeScenario : ShieldBlastPostScenario
{
    public override string Name => "shield_blast_blocks_orange";
    protected override WarningColour Colour => WarningColour.Orange;
    protected override int KeyAtTicksLeft => 8;
    protected override bool TouchInPerfectWindow => false;
    protected override bool ExpectPerfect => false;
}

/// <summary>
/// An orange strike from behind the player 3 ticks into the shield blast, inside its guard window: it lands with its full
/// damage and flinches the player (the guard only faces forward).
/// </summary>
public sealed class ShieldBlastBehindLandsScenario : Scenario
{
    private const int Damage = 20;
    private const int Last = 120;

    private readonly ReactionSetup.HitLog _log = new();
    private Hitbox? _strike;
    private int _skillFrame = -1;
    private bool _inGuardWindow;

    public override string Name => "shield_blast_behind_lands";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                SparringSetup.Quiet(ctx);
                var from = new Vector3(0, 0, 1.5f);
                _strike = new Hitbox
                {
                    Name = "ScenarioOrangeBehind", AttackId = "scenario_orange_behind", Damage = Damage, GuardBreak = true,
                    HitStopTicks = 6, KnockbackDistance = 0.5f, KnockbackTicks = 6, Position = SparringSetup.InFront + from, Offset = -from,
                    StepsItself = true, ShowVolume = true, Team = Team.Enemies, Size = new Vector3(1f, 1.8f, 1.6f),
                };
                ctx.Scene.AddChild(_strike);
                _log.Start(ctx, _strike);
            }, "the post quiet; an orange strike behind the player")
            .At(9, BaseSkills.PressBlast, "S+RMB")
            .At(10, ctx => ctx.SendNextFrame(InputActions.AttackRight, false), "RMB up");
        for (var f = 10; f <= Last; f++) s.At(f, Watch, "start the strike 3 ticks into the blast");
        s.Check(Last, "the strike from behind landed inside the guard window with its full damage and flinched the player", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"skill {_skillFrame}, in guard window {_inGuardWindow}, hits {_log.Hits.Count}, flinches {player.Flinches}, taken {player.DamageTaken}");
                return _skillFrame > 0 && _inGuardWindow && _log.Hits.Count == 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit, Damage: Damage }
                    && player is { Flinches: 1, HitsGuarded: 0, PerfectGuards: 0, DamageTaken: Damage };
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .Release(Last - 1, InputActions.MoveBack)
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_skillFrame < 0)
        {
            if (player.Motor.Chain.Skill?.Id != BaseSkills.BlastId) return;
            _skillFrame = ctx.Frame;
        }
        if (ctx.Frame != _skillFrame + 2) return;
        _inGuardWindow = player.Motor.InSkillGuard;
        _strike!.Activate(2);
    }
}

/// <summary>
/// The side swing: A (or D) and LMB go down together and LMB stays held. A hold of exactly the long-press threshold turns
/// L1 into the side swing on L1's tick 17, toward the held side, and it hits a dummy standing on that side for its data
/// damage; L1 itself doesn't reach it.
/// </summary>
public abstract class SideSwingScenario : Scenario
{
    protected const int Press = 10;
    private const int Last = 120;

    private readonly List<HitEvent> _hits = [];
    private int _l1Frame = -1;
    private int _swingFrame = -1;
    private int _l1TickBeforeSwing = -1;
    private bool _shot;
    private Transform3D _swordRest;
    private Transform3D? _swordAtStrike;

    /// <summary>The side the player holds (A or D); the dummy stands 1.6 m to that side.</summary>
    protected abstract string SideAction { get; }

    /// <summary>Frames LMB stays held from the press (the threshold is 18 gameplay ticks).</summary>
    protected abstract int HoldFrames { get; }

    protected abstract bool ExpectSwing { get; }

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var dummy = LaunchWatch.Dummy(ctx).GlobalPosition;
                // Facing -Z, the player's left is -X: stand 1.6 m to the dummy's other side.
                var side = SideAction == InputActions.MoveLeft ? 1.6f : -1.6f;
                new LaunchWatch().Setup(ctx, new Vector3(dummy.X + side, 0, dummy.Z));
                _swordRest = Sword(ctx).Transform;
                var player = LaunchWatch.Player(ctx);
                LaunchWatch.Dummy(ctx).HitReceived += hit =>
                {
                    if (hit.AttackerId == player.GetInstanceId()) _hits.Add(hit);
                };
            }, "player 1.6 m beside the dummy, facing -Z")
            .Press(Press, SideAction)
            .Press(Press, InputActions.AttackLeft)
            .Release(Press + HoldFrames, InputActions.AttackLeft)
            .Release(Press + 40, SideAction);
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "watch L1 and the swing");
        s.Check(Last, "L1 started on the press", _ => _l1Frame == Press + 1);
        if (ExpectSwing)
        {
            s.Check(Last, "the side swing cut L1 short on L1's tick 17 and its hit landed on the dummy for 16; L1 didn't touch it", ctx =>
            {
                ctx.Log($"L1 frame {_l1Frame}, swing frame {_swingFrame} after L1 tick {_l1TickBeforeSwing}; hits {string.Join(", ", _hits.Select(h => $"{h.AttackId} {h.Damage}"))}");
                return _l1TickBeforeSwing == 16 && _hits.Count == 1 && _hits[0] is { AttackId: "warrior.side_swing.h1", Outcome: HitOutcome.Hit, Damage: 16 };
            });
            // The character's local -X is its left: the slash ends on the held side.
            s.Check(Last, "on the swing's first active tick the sword has left its rest pose and struck to the held side", ctx =>
            {
                var left = SideAction == InputActions.MoveLeft;
                ctx.Log($"sword at the strike {_swordAtStrike?.Origin}, rest {_swordRest.Origin}");
                return _swordAtStrike is { } strike && !strike.IsEqualApprox(_swordRest) && (left ? strike.Origin.X < 0f : strike.Origin.X > 0f);
            });
        }
        else
        {
            s.Check(Last, "a hold one tick under the threshold stays a plain L1: no skill, no MP or cooldown, nothing hits the dummy", ctx =>
            {
                var progress = SkillBench.Progress(ctx);
                ctx.Log($"swing frame {_swingFrame}, hits {_hits.Count}, MP {progress.User.Mp.Current}, cooldown {progress.User.Cooldowns.TicksLeft(BaseSkills.SwingId)}");
                return _swingFrame < 0 && _hits.Count == 0 && progress.User.Mp.Current == progress.User.Mp.Max
                    && progress.User.Cooldowns.TicksLeft(BaseSkills.SwingId) == 0;
            });
        }
        s.End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        if (_l1Frame < 0 && chain.Step == new ChainStep(AttackButton.Left, 1)) _l1Frame = ctx.Frame;
        if (_swingFrame < 0 && chain.Skill?.Id == BaseSkills.SwingId) _swingFrame = ctx.Frame;
        if (_swingFrame < 0 && chain.Step == new ChainStep(AttackButton.Left, 1)) _l1TickBeforeSwing = chain.Tick;
        if (_swordAtStrike is null && chain.Skill?.Id == BaseSkills.SwingId && chain.Phase == AttackPhase.Active
            && chain.Tick == chain.Skill.Frames.StartupTicks)
            _swordAtStrike = Sword(ctx).Transform;
        if (!_shot && _hits.Count > 0)
        {
            _shot = true;
            ctx.Screenshot("side_swing_hit");
        }
    }

    private static Node3D Sword(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/WeaponSocket");
}

public sealed class SideSwingHitsLeftScenario : SideSwingScenario
{
    public override string Name => "side_swing_hits_left";
    protected override string SideAction => InputActions.MoveLeft;
    protected override int HoldFrames => 18;
    protected override bool ExpectSwing => true;
}

/// <summary>D instead of A: the swing goes right, its box mirrored, and hits a dummy on the right.</summary>
public sealed class SideSwingHitsRightScenario : SideSwingScenario
{
    public override string Name => "side_swing_hits_right";
    protected override string SideAction => InputActions.MoveRight;
    protected override int HoldFrames => 18;
    protected override bool ExpectSwing => true;
}

public sealed class SideSwingShortHoldIsL1Scenario : SideSwingScenario
{
    public override string Name => "side_swing_short_hold_is_l1";
    protected override string SideAction => InputActions.MoveLeft;
    protected override int HoldFrames => 17;
    protected override bool ExpectSwing => false;
}

/// <summary>The side swing can't go in a skillbar slot: the skillbar refuses it in every slot and the slots stay empty.</summary>
public sealed class SideSwingNotSlottableScenario : Scenario
{
    public override string Name => "side_swing_not_slottable";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "the side swing is learned, and the skillbar refuses it in slots 1 to 9", ctx =>
        {
            var bar = SkillBench.Progress(ctx).Bar;
            var results = Enumerable.Range(1, Skillbar.SlotCount).Select(slot => bar.Assign(slot, BaseSkills.SwingId)).ToList();
            ctx.Log($"results: {string.Join(", ", results)}");
            return bar.Tree.IsLearned(BaseSkills.SwingId) && results.All(r => r == SkillbarResult.NotSlottable)
                && Enumerable.Range(1, Skillbar.SlotCount).All(slot => bar.SkillAt(slot) is null);
        })
        .End(2);
}

#if DEBUG
/// <summary>The dev console's <c>bind</c> refuses the side swing with the reason, and the slot stays empty on the HUD.</summary>
public sealed class SideSwingBindRefusedScenario : Scenario
{
    private string _message = "";
    private bool _ok = true;

    public override string Name => "side_swing_bind_refused";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            var console = ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
            var result = console.Submit($"bind 3 {BaseSkills.SwingId}");
            _ok = result.Ok;
            _message = result.Message;
        }, "bind 3 warrior.side_swing")
        .Check(3, "refused with the reason; slot 3 empty on the bar and the HUD", ctx =>
        {
            ctx.Log($"ok {_ok}: {_message}");
            return !_ok && _message.Contains("can't go on the skillbar") && SkillBench.Progress(ctx).Bar.SkillAt(3) is null
                && SkillbarBench.Hud(ctx).Shown(3) is { SkillId: null };
        })
        .End(4);
}
#endif

/// <summary>L, L, then S+RMB sent on L2's tick 3: the press waits in the buffer and the shield blast cuts L2 short on the first tick of L2's skill cancel window (9).</summary>
public sealed class L2IntoShieldBlastScenario : Scenario
{
    private const int Last = 150;

    private int _l2Frame = -1;
    private int _sent = -1;
    private int _blastFrame = -1;
    private int _l2TickBeforeBlast = -1;

    public override string Name => "l2_into_shield_blast";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => new LaunchWatch().Setup(ctx), "player 1 m in front of the dummy")
            .Tap(10, InputActions.AttackLeft)
            .Tap(22, InputActions.AttackLeft);
        for (var f = 11; f <= Last; f++) s.At(f, Watch, "watch L2 and send S+RMB on its tick 3");
        s.Check(Last, "the blast started on L2's tick 9", ctx =>
            {
                var cancel = ShippedSkillWindows.L2CancelStart(ctx);
                ctx.Log($"L2 frame {_l2Frame}, S+RMB sent {_sent}, blast frame {_blastFrame} after L2 tick {_l2TickBeforeBlast}; L2 skill cancel from {cancel}");
                return _blastFrame > 0 && cancel == 9 && _l2TickBeforeBlast == cancel - 1;
            })
            .Release(Last - 1, InputActions.MoveBack)
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var chain = LaunchWatch.Player(ctx).Motor.Chain;
        var l2 = chain.Step == new ChainStep(AttackButton.Left, 2) && chain.Skill is null;
        if (_l2Frame < 0 && l2) _l2Frame = ctx.Frame;
        if (_sent < 0 && l2 && chain.Tick == 3)
        {
            _sent = ctx.Frame;
            BaseSkills.PressBlast(ctx);
        }
        if (_sent > 0 && ctx.Frame == _sent + 1) ctx.SendNextFrame(InputActions.AttackRight, false);
        if (_blastFrame < 0 && chain.Skill?.Id == BaseSkills.BlastId) _blastFrame = ctx.Frame;
        if (_blastFrame < 0 && l2) _l2TickBeforeBlast = chain.Tick;
    }
}

internal static class ShippedSkillWindows
{
    /// <summary>The first tick of L2's skill cancel window, from the player's own chain data.</summary>
    public static int L2CancelStart(ScenarioContext ctx) => LaunchWatch.Player(ctx).Motor.Chain.Tuning.Left[1].CancelWindow.Start;
}

/// <summary>
/// The game's own loading of the shipped skill files carries every field the base skills use: the blast's moves, guard and
/// perfect-guard windows, attack cancels and super armor resistance; the side swing's long press and slot refusal; the
/// launcher's per-rank cooldowns.
/// </summary>
public sealed class BaseSkillFieldsLoadScenario : Scenario
{
    public override string Name => "base_skill_fields_load";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "the shield blast file's fields arrived", ctx =>
        {
            var b = BaseSkills.Data(BaseSkills.BlastId);
            ctx.Log($"moves {string.Join("; ", b.Moves)}, guard {b.GuardWindow}, perfect {b.PerfectGuardTicks}, armor {b.SuperArmorWindow} {b.SuperArmorResistance}, "
                + $"cancels {b.CancelledByAttacks}, slottable {b.Slottable}, sequence {b.Sequence}");
            return b.Moves.Count == 2
                && b.Moves[0] == new SkillMove { Ticks = new TickWindow(0, 9), Distance = -0.6f }
                && b.Moves[1] == new SkillMove { Ticks = new TickWindow(12, 18), Distance = 1.0f }
                && b.GuardWindow == new TickWindow(0, 21) && b.PerfectGuardTicks == 5
                && b.SuperArmorWindow.IsEmpty && b.SuperArmorResistance == SkillData.DefaultSuperArmorResistance
                && b.CancelledByAttacks == (SkillAttackCancels.Left | SkillAttackCancels.Right)
                && b.Slottable && Equals(b.Sequence, InputSequence.Parse("S+R")) && b.Role == SkillRole.BasicSet;
        })
        .Check(1, "the side swing file's fields arrived", ctx =>
        {
            var w = BaseSkills.Data(BaseSkills.SwingId);
            ctx.Log($"long press {w.LongPress}, slottable {w.Slottable}, sequence {w.Sequence}");
            return w.LongPress && !w.Slottable && Equals(w.Sequence, InputSequence.Parse("A+L"));
        })
        .Check(1, "the launcher's cooldowns per rank arrived", ctx =>
        {
            var l = BaseSkills.Data("warrior.launcher");
            var cooldowns = Enumerable.Range(1, l.MaxRank).Select(r => l.Resolve(r).CooldownTicks).ToList();
            ctx.Log($"cooldowns {string.Join(", ", cooldowns)}");
            return cooldowns.SequenceEqual([150, 144, 138, 132, 126]);
        })
        .End(2);
}

/// <summary>
/// The placeholder super armor cue: a test skill on key 4 with super armor on ticks 10-40 of its 90; on every frame the cue
/// shows exactly while the motor reports super armor, and it shows inside the window and not after it.
/// </summary>
public sealed class SuperArmorCueScenario : Scenario
{
    private const int Slot = 4;
    private const int Last = 140;

    private int _mismatch = -1;
    private int _shownFrames;
    private bool _hiddenAfter;
    private int _skillFrame = -1;

    public override string Name => "super_armor_cue";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var armor = SuperArmorThroughRedAndOrangeScenario.ArmorSkill() with { SuperArmorWindow = new TickWindow(10, 40) };
                TestSkill.Learn(ctx, armor, Slot);
                SparringSetup.Quiet(ctx);
            }, "test super armor skill on key 4")
            .Tap(10, InputActions.Skill(Slot));
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                if (_mismatch < 0 && player.SuperArmorCueShown != player.Motor.HasSuperArmor) _mismatch = ctx.Frame;
                var running = player.Motor.Chain.Skill?.Id == SuperArmorThroughRedAndOrangeScenario.ArmorId;
                if (running && _skillFrame < 0) _skillFrame = ctx.Frame;
                if (player.SuperArmorCueShown)
                {
                    if (_shownFrames == 5) ctx.Screenshot("super_armor_cue");
                    _shownFrames++;
                }
                if (running && player.Motor.Chain.Tick > 40) _hiddenAfter |= !player.SuperArmorCueShown;
            }, "compare the cue with the motor");
        s.Check(Last, "the cue matched the super armor on every frame, showed for the window's 31 ticks and hid after it", ctx =>
            {
                ctx.Log($"first mismatch {_mismatch}, shown {_shownFrames} frames, hidden after {_hiddenAfter}, skill {_skillFrame}");
                return _mismatch < 0 && _shownFrames == 31 && _hiddenAfter && _skillFrame > 0;
            })
            .End(Last);
    }
}

/// <summary>
/// The "not ready" cue: S+LMB launches; a second S+LMB during the cooldown is used up without firing, and the cue shows over
/// the skillbar for its half second (30 frames at the scenarios' fixed 60 per second), then hides. Nothing shows before the spent press.
/// </summary>
public sealed class NotReadyCueScenario : Scenario
{
    private const int Second = 60;
    private const int Last = 140;

    private bool _shownEarly;
    private int _firstShown = -1;
    private int _lastShown = -1;

    public override string Name => "not_ready_cue";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => new LaunchWatch().Setup(ctx), "player 1 m in front of the dummy")
            .Press(10, InputActions.MoveBack).Tap(10, InputActions.AttackLeft).Release(11, InputActions.MoveBack)
            .Press(Second, InputActions.MoveBack).Tap(Second, InputActions.AttackLeft).Release(Second + 1, InputActions.MoveBack);
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var shown = SkillbarBench.Hud(ctx).NotReadyShown;
                if (ctx.Frame < Second) _shownEarly |= shown;
                if (!shown) return;
                if (_firstShown < 0)
                {
                    _firstShown = ctx.Frame;
                    ctx.Screenshot("not_ready");
                }
                _lastShown = ctx.Frame;
            }, "watch the cue");
        s.Check(Last, "no cue for the launch; the spent S+LMB showed it right away for half a second (30 frames), then it hid", ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                ctx.Log($"early {_shownEarly}, first {_firstShown}, last {_lastShown}, spent {player.SpentSkillPresses}");
                return !_shownEarly && player.SpentSkillPresses == 1 && _firstShown is > Second and <= Second + 3
                    && _lastShown - _firstShown + 1 == Mathf.RoundToInt(SkillbarHud.NotReadySeconds * 60);
            })
            .End(Last);
    }
}

/// <summary>
/// The shield pose through a shield blast: raised in the guard pose while the back step guards (ticks before the hit),
/// thrust ahead of it while the hit is live, and both sockets back at rest on the first frame the skill is over.
/// </summary>
public sealed class ShieldBlastLowersShieldScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 90;

    private Transform3D _swordRest;
    private Transform3D _shieldRest;
    private readonly List<string> _wrong = [];
    private int _raisedTicks;
    private int _strikeTicks;
    private int _endFrame = -1;
    private bool _restAtEnd;

    public override string Name => "shield_blast_lowers_shield";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DummySetup.MoveAside(ctx);
                DodgeSetup.Place(ctx, new Vector3(0, 0, 1));
                _swordRest = Sword(ctx).Transform;
                _shieldRest = Shield(ctx).Transform;
            }, "move the dummy aside, place the player, note the rest pose")
            .Press(Press, InputActions.MoveBack).Tap(Press, InputActions.AttackRight).Release(Press + 2, InputActions.MoveBack);
        for (var f = Press; f <= Last; f++) s.At(f, Watch, "watch the shield");
        s.Check(Last, "raised on every guarding tick before the hit, ahead of the guard pose while the hit is live, at rest once the skill ended", ctx =>
            {
                var frames = BaseSkills.Data(BaseSkills.BlastId).Frames;
                ctx.Log($"raised {_raisedTicks}, strike {_strikeTicks}, end frame {_endFrame}, rest at end {_restAtEnd}; wrong: {string.Join("; ", _wrong.Take(5))}");
                return _wrong.Count == 0 && _raisedTicks == frames.StartupTicks && _strikeTicks == frames.ActiveTicks && _endFrame > 0 && _restAtEnd;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        var shield = Shield(ctx).Transform;
        if (player.Motor.Chain.Skill?.Id == BaseSkills.BlastId)
        {
            var chain = player.Motor.Chain;
            if (chain.Phase == AttackPhase.Startup)
            {
                _raisedTicks++;
                if (!shield.IsEqualApprox(GuardPose.RaisedShield)) _wrong.Add($"tick {chain.Tick}: not raised");
            }
            else if (chain.Phase == AttackPhase.Active)
            {
                _strikeTicks++;
                if (shield.Origin.Z >= GuardPose.RaisedShield.Origin.Z) _wrong.Add($"tick {chain.Tick}: shield at z {shield.Origin.Z:0.00}, not ahead of the guard pose");
            }
            return;
        }
        if (_raisedTicks == 0 || _endFrame > 0) return;
        _endFrame = ctx.Frame;
        _restAtEnd = shield.IsEqualApprox(_shieldRest) && Sword(ctx).Transform.IsEqualApprox(_swordRest);
    }

    private static Node3D Sword(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/WeaponSocket");

    private static Node3D Shield(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/ShieldSocket");
}
