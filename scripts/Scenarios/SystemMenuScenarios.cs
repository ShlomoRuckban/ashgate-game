using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Esc opens the system menu (mouse free, player input and camera stopped), Esc
/// or Resume closes it and the camera takes the mouse again; Quit calls the quit
/// handler. Losing window focus frees the mouse until a click or closing the menu;
/// Ctrl alone doesn't take it back.
/// Headless Godot ignores mouse modes, so the real <see cref="Input.MouseMode"/>
/// is only checked in a windowed run; the camera's wanted mode is checked always.
/// </summary>
public sealed class SystemMenuScenario : Scenario
{
    private float _yaw;
    private int _quits;

    public override string Name => "system_menu";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(0, "the menu exists and starts closed", ctx => Menu(ctx) is { IsOpen: false })
        .Check(1, "in play the camera wants the mouse captured", ctx => Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && Applied(ctx))

        // Esc opens it.
        .Tap(5, InputActions.SystemMenu)
        .Check(6, "Esc opens the menu", ctx => Menu(ctx).IsOpen)
        .Check(6, "Resume has keyboard focus", ctx => Menu(ctx).ResumeButton.HasFocus())
        .Check(6, "the menu turns PlayerInput off and blocks the camera", ctx => !Pi(ctx).ReadsKeys && Cam(ctx).LookBlocked)
        .Check(7, "the mouse is free", _ => Real(Input.MouseModeEnum.Visible))
        .Screenshot(7, "menu_open")
        .At(7, ctx => _yaw = Cam(ctx).Yaw, "record the yaw")
        .MouseMotion(8, new Vector2(200, 0))
        .Check(8, "the mouse doesn't turn the camera", ctx => Cam(ctx).Yaw == _yaw)
        .Press(8, InputActions.MoveRight)
        .Check(9, "D gives no move", ctx => Pi(ctx) is { Active: false } pi && pi.Frame.Move == System.Numerics.Vector2.Zero)
        .Release(9, InputActions.MoveRight)

        // Esc again closes it.
        .Tap(11, InputActions.SystemMenu)
        .Check(12, "Esc closes the menu and gives input back", ctx => !Menu(ctx).IsOpen && Pi(ctx).ReadsKeys && !Cam(ctx).LookBlocked)
        .Check(13, "the mouse is captured again", ctx => Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && Applied(ctx))
        .MouseMotion(14, new Vector2(10, 0))
        .Check(14, "mouse-look is back", ctx => Cam(ctx).Yaw != _yaw)

        // Resume closes it too.
        .Tap(16, InputActions.SystemMenu)
        .Check(17, "Esc reopens the menu", ctx => Menu(ctx).IsOpen && !Pi(ctx).ReadsKeys)
        .At(18, ctx => Menu(ctx).ResumeButton.EmitSignal(BaseButton.SignalName.Pressed), "press Resume")
        .Check(18, "Resume closes the menu", ctx => !Menu(ctx).IsOpen && Pi(ctx).ReadsKeys)
        .Check(19, "and the mouse is captured again", ctx => Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && Applied(ctx))

        // Quit.
        .At(20, ctx =>
        {
            Menu(ctx).QuitHandler = () => _quits++;
            Menu(ctx).Open();
            Menu(ctx).QuitButton.EmitSignal(BaseButton.SignalName.Pressed);
            Menu(ctx).Close();
        }, "press Quit with a stand-in quit handler")
        .Check(20, "Quit calls the quit handler once", _ => _quits == 1)

