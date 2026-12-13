using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Input;
using Ashgate.Controls;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared checks for the stacked input gate scenarios.</summary>
internal static class GateWatch
{
    /// <summary>The current scene's PlayerInput (found by group, so it is the new one after a scene change).</summary>
    public static PlayerInput Pi(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(PlayerInput.Group) as PlayerInput ?? throw new ScenarioFailure("no PlayerInput in the tree");

    public static ThirdPersonCamera Cam(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(ThirdPersonCamera.Group) as ThirdPersonCamera ?? throw new ScenarioFailure("no player camera in the tree");

    public static SystemMenu Menu(ScenarioContext ctx) => SystemMenuScenario.Menu(ctx);

    private static bool Headless => DisplayServer.GetName() == "headless";

    /// <summary>
    /// The gate is held: input reads nothing, the camera blocked and wanting the cursor shown (also the real mode
    /// in a windowed run), even though <see cref="ThirdPersonCamera.CaptureWanted"/> may already be true.
    /// </summary>
    public static bool Held(ScenarioContext ctx, int owners)
    {
        var cam = Cam(ctx);
        ctx.Log($"gate owners {UiInputGate.OwnerCount}, input reads keys {Pi(ctx).ReadsKeys}, ui wants cursor {cam.UiWantsCursor}, "
            + $"capture wanted {cam.CaptureWanted}, wanted mode {cam.WantedMouseMode}, real mode {Input.MouseMode}");
        return UiInputGate.IsHeld && UiInputGate.OwnerCount == owners && !Pi(ctx).ReadsKeys
            && cam.UiWantsCursor && cam.LookBlocked && cam.WantedMouseMode == Input.MouseModeEnum.Visible
            && (Headless || Input.MouseMode == Input.MouseModeEnum.Visible);
    }

    /// <summary>The gate is released: input reads keys, the camera unblocked and capturing the mouse again.</summary>
    public static bool Released(ScenarioContext ctx)
    {
        var cam = Cam(ctx);
        ctx.Log($"gate owners {UiInputGate.OwnerCount}, input reads keys {Pi(ctx).ReadsKeys}, wanted mode {cam.WantedMouseMode}, real mode {Input.MouseMode}");
        return !UiInputGate.IsHeld && Pi(ctx).ReadsKeys && !cam.UiWantsCursor && !cam.LookBlocked
            && cam.WantedMouseMode == Input.MouseModeEnum.Captured
            && (Headless || Input.MouseMode == Input.MouseModeEnum.Captured);
    }

    /// <summary>The latest tick read no keys and holds no press, and nothing reached the buffer.</summary>
    public static bool NoGameplayInput(ScenarioContext ctx) =>
        Pi(ctx) is { Active: false } pi && pi.Frame.Presses.Count == 0 && pi.Frame.Held == HeldButtons.None
        && pi.Frame.Move == System.Numerics.Vector2.Zero && pi.Buffer.Count == 0;

    public static bool MovesRight(ScenarioContext ctx) => Pi(ctx) is { Active: true, Frame.Move.X: > 0.99f };

    public static void Mouse(MouseButton button, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed, Device = ScenarioRunner.ScriptedDevice });
}

/// <summary>
/// Two UI owners stacked on the gate, in both closing orders: the system menu and a stand-in owner node
/// (the revive and results panels will be owners the same way). Closing the first never gives input or
/// the mouse back; closing the last does. Runs in release builds too, unlike the console scenario.
/// </summary>
public sealed class InputGateStackedOwnersScenario : Scenario
{
    private Node? _panel;
    private float _yaw;

    public override string Name => "input_gate_stacked_owners";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "the gate starts released", ctx => GateWatch.Released(ctx) && UiInputGate.OwnerCount == 0)

