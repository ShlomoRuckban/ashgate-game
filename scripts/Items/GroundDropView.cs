using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// One ground drop's look (Godot primitives, placeholder): a small box in its rarity's colour on the floor and a thin beam of
/// light above it, its colour and height from the rarity (<see cref="DropLook"/>). Built and freed by <see cref="GroundDrops"/>;
/// it changes nothing.
/// </summary>
public partial class GroundDropView : Node3D
{
    public long DropId { get; private set; }

    public Rarity Rarity { get; private set; }

    /// <summary>The beam's height and colour as built.</summary>
    public float BeamHeight { get; private set; }

    public Color BeamColor { get; private set; }

    public MeshInstance3D? Item { get; private set; }

    public MeshInstance3D? Beam { get; private set; }

    /// <summary>Fills the view for <paramref name="drop"/>; meshes and materials are shared per rarity by the caller.</summary>
    public void Build(GroundDrop drop, DropLook look, Mesh itemMesh, Material itemMaterial, Mesh beamMesh, Material beamMaterial)
    {
        DropId = drop.Id;
        Rarity = drop.Item.Rarity;
        Name = $"Drop{drop.Id}";
        BeamHeight = look.BeamHeight(Rarity);
        var c = look.BeamColor(Rarity);
        BeamColor = new Color(c.R, c.G, c.B);
        var size = look.DropRadius;
        Item = new MeshInstance3D
        {
            Name = "Item",
            Mesh = itemMesh,
            MaterialOverride = itemMaterial,
            Position = new Vector3(0, size * 0.6f, 0),
            Rotation = new Vector3(0, Mathf.Pi / 4f, 0),
        };
        AddChild(Item);
        Beam = new MeshInstance3D
        {
            Name = "Beam",
            Mesh = beamMesh,
            MaterialOverride = beamMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0, BeamHeight / 2f, 0),
        };
        AddChild(Beam);
    }
}
