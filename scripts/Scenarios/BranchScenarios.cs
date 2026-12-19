using System.Linq;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The Warrior's branch A skills (guard and control), as the tree and the scenarios name them.</summary>
internal static class BranchSkills
{
    public const string SweepId = "warrior.shield_sweep";
    public const string BashId = "warrior.bulwark_bash";
    public const string StompId = "warrior.heaving_stomp";
}

/// <summary>
/// The branch choice in the skill window: at level 9 both choose buttons are disabled and both branch sections are locked until
/// level 10. At level 10 choosing branch A asks first; cancel leaves no branch; choose and confirm opens branch A's section (its
/// first skill can be unlocked) while branch B's stays locked, and the choose buttons are gone. Ends with the window open on
/// the chosen branch (screenshot <c>branch_a_chosen</c>).
/// </summary>
public sealed class BranchChoiceWindowScenario : Scenario
{
    public override string Name => "branch_choice_window";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static SkillWindow Window(ScenarioContext ctx) => SkillWindowBench.Window(ctx);

    private static Button Choose(ScenarioContext ctx, SkillSection branch) =>
        Window(ctx).ChooseButton(branch) ?? throw new ScenarioFailure($"no choose button for {branch}");

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => SkillBench.Progress(ctx).Level.SetLevel(9, 0), "level 9")
        .Tap(2, InputActions.Skills)
        .Check(3, "at level 9 both choose buttons show but are disabled, and both branch sections say they open at level 10", ctx =>
        {
            var w = Window(ctx);
            ctx.Log($"'{w.SectionHeader(SkillSection.BranchA)}' | '{w.SectionHeader(SkillSection.BranchB)}' | tooltip '{Choose(ctx, SkillSection.BranchA).TooltipText}'");
            return w.IsOpen && Choose(ctx, SkillSection.BranchA) is { Visible: true, Disabled: true } && Choose(ctx, SkillSection.BranchB) is { Visible: true, Disabled: true }
                && w.SectionHeader(SkillSection.BranchA).Contains("opens with the advanced class at level 10")
                && w.SectionHeader(SkillSection.BranchB).Contains("opens with the advanced class at level 10");
        })
        .At(4, ctx => SkillWindowBench.Press(Choose(ctx, SkillSection.BranchA)), "press Choose on branch A anyway")
        .Check(4, "nothing is asked and no branch is chosen", ctx =>
            Window(ctx).PendingBranch is null && !Window(ctx).BranchConfirm.Visible && SkillBench.Progress(ctx).Tree.Branch is null)
        .At(5, ctx => SkillBench.Progress(ctx).Level.SetLevel(10, 0), "level 10")
        .Check(6, "at level 10 both choose buttons are enabled", ctx =>
            !Choose(ctx, SkillSection.BranchA).Disabled && !Choose(ctx, SkillSection.BranchB).Disabled)
        .At(7, ctx => SkillWindowBench.Press(Choose(ctx, SkillSection.BranchA)), "press Choose on branch A")
        .Check(7, "the window asks to confirm the final choice, and no branch is chosen yet", ctx =>
        {
            var w = Window(ctx);
            ctx.Log($"'{w.BranchQuestion.Text}'");
            return w.BranchConfirm.Visible && w.PendingBranch == SkillSection.BranchA && w.BranchQuestion.Text.Contains("final")
                && SkillBench.Progress(ctx).Tree.Branch is null;
        })
        .At(8, ctx => SkillWindowBench.Press(Window(ctx).CancelBranchButton), "press Cancel")
        .Check(8, "cancel leaves no branch and hides the question", ctx =>
            !Window(ctx).BranchConfirm.Visible && SkillBench.Progress(ctx).Tree.Branch is null)
        .At(9, ctx =>
        {
            SkillWindowBench.Press(Choose(ctx, SkillSection.BranchA));
            SkillWindowBench.Press(Window(ctx).ConfirmBranchButton);
        }, "Choose branch A, then Confirm")
        .Check(9, "branch A is chosen: its section opens and its first skill can be unlocked", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var w = Window(ctx);
            ctx.Log($"'{w.Message.Text}' | '{w.SectionHeader(SkillSection.BranchA)}'");
            return p.Tree.Branch == SkillSection.BranchA && p.Tree.IsSectionOpen(SkillSection.BranchA)
                && w.SectionHeader(SkillSection.BranchA).EndsWith("(chosen)")
                && SkillWindowBench.Row(ctx, BranchSkills.SweepId).UnlockButton is { Visible: true, Disabled: false };
        })
        .Check(9, "branch B stays locked and says so, and neither choose button shows any more", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var w = Window(ctx);
            ctx.Log($"'{w.SectionHeader(SkillSection.BranchB)}'");
            return !p.Tree.IsSectionOpen(SkillSection.BranchB) && p.Tree.CanChooseBranch(SkillSection.BranchB, 20) == SkillTreeResult.BranchAlreadyChosen
                && w.SectionHeader(SkillSection.BranchB).Contains("the other branch is chosen")
                && !Choose(ctx, SkillSection.BranchA).Visible && !Choose(ctx, SkillSection.BranchB).Visible && !w.BranchConfirm.Visible;
        })
        .At(10, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, BranchSkills.SweepId).UnlockButton), "unlock the shield sweep")
        .Check(11, "the shield sweep is learned with one of level 10's points", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            return p.Tree.Find(BranchSkills.SweepId)?.Rank == 1 && p.Tree.AvailablePoints(p.Level.SkillPointsEarned) == p.Level.SkillPointsEarned - 1;
        })
        .At(11, ctx =>
        {
            // Scrolls the list so branch A's header is at the top, with its skills and branch B's locked header below it.
            var scroll = Window(ctx).Scroll;
            var header = Header(ctx, SkillSection.BranchA);
            scroll.ScrollVertical = (int)(header.GlobalPosition.Y - scroll.GetChild<Control>(0).GlobalPosition.Y);
        }, "scroll to the branch sections")
        .Check(12, "both branch headers are inside the window's visible list, so the screenshot shows the branches", ctx =>
        {
            var view = Window(ctx).Scroll.GetGlobalRect();
            var a = Header(ctx, SkillSection.BranchA).GetGlobalRect();
            var b = Header(ctx, SkillSection.BranchB).GetGlobalRect();
            ctx.Log($"list {view}, branch A header {a}, branch B header {b}");
            return view.Encloses(a) && view.Encloses(b);
        })
        .Screenshot(12, "branch_a_chosen")
        .End(13);

    private static Label Header(ScenarioContext ctx, SkillSection section) =>
        Window(ctx).SectionHeaderLabel(section) ?? throw new ScenarioFailure($"no header for {section}");
}

