using System.Numerics;

namespace Ashgate.Combat.Movement;

/// <summary>
/// Ground-plane math shared by the client and a future server. World vectors
/// on the ground are (X, Z) packed into a <see cref="Vector2"/>. Yaw is the
/// rotation about the up axis in radians, 0 facing -Z and positive turning
/// left (counter-clockwise seen from above), the same convention as Godot's
/// <c>rotation.y</c>.
/// </summary>
public static class MoveMath
{
    /// <summary>
    /// Turns camera-relative intent (X right, Y forward) into a world ground
    /// direction for a camera at <paramref name="cameraYaw"/>.
    /// </summary>
    public static Vector2 ToWorld(Vector2 move, float cameraYaw)
    {
        var (sin, cos) = MathF.SinCos(cameraYaw);
        var right = new Vector2(cos, -sin);
        var forward = new Vector2(-sin, -cos);
        return right * move.X + forward * move.Y;
    }

    /// <summary>The yaw in (-π, π] that faces world ground direction <paramref name="direction"/> (X, Z).</summary>
    public static float YawOf(Vector2 direction) => WrapAngle(MathF.Atan2(-direction.X, -direction.Y));

    /// <summary>Wraps an angle into (-π, π].</summary>
    public static float WrapAngle(float angle)
    {
        var a = MathF.IEEERemainder(angle, MathF.Tau);
        return a <= -MathF.PI ? a + MathF.Tau : a;
    }

    /// <summary>Turns from <paramref name="from"/> toward <paramref name="to"/> along the shorter arc by at most <paramref name="maxStep"/> radians.</summary>
    public static float TurnToward(float from, float to, float maxStep)
    {
        var diff = WrapAngle(to - from);
        if (MathF.Abs(diff) <= maxStep) return WrapAngle(to);
        return WrapAngle(from + MathF.CopySign(maxStep, diff));
    }

    /// <summary>Moves <paramref name="from"/> toward <paramref name="to"/> by at most <paramref name="maxDelta"/>.</summary>
    public static Vector2 MoveToward(Vector2 from, Vector2 to, float maxDelta)
    {
        var diff = to - from;
        var length = diff.Length();
        return length <= maxDelta || length < 1e-6f ? to : from + diff / length * maxDelta;
    }

    /// <summary>Launch speed that reaches <paramref name="height"/> under constant <paramref name="gravity"/>.</summary>
    public static float JumpSpeed(float gravity, float height) => MathF.Sqrt(2f * gravity * height);
}
