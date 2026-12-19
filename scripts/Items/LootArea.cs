using Ashgate.Combat.Loot;
using Godot;

namespace Ashgate.Items;

/// <summary>
/// A walkable floor rectangle outside the rooms (a corridor or a door gap) that drops thrown from the inventory can lie in, so a
/// drop thrown there belongs to it and can't be picked up through a wall (<see cref="GroundAreas"/>). Centred on the node, axis
/// aligned (the node's turn is ignored), <see cref="Size"/> wide on X and Z.
/// </summary>
public partial class LootArea : Node3D
{
    public const string Group = "loot_area";

    [Export] public Vector2 Size { get; set; } = new(3f, 8f);

    public override void _EnterTree() => AddToGroup(Group);

    /// <summary>The rectangle in world X and Z.</summary>
    public GroundBounds Bounds
    {
        get
        {
            var c = GlobalPosition;
            var half = new Vector2(Mathf.Abs(Size.X), Mathf.Abs(Size.Y)) / 2f;
            return new GroundBounds(c.X - half.X, c.Z - half.Y, c.X + half.X, c.Z + half.Y);
        }
    }
}