/// <summary>
/// With branch A chosen and its first skill learned in the window, the window's Reset refunds every point and unlearns the
/// skill but keeps the branch: its section stays open and the skill can be unlocked again.
/// </summary>
public sealed class BranchResetKeepsBranchScenario : Scenario
{
    public override string Name => "branch_reset_keeps_branch";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => SkillBench.Progress(ctx).Level.SetLevel(10, 0), "level 10")
        .Tap(2, InputActions.Skills)
        .At(3, ctx =>
        {
            SkillWindowBench.Press(SkillWindowBench.Window(ctx).ChooseButton(SkillSection.BranchA)!);
            SkillWindowBench.Press(SkillWindowBench.Window(ctx).ConfirmBranchButton);
            SkillWindowBench.Press(SkillWindowBench.Row(ctx, BranchSkills.SweepId).UnlockButton);
        }, "choose branch A in the window and unlock the shield sweep")
        .Check(3, "set up: branch A chosen, the shield sweep learned", ctx =>
            SkillBench.Progress(ctx).Tree is { Branch: SkillSection.BranchA } tree && tree.IsLearned(BranchSkills.SweepId))
        .At(4, ctx => SkillWindowBench.Press(SkillWindowBench.Window(ctx).ResetButton), "press Reset")
        .Check(4, "the reset unlearned the sweep and refunded every point, and branch A is still chosen and open", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var w = SkillWindowBench.Window(ctx);
            ctx.Log($"'{w.Message.Text}' | '{w.SectionHeader(SkillSection.BranchA)}' | spent {p.Tree.PointsSpent}");
            return p.Tree.Branch == SkillSection.BranchA && !p.Tree.IsLearned(BranchSkills.SweepId) && p.Tree.PointsSpent == 0
                && w.SectionHeader(SkillSection.BranchA).EndsWith("(chosen)")
                && SkillWindowBench.Row(ctx, BranchSkills.SweepId).UnlockButton is { Visible: true, Disabled: false };
        })
        .End(5);
}

/// <summary>The shield sweep from 3 m: its hit pulls the dummy in to about 1.2 m in front of the player.</summary>
public sealed class ShieldSweepPullsDummyScenario : KeySkillOnDummyScenario
{
    private float _before = float.NaN;
    private float _after = float.NaN;

