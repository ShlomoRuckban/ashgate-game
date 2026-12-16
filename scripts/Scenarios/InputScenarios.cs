using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Every control-table action is in the InputMap with its default key, loaded from the bindings file.</summary>
public sealed class InputBindingsScenario : Scenario
{
    public override string Name => "input_bindings";

    public override void Build(ScenarioScript s) => s
        .Check(0, "the shipped bindings file loads without problems", _ =>
        {
            InputBindings.LoadDefaults(out var problems);
            foreach (var p in problems) GD.PrintErr($"[scenario] bindings problem: {p}");
            return problems.Count == 0;
        })
        .Check(0, "every control-table action is in the InputMap", _ => InputActions.All.All(a => InputMap.HasAction(a)))
        .Check(0, "WASD are physical keys", _ =>
            IsKey(InputActions.MoveForward, Key.W) && IsKey(InputActions.MoveLeft, Key.A)
            && IsKey(InputActions.MoveBack, Key.S) && IsKey(InputActions.MoveRight, Key.D))
        .Check(0, "attacks are the mouse buttons", _ =>
            IsMouse(InputActions.AttackLeft, MouseButton.Left) && IsMouse(InputActions.AttackRight, MouseButton.Right))
        .Check(0, "wheel zooms", _ =>
            IsMouse(InputActions.CameraZoomIn, MouseButton.WheelUp) && IsMouse(InputActions.CameraZoomOut, MouseButton.WheelDown))
        .Check(0, "the middle mouse button swaps the camera shoulder", _ => IsMouse(InputActions.CameraSwapShoulder, MouseButton.Middle))
        .Check(0, "a player file from before the shoulder swap existed still gets its default", _ =>
        {
            var defaults = InputBindings.LoadDefaults(out var defaultProblems);
            var user = InputBindings.Parse("""{"version": 1, "bindings": {"jump": ["J"]}}""", out var problems);
            var merged = InputBindings.Merge(defaults, user, problems);
            return defaultProblems.Count == 0 && problems.Count == 0 && merged.TryGetValue(InputActions.CameraSwapShoulder, out var events)
                && events is [InputEventMouseButton { ButtonIndex: MouseButton.Middle }];
        })
        .Check(0, "Space, Shift, Q, F, R", _ =>
            IsKey(InputActions.Jump, Key.Space) && IsKey(InputActions.Dodge, Key.Shift) && IsKey(InputActions.Guard, Key.Q)
            && IsKey(InputActions.DownAttack, Key.F) && IsKey(InputActions.PickUp, Key.R))
        .Check(0, "H holsters", _ => IsKey(InputActions.Holster, Key.H))
        .Check(0, "skillbar 1 to 9", _ => Enumerable.Range(1, 9).All(i => IsKey(InputActions.Skill(i), Key.Key0 + i)))
        .Check(0, "quick slots 0 Z X C T G V", _ =>
            new[] { Key.Key0, Key.Z, Key.X, Key.C, Key.T, Key.G, Key.V }
                .Select((k, i) => IsKey(InputActions.QuickSlot(i + 1), k)).All(ok => ok))
        .Check(0, "menus I P K L M U", _ =>
            IsKey(InputActions.Inventory, Key.I) && IsKey(InputActions.Character, Key.P) && IsKey(InputActions.Skills, Key.K)
            && IsKey(InputActions.Quests, Key.L) && IsKey(InputActions.WorldMap, Key.M) && IsKey(InputActions.Guild, Key.U))
        .Check(0, "Enter, Tab, Ctrl, Esc, F1, Num Lock", _ =>
            IsKey(InputActions.Chat, Key.Enter) && IsKey(InputActions.ChatChannel, Key.Tab)
            && IsKey(InputActions.ShowCursor, Key.Ctrl) && IsKey(InputActions.SystemMenu, Key.Escape)
            && IsKey(InputActions.Help, Key.F1) && IsKey(InputActions.AutoRun, Key.Numlock))
        .Check(1, "a player file overrides per action and bad entries keep the default", _ =>
        {
            var defaults = InputBindings.LoadDefaults(out var defaultProblems);
            const string user = """
                {"version": 1, "bindings": {
                  "jump": ["J", "MouseMiddle"],
                  "dodge": ["NotAKey"],
                  "guard": ["Ctrl+Q"],
                  "no_such_action": ["K"],
                  "help": []
                }}
                """;
            var parsed = InputBindings.Parse(user, out var problems);
            var merged = InputBindings.Merge(defaults, parsed, problems);
            return defaultProblems.Count == 0 && problems.Count == 4
                && merged[InputActions.Jump] is [InputEventKey { PhysicalKeycode: Key.J }, InputEventMouseButton { ButtonIndex: MouseButton.Middle }]
                && merged[InputActions.CameraSwapShoulder].Length == 0
                && merged[InputActions.Dodge] is [InputEventKey { PhysicalKeycode: Key.Shift }]
                && merged[InputActions.Guard] is [InputEventKey { PhysicalKeycode: Key.Q }]
                && merged[InputActions.Help].Length == 0
                && !merged.ContainsKey("no_such_action");
        })
        .Check(1, "a default input the player file puts on another action leaves the action that only had it by default", ctx =>
        {
            var defaults = InputBindings.LoadDefaults(out _);
            var problems = new List<string>();
            var mouse = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"jump": ["MouseMiddle"]}}""", out _), problems);
            var key = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"guard": ["F"]}}""", out _), problems);
            var both = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"guard": ["F"], "down_attack": ["F", "B"]}}""", out _), problems);
            var swap = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"camera_swap_shoulder": ["MouseMiddle"], "jump": ["MouseMiddle"]}}""", out _), problems);
            foreach (var p in problems) GD.Print($"[scenario] merge problem: {p}");
            return problems.Count == 2
                && mouse[InputActions.Jump] is [InputEventMouseButton { ButtonIndex: MouseButton.Middle }]
                && mouse[InputActions.CameraSwapShoulder].Length == 0
                && mouse[InputActions.AttackLeft] is [InputEventMouseButton { ButtonIndex: MouseButton.Left }]
                && key[InputActions.Guard] is [InputEventKey { PhysicalKeycode: Key.F }]
                && key[InputActions.DownAttack].Length == 0
                && both[InputActions.DownAttack] is [InputEventKey { PhysicalKeycode: Key.F }, InputEventKey { PhysicalKeycode: Key.B }]
                && swap[InputActions.CameraSwapShoulder] is [InputEventMouseButton { ButtonIndex: MouseButton.Middle }]
                && swap[InputActions.Jump] is [InputEventMouseButton { ButtonIndex: MouseButton.Middle }];
        })
        .Check(1, "the system menu can't be bound to a mouse button (default kept), but can be a key", ctx =>
        {
            var defaults = InputBindings.LoadDefaults(out _);
            var problems = new List<string>();
            var mouse = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"system_menu": ["MouseLeft"]}}""", out _), problems);
            var wheel = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"system_menu": ["F10", "WheelUp"]}}""", out _), problems);
            var key = InputBindings.Merge(defaults, InputBindings.Parse("""{"bindings": {"system_menu": ["F10"]}}""", out _), problems);
            return problems.Count == 2
                && mouse[InputActions.SystemMenu] is [InputEventKey { PhysicalKeycode: Key.Escape }]
                && wheel[InputActions.SystemMenu] is [InputEventKey { PhysicalKeycode: Key.Escape }]
                && key[InputActions.SystemMenu] is [InputEventKey { PhysicalKeycode: Key.F10 }];
        })
        .Check(1, "a broken file loads nothing and says why", _ =>
            Rejects("{ not json") && Rejects("[1, 2]") && Rejects("""{"version": 2, "bindings": {"jump": ["J"]}}""")
            && Rejects("""{"bindings": "jump"}"""))
        .Check(1, "applying a rebind changes the InputMap", _ =>
        {
            InputBindings.Apply(new Dictionary<string, InputEvent[]> { [InputActions.Jump] = [new InputEventKey { PhysicalKeycode = Key.J }] });
            return IsKey(InputActions.Jump, Key.J);
        })
        .End(1);

    private static bool Rejects(string json) => InputBindings.Parse(json, out var problems).Count == 0 && problems.Count == 1;

    private static bool IsKey(string action, Key key) =>
        InputMap.ActionGetEvents(action) is [InputEventKey k] && k.PhysicalKeycode == key && k.Keycode == Key.None;

    private static bool IsMouse(string action, MouseButton button) =>
        InputMap.ActionGetEvents(action) is [InputEventMouseButton m] && m.ButtonIndex == button;
}

