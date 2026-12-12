#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Dev;

/// <summary>
/// Draws every 3D collision shape as a wireframe on top of the scene while
/// <see cref="Enabled"/> is true, including shapes added later (new scenes,
/// spawned or duplicated objects). Area shapes (hit and trigger volumes) are
/// orange, bodies cyan; a disabled shape (an inactive hitbox) is drawn in a dim
/// shade of its colour. An area's <c>Monitoring</c> flag doesn't count: hitboxes
/// use shape queries and keep it off while live. Outlines follow resized or
/// replaced shapes. Its own nodes rather than Godot's "Visible Collision Shapes"
/// debug setting, so it switches at runtime and scenarios can count what it draws.
/// </summary>
public partial class HitboxOverlay : Node
{
    public const string OverlayName = "DevHitbox";

    public static readonly Color AreaColor = new(1f, 0.55f, 0.1f);
    public static readonly Color BodyColor = new(0.2f, 0.85f, 1f);
    public static readonly Color DisabledAreaColor = new(0.4f, 0.25f, 0.12f);
    public static readonly Color DisabledBodyColor = new(0.12f, 0.32f, 0.38f);

    private sealed class Entry(MeshInstance3D overlay)
    {
        public MeshInstance3D Overlay { get; } = overlay;
        public Shape3D? DrawnShape { get; set; }
        public bool DrawnStale { get; set; } = true;
        public Color? DrawnColor { get; set; }
        // Set by any physics tick that saw the shape enabled or a Hitbox reported it live, so a hitbox live for fewer ticks than a draw still shows.
        public bool EnabledSinceDraw { get; set; }
    }

    private readonly Dictionary<CollisionShape3D, Entry> _entries = [];
    private readonly Dictionary<Shape3D, Mesh> _meshes = [];
    private readonly Dictionary<Shape3D, Action> _changeHandlers = [];
    private readonly Dictionary<Color, StandardMaterial3D> _materials = [];
    private bool _enabled;
    // Set when a shape stopped being drawn, so cached outlines and Changed handlers are dropped only then, not every frame.
    private bool _unusedMeshes;

    /// <summary>Number of shapes in the scene tree currently drawn.</summary>
    public int Count
    {
        get
        {
            Prune();
            return _entries.Keys.Count(s => s.IsInsideTree());
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            _enabled = value;
            if (value)
            {
                var shapes = new List<CollisionShape3D>();
                Collect(GetTree().Root, shapes);
                foreach (var shape in shapes) AddOverlay(shape);
            }
            else
            {
                foreach (var entry in _entries.Values) Discard(entry.Overlay);
                _entries.Clear();
                ForgetMeshes(_ => true);
            }
        }
    }

