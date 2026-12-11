using System;
using System.Linq;
using Ashgate.Combat.Input;
using Godot;

namespace Ashgate.Controls;

/// <summary>
/// The only place gameplay input touches keys and mice. Each physics tick it
/// samples the InputMap, turns it into an <see cref="InputFrame"/> of commands
/// stamped with the tick, and adds the presses to <see cref="Buffer"/>.
/// Gameplay reads <see cref="Frame"/> and <see cref="Buffer"/>, never raw input,
/// so another source (a network peer, a replay) can feed the same commands.
/// Runs before every gameplay node in the tick (only the scenario runner goes earlier).
/// </summary>
public partial class PlayerInput : Node
{
    /// <summary>How long a press stays usable (design.md, Skills: "~0.3 s").</summary>
    [Export(PropertyHint.Range, "0,1,0.01,suffix:s")]
    public double BufferSeconds { get; set; } = 0.3;

    /// <summary>Move length below which no direction counts as held.</summary>
    [Export(PropertyHint.Range, "0,1,0.01")]
    public float DirectionDeadzone { get; set; } = Directions.DefaultDeadzone;

    /// <summary>Input for the latest tick this node processed.</summary>
    public InputFrame Frame { get; private set; } = InputFrame.Empty(0);

    /// <summary>Recent presses, for buffered actions and sequence matching.</summary>
    public InputBuffer Buffer { get; private set; } = new(0);

    /// <summary>The tick of <see cref="Frame"/>; use it as "now" when reading <see cref="Buffer"/>.</summary>
    public long Tick => Frame.Tick;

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

    private static readonly StringName[] SkillActions =
        Enumerable.Range(1, CommandTranslator.SkillSlots).Select(s => (StringName)InputActions.Skill(s)).ToArray();

    public override void _Ready()
    {
        ProcessPhysicsPriority = int.MinValue + 1;
        var seconds = BufferSeconds;
        if (!(seconds >= 0))
        {
            GD.PushWarning($"[input] {Name}: BufferSeconds {seconds} is invalid; using 0.3");
            seconds = 0.3;
        }
        Buffer = new InputBuffer(InputBuffer.TicksFor(seconds, Math.Max(1, Engine.PhysicsTicksPerSecond)));
        Frame = InputFrame.Empty((long)Engine.GetPhysicsFrames());
    }

    public override void _PhysicsProcess(double delta)
    {
        Frame = CommandTranslator.Translate((long)Engine.GetPhysicsFrames(), Sample(), DirectionDeadzone);
        Buffer.AddRange(Frame.Presses);
    }

    private static RawInput Sample()
    {
        var move = Input.GetVector(MoveLeft, MoveRight, MoveBack, MoveForward);
        var justPressed = HeldButtons.None;
        var held = HeldButtons.None;
        foreach (var (action, button) in Buttons)
        {
            // A press and release inside one tick reads as just pressed but not held; it still counts.
            if (Input.IsActionJustPressed(action)) justPressed |= button;
            if (Input.IsActionPressed(action)) held |= button;
        }
        var skills = 0;
        for (var slot = 1; slot <= SkillActions.Length; slot++)
            if (Input.IsActionJustPressed(SkillActions[slot - 1])) skills |= RawInput.SkillBit(slot);
        return new RawInput(new System.Numerics.Vector2(move.X, move.Y), justPressed, held, skills);
    }
}