/// <summary>
/// Scripted key presses become tick-stamped commands in <see cref="PlayerInput"/>:
/// direction captured at press time, sub-frame taps kept, held state, the
/// buffer window, and a skill sequence matched from the buffer.
/// </summary>
public sealed class InputCommandsScenario : Scenario
{
    private long _base;

    public override string Name => "input_commands";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    // Steps at frame N run before PlayerInput's tick N, so a press on frame N
    // shows up in PlayerInput.Frame from frame N + 1 on, stamped with tick N.
    private long TickOf(int frame) => _base + frame;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => _base = Pi(ctx).Clock.Tick + 1, "record the tick of frame 0 (PlayerInput advances its clock first)")
        .Check(0, "buffer window and sequence gap are 0.3 s = 18 ticks", ctx =>
            Pi(ctx).Buffer is { WindowTicks: 18, SequenceGapTicks: 18 })
        .Check(0, "a sequence gap under one tick falls back to the default (gap 0 would make sequences impossible)", ctx =>
        {
            var probe = new PlayerInput { SequenceGapSeconds = 0.001 };
            ctx.Scene.AddChild(probe);
            var gap = probe.Buffer.SequenceGapTicks;
            ctx.Scene.RemoveChild(probe);
            probe.QueueFree();
            return gap == 18;
        })

        // W + RMB: an attack command carrying the Forward direction (S+LMB and S+RMB fire basic-set skills and use the presses).
        .Press(2, InputActions.MoveForward)
        .Check(3, "holding W moves forward", ctx => Pi(ctx).Frame is { Direction: Direction.Forward, Presses.Count: 0 } f && f.Move.Y > 0.99f)
        .Tap(4, InputActions.AttackRight)
        .Check(5, "W+RMB is an AttackRight with Forward at tick 4", ctx =>
            Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackRight, Direction: Direction.Forward } c] && c.Tick == TickOf(4))
        .Check(5, "RMB is held for chaining", ctx => Pi(ctx).Frame.IsHeld(HeldButtons.AttackRight))
        .Release(6, InputActions.MoveForward)

        // Then L and R within the window: the buffer chain completes "W+R L R".
        .Tap(8, InputActions.AttackLeft)
        .Check(9, "plain LMB has no direction", ctx =>
            Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft, Direction: Direction.None }])
        .Tap(12, InputActions.AttackRight)
        .Check(13, "the buffer fires W+R L R", ctx =>
        {
            var pi = Pi(ctx);
            var matcher = new SequenceMatcher<string>(
            [
                KeyValuePair.Create("pair", InputSequence.Parse("L R")),
                KeyValuePair.Create("triple", InputSequence.Parse("W+R L R")),
            ]);
            return matcher.TryFire(pi.Buffer, pi.Tick, _ => true, out var id) && id == "triple";
        })
        .Check(13, "firing used the presses up", ctx =>
            Pi(ctx).Buffer.Chain(Pi(ctx).Tick).Count == 0 && !Pi(ctx).Buffer.TryConsume(Pi(ctx).Tick, CommandKind.AttackRight, out _))

        // Shift with A held, pressed and released inside one frame: still a dodge to the left.
        .Press(18, InputActions.MoveLeft)
        .Press(20, InputActions.Dodge)
        .Release(20, InputActions.Dodge)
        .Check(21, "a sub-frame Shift tap with A is a Left dodge, not held", ctx =>
            Pi(ctx).Frame is { Presses: [{ Kind: CommandKind.Dodge, Direction: Direction.Left }] } f && !f.IsHeld(HeldButtons.Dodge))
        .Release(22, InputActions.MoveLeft)
        .Tap(24, InputActions.Dodge)
        .Check(25, "Shift alone is a backstep (dodge without direction)", ctx =>
            Pi(ctx).Frame.Presses is [{ Kind: CommandKind.Dodge, Direction: Direction.None }])

        // Skillbar key.
        .Tap(26, InputActions.Skill(3))
        .Check(27, "key 3 is skill slot 3", ctx =>
            Pi(ctx).Frame.Presses is [{ Kind: CommandKind.Skill, Slot: 3 } c] && c.Tick == TickOf(26))

        // Guard is a press, then held with no new commands, then released.
        .Press(28, InputActions.Guard)
        .Check(29, "Q press is a Guard command and Q is held", ctx =>
            Pi(ctx).Frame is { Presses: [{ Kind: CommandKind.Guard }] } f && f.IsHeld(HeldButtons.Guard))
        .Check(30, "holding Q makes no new command", ctx =>
            Pi(ctx).Frame is { Presses.Count: 0 } f && f.IsHeld(HeldButtons.Guard))
        .Release(31, InputActions.Guard)
        .Check(32, "Q released", ctx => !Pi(ctx).Frame.IsHeld(HeldButtons.Guard))

        // Buffer window: the skill press (tick 26) is usable 18 ticks later, the dodge (tick 24) 19 ticks later is not.
        .Check(44, "the skill press is still buffered at tick 44", ctx =>
            Pi(ctx).Tick == TickOf(43) && Pi(ctx).Buffer.TryConsume(TickOf(44), CommandKind.Skill, out var c) && c.Slot == 3)
        .Check(44, "the backstep from tick 24 has expired", ctx =>
            !Pi(ctx).Buffer.TryConsume(TickOf(43), c => c.Kind == CommandKind.Dodge && c.Tick == TickOf(24), out _))
        .Check(44, "the chain lasts 18 ticks after the last press (Q at tick 28)", ctx =>
            Pi(ctx).Buffer.Chain(TickOf(46)).Count > 0 && Pi(ctx).Buffer.Chain(TickOf(47)).Count == 0)
        .End(44);

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");
}