    public override string Name => "shield_sweep_pulls_dummy";
    protected override string SkillId => BranchSkills.SweepId;
    protected override Vector3 Start => new(0, 0, 0f);

    protected override void Each(ScenarioContext ctx)
    {
        var d = LaunchWatch.Dummy(ctx).GlobalPosition - LaunchWatch.Player(ctx).GlobalPosition;
        var gap = new Vector2(d.X, d.Z).Length();
        if (ctx.Frame == Press) _before = gap;
        if (ctx.Frame == Last - 1) _after = gap;
    }

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the dummy was pulled from 3 m to about 1.2 m in front of the player", ctx =>
    {
        var dummy = LaunchWatch.Dummy(ctx);
        ctx.Log($"gap before {_before:0.00} m, after {_after:0.00} m; dummy at {dummy.GlobalPosition}");
        return Mathf.Abs(_before - 3f) < 0.05f && _after is > 1.1f and < 1.5f && dummy.GlobalPosition.Z < LaunchWatch.Player(ctx).GlobalPosition.Z;
    });
}

/// <summary>
/// The bulwark bash from 2 m: super armor is up on every tick of the skill up to its hit's last live tick and down after it,
/// its hit lands for its data damage and knocks the dummy back.
/// </summary>
public sealed class BulwarkBashHitsDummyScenario : KeySkillOnDummyScenario
{
    private int _armoredTicks;
    private int _bareTicksBeforeEnd = -1;
    private int _lastArmoredTick = -1;
    private int _hitEnd = -1;
    private float _dummyStartZ = float.NaN;

    public override string Name => "bulwark_bash_hits_dummy";
    protected override string SkillId => BranchSkills.BashId;
    protected override Vector3 Start => new(0, 0, -1f);

    protected override void Each(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        if (ctx.Frame == Press) _dummyStartZ = LaunchWatch.Dummy(ctx).GlobalPosition.Z;
        if (player.Motor.Chain.Skill?.Id != SkillId) return;
        var tick = player.Motor.Chain.Tick;
        _hitEnd = player.Motor.Chain.Skill.Hits.Max(h => h.Hit.Window.End);
        if (player.Motor.HasSuperArmor)
        {
            _armoredTicks++;
            _lastArmoredTick = System.Math.Max(_lastArmoredTick, tick);
        }
        else if (tick <= _hitEnd && _bareTicksBeforeEnd < 0) _bareTicksBeforeEnd = tick;
    }

    protected override void CheckEffect(ScenarioScript s) => s
        .Check(Last, "super armor was up from the skill's start through its hit's last live tick, and not after", ctx =>
        {
            ctx.Log($"armored frames {_armoredTicks}, last armored tick {_lastArmoredTick}, first bare tick before the hit's end {_bareTicksBeforeEnd}, hit ends {_hitEnd}");
            return _bareTicksBeforeEnd < 0 && _lastArmoredTick == _hitEnd && _armoredTicks >= _hitEnd + 1;
        })
        .Check(Last, "the bash knocked the dummy back at least 1 m", ctx =>
        {
            var z = LaunchWatch.Dummy(ctx).GlobalPosition.Z;
            ctx.Log($"dummy z {_dummyStartZ:0.00} -> {z:0.00}");
            return _dummyStartZ - z >= 1f;
        });
}

/// <summary>The heaving stomp 1 m from the dummy: its launcher hit launches the dummy.</summary>
public sealed class HeavingStompLaunchesDummyScenario : KeySkillOnDummyScenario
{
    public override string Name => "heaving_stomp_launches_dummy";
    protected override string SkillId => BranchSkills.StompId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the dummy was launched by the hit and rose more than 1 m", ctx =>
    {
        ctx.Log($"launch tick {Watch.LaunchOwnTick}, rose {Watch.MaxRise:0.00} m, states {string.Join(" ", Watch.Changes.Select(c => c.State))}");
        return Watch.LaunchOwnTick is not null && Watch.MaxRise > 1f && Watch.Changes.Any(c => c.State == TargetState.Airborne);
    });
}

/// <summary>
/// The heaving stomp with the dummy behind the player (the player faces away from it): it starts on the key's tick, and the
/// dummy is launched when it stands within the stomp's reach behind and untouched when it stands beyond it.
/// </summary>
public abstract class HeavingStompBehindScenario : Scenario
{
    private const int Press = 10;
    private const int Last = 120;

    private readonly LaunchWatch _watch = new();
    private bool _started;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    /// <summary>How far behind the player the dummy stands, centre to centre.</summary>
    protected abstract float Behind { get; }

