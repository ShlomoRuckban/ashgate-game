using System;
using System.Linq;
using Ashgate.Combat.Input;
using Ashgate.Combat.Timing;
using Godot;

namespace Ashgate.Controls;

/// <summary>
/// The only place gameplay input touches keys and mice. Each physics tick it
/// advances the character's <see cref="Clock"/>, samples the InputMap, turns it
/// into an <see cref="InputFrame"/> of commands stamped with the gameplay tick,
/// and adds the presses to <see cref="Buffer"/>.
/// Gameplay reads <see cref="Frame"/> and <see cref="Buffer"/>, never raw input,
/// so another source (a network peer, a replay) can feed the same commands.
/// Runs before every gameplay node in the tick (only the scenario runner goes earlier).
/// </summary>
public partial class PlayerInput : Node
{
    /// <summary>Node group every PlayerInput joins, so UI (the dev console, the system menu) can switch them off.</summary>
    public const string Group = "player_input";

    public const double DefaultBufferSeconds = 0.3;
    public const double DefaultSequenceGapSeconds = 0.3;

    /// <summary>How long a press stays usable (design.md, Skills: "~0.3 s").</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:s")]
    public double BufferSeconds { get; set; } = DefaultBufferSeconds;

    /// <summary>Longest gap between two steps of a skill sequence.</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:s")]
    public double SequenceGapSeconds { get; set; } = DefaultSequenceGapSeconds;

    /// <summary>Move length below which no direction counts as held.</summary>
    [Export(PropertyHint.Range, "0,1,0.01")]
    public float DirectionDeadzone { get; set; } = Directions.DefaultDeadzone;

    /// <summary>
    /// When false, every tick reads as nothing held or pressed. Input is also
    /// off while a text field (dev console, later chat) has keyboard focus.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Whether the latest tick read the keys (see <see cref="Enabled"/>).</summary>
    public bool Active { get; private set; } = true;

    /// <summary>Input for the latest tick this node processed.</summary>
    public InputFrame Frame { get; private set; } = InputFrame.Empty(0);

    /// <summary>Recent presses, for buffered actions and sequence matching.</summary>
    public InputBuffer Buffer { get; private set; } = new(0);

    /// <summary>The gameplay tick of <see cref="Frame"/>; use it as "now" when reading <see cref="Buffer"/>.</summary>
    public long Tick => Frame.Tick;

    /// <summary>
    /// The character's gameplay tick, advanced here at the start of every physics
    /// tick. Pausing it (hit-stop) stops presses from ageing; presses made while
    /// it is paused are stamped with the paused tick.
    /// </summary>
    public GameplayClock Clock { get; } = new();

    /// <summary>
    /// Yaw of the camera that Move is relative to (radians), set by the camera
    /// whenever it turns. Stamped into every frame and command.
    /// </summary>
    public float CameraYaw { get; set; }

    private static readonly StringName MoveLeft = InputActions.MoveLeft;
    private static readonly StringName MoveRight = InputActions.MoveRight;
    private static readonly StringName MoveBack = InputActions.MoveBack;
    private static readonly StringName MoveForward = InputActions.MoveForward;

    private static readonly (StringName Action, HeldButtons Button)[] Buttons =
    [
        (InputActions.AttackLeft, HeldButtons.AttackLeft),
        (InputActions.AttackRight, HeldButtons.AttackRight),
        (InputActions.Jump, HeldButtons.Jump),
        (InputActions.Dodge, HeldButtons.Dodge),
        (InputActions.Guard, HeldButtons.Guard),
        (InputActions.DownAttack, HeldButtons.DownAttack),
    ];

    private const HeldButtons Clicks = HeldButtons.AttackLeft | HeldButtons.AttackRight;

    // Buttons whose current press is not gameplay input, ignored until released.
    private HeldButtons _dropped;

    private static readonly StringName[] SkillActions =
        Enumerable.Range(1, CommandTranslator.SkillSlots).Select(s => (StringName)InputActions.Skill(s)).ToArray();

