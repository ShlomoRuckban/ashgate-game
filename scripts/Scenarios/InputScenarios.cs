using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Input;
using Ashgate.Controls;
using Ashgate.Testing;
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
        .Check(0, "Space, Shift, Q, F, R", _ =>
            IsKey(InputActions.Jump, Key.Space) && IsKey(InputActions.Dodge, Key.Shift) && IsKey(InputActions.Guard, Key.Q)
            && IsKey(InputActions.DownAttack, Key.F) && IsKey(InputActions.PickUp, Key.R))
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
            return defaultProblems.Count == 0 && problems.Count == 3
                && merged[InputActions.Jump] is [InputEventKey { PhysicalKeycode: Key.J }, InputEventMouseButton { ButtonIndex: MouseButton.Middle }]
                && merged[InputActions.Dodge] is [InputEventKey { PhysicalKeycode: Key.Shift }]
                && merged[InputActions.Guard] is [InputEventKey { PhysicalKeycode: Key.Q }]
                && merged[InputActions.Help].Length == 0
                && !merged.ContainsKey("no_such_action");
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
        .At(0, _ => _base = (long)Engine.GetPhysicsFrames(), "record the tick of frame 0")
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

        // S + LMB: an attack command carrying the Back direction.
        .Press(2, InputActions.MoveBack)
        .Check(3, "holding S moves back", ctx => Pi(ctx).Frame is { Direction: Direction.Back, Presses.Count: 0 } f && f.Move.Y < -0.99f)
        .Tap(4, InputActions.AttackLeft)
        .Check(5, "S+LMB is an AttackLeft with Back at tick 4", ctx =>
            Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft, Direction: Direction.Back } c] && c.Tick == TickOf(4))
        .Check(5, "LMB is held for chaining", ctx => Pi(ctx).Frame.IsHeld(HeldButtons.AttackLeft))
        .Release(6, InputActions.MoveBack)

        // Then L and R within the window: the buffer chain completes "S+L L R".
        .Tap(8, InputActions.AttackLeft)
        .Check(9, "plain LMB has no direction", ctx =>
            Pi(ctx).Frame.Presses is [{ Kind: CommandKind.AttackLeft, Direction: Direction.None }])
        .Tap(12, InputActions.AttackRight)
        .Check(13, "the buffer fires S+L L R", ctx =>
        {
            var pi = Pi(ctx);
            var matcher = new SequenceMatcher<string>(
            [
                KeyValuePair.Create("pair", InputSequence.Parse("L R")),
                KeyValuePair.Create("triple", InputSequence.Parse("S+L L R")),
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
