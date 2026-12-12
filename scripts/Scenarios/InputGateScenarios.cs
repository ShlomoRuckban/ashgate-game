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
    public static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    public static ThirdPersonCamera Cam(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");

    public static SystemMenu Menu(ScenarioContext ctx) => SystemMenuScenario.Menu(ctx);

    private static bool Headless => DisplayServer.GetName() == "headless";

    /// <summary>
    /// The gate is held: input off, the camera blocked and wanting the cursor shown (also the real mode in a
    /// windowed run), even though <see cref="ThirdPersonCamera.CaptureWanted"/> may already be true.
    /// </summary>
    public static bool Held(ScenarioContext ctx, int owners)
    {
        var cam = Cam(ctx);
        ctx.Log($"gate owners {UiInputGate.OwnerCount}, input enabled {Pi(ctx).Enabled}, ui wants cursor {cam.UiWantsCursor}, "
            + $"capture wanted {cam.CaptureWanted}, wanted mode {cam.WantedMouseMode}, real mode {Input.MouseMode}");
        return UiInputGate.IsHeld && UiInputGate.OwnerCount == owners && !Pi(ctx).Enabled
            && cam.UiWantsCursor && cam.LookBlocked && cam.WantedMouseMode == Input.MouseModeEnum.Visible
            && (Headless || Input.MouseMode == Input.MouseModeEnum.Visible);
    }

    /// <summary>The gate is released: input on, the camera unblocked and capturing the mouse again.</summary>
    public static bool Released(ScenarioContext ctx)
    {
        var cam = Cam(ctx);
        ctx.Log($"gate owners {UiInputGate.OwnerCount}, input enabled {Pi(ctx).Enabled}, wanted mode {cam.WantedMouseMode}, real mode {Input.MouseMode}");
        return !UiInputGate.IsHeld && Pi(ctx).Enabled && !cam.UiWantsCursor && !cam.LookBlocked
            && cam.WantedMouseMode == Input.MouseModeEnum.Captured
            && (Headless || Input.MouseMode == Input.MouseModeEnum.Captured);
    }

    /// <summary>The latest tick read no keys and holds no press, and nothing reached the buffer.</summary>
    public static bool NoGameplayInput(ScenarioContext ctx) =>
        Pi(ctx) is { Active: false } pi && pi.Frame.Presses.Count == 0 && pi.Frame.Held == HeldButtons.None
        && pi.Frame.Move == System.Numerics.Vector2.Zero && pi.Buffer.Count == 0;

    public static void Mouse(MouseButton button, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed, Device = ScenarioRunner.ScriptedDevice });
}

/// <summary>
/// Two UI owners stacked on the gate, in both closing orders: the system menu and a stand-in panel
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
        .Check(5, "two owners hold the gate", ctx => GateWatch.Held(ctx, 2))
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
        .Check(16, "two owners hold the gate", ctx => GateWatch.Held(ctx, 2) && GateWatch.Menu(ctx).IsOpen)
        .At(17, _ => UiInputGate.Close(_panel!), "the panel closes under the menu")
        .Check(18, "the menu still holds the gate", ctx => GateWatch.Held(ctx, 1) && GateWatch.Menu(ctx).IsOpen)
        .At(18, _ => GateWatch.Mouse(MouseButton.Left, true), "click (seen on frame 19)")
        .At(19, _ => GateWatch.Mouse(MouseButton.Left, false), "release the click")
        .Check(20, "the click is no attack", ctx => GateWatch.NoGameplayInput(ctx))
        .Tap(21, InputActions.SystemMenu)
        .Check(22, "Esc closes the menu, the last owner, and input comes back", ctx => !GateWatch.Menu(ctx).IsOpen && GateWatch.Released(ctx))
        .Press(24, InputActions.MoveRight)
        .Check(25, "D moves right again", ctx => GateWatch.Pi(ctx) is { Active: true, Frame.Move.X: > 0.99f })
        .Release(26, InputActions.MoveRight)
        .MouseMotion(27, new Vector2(10, 0))
        .Check(27, "mouse-look is back", ctx => GateWatch.Cam(ctx).Yaw != _yaw)
        .End(28);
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
        .Check(9, "input still works after the clear", ctx => GateWatch.Pi(ctx) is { Active: true, Frame.Move.X: > 0.99f })
        .Release(10, InputActions.MoveRight)
        .End(10);
}

#if DEBUG
/// <summary>
/// The task's stacked case: open the dev console, then the system menu over it, then close the menu
/// with Esc. The cursor stays shown, the mouse isn't recaptured, and no gameplay input passes until the
/// console closes too. Debug builds only, like the console.
/// </summary>
public sealed class InputGateConsoleThenMenuScenario : Scenario
{
    private float _yaw;

    public override string Name => "input_gate_console_then_menu";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Tap(3, Dev.DevConsole.ToggleAction)
        .Check(4, "the console is open and holds the gate", ctx => Console(ctx).IsOpen && GateWatch.Held(ctx, 1))
        // The menu can't be opened by Esc over the console (Esc closes the console), so a later panel stands for it.
        .At(5, ctx => GateWatch.Menu(ctx).Open(), "open the system menu over the console")
        .Check(5, "both hold the gate", ctx => GateWatch.Menu(ctx).IsOpen && Console(ctx).IsOpen && GateWatch.Held(ctx, 2))
        .At(6, _ => SystemMenuScenario.Escape(true), "press the real Esc key")
        .At(7, _ => SystemMenuScenario.Escape(false), "release Esc")
        .Check(8, "Esc closed the menu, the top panel, and left the console open", ctx =>
            !GateWatch.Menu(ctx).IsOpen && Console(ctx).IsOpen)
        .Check(9, "the console still holds the gate: cursor shown, mouse not recaptured", ctx => GateWatch.Held(ctx, 1))
        .At(9, ctx => _yaw = GateWatch.Cam(ctx).Yaw, "record the yaw")

        // No gameplay input passes: keys, a click, mouse motion.
        .Press(10, InputActions.MoveRight)
        .MouseMotion(10, new Vector2(200, 0))
        .Check(11, "D gives no move and the mouse doesn't turn the camera", ctx =>
            GateWatch.NoGameplayInput(ctx) && GateWatch.Cam(ctx).Yaw == _yaw)
        .Tap(12, InputActions.Jump)
        .Check(13, "Space gives no jump", ctx => GateWatch.NoGameplayInput(ctx))
        .At(13, _ => GateWatch.Mouse(MouseButton.Left, true), "click (seen on frame 14)")
        .At(14, _ => GateWatch.Mouse(MouseButton.Left, false), "release the click")
        .Check(15, "the click is no attack", ctx => GateWatch.NoGameplayInput(ctx))
        .Release(15, InputActions.MoveRight)
        .Check(16, "still held after all that", ctx => GateWatch.Held(ctx, 1))

        // Closing the console, the last owner, gives everything back.
        .Tap(18, Dev.DevConsole.ToggleAction)
        .Check(19, "the console is closed and the gate released", ctx => !Console(ctx).IsOpen && GateWatch.Released(ctx))
        .Press(21, InputActions.MoveRight)
        .Check(22, "D moves right again", ctx => GateWatch.Pi(ctx) is { Active: true, Frame.Move.X: > 0.99f })
        .Release(23, InputActions.MoveRight)
        .MouseMotion(24, new Vector2(10, 0))
        .Check(24, "mouse-look is back", ctx => GateWatch.Cam(ctx).Yaw != _yaw)
        .End(25);

    private static Dev.DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<Dev.DevConsole>("DevTools/DevConsole");
}
#endif
