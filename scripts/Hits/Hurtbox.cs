using Ashgate.Combat.Damage;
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
/// </summary>
public partial class Hurtbox : Area3D
{
    /// <summary>The node that takes the hits. Defaults to the parent.</summary>
    [Export] public NodePath TargetPath { get; set; } = "..";

    public IHittable? Target { get; private set; }

    /// <summary>The target's instance id, which hit claims and events use.</summary>
    public ulong TargetId { get; private set; }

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