/// <summary>
/// Pausing the player's gameplay clock (what hit-stop will do) freezes the body
/// and the buffer: the motor doesn't step, and a dodge pressed during a pause
/// longer than the dodge buffer still fires on the first tick after it.
/// </summary>
public sealed class GameplayClockPauseScenario : Scenario
{
    private long _pausedTick;
    private Vector3 _pausedAt;

    public override string Name => "gameplay_clock_pause";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.Press(2, InputActions.MoveRight)
            .Check(10, "the player is running", ctx => Player(ctx).Velocity.X > 1f)
            .At(10, ctx =>
            {
                Pi(ctx).Clock.Paused = true;
                _pausedTick = Pi(ctx).Clock.Tick;
                _pausedAt = Player(ctx).GlobalPosition;
            }, "pause the player's clock")
            .Tap(20, InputActions.Dodge);
        for (var f = 11; f <= 40; f++)
            s.Check(f, "paused: the gameplay tick holds, the body stays put and doesn't dodge", ctx =>
                Pi(ctx).Tick == _pausedTick && Player(ctx).GlobalPosition == _pausedAt && Player(ctx).Motor.State != MotorState.Dodging);
        s.Check(21, "the dodge press is stamped with the paused tick", ctx =>
                Pi(ctx).Frame.Presses is [{ Kind: CommandKind.Dodge } c] && c.Tick == _pausedTick)
            .At(40, ctx => Pi(ctx).Clock.Paused = false, "resume the clock")
            .Check(41, "after 30 paused ticks the buffered dodge fires on the first tick after the pause", ctx =>
                Pi(ctx).Tick == _pausedTick + 1 && Player(ctx).Motor is { State: MotorState.Dodging, DodgeTick: 0 })
            .Release(45, InputActions.MoveRight)
            .End(45);
    }

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    private static PlayerController Player(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");
}