    public override void _Ready()
    {
        ProcessPhysicsPriority = int.MinValue + 1;
        AddToGroup(Group);
        // The configured rate, not Engine.PhysicsTicksPerSecond: dev slow motion changes that.
        var tps = GameTime.BaseTicksPerSecond;
        var window = ValidTicks(BufferSeconds, DefaultBufferSeconds, 0, tps, nameof(BufferSeconds));
        // A gap under one tick would make every multi-step sequence impossible.
        var gap = ValidTicks(SequenceGapSeconds, DefaultSequenceGapSeconds, 1, tps, nameof(SequenceGapSeconds));
        Buffer = new InputBuffer(window, gap);
        Frame = InputFrame.Empty(Clock.Tick);
    }

    public override void _PhysicsProcess(double delta)
    {
        Clock.Advance();
        Active = Enabled && !TextFieldFocused();
        var raw = Active
            ? Sample(CameraYaw)
            : new RawInput(System.Numerics.Vector2.Zero, HeldButtons.None, HeldButtons.None, CameraYaw: CameraYaw);
        Frame = CommandTranslator.Translate(Clock.Tick, raw, DirectionDeadzone);
        Buffer.AddRange(Frame.Presses);
    }

    /// <summary>
    /// The click in <paramref name="event"/> took the mouse back (the camera calls this),
    /// so every button it is bound to reads as not pressed until it is released.
    /// </summary>
    public void DropPress(InputEvent @event)
    {
        foreach (var (action, button) in Buttons)
            if (@event.IsAction(action)) _dropped |= button;
    }

    /// <summary>
    /// Sets <see cref="Enabled"/> on every PlayerInput in the tree, and on any added
    /// while disabled (a scene loaded with the console or menu open). The console
    /// and the system menu never stay open together, so one caller owns the gate at a time.
    /// </summary>
    public static void SetEnabledInTree(SceneTree tree, bool enabled)
    {
        foreach (var node in tree.GetNodesInGroup(Group))
            if (node is PlayerInput input) input.Enabled = enabled;
        if (enabled && _disablingNewInputs)
        {
            tree.NodeAdded -= DisableNewPlayerInput;
            _disablingNewInputs = false;
        }
        else if (!enabled && !_disablingNewInputs)
        {
            tree.NodeAdded += DisableNewPlayerInput;
            _disablingNewInputs = true;
        }
    }

    private static bool _disablingNewInputs;

    private static void DisableNewPlayerInput(Node node)
    {
        if (node is PlayerInput input) input.Enabled = false;
    }

    private int ValidTicks(double seconds, double fallback, int minTicks, int ticksPerSecond, string property)
    {
        if (seconds >= 0 && InputBuffer.TicksFor(seconds, ticksPerSecond) is var ticks && ticks >= minTicks) return ticks;
        GD.PushWarning($"[input] {Name}: {property} {seconds} is invalid (minimum {minTicks} ticks); using {fallback}");
        return InputBuffer.TicksFor(fallback, ticksPerSecond);
    }

    private bool TextFieldFocused() => GetViewport()?.GuiGetFocusOwner() is LineEdit or TextEdit;

    private RawInput Sample(float cameraYaw)
    {
        var move = Input.GetVector(MoveLeft, MoveRight, MoveBack, MoveForward);
        // With Ctrl held the cursor is shown, so a click is for the UI, not an attack.
        var cursorShown = Input.IsActionPressed(InputActions.ShowCursor);
        var justPressed = HeldButtons.None;
        var held = HeldButtons.None;
        foreach (var (action, button) in Buttons)
        {
            var pressed = Input.IsActionPressed(action);
            if (Input.IsActionJustPressed(action) && cursorShown && (Clicks & button) != 0) _dropped |= button;
            if ((_dropped & button) != 0)
            {
                if (!pressed) _dropped &= ~button;
                continue;
            }
            // A press and release inside one tick reads as just pressed but not held; it still counts.
            if (Input.IsActionJustPressed(action)) justPressed |= button;
            if (pressed) held |= button;
        }
        var skills = 0;
        for (var slot = 1; slot <= SkillActions.Length; slot++)
            if (Input.IsActionJustPressed(SkillActions[slot - 1])) skills |= RawInput.SkillBit(slot);
        return new RawInput(new System.Numerics.Vector2(move.X, move.Y), justPressed, held, skills, cameraYaw);
    }
}
