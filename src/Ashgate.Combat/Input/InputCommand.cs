using System.Numerics;

namespace Ashgate.Combat.Input;

/// <summary>What a pressed button asks the character to do.</summary>
public enum CommandKind
{
    Jump,
    Dodge,
    Guard,
    DownAttack,
    AttackLeft,
    AttackRight,
    Skill,
    Holster,

    /// <summary>R: take the nearest ground drop in range. Decided on its own tick: never buffered and never part of a sequence.</summary>
    PickUp,
}

/// <summary>Camera-relative direction held when a command was pressed.</summary>
public enum Direction
{
    None,
    Forward,
    Back,
    Left,
    Right,
}

/// <summary>
/// One button press turned into a command. <see cref="Tick"/> is the physics
/// tick it was pressed on; <see cref="Direction"/> is the move direction held
/// at that moment (a Dodge with <see cref="Direction.None"/> is a backstep).
/// <see cref="Slot"/> is the skillbar slot (1 to 9) for <see cref="CommandKind.Skill"/>, else 0.
/// <see cref="CameraYaw"/> is the camera yaw at that moment (radians, see
/// <c>Movement.MoveMath</c>), so the direction can be turned into a world direction.
/// </summary>
public readonly record struct InputCommand(long Tick, CommandKind Kind, Direction Direction, int Slot = 0, float CameraYaw = 0f);

/// <summary>Buttons whose held state gameplay reads (hold to chain, hold to guard).</summary>
[Flags]
public enum HeldButtons
{
    None = 0,
    AttackLeft = 1 << 0,
    AttackRight = 1 << 1,
    Jump = 1 << 2,
    Dodge = 1 << 3,
    Guard = 1 << 4,
    DownAttack = 1 << 5,
    Holster = 1 << 6,
    PickUp = 1 << 7,
}

/// <summary>
/// Everything gameplay reads about input for one physics tick. <see cref="Move"/>
/// is camera-relative intent: X right, Y forward, length at most 1, relative to
/// <see cref="CameraYaw"/> (radians, see <c>Movement.MoveMath</c>).
/// <see cref="Presses"/> are the commands pressed this tick, in a fixed order
/// (see <see cref="CommandTranslator"/>). <see cref="HeldSkillSlots"/> are the skillbar keys held (<see cref="RawInput.SkillBit"/> bits).
/// </summary>
public sealed record InputFrame(long Tick, Vector2 Move, Direction Direction, HeldButtons Held, IReadOnlyList<InputCommand> Presses, float CameraYaw = 0f,
    int HeldSkillSlots = 0)
{
    public static InputFrame Empty(long tick) => new(tick, Vector2.Zero, Direction.None, HeldButtons.None, []);

    public bool IsHeld(HeldButtons button) => (Held & button) == button;
}