        // Menu first, panel second, menu closes first.
        .Tap(3, InputActions.SystemMenu)
        .Check(4, "Esc opens the menu and holds the gate", ctx => GateWatch.Menu(ctx).IsOpen && GateWatch.Held(ctx, 1))
        .At(5, ctx =>
        {
            _panel = new Node { Name = "StandInPanel" };
            ctx.Scene.AddChild(_panel);
            UiInputGate.Open(_panel);
        }, "a stand-in panel opens over the menu")
        .Check(5, "two owners hold the gate, the panel on top", ctx => GateWatch.Held(ctx, 2) && UiInputGate.Top == _panel)
        .At(6, ctx => GateWatch.Menu(ctx).ResumeButton.EmitSignal(BaseButton.SignalName.Pressed), "press Resume")
        .Check(6, "the menu is closed", ctx => !GateWatch.Menu(ctx).IsOpen)
        .Check(7, "the panel still holds the gate and the cursor, after the menu asked the camera to recapture", ctx =>
            GateWatch.Held(ctx, 1) && GateWatch.Cam(ctx).CaptureWanted)
        .At(7, ctx => _yaw = GateWatch.Cam(ctx).Yaw, "record the yaw")
        .Press(8, InputActions.MoveRight)
        .MouseMotion(8, new Vector2(200, 0))
        .Check(9, "D gives no move and the mouse doesn't turn the camera", ctx =>
            GateWatch.NoGameplayInput(ctx) && GateWatch.Cam(ctx).Yaw == _yaw)
        .Release(10, InputActions.MoveRight)
        .At(12, _ => UiInputGate.Close(_panel!), "the panel closes")
        .Check(13, "closing the last owner gives input and the mouse back", ctx => GateWatch.Released(ctx))

        // Panel first, menu second, panel closes first.
        .At(15, _ => UiInputGate.Open(_panel!), "the panel opens again")
        .Check(15, "the panel holds the gate", ctx => GateWatch.Held(ctx, 1))
        .At(16, ctx => GateWatch.Menu(ctx).Open(), "the menu opens over the panel")
        .Check(16, "two owners hold the gate, the menu on top with focus", ctx =>
            GateWatch.Held(ctx, 2) && GateWatch.Menu(ctx) is { IsOpen: true, IsTop: true } m && m.ResumeButton.HasFocus())
        .At(17, _ => UiInputGate.Close(_panel!), "the panel closes under the menu")
        .Check(18, "the menu still holds the gate and keeps focus", ctx =>
            GateWatch.Held(ctx, 1) && GateWatch.Menu(ctx).IsOpen && GateWatch.Menu(ctx).ResumeButton.HasFocus())
        .At(18, _ => GateWatch.Mouse(MouseButton.Left, true), "click (seen on frame 19)")
        .At(19, _ => GateWatch.Mouse(MouseButton.Left, false), "release the click")
        .Check(20, "the click is no attack", ctx => GateWatch.NoGameplayInput(ctx))
        .Tap(21, InputActions.SystemMenu)
        .Check(22, "Esc closes the menu, the last owner, and input comes back", ctx => !GateWatch.Menu(ctx).IsOpen && GateWatch.Released(ctx))
        .Press(24, InputActions.MoveRight)
        .Check(25, "D moves right again", GateWatch.MovesRight)
        .Release(26, InputActions.MoveRight)
        .MouseMotion(27, new Vector2(10, 0))
        .Check(27, "mouse-look is back", ctx => GateWatch.Cam(ctx).Yaw != _yaw)
        .End(28);
}

/// <summary>
/// Only the top panel takes Esc: with a stand-in panel open over the system menu, Esc leaves the menu open.
/// When the panel closes, the menu is the top again, gets focus back, and Esc closes it. Release builds too.
/// </summary>
public sealed class InputGateEscTopOnlyScenario : Scenario
{
    private GatedPanel? _panel;

    public override string Name => "input_gate_esc_top_only";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Tap(3, InputActions.SystemMenu)
        .Check(4, "Esc opens the menu", ctx => GateWatch.Menu(ctx).IsOpen && GateWatch.Held(ctx, 1))
        .At(5, ctx =>
        {
            _panel = new GatedPanel { Name = "StandInPanel" };
            ctx.Scene.AddChild(_panel);
            _panel.Open();
        }, "a stand-in panel opens over the menu")
        .Check(5, "the panel is on top and the menu lost focus", ctx =>
            _panel!.IsTop && GateWatch.Menu(ctx) is { IsOpen: true, IsTop: false } m && !m.ResumeButton.HasFocus() && GateWatch.Held(ctx, 2))
        .Tap(6, InputActions.SystemMenu)
        .Check(7, "Esc under the panel leaves the menu open", ctx => GateWatch.Menu(ctx).IsOpen && GateWatch.Held(ctx, 2))
        .At(8, _ => _panel!.Close(), "the panel closes")
        .Check(8, "the menu is on top again with focus", ctx =>
            GateWatch.Menu(ctx) is { IsOpen: true, IsTop: true } m && m.ResumeButton.HasFocus() && GateWatch.Held(ctx, 1))
        .Tap(10, InputActions.SystemMenu)
        .Check(11, "Esc closes the menu and the gate is released", ctx => !GateWatch.Menu(ctx).IsOpen && GateWatch.Released(ctx))
        .At(11, _ => _panel!.QueueFree(), "free the panel")
        .End(12);
}