        // Focus loss frees the mouse; Ctrl doesn't take it back, a click does.
        .At(22, ctx => ctx.Tree.Root.PropagateNotification((int)Node.NotificationApplicationFocusOut), "the window loses focus")
        .Check(22, "focus loss frees the mouse", ctx =>
            !Cam(ctx).CaptureWanted && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Visible && Real(Input.MouseModeEnum.Visible))
        .At(23, ctx => _yaw = Cam(ctx).Yaw, "record the yaw")
        .MouseMotion(24, new Vector2(50, 0))
        .Check(24, "without the capture the mouse doesn't turn the camera", ctx => Cam(ctx).Yaw == _yaw)
        .Tap(25, InputActions.ShowCursor, holdFrames: 2)
        .Check(26, "Ctrl still shows the cursor", ctx => Cam(ctx).CursorShown)
        .Check(28, "releasing Ctrl doesn't take the mouse back", ctx =>
            !Cam(ctx).CursorShown && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Visible && Applied(ctx))
        .At(28, _ => Mouse(MouseButton.WheelUp, true), "scroll the wheel over the window")
        .At(29, _ => Mouse(MouseButton.WheelUp, false), "wheel event ends")
        .Check(30, "the wheel doesn't take the mouse back", ctx =>
            !Cam(ctx).CaptureWanted && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Visible && Applied(ctx))
        .At(31, _ => Mouse(MouseButton.Left, true), "click into the window")
        .At(32, _ => Mouse(MouseButton.Left, false), "release the click")
        .Check(33, "the click takes the mouse back", ctx =>
            Cam(ctx).CaptureWanted && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && Applied(ctx))
        .MouseMotion(34, new Vector2(10, 0))
        .Check(34, "mouse-look is back after the click", ctx => Cam(ctx).Yaw != _yaw)

        // Focus lost while the menu is open: closing the menu takes the mouse back.
        .Tap(35, InputActions.SystemMenu)
        .At(37, ctx => ctx.Tree.Root.PropagateNotification((int)Node.NotificationApplicationFocusOut), "the window loses focus")
        .Check(38, "the menu stays open and the mouse free", ctx => Menu(ctx).IsOpen && !Cam(ctx).CaptureWanted && Real(Input.MouseModeEnum.Visible))
        .Tap(40, InputActions.SystemMenu)
        .Check(42, "closing the menu takes the mouse back", ctx =>
            !Menu(ctx).IsOpen && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && Applied(ctx))

        // Ctrl-to-show-cursor still works in play.
        .Press(44, InputActions.ShowCursor)
        .Check(45, "Ctrl shows the cursor", ctx => Cam(ctx).CursorShown && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Visible && Applied(ctx))
        .Release(46, InputActions.ShowCursor)
        .Check(47, "releasing Ctrl captures again", ctx => !Cam(ctx).CursorShown && Cam(ctx).WantedMouseMode == Input.MouseModeEnum.Captured && Applied(ctx))

        // Physical Esc works even when a player's bindings leave system_menu unbound.
        .At(49, _ => InputMap.ActionEraseEvents(InputActions.SystemMenu), "unbind system_menu")
        .At(50, _ => Escape(true), "press the real Esc key")
        .At(51, _ => Escape(false), "release Esc")
        .Check(52, "Esc opens the menu with system_menu unbound", ctx => Menu(ctx).IsOpen)
        .At(53, _ => Escape(true), "press Esc again")
        .At(54, _ => Escape(false), "release Esc")
        .Check(55, "and closes it", ctx => !Menu(ctx).IsOpen && Pi(ctx).ReadsKeys)
        .At(56, ctx => InputBindings.Apply(InputBindings.LoadDefaults(out _)), "restore the default bindings")

        // While a text field has focus (console, later chat) the menu key is typing, not the menu.
        .At(58, ctx =>
        {
            _field = new LineEdit { Name = "TestField" };
            ctx.Scene.AddChild(_field);
            _field.GrabFocus();
        }, "focus a text field")
        .Tap(59, InputActions.SystemMenu)
        .Check(60, "the menu doesn't open while a text field has focus", ctx => !Menu(ctx).IsOpen)
        .At(61, _ => _field!.QueueFree(), "remove the text field")
        .End(63);

    private LineEdit? _field;

