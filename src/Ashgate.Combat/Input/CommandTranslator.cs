using System.Numerics;

namespace Ashgate.Combat.Input;

/// <summary>
/// Raw button state for one tick, as sampled by the client. The client knows
/// keys and mice; everything after this point only sees commands.
/// <see cref="CameraYaw"/> is the camera's yaw this tick (radians); Move is relative to it.
/// <see cref="SkillSlotsHeld"/> are the skillbar keys held now (bits from <see cref="SkillBit"/>).
/// </summary>
public readonly record struct RawInput(Vector2 Move, HeldButtons JustPressed, HeldButtons Held, int SkillSlotsJustPressed = 0, float CameraYaw = 0f, int SkillSlotsHeld = 0)
{
    /// <summary>True if skillbar slot <paramref name="slot"/> (1 to 9) was pressed this tick.</summary>
    public bool SkillPressed(int slot) => (SkillSlotsJustPressed & (1 << slot)) != 0;

    /// <summary>Bit mask for <see cref="SkillSlotsJustPressed"/>.</summary>
    public static int SkillBit(int slot) =>
        slot is >= 1 and <= CommandTranslator.SkillSlots
            ? 1 << slot
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "Skill slots are 1 to 9.");
}

/// <summary>Turns one tick of raw input into an <see cref="InputFrame"/>.</summary>
public static class CommandTranslator
{
    public const int SkillSlots = 9;

    /// <summary>
    /// Builds the frame for <paramref name="tick"/>. Presses come out in this
    /// order when several land on the same tick: Jump, Dodge, Guard, DownAttack,
    /// Holster, AttackLeft, AttackRight, skills by slot, then PickUp. Jump goes first so that
    /// Jump and an attack on the same tick read as "Jump, then attack"; Holster goes
    /// before the attacks so it can't end up after a sequence's last click. PickUp is
    /// never buffered and never part of a sequence (<see cref="InputBuffer.IsBuffered"/>).
    /// </summary>
    public static InputFrame Translate(long tick, RawInput raw, float directionDeadzone = Directions.DefaultDeadzone)
    {
        var move = raw.Move.LengthSquared() > 1f ? Vector2.Normalize(raw.Move) : raw.Move;
        var direction = Directions.FromMove(move, directionDeadzone);
        List<InputCommand>? presses = null;

        void Add(HeldButtons button, CommandKind kind)
        {
            if ((raw.JustPressed & button) != 0) (presses ??= []).Add(new InputCommand(tick, kind, direction, 0, raw.CameraYaw));
        }

        Add(HeldButtons.Jump, CommandKind.Jump);
        Add(HeldButtons.Dodge, CommandKind.Dodge);
        Add(HeldButtons.Guard, CommandKind.Guard);
        Add(HeldButtons.DownAttack, CommandKind.DownAttack);
        Add(HeldButtons.Holster, CommandKind.Holster);
        Add(HeldButtons.AttackLeft, CommandKind.AttackLeft);
        Add(HeldButtons.AttackRight, CommandKind.AttackRight);
        for (var slot = 1; slot <= SkillSlots; slot++)
            if (raw.SkillPressed(slot)) (presses ??= []).Add(new InputCommand(tick, CommandKind.Skill, direction, slot, raw.CameraYaw));
        Add(HeldButtons.PickUp, CommandKind.PickUp);

        return new InputFrame(tick, move, direction, raw.Held, presses is null ? [] : presses, raw.CameraYaw, raw.SkillSlotsHeld);
    }
}

public static class Directions
{
    /// <summary>Move length below which no direction is held.</summary>
    public const float DefaultDeadzone = 0.3f;

    /// <summary>
    /// The dominant axis of a camera-relative move vector (X right, Y forward).
    /// On an exact diagonal (W+D on a keyboard) forward/back wins, so "S+LMB"
    /// still reads as S while strafing.
    /// </summary>
    public static Direction FromMove(Vector2 move, float deadzone = DefaultDeadzone)
    {
        if (move.Length() < deadzone) return Direction.None;
        if (MathF.Abs(move.Y) >= MathF.Abs(move.X)) return move.Y > 0 ? Direction.Forward : Direction.Back;
        return move.X > 0 ? Direction.Right : Direction.Left;
    }

    /// <summary>Unit camera-relative vector (X right, Y forward) for a direction; zero for <see cref="Direction.None"/>.</summary>
    public static Vector2 ToVector(Direction direction) => direction switch
    {
        Direction.Forward => new Vector2(0, 1),
        Direction.Back => new Vector2(0, -1),
        Direction.Left => new Vector2(-1, 0),
        Direction.Right => new Vector2(1, 0),
        _ => Vector2.Zero,
    };
}