/// <summary>
/// The gate never writes <see cref="PlayerInput.Enabled"/>: gameplay turns input off, the menu opens and
/// closes, and input is still off.
/// </summary>
public sealed class InputGateKeepsGameplayDisableScenario : Scenario
{
    public override string Name => "input_gate_keeps_gameplay_disable";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(2, ctx => GateWatch.Pi(ctx).Enabled = false, "gameplay turns input off")
        .Tap(4, InputActions.SystemMenu)
        .Check(5, "the menu is open", ctx => GateWatch.Menu(ctx).IsOpen && UiInputGate.IsHeld)
        .Tap(7, InputActions.SystemMenu)
        .Check(8, "the menu closed and released the gate, and input is still off", ctx =>
            !GateWatch.Menu(ctx).IsOpen && !UiInputGate.IsHeld && !GateWatch.Pi(ctx).Enabled && !GateWatch.Pi(ctx).ReadsKeys)
        .Press(9, InputActions.MoveRight)
        .Check(10, "D gives no move", ctx => GateWatch.Pi(ctx) is { Active: false } pi && pi.Frame.Move == System.Numerics.Vector2.Zero)
        .Release(11, InputActions.MoveRight)
        .At(12, ctx => GateWatch.Pi(ctx).Enabled = true, "gameplay turns input back on")
        .Press(13, InputActions.MoveRight)
        .Check(14, "D moves right once gameplay turns input on", GateWatch.MovesRight)
        .Release(15, InputActions.MoveRight)
        .End(15);
}

/// <summary>
/// Opening the gate for a node outside the tree is refused and reported, and changes nothing: the gate stays
/// released and the camera still captures. The report is caught through <see cref="UiInputGate.ReportRefusal"/>,
/// since the runner fails a scenario on any logged error.
/// </summary>
public sealed class InputGateOpenOutsideTreeScenario : Scenario
{
    private readonly List<string> _reports = [];
    private bool _opened = true;
    private bool _panelOpen = true;

    public override string Name => "input_gate_open_outside_tree";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(2, _ =>
        {
            var node = new Node { Name = "Loose" };
            var panel = new GatedPanel { Name = "LoosePanel" };
            UiInputGate.ReportRefusal = _reports.Add;
            try
            {
                _opened = UiInputGate.Open(node);
                panel.Open();
                _panelOpen = panel.IsOpen;
            }
            finally
            {
                UiInputGate.ReportRefusal = UiInputGate.DefaultReport;
                node.Free();
                panel.Free();
            }
        }, "open the gate for a node and a panel outside the tree")
        .Check(2, "both are refused and reported", ctx =>
        {
            foreach (var r in _reports) ctx.Log($"report: {r}");
            return !_opened && !_panelOpen && _reports.Count == 2 && _reports.All(r => r.Contains("not inside the tree"));
        })
        .Check(2, "the gate has no owner", _ => UiInputGate.OwnerCount == 0)
        .Check(3, "the gate is released and the camera captures", ctx => GateWatch.Released(ctx))
        .Press(4, InputActions.MoveRight)
        .Check(5, "D moves right", GateWatch.MovesRight)
        .Release(6, InputActions.MoveRight)
        .End(6);
}

/// <summary>
/// A <see cref="GatedPanel"/> lets go of the gate when it leaves the tree while open, and takes it back when it
/// returns: on a scene change, on QueueFree, and on being removed and added back.
/// </summary>
public sealed class InputGateSceneChangePanelScenario : Scenario
{
    private const int ChangeFrame = 3;
    private GatedPanel? _panel;
    private int _releasedFrame = -1;

    public override string Name => "input_gate_scene_change_panel";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(2, ctx => _panel = OpenPanel(ctx), "a stand-in panel opens in the scene")
            .Check(2, "it holds the gate", ctx => _panel!.IsOpen && GateWatch.Held(ctx, 1))
            .At(ChangeFrame, ctx =>
            {
                if (SceneCache.ChangeTo(ctx.Tree, "res://scenes/TestRoom.tscn") != Error.Ok) ScenarioContext.Fail("scene change failed");
            }, "change the scene with the panel open");
        for (var f = ChangeFrame + 1; f <= ChangeFrame + 5; f++)
            s.At(f, ctx => { if (_releasedFrame < 0 && !UiInputGate.IsHeld) _releasedFrame = ctx.Frame; }, "watch for the release");
        s.Press(ChangeFrame + 3, InputActions.MoveRight)
            .Check(ChangeFrame + 5, "within 5 frames the gate is released and D moves", ctx =>
            {
                ctx.Log($"released on frame {_releasedFrame}, owners {UiInputGate.OwnerCount}");
                return _releasedFrame > 0 && UiInputGate.OwnerCount == 0 && GateWatch.MovesRight(ctx);
            })
            .Release(ChangeFrame + 6, InputActions.MoveRight)