    private static void Mouse(MouseButton button, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed, Device = ScenarioRunner.ScriptedDevice });

    internal static void Escape(bool pressed) =>
        Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, PhysicalKeycode = Key.Escape, Pressed = pressed });

    private static bool Headless => DisplayServer.GetName() == "headless";

    /// <summary>In a windowed run, the real mouse mode is <paramref name="mode"/>.</summary>
    private static bool Real(Input.MouseModeEnum mode) => Headless || Input.MouseMode == mode;

    /// <summary>In a windowed run, the camera's wanted mode is the real one.</summary>
    private static bool Applied(ScenarioContext ctx) => Headless || Input.MouseMode == Cam(ctx).WantedMouseMode;

    internal static SystemMenu Menu(ScenarioContext ctx) => (SystemMenu)ctx.Tree.GetFirstNodeInGroup(SystemMenu.Group);
    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");
    private static ThirdPersonCamera Cam(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");
}

/// <summary>
/// A scene loaded while the menu is open doesn't capture the mouse under it; closing the menu does.
/// The real mouse mode is only visible in a windowed run.
/// </summary>
public sealed class SystemMenuSceneChangeScenario : Scenario
{
    private Node? _oldCamera;

    public override string Name => "system_menu_scene_change";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Tap(2, InputActions.SystemMenu)
        .Check(3, "the menu is open", ctx => SystemMenuScenario.Menu(ctx).IsOpen)
        .At(4, ctx =>
        {
            _oldCamera = Cam(ctx);
            if (SceneCache.ChangeTo(ctx.Tree, "res://scenes/TestRoom.tscn") != Error.Ok) ScenarioContext.Fail("scene change failed");
        }, "load the test room again under the menu")
        .Check(7, "a new camera is in, blocked, and the mouse stays free", ctx =>
            Cam(ctx) is { } cam && cam != _oldCamera && cam.LookBlocked
            && (DisplayServer.GetName() == "headless" || Input.MouseMode == Input.MouseModeEnum.Visible))
        .At(8, ctx => SystemMenuScenario.Menu(ctx).Close(), "close the menu")
        .Check(10, "closing the menu captures the mouse", ctx =>
            !Cam(ctx)!.LookBlocked && Cam(ctx)!.WantedMouseMode == Input.MouseModeEnum.Captured
            && (DisplayServer.GetName() == "headless" || Input.MouseMode == Input.MouseModeEnum.Captured))
        .End(11);

    private static ThirdPersonCamera? Cam(ScenarioContext ctx) => ctx.Tree.GetFirstNodeInGroup(ThirdPersonCamera.Group) as ThirdPersonCamera;
}

#if DEBUG
/// <summary>
/// The dev console and the system menu share Esc: the press that closes the console
/// doesn't open the menu, and the console doesn't open over the menu. Debug builds only, like the console.
/// </summary>
public sealed class SystemMenuConsoleScenario : Scenario
{
    public override string Name => "system_menu_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Tap(3, Dev.DevConsole.ToggleAction)
        .Check(4, "the console is open", ctx => Console(ctx).IsOpen)
        .At(5, _ => Escape(true), "press the real Esc key")
        .At(6, _ => Escape(false), "release Esc")
        .Check(7, "Esc closed the console", ctx => !Console(ctx).IsOpen)
        .Check(7, "and did not open the menu", ctx => !SystemMenuScenario.Menu(ctx).IsOpen && Pi(ctx).ReadsKeys)

        .At(9, _ => Escape(true), "press Esc again")
        .At(10, _ => Escape(false), "release Esc")
        .Check(11, "the next Esc opens the menu", ctx => SystemMenuScenario.Menu(ctx).IsOpen && !Pi(ctx).ReadsKeys)
        .Tap(12, Dev.DevConsole.ToggleAction)
        .Check(13, "the console doesn't open over the menu", ctx => !Console(ctx).IsOpen && SystemMenuScenario.Menu(ctx).IsOpen && !Pi(ctx).ReadsKeys)
        .At(14, _ => Escape(true), "press Esc")
        .At(15, _ => Escape(false), "release Esc")
        .Check(16, "Esc closes the menu and gives input back", ctx => !SystemMenuScenario.Menu(ctx).IsOpen && Pi(ctx).ReadsKeys)
        .End(18);

    private static void Escape(bool pressed) => SystemMenuScenario.Escape(pressed);

    private static Dev.DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<Dev.DevConsole>("DevTools/DevConsole");
    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");
}
#endif