/// <summary>
/// Clicks that aren't attacks never reach gameplay: LMB or RMB while Ctrl shows
/// the cursor (also a button still held after Ctrl is let go), and the click that
/// takes the mouse back after a focus loss. Ordinary clicks still attack.
/// Clicks are real mouse-button events, sent on frame N and seen by gameplay on N + 1.
/// </summary>
public sealed class IgnoredClicksScenario : Scenario
{
    private int _bufferedBefore;
    private int _blockerClicks;

    public override string Name => "ignored_clicks";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.Check(0, "the buffer starts empty", ctx => Pi(ctx).Buffer.Count == 0);

        // Ctrl down, LMB click, Ctrl up 3 ticks after gameplay saw the click.
        s.Press(5, InputActions.ShowCursor)
            .At(6, _ => Mouse(MouseButton.Left, true), "LMB down with Ctrl held")
            .At(7, _ => Mouse(MouseButton.Left, false), "LMB up")
            .Check(8, "the Ctrl click doesn't read as held", ctx => !Pi(ctx).Frame.IsHeld(HeldButtons.AttackLeft))
            .Release(10, InputActions.ShowCursor);
        NoClickPresses(s, 7, 28, "after the Ctrl+LMB click");
        s.Check(28, "nothing attack-related was buffered for Ctrl+LMB", ctx => Pi(ctx).Buffer.Count == 0);