    /// <summary>Whether the stomp should reach the dummy there.</summary>
    protected abstract bool Reaches { get; }

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                // The dummy stands at z = -3 and the player faces -Z, so standing at -3 - Behind puts the dummy behind.
                _watch.Setup(ctx, new Vector3(0, 0, -3f - Behind));
                KeySkills.Learn(ctx, BranchSkills.StompId, 3);
            }, $"dummy {Behind} m behind the player, the stomp learned on key 3")
            .Tap(Press, InputActions.Skill(3));
        LaunchWatch.EveryFrame(s, _watch, 1, Last, ctx => _started |= LaunchWatch.Player(ctx).Motor.Chain.Skill?.Id == BranchSkills.StompId);
        s.Check(Last, Reaches ? "the stomp started and launched the dummy behind" : "the stomp started and didn't touch the dummy", ctx =>
            {
                ctx.Log($"started {_started}, hits {_watch.Hits.Count}, launch tick {_watch.LaunchOwnTick}, states {string.Join(" ", _watch.Changes.Select(c => c.State))}");
                if (!_started) ScenarioContext.Fail("setup: the stomp never started");
                return Reaches
                    ? _watch.LaunchOwnTick is not null && _watch.Changes.Any(c => c.State == TargetState.Airborne)
                    : _watch.Hits.Count == 0 && _watch.Changes.Count == 0;
            })
            .End(Last);
    }
}

public sealed class HeavingStompLaunchesBehindScenario : HeavingStompBehindScenario
{
    public override string Name => "heaving_stomp_launches_behind";
    protected override float Behind => 1.2f;
    protected override bool Reaches => true;
}

public sealed class HeavingStompMissesFarBehindScenario : HeavingStompBehindScenario
{
    public override string Name => "heaving_stomp_misses_far_behind";
    protected override float Behind => 2.2f;
    protected override bool Reaches => false;
}

/// <summary>The shield sweep with the dummy off to the side and ahead, at (2.3, 0, -1.0) from the player: it is pulled in to about 1.2 m and ends up in front.</summary>
public sealed class ShieldSweepPullsFlankScenario : KeySkillOnDummyScenario
{
    private float _before = float.NaN;
    private float _after = float.NaN;

    public override string Name => "shield_sweep_pulls_flank";
    protected override string SkillId => BranchSkills.SweepId;
    // The dummy stands at (0, 0, -3).
    protected override Vector3 Start => new(-2.3f, 0, -2f);

    protected override void Each(ScenarioContext ctx)
    {
        var d = LaunchWatch.Dummy(ctx).GlobalPosition - LaunchWatch.Player(ctx).GlobalPosition;
        var gap = new Vector2(d.X, d.Z).Length();
        if (ctx.Frame == Press) _before = gap;
        if (ctx.Frame == Last - 1) _after = gap;
    }

    protected override void CheckEffect(ScenarioScript s) => s.Check(Last, "the flank dummy was pulled from 2.5 m to about 1.2 m, in front of the player", ctx =>
    {
        var dummy = LaunchWatch.Dummy(ctx).GlobalPosition;
        var player = LaunchWatch.Player(ctx).GlobalPosition;
        ctx.Log($"gap before {_before:0.00} m, after {_after:0.00} m; dummy at {dummy}, player at {player}");
        return Mathf.Abs(_before - 2.51f) < 0.05f && _after is > 1.0f and < 1.5f && dummy.Z < player.Z;
    });
}

/// <summary>
/// The shield's resting place follows the chosen branch's data: with branch A (sword and shield) it stays in hand, with
/// branch B (shield on the back) it moves to the back on the next tick, and an L1 swing still puts it back there when it ends.
/// </summary>
public sealed class BranchShieldPlaceScenario : Scenario
{
    private Transform3D _inHand;

