using System.Collections.Generic;
using Ashgate.World;
using Godot;

namespace Ashgate.Hits;

/// <summary>Physics layers of the hit pipeline (see <c>project.godot</c>, <c>layer_names</c>).</summary>
public static class HitLayers
{
    /// <summary>Layer 4, "hurtboxes". Hitboxes query only this layer.</summary>
    public const uint Hurtboxes = 1u << 3;
}

/// <summary>
/// The volume of an <see cref="IHittable"/> that hitboxes can touch: an
/// <c>Area3D</c> with a shape child, on the <see cref="HitLayers.Hurtboxes"/>
/// layer. It works under any node (a static dummy or a moving body).
/// Godot pushes a child area's new transform to the physics server only after
/// the physics callbacks, so a hurtbox under a body that moved this tick would
/// be queried where it was last tick; <see cref="SyncTransforms"/> fixes that.
/// </summary>
public partial class Hurtbox : Area3D
{
    /// <summary>The node that takes the hits. Defaults to the parent.</summary>
    [Export] public NodePath TargetPath { get; set; } = "..";

    private static readonly List<Hurtbox> InTree = [];
    private static ulong _syncedTick = ulong.MaxValue;

    public IHittable? Target { get; private set; }

    private Node? _targetNode;

    /// <summary>The target's entity id (<see cref="Entities"/>), which hit claims and events use; 0 without a target.</summary>
    public ulong TargetId => _targetNode is null ? 0 : Entities.Of(_targetNode);

    /// <summary>The first hurtbox in the tree whose target has this entity id, or null.</summary>
    public static Hurtbox? ForTarget(ulong targetId)
    {
        foreach (var h in InTree)
            if (h.TargetId == targetId && h.Target is not null) return h;
        return null;
    }

    /// <summary>Every hurtbox in the tree (telegraph zones test each one against their shape).</summary>
    public static IReadOnlyList<Hurtbox> All => InTree;

    /// <summary>The centre of its first enabled shape, else its own position.</summary>
    public Vector3 Centre
    {
        get
        {
            foreach (var child in GetChildren())
                if (child is CollisionShape3D { Disabled: false } node) return node.GlobalPosition;
            return GlobalPosition;
        }
    }

    /// <summary>
    /// Where its first enabled shape stands on the ground: the shape's centre (X, Z), its bottom height
    /// and its radius (a box counts as a disc of half its larger side). For upright capsules,
    /// cylinders, spheres and boxes; false when it has no such shape.
    /// </summary>
    public bool TryFootprint(out System.Numerics.Vector2 feet, out float feetY, out float radius)
    {
        foreach (var child in GetChildren())
        {
            if (child is not CollisionShape3D { Disabled: false, Shape: { } shape } node) continue;
            float halfHeight;
            switch (shape)
            {
                case CapsuleShape3D c: radius = c.Radius; halfHeight = c.Height / 2f; break;
                case CylinderShape3D c: radius = c.Radius; halfHeight = c.Height / 2f; break;
                case SphereShape3D c: radius = c.Radius; halfHeight = c.Radius; break;
                case BoxShape3D c: radius = Mathf.Max(c.Size.X, c.Size.Z) / 2f; halfHeight = c.Size.Y / 2f; break;
                default: continue;
            }
            var centre = node.GlobalPosition;
            feet = new System.Numerics.Vector2(centre.X, centre.Z);
            feetY = centre.Y - halfHeight;
            return true;
        }
        feet = default;
        feetY = 0f;
        radius = 0f;
        return false;
    }

    public override void _EnterTree() => InTree.Add(this);

    public override void _ExitTree() => InTree.Remove(this);

    /// <summary>
    /// Pushes every hurtbox's current transform to the physics server, once
    /// per physics tick; hitboxes call it before they query.
    /// </summary>
    public static void SyncTransforms()
    {
        // The engine's physics step, not the world clock: this syncs physics server state once per step.
        var tick = Engine.GetPhysicsFrames();
        if (tick == _syncedTick) return;
        _syncedTick = tick;
        foreach (var h in InTree) PhysicsServer3D.AreaSetTransform(h.GetRid(), h.GlobalTransform);
    }

    public override void _Ready()
    {
        CollisionLayer = HitLayers.Hurtboxes;
        CollisionMask = 0;
        Monitoring = false;
        Monitorable = true;

        var node = GetNodeOrNull(TargetPath);
        if (node is not IHittable target)
        {
            GD.PushError($"[hits] {GetPath()}: '{TargetPath}' is not an IHittable; nothing can hit it");
            return;
        }
        Target = target;
        _targetNode = node;
    }
}
