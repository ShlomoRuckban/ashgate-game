using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the skill window scenarios: the window, its rows and a learnable test skill with a milestone.</summary>
internal static class SkillWindowBench
{
    /// <summary>A base-section test skill, not in the basic set, learnable from level 1.</summary>
    public const string TestId = "warrior.test_cleave";

    public const string Heavy = "heavy";
    public const string Wide = "wide";

    /// <summary>The test skill's one hit at rank 1 and 2 (no rank rows), before any pick.</summary>
    public const int BaseDamage = 10;

    /// <summary>The heavy pick's damage change.</summary>
    public const int HeavyPercent = 50;

    public static SkillWindow Window(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(SkillWindow.Group) as SkillWindow ?? throw new ScenarioFailure("no skill window autoload");

    public static SkillWindow.SkillRow Row(ScenarioContext ctx, string id) =>
        Window(ctx).Row(id) ?? throw new ScenarioFailure($"the window has no row for {id}");

    public static void Press(BaseButton button) => button.EmitSignal(BaseButton.SignalName.Pressed);

    /// <summary>Null when the Reset and Close buttons lie fully inside the viewport; else where they are.</summary>
    public static string? ButtonsOffScreen(ScenarioContext ctx)
    {
        var w = Window(ctx);
        var screen = w.GetViewport().GetVisibleRect();
        var reset = w.ResetButton.GetGlobalRect();
        var close = w.CloseButton.GetGlobalRect();
        return screen.Encloses(reset) && screen.Encloses(close) && reset.Size.Y > 0 ? null : $"screen {screen}, reset {reset}, close {close}";
    }

    /// <summary>Sends a real left click (press now, release on the next frame's input) at the middle of <paramref name="control"/>.</summary>
    public static void Click(Control control, bool pressed)
    {
        var at = control.GetGlobalRect().GetCenter();
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = at, GlobalPosition = at });
    }

    /// <summary>
    /// Replaces player 1's record with the class's skills plus the test skill (a milestone at rank 2: heavy, +50% damage, or
    /// wide, a bigger hitbox) in the base section, and sets the level to <paramref name="level"/>.
    /// </summary>
    public static PlayerSkills AddTestSkill(ScenarioContext ctx, int level)
    {
        var player = LaunchWatch.Player(ctx);
        var cleave = SkillbarBench.TestStrike(TestId) with
        {
            Hits = [new SkillHit { Window = new(6, 9), Damage = BaseDamage }],
            Milestones =
            [
                new SkillMilestone { Rank = 2, Options = [new() { Id = Heavy, DamagePercent = HeavyPercent }, new() { Id = Wide, HitboxScale = 1.3f }] },
            ],
        };
        cleave = cleave.Sanitized(out var problems);
        if (problems.Count > 0) throw new ScenarioFailure($"test skill: {string.Join(" | ", problems)}");
        var skills = SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass).Append(cleave).ToList();
        var record = SkillSession.Replace(player.PlayerId, skills, SkillbarBench.TreeWith(TestId));
        if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
        player.ReloadSkills();
        if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
        record.Level.SetLevel(level, 0);
        return record;
    }
}

/// <summary>
/// With points given through code (level 3: 2 points), the window unlocks the test skill and ranks it up to its milestone
/// rank 2, where it asks for one of the two modifiers and the rank-up stays disabled until one is picked. The heavy pick is
/// taken in the window, the skill is put in slot 4 with the 4 key, and after the window closes key 4 fires it: its landed
/// hit on the dummy deals the picked damage (base +50%).
/// </summary>
public sealed class SkillWindowUnlockPickScenario : Scenario
{
    private const int FireAt = 30;
    private const int Last = 90;

    private readonly LaunchWatch _w = new();

