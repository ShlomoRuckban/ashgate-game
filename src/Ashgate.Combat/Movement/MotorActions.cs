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

    /// <summary>A holster press made this tick. Asked only when the character is free and didn't attack this tick.</summary>
    bool TryTakeHolster() => false;
}

/// <summary>
/// Takes motor presses from an <see cref="InputBuffer"/>: a Dodge at most
/// <see cref="DodgeTuning.BufferTicks"/> old, a Jump at most
/// <see cref="MovementTuning.JumpBufferTicks"/> old, a Holster only on the tick it was pressed. Set <see cref="Now"/>
/// to the character's current gameplay tick before each <see cref="CharacterMotor.Step"/>.
/// </summary>
public sealed class BufferedMotorActions(InputBuffer buffer, int jumpBufferTicks, int dodgeBufferTicks) : IMotorActions
{
    public long Now { get; set; }

    public bool TryTakeDodge(out InputCommand press) => TryTake(CommandKind.Dodge, dodgeBufferTicks, out press);

    public bool TryTakeJump() => TryTake(CommandKind.Jump, jumpBufferTicks, out _);

    // Not buffered: a press made mid-attack or mid-dodge must not holster once it ends.
    public bool TryTakeHolster() => TryTake(CommandKind.Holster, 0, out _);

    private bool TryTake(CommandKind kind, int window, out InputCommand press)
    {
        var now = Now;
        return buffer.TryConsume(now, c => c.Kind == kind && now - c.Tick <= window, out press);
    }
}