            // QueueFree while open.
            .At(12, ctx => _panel = OpenPanel(ctx), "another panel opens in the new scene")
            .Check(12, "it holds the gate", ctx => GateWatch.Held(ctx, 1))
            .At(13, _ => _panel!.QueueFree(), "free the open panel")
            .Check(14, "the gate is released", ctx => GateWatch.Released(ctx))
            .Press(15, InputActions.MoveRight)
            .Check(16, "D moves right", GateWatch.MovesRight)
            .Release(17, InputActions.MoveRight)

            // Removed and added back while open.
            .At(19, ctx => _panel = OpenPanel(ctx), "a third panel opens")
            .At(20, ctx => ctx.Tree.CurrentScene.RemoveChild(_panel), "take it out of the tree")
            .Check(20, "out of the tree, it lets go", ctx => _panel!.IsOpen && GateWatch.Released(ctx))
            .At(21, ctx => ctx.Tree.CurrentScene.AddChild(_panel), "put it back")
            .Check(21, "back in the tree while open, it holds the gate again", ctx => GateWatch.Held(ctx, 1))
            .At(22, _ => _panel!.Close(), "close it")
            .Check(23, "closed, the gate is released", ctx => !_panel!.IsOpen && GateWatch.Released(ctx))
            .At(23, _ => _panel!.QueueFree(), "free it")
            .End(24);
    }

    private static GatedPanel OpenPanel(ScenarioContext ctx)
    {
        var panel = new GatedPanel { Name = "StandInPanel" };
        ctx.Tree.CurrentScene.AddChild(panel);
        panel.Open();
        return panel;
    }
}

/// <summary>
/// <see cref="PlayerInput.ClearBuffer"/> drops every buffered press: an attack press is in the buffer
/// before the call and gone after it.
/// </summary>
public sealed class InputClearBufferScenario : Scenario
{
    public override string Name => "input_clear_buffer";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Tap(3, InputActions.AttackLeft)
        .Tap(5, InputActions.Dodge)
        .Check(6, "setup: the presses are in the buffer", ctx =>
        {
            var pi = GateWatch.Pi(ctx);
            ctx.Log($"buffer count {pi.Buffer.Count}, chain {pi.Buffer.Chain(pi.Tick).Count}");
            return pi.Buffer.Count >= 2;
        })
        .At(6, ctx => GateWatch.Pi(ctx).ClearBuffer(), "clear the buffer")
        .Check(6, "the buffer is empty", ctx => GateWatch.Pi(ctx) is { Buffer.Count: 0 } pi && pi.Buffer.Chain(pi.Tick).Count == 0)
        .Press(8, InputActions.MoveRight)
        .Check(9, "input still works after the clear", GateWatch.MovesRight)
        .Release(10, InputActions.MoveRight)
        .End(10);
}

/// <summary>
/// A Q press made while the player's clock is paused (as in hit-stop) waits for the next stepped tick outside
/// the buffer. <see cref="PlayerInput.ClearBuffer"/> drops it too: after the pause the guard rises from the held
/// Q, but with no fresh press (no perfect-guard window).
/// </summary>
public sealed class InputClearBufferDropsGuardPressScenario : Scenario
{
    private const int PauseAt = 30;

    public override string Name => "input_clear_buffer_drops_guard_press";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => DodgeSetup.Place(ctx, new Vector3(2, 0, 2)), "the player in the open, Q released")
        .Check(PauseAt, "setup: no guard, Q released long enough for a fresh press", ctx =>
            DodgeSetup.Player(ctx).Motor is { IsGuarding: false } m && m.GuardReleasedTicks >= m.Guard.FreshPressTicks
            && DodgeSetup.Player(ctx).FreshGuardPressTick < 0)
        .At(PauseAt, ctx => GateWatch.Pi(ctx).Clock.Paused = true, "pause the player's clock")
        .Press(PauseAt + 2, InputActions.Guard)
        .Check(PauseAt + 3, "setup: Q reached the game while paused", ctx =>
            GateWatch.Pi(ctx).Frame.Presses.Any(c => c.Kind == CommandKind.Guard) && !DodgeSetup.Player(ctx).Motor.IsGuarding)
        .At(PauseAt + 4, ctx => GateWatch.Pi(ctx).ClearBuffer(), "clear the buffer while paused")
        .At(PauseAt + 6, ctx => GateWatch.Pi(ctx).Clock.Paused = false, "resume")
        .Check(PauseAt + 12, "the held Q raises the guard without a fresh press", ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            ctx.Log($"guarding {player.Motor.IsGuarding}, fresh press tick {player.FreshGuardPressTick}");
            return player.Motor.IsGuarding && player.FreshGuardPressTick < 0;
        })
        .Release(PauseAt + 13, InputActions.Guard)
        .End(PauseAt + 14);
}