    public override string Name => "skill_window_unlock_pick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            SkillWindowBench.AddTestSkill(ctx, level: 3);
            _w.Setup(ctx);
        }, "the test skill in the tree, level 3 (2 points); player 1 m in front of the dummy")
        .Tap(2, InputActions.Skills)
        .Check(3, "K opens the window, which blocks gameplay input", ctx =>
            SkillWindowBench.Window(ctx).IsOpen && !SkillbarBench.Pi(ctx).ReadsKeys)
        .Check(3, "the test skill shows not learned, with unlock enabled and 2 points available", ctx =>
        {
            var w = SkillWindowBench.Window(ctx);
            var row = SkillWindowBench.Row(ctx, SkillWindowBench.TestId);
            ctx.Log($"'{w.PointsLabel.Text}' | '{row.Info.Text}'");
            return w.PointsLabel.Text.EndsWith("Skill points: 2") && row.UnlockButton is { Visible: true, Disabled: false } && !row.RankUpButton.Visible
                && row.Info.Text.Contains("Not learned");
        })
        .At(4, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, SkillWindowBench.TestId).UnlockButton), "press Unlock")
        .Check(4, "it is learned at rank 1 for 1 point; rank up is enabled", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var row = SkillWindowBench.Row(ctx, SkillWindowBench.TestId);
            ctx.Log($"'{row.Info.Text}' | '{SkillWindowBench.Window(ctx).Message.Text}'");
            return p.Tree.Find(SkillWindowBench.TestId)?.Rank == 1 && p.Tree.AvailablePoints(p.Level.SkillPointsEarned) == 1
                && row.RankUpButton is { Visible: true, Disabled: false } && row.PickIds.Count == 0;
        })
        .At(5, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, SkillWindowBench.TestId).RankUpButton), "press Rank up")
        .Check(5, "at the milestone rank 2 the window asks for one of its two modifiers and rank up is disabled", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var row = SkillWindowBench.Row(ctx, SkillWindowBench.TestId);
            ctx.Log($"picks offered {string.Join(", ", row.PickIds)}; '{row.Info.Text}'");
            return p.Tree.Find(SkillWindowBench.TestId)?.Rank == 2 && p.Tree.NeedsPick(SkillWindowBench.TestId)
                && row.Picks.Visible && row.PickIds.SequenceEqual([SkillWindowBench.Heavy, SkillWindowBench.Wide])
                && row.PickButton(SkillWindowBench.Heavy)!.Text.Contains("damage +50%") && row.RankUpButton.Disabled;
        })
        .Check(6, "with the pick row showing, Reset and Close lie inside the screen", ctx =>
        {
            var off = SkillWindowBench.ButtonsOffScreen(ctx);
            if (off is not null) ctx.Log(off);
            return off is null && SkillWindowBench.Row(ctx, SkillWindowBench.TestId).Picks.Visible;
        })
        .Screenshot(6, "pick_asked")
        .At(7, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, SkillWindowBench.TestId).PickButton(SkillWindowBench.Heavy)!), "pick heavy")
        .Check(7, "the pick is taken and the question goes away", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var row = SkillWindowBench.Row(ctx, SkillWindowBench.TestId);
            return p.Tree.Find(SkillWindowBench.TestId)!.Modifiers.SequenceEqual([SkillWindowBench.Heavy]) && !row.Picks.Visible
                && row.Info.Text.Contains("picks: Heavy");
        })
        .At(8, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, SkillWindowBench.TestId).SelectButton), "select the test skill")
        .Tap(9, InputActions.Skill(4))
        .Check(10, "key 4 put it in slot 4, and it didn't fire in the window", ctx =>
            SkillBench.Progress(ctx).Bar.SkillAt(4) == SkillWindowBench.TestId && SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(SkillWindowBench.TestId) == 0)
        .Tap(12, InputActions.Skills)
        .Check(13, "K closes the window and gives input back", ctx => !SkillWindowBench.Window(ctx).IsOpen && SkillbarBench.Pi(ctx).ReadsKeys)
        .Tap(FireAt, InputActions.Skill(4))
        .Check(Last, "key 4 fired the test skill, whose hit on the dummy dealt the heavy pick's damage", ctx =>
        {
            var hits = _w.Hits.Where(h => h.Hit.AttackId.StartsWith(SkillWindowBench.TestId)).ToList();
            ctx.Log($"hits {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Damage}@{h.Hit.Tick}"))}");
            return hits.Count == 1 && hits[0].Hit.Damage == SkillWindowBench.BaseDamage * (100 + SkillWindowBench.HeavyPercent) / 100;
        })
        .End(Last);
}

