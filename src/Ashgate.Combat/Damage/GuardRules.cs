using System.Numerics;

namespace Ashgate.Combat.Damage;

/// <summary>
/// A raised guard, as part of a target's state (<see cref="TargetSnapshot.Guard"/>).
/// <paramref name="FreshPressTick"/> is the world tick of the latest fresh guard
/// press (the same clock as <see cref="HitClaim.Tick"/>), or -1 when there was none.
/// A hit whose first touch lands 0 to <paramref name="PerfectGuardTicks"/> - 1
/// ticks after it is a perfect guard. <paramref name="ArcDegrees"/> is the full
/// width of the frontal arc that blocks, centred on the target's facing.
/// <paramref name="HoldsGuardBreak"/>: a skill's guard window, which blocks guard-breaking (orange) attacks too; the Guard (Q) doesn't.
/// </summary>
public readonly record struct GuardSnapshot(long FreshPressTick, int PerfectGuardTicks, float ArcDegrees, bool HoldsGuardBreak = false);

/// <summary>
/// Where a body stands on the ground (X, Z) and which way it faces (yaw in
/// radians, 0 facing -Z, the convention of <c>Movement.MoveMath</c>). The
/// resolver looks these up from its own simulation, never from a claim.
/// </summary>
public readonly record struct BodyPose(Vector2 Position, float Yaw)
{
    /// <summary>The ground direction the body faces, unit length.</summary>
    public Vector2 Forward => new(-MathF.Sin(Yaw), -MathF.Cos(Yaw));
}

/// <summary>The guard rules the <see cref="HitResolver"/> applies (M3.5b).</summary>
public static class GuardRules
{
    /// <summary>
    /// Whether an attacker standing at <paramref name="attacker"/> is inside the
    /// frontal arc of a target at <paramref name="target"/> (edges included). An
    /// attacker on the target's own spot counts as in front.
    /// </summary>
    public static bool InFront(BodyPose target, Vector2 attacker, float arcDegrees)
    {
        var toAttacker = attacker - target.Position;
        if (toAttacker.LengthSquared() < 1e-8f) return true;
        var cos = Vector2.Dot(Vector2.Normalize(toAttacker), target.Forward);
        var half = Math.Clamp(arcDegrees, 0f, 360f) * MathF.PI / 360f;
        // A small tolerance so an attacker exactly on the edge counts as inside despite float error.
        return cos >= MathF.Cos(half) - 1e-5f;
    }

    /// <summary>
    /// A first touch on world tick <paramref name="firstTouchTick"/> is a perfect
    /// guard when it lands 0 to <see cref="GuardSnapshot.PerfectGuardTicks"/> - 1
    /// ticks after the fresh press.
    /// </summary>
    public static bool IsPerfect(GuardSnapshot guard, long firstTouchTick)
    {
        if (guard.FreshPressTick < 0) return false;
        var since = firstTouchTick - guard.FreshPressTick;
        return since >= 0 && since < guard.PerfectGuardTicks;
    }

    /// <summary>
    /// The ground direction from <paramref name="attacker"/> to <paramref name="target"/>,
    /// unit length; the attacker's forward when they stand on the same spot.
    /// </summary>
    public static Vector2 Away(BodyPose attacker, Vector2 target)
    {
        var d = target - attacker.Position;
        return d.LengthSquared() < 1e-8f ? attacker.Forward : Vector2.Normalize(d);
    }
}
