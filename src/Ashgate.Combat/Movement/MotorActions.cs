using Ashgate.Combat.Input;

namespace Ashgate.Combat.Movement;

/// <summary>
/// Where <see cref="CharacterMotor"/> gets its action presses from. The motor
/// asks only when the character is free to act, dodge first: a defensive
/// press beats a jump pressed around the same time. A method that returns
/// true has used the press up.
/// </summary>
public interface IMotorActions
{
    bool TryTakeDodge(out InputCommand press);

    bool TryTakeJump();

    /// <summary>A waiting holster press. Asked only when the character is on the ground, free, and didn't attack this tick.</summary>
    bool TryTakeHolster() => false;

    /// <summary>Uses up every waiting holster press; called when an attack or dodge starts, so none fires after it.</summary>
    void DropHolster() { }

    /// <summary>Uses up every waiting dodge, jump and holster press; called while the character is floored, so none fires after the get-up.</summary>
    void DropAll() => DropHolster();
}

/// <summary>
/// Takes motor presses from an <see cref="InputBuffer"/>: a Dodge at most
/// <see cref="DodgeTuning.BufferTicks"/> old, a Jump at most
/// <see cref="MovementTuning.JumpBufferTicks"/> old, a Holster as old as a Jump may be. Set <see cref="Now"/>
/// to the character's current gameplay tick before each <see cref="CharacterMotor.Step"/>.
/// </summary>
public sealed class BufferedMotorActions(InputBuffer buffer, int jumpBufferTicks, int dodgeBufferTicks) : IMotorActions
{
    public long Now { get; set; }

    public bool TryTakeDodge(out InputCommand press) => TryTake(CommandKind.Dodge, dodgeBufferTicks, out press);

    public bool TryTakeJump() => TryTake(CommandKind.Jump, jumpBufferTicks, out _);

    public bool TryTakeHolster() => TryTake(CommandKind.Holster, jumpBufferTicks, out _);

    public void DropHolster() => buffer.ConsumeAll(c => c.Kind == CommandKind.Holster);

    public void DropAll() => buffer.ConsumeAll(c => c.Kind is CommandKind.Dodge or CommandKind.Jump or CommandKind.Holster);

    private bool TryTake(CommandKind kind, int window, out InputCommand press) =>
        buffer.TryConsume(Now, (Kind: kind, Now, Window: window), static (c, s) => c.Kind == s.Kind && s.Now - c.Tick <= s.Window, out press);
}