/// <summary>
/// The launcher is selected in the window and key 5 puts it in slot 5; the skillbar HUD shows it there at once. The side
/// swing can't be assigned: the window says why and slot 6 stays empty. Key 5 pressed while the window is open doesn't
/// fire anything; after the window closes, key 5 fires the launcher.
/// </summary>
public sealed class SkillWindowAssignSlotScenario : Scenario
{
    private const string SwingId = "warrior.side_swing";
    private const int FireAt = 30;
    private const int Last = 70;

    private readonly LaunchWatch _w = new();

    public override string Name => "skill_window_assign_slot";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy")
            .Tap(2, InputActions.Skills)
            .At(3, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, Launcher(ctx)).SelectButton), "select the launcher")
            .Check(3, "the launcher is selected", ctx => SkillWindowBench.Window(ctx).Selected == Launcher(ctx))
            .Tap(4, InputActions.Skill(5))
            .Check(5, "key 5 put the launcher in slot 5; the window and the HUD show it", ctx =>
            {
                var w = SkillWindowBench.Window(ctx);
                ctx.Log($"'{w.Message.Text}' | slot 5 '{w.SlotText(5)}'");
                return SkillBench.Progress(ctx).Bar.SkillAt(5) == Launcher(ctx) && w.SlotText(5).EndsWith(SkillCatalog.Current.NameOf(Launcher(ctx)))
                    && SkillbarBench.Hud(ctx).Shown(5)?.SkillId == Launcher(ctx);
            })
            .Check(6, "Reset and Close lie inside the screen", ctx =>
            {
                var off = SkillWindowBench.ButtonsOffScreen(ctx);
                if (off is not null) ctx.Log(off);
                return off is null;
            })
            .Screenshot(6, "window_assigned")
            .At(7, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, SwingId).SelectButton), "select the side swing")
            .Tap(8, InputActions.Skill(6))
            .Check(9, "the side swing is refused for slot 6 and the window says so", ctx =>
            {
                var w = SkillWindowBench.Window(ctx);
                ctx.Log($"'{w.Message.Text}' | '{SkillWindowBench.Row(ctx, SwingId).Info.Text}'");
                return SkillBench.Progress(ctx).Bar.SkillAt(6) is null && w.Message.Text.Contains("can't go on the skillbar")
                    && SkillWindowBench.Row(ctx, SwingId).Info.Text.Contains("not for the skillbar");
            })
            .Tap(10, InputActions.Skill(5))
            .Check(14, "key 5 in the window started nothing", ctx => _w.Launches.Count == 0 && SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(Launcher(ctx)) == 0)
            .Tap(16, InputActions.Skills)
            .Check(17, "K closed the window", ctx => !SkillWindowBench.Window(ctx).IsOpen)
            .Tap(FireAt, InputActions.Skill(5));
        LaunchWatch.EveryFrame(s, _w, 1, Last, _ => { });
        s.Check(Last, "after the window closed, key 5 fired the launcher once", ctx =>
            {
                ctx.Log($"launches {string.Join(", ", _w.Launches.Select(l => l.Frame))}");
                return _w.Launches.Count == 1 && _w.Launches[0].Frame >= FireAt;
            })
            .End(Last);
    }

    private static string Launcher(ScenarioContext ctx) => LaunchWatch.Player(ctx).LaunchSkillId;
}