    public override string Name => "branch_shield_place";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static Node3D Shield(ScenarioContext ctx) =>
        LaunchWatch.Player(ctx).GetNodeOrNull<Node3D>(LaunchWatch.Player(ctx).ShieldSocketPath) ?? throw new ScenarioFailure("no shield socket");

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DummySetup.MoveAside(ctx);
            _inHand = Shield(ctx).Transform;
            if (SkillBench.Progress(ctx).Tree.ChooseBranch(SkillSection.BranchA, 10) != SkillTreeResult.Done) throw new ScenarioFailure("choosing branch A");
        }, "branch A chosen in code")
        .Check(2, "with branch A the shield stays in hand", ctx =>
            !LaunchWatch.Player(ctx).ShieldOnBack && Shield(ctx).Transform.IsEqualApprox(_inHand))
        .At(3, ctx =>
        {
            if (SkillBench.Progress(ctx).Tree.ChangeBranch(SkillSection.BranchB, 10, runActive: false, out _) != SkillTreeResult.Done)
                throw new ScenarioFailure("changing to branch B");
        }, "branch B set in code, as the console does")
        .Check(5, "with branch B the shield rests on the back", ctx =>
        {
            ctx.Log($"shield at {Shield(ctx).Transform.Origin}, stowed {Characters.HolsterPose.ShieldStowed.Origin}");
            return LaunchWatch.Player(ctx).ShieldOnBack && Shield(ctx).Transform.IsEqualApprox(Characters.HolsterPose.ShieldStowed);
        })
        .Tap(6, InputActions.AttackLeft)
        .Check(80, "after an L1 the shield is back on the back", ctx =>
            LaunchWatch.Player(ctx).Motor.Chain.Attack is null && Shield(ctx).Transform.IsEqualApprox(Characters.HolsterPose.ShieldStowed))
        .End(81);
}

#if DEBUG
/// <summary>
/// The console's <c>branch</c>: refused below level 10; at level 10 <c>branch a</c> sets branch A; with the shield sweep learned
/// and bound, <c>branch b</c> forgets it (point back, slot emptied) and moves the shield to the back; during a dungeon run it is
/// refused; <c>branch none</c> clears the branch and the shield goes back in hand.
/// </summary>
public sealed class BranchConsoleScenario : Scenario
{
    private readonly System.Collections.Generic.List<string> _replies = [];
    private readonly System.Collections.Generic.List<bool> _ok = [];

    public override string Name => "branch_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private void Submit(ScenarioContext ctx, string line)
    {
        var result = LevelConsoleScenario.Console(ctx).Submit(line);
        _replies.Add(result.Message);
        _ok.Add(result.Ok);
        ctx.Log($"'{line}' -> {(result.Ok ? "ok" : "error")}: {result.Message}");
    }

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            SkillBench.Progress(ctx).Level.SetLevel(9, 0);
            Submit(ctx, "branch a");
        }, "level 9: branch a")
        .Check(1, "below level 10 it is refused and no branch is set", ctx =>
            !_ok[^1] && _replies[^1].Contains("level 10") && SkillBench.Progress(ctx).Tree.Branch is null)
        .At(2, ctx =>
        {
            SkillBench.Progress(ctx).Level.SetLevel(10, 0);
            Submit(ctx, "branch a");
            Submit(ctx, $"learn {BranchSkills.SweepId}");
            Submit(ctx, $"bind 6 {BranchSkills.SweepId}");
        }, "level 10: branch a, learn the shield sweep and bind it to slot 6")
        .Check(2, "branch A is set, the sweep learned in slot 6", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            return _ok.Skip(1).All(ok => ok) && p.Tree.Branch == SkillSection.BranchA && p.Tree.IsLearned(BranchSkills.SweepId)
                && p.Bar.SkillAt(6) == BranchSkills.SweepId && p.Tree.PointsSpent == 1 && _replies[^3].Contains("Holdfast");
        })
        .At(3, ctx => Submit(ctx, "branch b"), "branch b")
        .Check(3, "branch B is set, the sweep is forgotten with its point back and off slot 6, and the reply says so", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            return _ok[^1] && p.Tree.Branch == SkillSection.BranchB && !p.Tree.IsLearned(BranchSkills.SweepId) && p.Tree.PointsSpent == 0
                && p.Bar.SkillAt(6) is null && _replies[^1].Contains(BranchSkills.SweepId);
        })
        .Check(5, "the shield rests on the back", ctx => LaunchWatch.Player(ctx).ShieldOnBack)
        .At(6, ctx =>
        {
            Run.RunState.Start(ResultsBench.Tick, [LaunchWatch.Player(ctx).GetInstanceId()], 3);
            Submit(ctx, "branch a");
            Run.RunState.Leave();
        }, "a scripted run going: branch a")
        .Check(6, "during a run it is refused and branch B stays", ctx =>
            !_ok[^1] && _replies[^1].Contains("dungeon run") && SkillBench.Progress(ctx).Tree.Branch == SkillSection.BranchB)
        .At(7, ctx => Submit(ctx, "branch none"), "branch none")
        .Check(9, "no branch, and the shield is back in hand", ctx =>
            _ok[^1] && SkillBench.Progress(ctx).Tree.Branch is null && !LaunchWatch.Player(ctx).ShieldOnBack && _replies[^1].Contains("No advanced branch"))
        .End(10);
}
#endif