    public override void _EnterTree()
    {
        // After every gameplay node, so a sample sees the state each tick ends with.
        ProcessPhysicsPriority = int.MaxValue;
        // Also while off: a copy duplicated while on can enter the tree after the overlay was turned off.
        GetTree().NodeAdded += OnNodeAdded;
        // A Hitbox turns its shape off within its last live tick, before the sample above can see it.
        Hitbox.LiveTick += OnHitboxLiveTick;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_enabled) SampleShapes();
    }

    public override void _Process(double delta)
    {
        if (_enabled) Refresh();
    }

    public override void _ExitTree()
    {
        Enabled = false;
        GetTree().NodeAdded -= OnNodeAdded;
        Hitbox.LiveTick -= OnHitboxLiveTick;
    }

    /// <summary>Notes which shapes are enabled now; the next <see cref="Refresh"/> draws those as active.</summary>
    public void SampleShapes()
    {
        foreach (var (shape, entry) in _entries)
            if (IsInstanceValid(shape) && !shape.Disabled) entry.EnabledSinceDraw = true;
    }

    private void OnHitboxLiveTick(CollisionShape3D shape)
    {
        if (_enabled && _entries.TryGetValue(shape, out var entry)) entry.EnabledSinceDraw = true;
    }

    /// <summary>Brings every overlay in line with its shape: enabled or disabled, current resource and size.</summary>
    public void Refresh()
    {
        Prune();
        foreach (var (shape, entry) in _entries) Sync(shape, entry);
        if (!_unusedMeshes) return;
        _unusedMeshes = false;
        var used = _entries.Values.Select(e => e.DrawnShape).OfType<Shape3D>().ToHashSet();
        ForgetMeshes(s => !used.Contains(s));
    }

    private void Sync(CollisionShape3D shape, Entry entry)
    {
        if (entry.DrawnStale || entry.DrawnShape != shape.Shape)
        {
            entry.Overlay.Mesh = shape.Shape is null ? null : Wireframe(shape.Shape);
            _unusedMeshes |= entry.DrawnShape != shape.Shape;
            entry.DrawnShape = shape.Shape;
            entry.DrawnStale = false;
        }
        var color = ColorFor(shape, active: !shape.Disabled || entry.EnabledSinceDraw);
        entry.EnabledSinceDraw = false;
        if (entry.DrawnColor == color) return;
        entry.Overlay.MaterialOverride = MaterialOf(color);
        entry.DrawnColor = color;
    }

    private void OnNodeAdded(Node node)
    {
        // The parent may still be adding children, so both act on the next idle step.
        if (node is CollisionShape3D shape)
        {
            if (_enabled) Callable.From(() => AddOverlay(shape)).CallDeferred();
        }
        else if (node is MeshInstance3D overlay && node.Name == OverlayName && node.GetParent() is CollisionShape3D)
        {
            Callable.From(() =>
            {
                if (!_enabled) Discard(overlay);
            }).CallDeferred();
        }
    }

    private static void Collect(Node node, List<CollisionShape3D> shapes)
    {
        if (node is CollisionShape3D shape) shapes.Add(shape);
        foreach (var child in node.GetChildren()) Collect(child, shapes);
    }

    private void AddOverlay(CollisionShape3D shape)
    {
        if (!_enabled || !IsInstanceValid(shape) || !shape.IsInsideTree() || _entries.ContainsKey(shape)) return;
        // A node copied with Duplicate() brings a copy of the original's overlay; take it over so it is tracked.
        if (shape.GetNodeOrNull<MeshInstance3D>(OverlayName) is not { } overlay)
        {
            overlay = new MeshInstance3D
            {
                Name = OverlayName,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            shape.AddChild(overlay);
        }
        var entry = new Entry(overlay);
        _entries[shape] = entry;
        Sync(shape, entry);
    }

    private void Prune()
    {
        List<CollisionShape3D>? gone = null;
        foreach (var (shape, entry) in _entries)
        {
            if (!IsInstanceValid(shape) || !IsInstanceValid(entry.Overlay) || entry.Overlay.GetParent() != shape)
                (gone ??= []).Add(shape);
        }
        if (gone is null) return;
        _unusedMeshes = true;
        foreach (var shape in gone)
        {
            if (IsInstanceValid(shape)) Discard(_entries[shape].Overlay);
            _entries.Remove(shape);
        }
    }

    /// <summary>Detached at once, so turning the overlay back on in the same frame can't take over a node about to be freed.</summary>
    private static void Discard(MeshInstance3D overlay)
    {
        if (!IsInstanceValid(overlay)) return;
        overlay.GetParent()?.RemoveChild(overlay);
        overlay.QueueFree();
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
        if (!_changeHandlers.ContainsKey(shape))
        {
            // A resized shape keeps its resource but emits Changed: drop its cached outline.
            Action handler = () => OnShapeChanged(shape);
            shape.Changed += handler;
            _changeHandlers[shape] = handler;
        }
        return _meshes[shape] = lines;
    }

    private void OnShapeChanged(Shape3D shape)
    {
        _meshes.Remove(shape);
        foreach (var entry in _entries.Values)
            if (entry.DrawnShape == shape) entry.DrawnStale = true;
    }

    private void ForgetMeshes(Func<Shape3D, bool> which)
    {
        foreach (var shape in _changeHandlers.Keys.Where(which).ToList())
        {
            if (IsInstanceValid(shape)) shape.Changed -= _changeHandlers[shape];
            _changeHandlers.Remove(shape);
            _meshes.Remove(shape);
        }
    }

    private static Color ColorFor(CollisionShape3D shape, bool active)
    {
        var area = shape.GetParent() is Area3D;
        return active
            ? area ? AreaColor : BodyColor
            : area ? DisabledAreaColor : DisabledBodyColor;
    }

    private StandardMaterial3D MaterialOf(Color color)
    {
        if (!_materials.TryGetValue(color, out var material))
        {
            material = new StandardMaterial3D
            {
                AlbedoColor = color,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                NoDepthTest = true,
            };
            _materials[color] = material;
        }
        return material;
    }
}
#endif