/// <summary>
/// Reset in the window refunds every point and takes the skills it unlearns off the skillbar (the HUD's slot empties). In a
/// dungeon run the reset button is disabled, and pressing it anyway changes nothing.
/// </summary>
public sealed class SkillWindowResetScenario : Scenario
{
    public override string Name => "skill_window_reset";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => SkillWindowBench.AddTestSkill(ctx, level: 3), "the test skill in the tree, level 3 (2 points)")
        .Tap(2, InputActions.Skills)
        .At(3, ctx =>
        {
            var row = SkillWindowBench.Row(ctx, SkillWindowBench.TestId);
            SkillWindowBench.Press(row.UnlockButton);
            SkillWindowBench.Press(row.RankUpButton);
            SkillWindowBench.Press(row.SelectButton);
        }, "unlock and rank up the test skill, then select it")
        .Tap(4, InputActions.Skill(2))
        .Check(5, "it is at rank 2 in slot 2 with no points left; the HUD shows it", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            return p.Tree.Find(SkillWindowBench.TestId)?.Rank == 2 && p.Bar.SkillAt(2) == SkillWindowBench.TestId
                && p.Tree.AvailablePoints(p.Level.SkillPointsEarned) == 0 && SkillbarBench.Hud(ctx).Shown(2)?.SkillId == SkillWindowBench.TestId;
        })
        .Check(5, "outside a run the reset button is enabled", ctx => RunState.Current is null && !SkillWindowBench.Window(ctx).ResetButton.Disabled)
        .At(6, ctx => SkillWindowBench.Press(SkillWindowBench.Window(ctx).ResetButton), "press Reset")
        .Check(6, "reset refunded both points, unlearned the test skill and cleared its slot", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            var w = SkillWindowBench.Window(ctx);
            ctx.Log($"'{w.Message.Text}' | '{w.PointsLabel.Text}' | slot 2 '{w.SlotText(2)}'");
            return !p.Tree.IsLearned(SkillWindowBench.TestId) && p.Bar.SkillAt(2) is null && p.Tree.AvailablePoints(p.Level.SkillPointsEarned) == 2
                && w.PointsLabel.Text.EndsWith("Skill points: 2") && w.SlotText(2).EndsWith("empty");
        })
        .Check(8, "the HUD's slot 2 is empty", ctx => SkillbarBench.Hud(ctx).Shown(2) is { Status: SkillSlotStatus.Empty })
        .At(9, ctx =>
        {
            SkillWindowBench.Press(SkillWindowBench.Row(ctx, SkillWindowBench.TestId).UnlockButton);
            RunState.Start((long)Engine.GetPhysicsFrames(), [LaunchWatch.Player(ctx).GetInstanceId()], 3);
        }, "unlock the test skill again, then a dungeon run starts")
        .Check(11, "in the run the reset button is disabled", ctx => SkillWindowBench.Window(ctx).ResetButton.Disabled)
        .At(12, ctx => SkillWindowBench.Press(SkillWindowBench.Window(ctx).ResetButton), "press Reset anyway")
        .Check(12, "nothing was reset and the window says why", ctx =>
        {
            var p = SkillBench.Progress(ctx);
            ctx.Log($"'{SkillWindowBench.Window(ctx).Message.Text}'");
            return p.Tree.IsLearned(SkillWindowBench.TestId) && p.Tree.AvailablePoints(p.Level.SkillPointsEarned) == 1
                && SkillWindowBench.Window(ctx).Message.Text.Contains("during a dungeon run");
        })
        .At(13, _ => RunState.Leave(), "leave the run")
        .Check(15, "after the run the reset button is enabled again", ctx => !SkillWindowBench.Window(ctx).ResetButton.Disabled)
        .End(16);
}

/// <summary>
/// While the window is open, gameplay reads no input (D doesn't move, LMB doesn't attack). Esc over the open window closes
/// it and doesn't open the menu; the next Esc opens the menu; K over the menu doesn't open the window.
/// </summary>
public sealed class SkillWindowEscScenario : Scenario
{
    private Vector3 _at;

