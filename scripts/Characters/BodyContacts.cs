using System.Collections.Generic;
using Ashgate.World;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// What a <see cref="CharacterBody3D"/> stands on. <c>IsOnFloor()</c> doesn't
/// say which collider is the floor, and on ticks where floor snapping keeps it
/// down there are no slide collisions to ask, so this probes straight down.
/// </summary>
public static class BodyContacts
{
    private const float ProbeDepth = 0.1f;
    private const int ProbeContacts = 4;

    /// <summary>
    /// Whether the body is on the floor only through colliders in
    /// <paramref name="layers"/>. <paramref name="away"/> is the horizontal
    /// direction off them: the contact normals' horizontal part, or the body's
    /// back (+Z) when it sits dead centre.
    /// </summary>
    public static bool RestsOn(CharacterBody3D body, uint layers, out Vector3 away)
    {
        away = Vector3.Zero;
        if (!body.IsOnFloor()) return false;
        Probe(body, layers, out var onLayer, out var onOther, out away);
        if (!onLayer || onOther) return false;
        if (away.LengthSquared() < 1e-6f) away = body.GlobalBasis.Z with { Y = 0 };
        away = away.LengthSquared() < 1e-6f ? Vector3.Back : away.Normalized();
        return true;
    }

    /// <summary><c>IsOnFloor()</c>, except that resting only on colliders in <paramref name="notFloor"/> doesn't count.</summary>
    public static bool StandsOnFloor(CharacterBody3D body, uint notFloor) =>
        body.IsOnFloor() && !RestsOn(body, notFloor, out _);

    /// <summary>
    /// Call after <c>MoveAndSlide</c>: a body resting only on colliders in
    /// <paramref name="notFloor"/> gets at least <paramref name="speed"/>
    /// horizontally away from them, so it slides off instead of standing there.
    /// </summary>
    public static void SlideOff(CharacterBody3D body, uint notFloor, float speed)
    {
        if (!RestsOn(body, notFloor, out var away)) return;
        var v = body.Velocity;
        var along = v.X * away.X + v.Z * away.Z;
        if (along >= speed) return;
        var push = away * (speed - along);
        body.Velocity = new Vector3(v.X + push.X, v.Y, v.Z + push.Z);
    }

    /// <summary>
    /// Call after <c>MoveAndSlide</c>: whether the last move ran head on into one of <paramref name="colliders"/> (entity ids, <see cref="Entities"/>)
    /// in <paramref name="layers"/>: its contact normal against <paramref name="forward"/> (a ground direction) with a cosine of
    /// at least <paramref name="minCos"/>.
    /// </summary>
    public static bool RanInto(CharacterBody3D body, uint layers, Vector3 forward, float minCos, IReadOnlySet<ulong> colliders)
    {
        forward = forward with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f) return false;
        forward = forward.Normalized();
        for (var i = 0; i < body.GetSlideCollisionCount(); i++)
        {
            // Freed here, not by the GC (see Probe).
            using var hit = body.GetSlideCollision(i);
            if (hit.GetCollider() is not CollisionObject3D other || (other.CollisionLayer & layers) == 0 || !colliders.Contains(Entities.Peek(other))) continue;
            // The unit normal's ground part, not normalized: a near-vertical contact (a body brushed from below) stays short of minCos.
            var normal = hit.GetNormal().Normalized() with { Y = 0 };
            if (normal.Dot(forward) <= -minCos) return true;
        }
        return false;
    }

    public static Vector3 Flat(Vector3 v) => new(v.X, 0f, v.Z);

    /// <summary>The ground radius of a body's widest direct collision shape (capsule, cylinder, sphere or box), 0 with none.</summary>
    public static float FlatRadius(CollisionObject3D body)
    {
        var radius = 0f;
        foreach (var child in body.GetChildren())
        {
            if (child is not CollisionShape3D { Disabled: false } shape) continue;
            radius = Mathf.Max(radius, shape.Shape switch
            {
                CapsuleShape3D capsule => capsule.Radius,
                CylinderShape3D cylinder => cylinder.Radius,
                SphereShape3D sphere => sphere.Radius,
                BoxShape3D box => Mathf.Max(box.Size.X, box.Size.Z) / 2f,
                _ => 0f,
            });
        }
        return radius;
    }

    private static void Probe(CharacterBody3D body, uint layers, out bool onLayer, out bool onOther, out Vector3 away)
    {
        onLayer = false;
        onOther = false;
        away = Vector3.Zero;
        // Freed here, not by the GC: thousands of these waiting for finalizers at exit crash the .NET runtime on shutdown.
        using var hit = new KinematicCollision3D();
        if (!body.TestMove(body.GlobalTransform, -body.UpDirection * ProbeDepth, hit, body.SafeMargin, true, ProbeContacts)) return;
        var minDot = Mathf.Cos(body.FloorMaxAngle);
        for (var i = 0; i < hit.GetCollisionCount(); i++)
        {
            var normal = hit.GetNormal(i);
            if (normal.Dot(body.UpDirection) < minDot) continue;
            if (hit.GetCollider(i) is CollisionObject3D other && (other.CollisionLayer & layers) != 0)
            {
                onLayer = true;
                away += normal with { Y = 0 };
            }
            else
            {
                onOther = true;
            }
        }
    }
}