        // The same for RMB, held past the Ctrl release: ignored until it is let go.
        s.Press(30, InputActions.ShowCursor)
            .At(30, _ => Mouse(MouseButton.Right, true), "RMB down with Ctrl held")
            .Release(34, InputActions.ShowCursor)
            .Check(36, "RMB still held after Ctrl is up doesn't read as held", ctx => !Pi(ctx).Frame.IsHeld(HeldButtons.AttackRight))
            .At(37, _ => Mouse(MouseButton.Right, false), "RMB up");
        NoClickPresses(s, 31, 52, "after the Ctrl+RMB click");
        s.Check(52, "nothing attack-related was buffered for Ctrl+RMB", ctx => Pi(ctx).Buffer.Count == 0);

        // Control: without Ctrl, the same clicks attack.
        s.At(54, _ => Mouse(MouseButton.Left, true), "plain LMB down")
            .At(55, _ => Mouse(MouseButton.Left, false), "plain LMB up")
            .Check(56, "a plain LMB click is an AttackLeft press", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft }])
            .At(57, _ => Mouse(MouseButton.Right, true), "plain RMB down")
            .At(58, _ => Mouse(MouseButton.Right, false), "plain RMB up")
            .Check(59, "a plain RMB click is an AttackRight press", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackRight }]);

        // Focus loss, then the click that takes the mouse back.
        s.At(62, ctx =>
            {
                ctx.Tree.Root.PropagateNotification((int)Node.NotificationApplicationFocusOut);
                _bufferedBefore = Pi(ctx).Buffer.Count;
            }, "the window loses focus")
            .Check(63, "the camera gave the mouse up", ctx => !Cam(ctx).CaptureWanted)
            .At(64, _ => Mouse(MouseButton.Left, true), "click into the window")
            .At(65, _ => Mouse(MouseButton.Left, false), "release the click")
            .Check(66, "the click took the mouse back", ctx => Cam(ctx).CaptureWanted);
        NoClickPresses(s, 65, 86, "after the recapture click");
        s.Check(86, "the recapture click left nothing in the buffer", ctx => Pi(ctx).Buffer.Count == _bufferedBefore);

        // Control: the next click attacks again.
        s.At(88, _ => Mouse(MouseButton.Left, true), "LMB down")
            .At(89, _ => Mouse(MouseButton.Left, false), "LMB up")
            .Check(90, "the click after the recapture is an AttackLeft press", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft }]);

        // A full-screen control that stops mouse events doesn't let the recapture click through as an attack.
        s.At(92, ctx =>
            {
                var layer = new CanvasLayer { Name = "StopLayer" };
                var blocker = new Control { Name = "Blocker", MouseFilter = Control.MouseFilterEnum.Stop };
                layer.AddChild(blocker);
                ctx.Scene.AddChild(layer);
                blocker.Size = new Vector2(100000, 100000);
                blocker.GuiInput += e => { if (e is InputEventMouseButton { Pressed: true }) _blockerClicks++; };
            }, "cover the screen with a Stop control")
            .At(93, ctx =>
            {
                ctx.Tree.Root.PropagateNotification((int)Node.NotificationApplicationFocusOut);
                _bufferedBefore = Pi(ctx).Buffer.Count;
            }, "the window loses focus again")
            .Check(94, "the camera gave the mouse up", ctx => !Cam(ctx).CaptureWanted)
            .At(95, _ => Mouse(MouseButton.Left, true), "click on the control")
            .At(96, _ => Mouse(MouseButton.Left, false), "release the click")
            .Check(97, "the control got the click", _ => _blockerClicks == 1)
            .Check(97, "the click over the control took the mouse back", ctx => Cam(ctx).CaptureWanted);
        NoClickPresses(s, 96, 116, "after the recapture click over a Stop control");
        s.Check(116, "that click left nothing in the buffer", ctx => Pi(ctx).Buffer.Count == _bufferedBefore)
            .End(116);
    }

    /// <summary>No attack press in the frame gameplay read on each frame from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static void NoClickPresses(ScenarioScript s, int from, int to, string when)
    {
        for (var f = from; f <= to; f++)
            s.Check(f, $"no attack press reaches gameplay {when}", ctx =>
                !Pi(ctx).Frame.Presses.Any(c => c.Kind is CommandKind.AttackLeft or CommandKind.AttackRight));
    }

    // Device 0 like the real mouse: the InputMap's mouse bindings only match device 0.
    private static void Mouse(MouseButton button, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed, Position = new Vector2(8, 8), GlobalPosition = new Vector2(8, 8) });

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    private static ThirdPersonCamera Cam(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");
}