    public override string Name => "skill_window_esc";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "the window starts closed", ctx => !SkillWindowBench.Window(ctx).IsOpen)
        .Tap(2, InputActions.Skills)
        .Check(3, "K opens it, with the cursor free and gameplay input off", ctx =>
            SkillWindowBench.Window(ctx).IsOpen && UiInputGate.UiWantsCursor && !SkillbarBench.Pi(ctx).ReadsKeys)
        .Check(3, "the branch sections show as locked", ctx =>
            SkillWindowBench.Window(ctx).SectionHeader(SkillSection.BranchA).Contains("locked")
            && SkillWindowBench.Window(ctx).SectionHeader(SkillSection.BranchB).Contains("locked")
            && !SkillWindowBench.Window(ctx).SectionHeader(SkillSection.Base).Contains("locked"))
        .At(3, ctx => _at = LaunchWatch.Player(ctx).GlobalPosition, "record where the player stands")
        .Press(4, InputActions.MoveRight)
        .Tap(5, InputActions.AttackLeft)
        .Release(14, InputActions.MoveRight)
        .Check(16, "D and LMB did nothing in the window", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            ctx.Log($"moved {player.GlobalPosition.DistanceTo(_at):0.000} m, attacking {player.Motor.Chain.IsAttacking}");
            return player.GlobalPosition.DistanceTo(_at) < 0.01f && !player.Motor.Chain.IsAttacking;
        })
        .Tap(18, InputActions.SystemMenu)
        .Check(19, "Esc closes the window and doesn't open the menu", ctx =>
            !SkillWindowBench.Window(ctx).IsOpen && !SystemMenu.IsOpenIn(ctx.Tree) && SkillbarBench.Pi(ctx).ReadsKeys)
        .Tap(21, InputActions.SystemMenu)
        .Check(22, "the next Esc opens the menu", ctx => SystemMenu.IsOpenIn(ctx.Tree))
        .Tap(24, InputActions.Skills)
        .Check(25, "K over the menu doesn't open the window", ctx => !SkillWindowBench.Window(ctx).IsOpen && SystemMenu.IsOpenIn(ctx.Tree))
        .Tap(27, InputActions.SystemMenu)
        .Check(28, "Esc closes the menu; gameplay input is back", ctx => !SystemMenu.IsOpenIn(ctx.Tree) && SkillbarBench.Pi(ctx).ReadsKeys)
        .End(29);
}

/// <summary>
/// Space (ui_accept) after a click on Rank up doesn't press it again: at level 3 (2 points), Rank up raises the launcher to
/// rank 2 through a real mouse click, which leaves no button with keyboard focus, and ui_accept then leaves the rank and the
/// points as they were.
/// </summary>
public sealed class SkillWindowSpaceNoRepeatScenario : Scenario
{
    public override string Name => "skill_window_space_no_repeat";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => SkillBench.Progress(ctx).Level.SetLevel(3, 0), "level 3 (2 points)")
        .Tap(2, InputActions.Skills)
        .At(4, ctx => SkillWindowBench.Click(SkillWindowBench.Row(ctx, Launcher(ctx)).RankUpButton, true), "mouse down on the launcher's Rank up")
        .At(5, ctx => SkillWindowBench.Click(SkillWindowBench.Row(ctx, Launcher(ctx)).RankUpButton, false), "mouse up")
        .Check(7, "the click raised the launcher to rank 2 with 1 point left, and no control has keyboard focus", ctx =>
        {
            ctx.Log($"rank {Rank(ctx)}, points {Points(ctx)}, focus {ctx.Tree.Root.GuiGetFocusOwner()?.Name}");
            return Rank(ctx) == 2 && Points(ctx) == 1 && ctx.Tree.Root.GuiGetFocusOwner() is null;
        })
        .Tap(8, "ui_accept")
        .Check(10, "ui_accept pressed nothing: rank 2, 1 point left", ctx =>
        {
            ctx.Log($"rank {Rank(ctx)}, points {Points(ctx)}, focus {ctx.Tree.Root.GuiGetFocusOwner()?.Name}");
            return Rank(ctx) == 2 && Points(ctx) == 1;
        })
        .End(11);

    private static string Launcher(ScenarioContext ctx) => LaunchWatch.Player(ctx).LaunchSkillId;

    private static int Rank(ScenarioContext ctx) => SkillBench.Progress(ctx).Tree.Find(Launcher(ctx))?.Rank ?? 0;

    private static int Points(ScenarioContext ctx) => SkillBench.Progress(ctx).Tree.AvailablePoints(SkillBench.Progress(ctx).Level.SkillPointsEarned);
}

