#if DEBUG
using System.Collections.Generic;
using Godot;

namespace Ashgate.Dev;

/// <summary>
/// Draws every 3D collision shape as a wireframe on top of the scene while
/// <see cref="Enabled"/> is true, including shapes added later (new scenes,
/// spawned objects). Area shapes (hit and trigger volumes) are orange, bodies
/// cyan. Its own nodes rather than Godot's "Visible Collision Shapes" debug
/// setting, so it switches at runtime and scenarios can count what it draws.
/// </summary>
public partial class HitboxOverlay : Node
{
    public const string OverlayName = "DevHitbox";

    private static readonly Color AreaColor = new(1f, 0.55f, 0.1f);
    private static readonly Color BodyColor = new(0.2f, 0.85f, 1f);

    private readonly List<MeshInstance3D> _overlays = [];
    private readonly Dictionary<Shape3D, Mesh> _meshes = [];
    private StandardMaterial3D? _areaMaterial;
    private StandardMaterial3D? _bodyMaterial;
    private bool _enabled;

    /// <summary>Number of shapes currently drawn.</summary>
    public int Count
    {
        get
        {
            _overlays.RemoveAll(o => !IsInstanceValid(o));
            return _overlays.Count;
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            _enabled = value;
            var tree = GetTree();
            if (value)
            {
                tree.NodeAdded += OnNodeAdded;
                var shapes = new List<CollisionShape3D>();
                Collect(tree.Root, shapes);
                foreach (var shape in shapes) AddOverlay(shape);
            }
            else
            {
                tree.NodeAdded -= OnNodeAdded;
                foreach (var overlay in _overlays)
                    if (IsInstanceValid(overlay)) overlay.QueueFree();
                _overlays.Clear();
                _meshes.Clear();
            }
        }
    }

    public override void _ExitTree()
    {
        Enabled = false;
    }

    private void OnNodeAdded(Node node)
    {
        // The parent may still be adding children; attach on the next idle step.
        if (node is CollisionShape3D shape) Callable.From(() => AddOverlay(shape)).CallDeferred();
    }

    private static void Collect(Node node, List<CollisionShape3D> shapes)
    {
        if (node is CollisionShape3D shape) shapes.Add(shape);
        foreach (var child in node.GetChildren()) Collect(child, shapes);
    }

    private void AddOverlay(CollisionShape3D shape)
    {
        if (!_enabled || !IsInstanceValid(shape) || !shape.IsInsideTree() || shape.Shape is null) return;
        if (shape.HasNode(OverlayName)) return;
        var overlay = new MeshInstance3D
        {
            Name = OverlayName,
            Mesh = Wireframe(shape.Shape),
            MaterialOverride = shape.GetParent() is Area3D ? AreaMaterial() : BodyMaterial(),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        shape.AddChild(overlay);
        _overlays.Add(overlay);
    }

    /// <summary>The line surfaces of the shape's debug mesh; its filled faces would hide the scene.</summary>
    private Mesh Wireframe(Shape3D shape)
    {
        if (_meshes.TryGetValue(shape, out var cached)) return cached;
        var debug = shape.GetDebugMesh();
        var lines = new ArrayMesh();
        for (var i = 0; i < debug.GetSurfaceCount(); i++)
            if (debug.SurfaceGetPrimitiveType(i) == Mesh.PrimitiveType.Lines)
                lines.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines, debug.SurfaceGetArrays(i));
        return _meshes[shape] = lines;
    }

    private StandardMaterial3D AreaMaterial() => _areaMaterial ??= Material(AreaColor);

    private StandardMaterial3D BodyMaterial() => _bodyMaterial ??= Material(BodyColor);

    private static StandardMaterial3D Material(Color color) => new()
    {
        AlbedoColor = color,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        NoDepthTest = true,
    };
}
#endif