/// <summary>
/// Click drops go by "this press came from a mouse button", for every gameplay
/// action: a keyboard-bound attack still works with Ctrl held, guard rebound to
/// RMB is dropped under Ctrl, and a side button bound to a skill slot leaves no
/// skill press when its click takes the mouse back.
/// </summary>
public sealed class MouseClickDropsScenario : Scenario
{
    public override string Name => "mouse_click_drops";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(2, _ =>
        {
            InputMap.ActionAddEvent(InputActions.AttackLeft, new InputEventKey { PhysicalKeycode = Key.J });
            InputMap.ActionAddEvent(InputActions.Guard, new InputEventMouseButton { ButtonIndex = MouseButton.Right });
            InputMap.ActionAddEvent(InputActions.Skill(3), new InputEventMouseButton { ButtonIndex = MouseButton.Xbutton1 });
        }, "bind J (unbound) to attack_left, RMB also to guard, mouse button 4 to skill 3");

        // Ctrl + a keyboard-bound attack is still an attack.
        s.Press(5, InputActions.ShowCursor)
            .At(6, _ => KeyEvent(Key.J, true), "J down with Ctrl held")
            .At(7, _ => KeyEvent(Key.J, false), "J up")
            .Check(8, "Ctrl + J is an AttackLeft press", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft }])

            // Ctrl + RMB, bound to attack_right and guard: neither.
            .At(9, _ => Mouse(MouseButton.Right, true), "RMB down with Ctrl held")
            .At(10, _ => Mouse(MouseButton.Right, false), "RMB up")
            .Release(12, InputActions.ShowCursor);
        for (var f = 10; f <= 16; f++)
            s.Check(f, "no attack or guard press from Ctrl + RMB", ctx => Pi(ctx).Frame.Presses.Count == 0);

        // Focus loss, then mouse button 4 (skill 3) takes the mouse back: no skill press.
        s.At(18, ctx => ctx.Tree.Root.PropagateNotification((int)Node.NotificationApplicationFocusOut), "the window loses focus")
            .Check(19, "the camera gave the mouse up", ctx => !Cam(ctx).CaptureWanted)
            .At(20, _ => Mouse(MouseButton.Xbutton1, true), "mouse button 4 down")
            .At(21, _ => Mouse(MouseButton.Xbutton1, false), "mouse button 4 up")
            .Check(22, "mouse button 4 took the mouse back", ctx => Cam(ctx).CaptureWanted);
        for (var f = 21; f <= 27; f++)
            s.Check(f, "no skill press from the recapture click", ctx => Pi(ctx).Frame.Presses.Count == 0);

        // Control: the next mouse button 4 click is a skill press.
        s.At(29, _ => Mouse(MouseButton.Xbutton1, true), "mouse button 4 down")
            .At(30, _ => Mouse(MouseButton.Xbutton1, false), "mouse button 4 up")
            .Check(31, "mouse button 4 is skill slot 3", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.Skill, Slot: 3 }])
            .At(32, ctx => InputBindings.Apply(InputBindings.LoadDefaults(out _)), "restore the default bindings")
            .End(32);
    }

    // Device 0 like the real mouse and keyboard: the InputMap's bindings only match device 0.
    private static void Mouse(MouseButton button, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed });

    private static void KeyEvent(Key key, bool pressed) =>
        Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = key, Keycode = key, Pressed = pressed });

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    private static ThirdPersonCamera Cam(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");
}