/// <summary>
/// A slot key pressed on the same tick as the K that closes the window goes to the window, not to gameplay: with the
/// launcher selected, key 5 and K on one frame put the launcher in slot 5 and close the window, and nothing fires.
/// </summary>
public sealed class SkillWindowCloseSameTickScenario : Scenario
{
    private const int Both = 10;
    private const int Last = Both + 10;

    private readonly LaunchWatch _w = new();

    public override string Name => "skill_window_close_same_tick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _w.Setup(ctx), "player 1 m in front of the dummy")
            .Tap(2, InputActions.Skills)
            .At(3, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, Launcher(ctx)).SelectButton), "select the launcher")
            .Tap(Both, InputActions.Skill(5))
            .Tap(Both, InputActions.Skills)
            .Check(Both + 1, "key 5 put the launcher in slot 5 and K closed the window", ctx =>
                SkillBench.Progress(ctx).Bar.SkillAt(5) == Launcher(ctx) && !SkillWindowBench.Window(ctx).IsOpen);
        LaunchWatch.EveryFrame(s, _w, 1, Last, _ => { });
        s.Check(Last, "nothing fired: no launch, the launcher's cooldown untouched", ctx =>
            {
                ctx.Log($"launches {_w.Launches.Count}, cooldown {SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(Launcher(ctx))}");
                return _w.Launches.Count == 0 && SkillBench.Progress(ctx).User.Cooldowns.TicksLeft(Launcher(ctx)) == 0;
            })
            .End(Last);
    }

    private static string Launcher(ScenarioContext ctx) => LaunchWatch.Player(ctx).LaunchSkillId;
}

/// <summary>
/// The skill window can be used on the results screen: after a cleared run, K opens the window over the results panel (a
/// higher layer than the results and revive panels, and the top of the input gate), and Esc closes it with the results
/// still open.
/// </summary>
public sealed class SkillWindowOnResultsScenario : Scenario
{
    private const int Last = 300;

    private readonly ResultsBench _b = new();
    private int _intoRoomFrame = -1;
    private string? _over;
    private string? _afterEsc;

    public override string Name => "skill_window_on_results";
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
        s.Check(Last, "K opened the window over the results panel, above it and the revive panel", ctx =>
            {
                ctx.Log($"over: {_over}");
                return _over == "window open True, top True, results open True, above results True, above revive True";
            })
            .Check(Last, "Esc closed the window; the results stay open", ctx =>
            {
                ctx.Log($"after Esc: {_afterEsc}");
                return _afterEsc == "window open False, results open True, results top True";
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
        var window = SkillWindowBench.Window(ctx);
        switch (ctx.Frame - shown)
        {
            case 3: ctx.SendNextFrame(InputActions.Skills, true); break;
            case 4: ctx.SendNextFrame(InputActions.Skills, false); break;
            case 6:
                var revive = ctx.Tree.Root.GetNode<CanvasLayer>("RevivePanel");
                _over = $"window open {window.IsOpen}, top {window.IsTop}, results open {results.IsOpen}, "
                    + $"above results {window.Layer > results.Layer}, above revive {window.Layer > revive.Layer}";
                ctx.Screenshot("window_over_results");
                break;
            case 8: ctx.SendNextFrame(InputActions.SystemMenu, true); break;
            case 9: ctx.SendNextFrame(InputActions.SystemMenu, false); break;
            case 12:
                _afterEsc = $"window open {window.IsOpen}, results open {results.IsOpen}, results top {results.IsTop}";
                break;
        }
    }
}