#if DEBUG
/// <summary>
/// The stacked case and Esc routing: open the dev console, then the system menu over it. The console key does
/// nothing while the menu is on top; Esc closes the menu (the top panel), and focus returns to the console's
/// field. The cursor stays shown, the mouse isn't recaptured, and no gameplay input passes until the console
/// closes too. Debug builds only, like the console.
/// </summary>
public sealed class InputGateConsoleThenMenuScenario : Scenario
{
    private float _yaw;

    public override string Name => "input_gate_console_then_menu";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Tap(3, Dev.DevConsole.ToggleAction)
        .Check(4, "the console is open, holds the gate and has focus", ctx =>
            Console(ctx).IsOpen && Console(ctx).InputField.HasFocus() && GateWatch.Held(ctx, 1))
        // The menu can't be opened by Esc over the console (Esc closes the console), so a later panel stands for it.
        .At(5, ctx => GateWatch.Menu(ctx).Open(), "open the system menu over the console")
        .Check(5, "both hold the gate, the menu on top with focus", ctx =>
            GateWatch.Menu(ctx) is { IsOpen: true, IsTop: true } m && m.ResumeButton.HasFocus() && Console(ctx).IsOpen && GateWatch.Held(ctx, 2))
        .Tap(6, Dev.DevConsole.ToggleAction)
        .Check(7, "the console key does nothing under the menu", ctx =>
            Console(ctx).IsOpen && GateWatch.Menu(ctx) is { IsOpen: true, IsTop: true } && GateWatch.Held(ctx, 2))
        .At(8, _ => SystemMenuScenario.Escape(true), "press the real Esc key")
        .At(9, _ => SystemMenuScenario.Escape(false), "release Esc")
        .Check(10, "Esc closed the menu, the top panel, and left the console open with focus back", ctx =>
            !GateWatch.Menu(ctx).IsOpen && Console(ctx) is { IsOpen: true, IsTop: true } c && c.InputField.HasFocus())
        .Check(10, "the console still holds the gate: cursor shown, mouse not recaptured", ctx => GateWatch.Held(ctx, 1))
        .At(10, ctx => _yaw = GateWatch.Cam(ctx).Yaw, "record the yaw")

        // No gameplay input passes: keys, a click, mouse motion.
        .Press(11, InputActions.MoveRight)
        .MouseMotion(11, new Vector2(200, 0))
        .Check(12, "D gives no move and the mouse doesn't turn the camera", ctx =>
            GateWatch.NoGameplayInput(ctx) && GateWatch.Cam(ctx).Yaw == _yaw)
        .Tap(13, InputActions.Jump)
        .Check(14, "Space gives no jump", ctx => GateWatch.NoGameplayInput(ctx))
        .At(14, _ => GateWatch.Mouse(MouseButton.Left, true), "click (seen on frame 15)")
        .At(15, _ => GateWatch.Mouse(MouseButton.Left, false), "release the click")
        .Check(16, "the click is no attack", ctx => GateWatch.NoGameplayInput(ctx))
        .Release(16, InputActions.MoveRight)
        .Check(17, "still held after all that", ctx => GateWatch.Held(ctx, 1))

        // Closing the console, the last owner, gives everything back.
        .Tap(19, Dev.DevConsole.ToggleAction)
        .Check(20, "the console is closed and the gate released", ctx => !Console(ctx).IsOpen && GateWatch.Released(ctx))
        .Press(22, InputActions.MoveRight)
        .Check(23, "D moves right again", GateWatch.MovesRight)
        .Release(24, InputActions.MoveRight)
        .MouseMotion(25, new Vector2(10, 0))
        .Check(25, "mouse-look is back", ctx => GateWatch.Cam(ctx).Yaw != _yaw)
        .End(26);

    private static Dev.DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<Dev.DevConsole>("DevTools/DevConsole");
}
#endif