/// <summary>
/// A click dropped under Ctrl, released while the system menu is open, doesn't
/// leave a stale drop that eats the next real click after the menu closes.
/// Frames are the ones gameplay sees each change on (mouse events are sent a frame earlier).
/// </summary>
public sealed class DroppedClickClearedWhileMenuOpenScenario : Scenario
{
    public override string Name => "dropped_click_cleared_while_menu_open";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Press(5, InputActions.ShowCursor)
        .At(5, _ => Mouse(MouseButton.Left, true), "LMB down (seen on frame 6)")
        .Tap(8, InputActions.SystemMenu)
        .Check(9, "the menu is open and input is off", ctx => SystemMenu.IsOpenIn(ctx.Tree) && !Pi(ctx).ReadsKeys)
        .At(9, _ => Mouse(MouseButton.Left, false), "LMB up (seen on frame 10)")
        .Release(11, InputActions.ShowCursor)
        .Tap(14, InputActions.SystemMenu)
        .Check(15, "the menu is closed and input is back", ctx => !SystemMenu.IsOpenIn(ctx.Tree) && Pi(ctx).ReadsKeys)
        .Check(15, "no press reached gameplay so far", ctx => Pi(ctx).Buffer.Count == 0)
        .At(19, _ => Mouse(MouseButton.Left, true), "LMB down (seen on frame 20)")
        .At(20, _ => Mouse(MouseButton.Left, false), "LMB up")
        .Check(21, "the click after the menu is an AttackLeft press", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft }])

        // Again, but the next click arrives on the very tick the menu closes (queued right after
        // the close), so the drop must already be cleared while the menu was open.
        .Press(23, InputActions.ShowCursor)
        .At(23, _ => Mouse(MouseButton.Left, true), "LMB down (seen on frame 24)")
        .Tap(26, InputActions.SystemMenu)
        .Check(27, "the menu is open again", ctx => SystemMenu.IsOpenIn(ctx.Tree) && !Pi(ctx).ReadsKeys)
        .At(27, _ => Mouse(MouseButton.Left, false), "LMB up (seen on frame 28)")
        .Release(29, InputActions.ShowCursor)
        .At(31, _ =>
        {
            MenuAction(true);
            Mouse(MouseButton.Left, true);
        }, "close the menu and click right after it (both seen on frame 32)")
        .At(32, _ =>
        {
            MenuAction(false);
            Mouse(MouseButton.Left, false);
        }, "release both")
        .Check(33, "the menu closed on that tick", ctx => !SystemMenu.IsOpenIn(ctx.Tree) && Pi(ctx).ReadsKeys)
        .Check(33, "the click on the closing tick is an AttackLeft press", ctx => Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft }])
        .End(33);

    private static void Mouse(MouseButton button, bool pressed) =>
        Input.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed });

    private static void MenuAction(bool pressed) =>
        Input.ParseInputEvent(new InputEventAction { Action = InputActions.SystemMenu, Pressed = pressed, Strength = pressed ? 1f : 0f });

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");
}
