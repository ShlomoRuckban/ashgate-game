using System.Collections.Generic;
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

    /// <summary>The target's instance id, which hit claims and events use.</summary>
    public ulong TargetId { get; private set; }

    /// <summary>The first hurtbox in the tree whose target has this instance id, or null.</summary>
    public static Hurtbox? ForTarget(ulong targetId)
    {
        foreach (var h in InTree)
            if (h.TargetId == targetId && h.Target is not null) return h;
        return null;
    }

    public override void _EnterTree() => InTree.Add(this);

    public override void _ExitTree() => InTree.Remove(this);

    /// <summary>
    /// Pushes every hurtbox's current transform to the physics server, once
    /// per physics tick; hitboxes call it before they query.
    /// </summary>
    public static void SyncTransforms()
    {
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
        TargetId = node.GetInstanceId();
    }
}
