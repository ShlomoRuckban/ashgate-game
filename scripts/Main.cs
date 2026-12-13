using Godot;

namespace Ashgate;

public partial class Main : Node3D
{
    /// <summary>Project setting with the smallest window size the HUD is laid out for.</summary>
    public const string MinWindowSizeSetting = "ashgate/window/min_size";

    /// <summary>Used when <see cref="MinWindowSizeSetting"/> is missing or not a size.</summary>
    public static readonly Vector2I DefaultMinWindowSize = new(1152, 648);

    public override void _Ready()
    {
        // Narrower windows put the skillbar over the HP/MP block.
        GetTree().Root.MinSize = MinWindowSize();
        GD.Print("Ashgate boot OK");
    }

    public static Vector2I MinWindowSize()
    {
        var value = ProjectSettings.GetSetting(MinWindowSizeSetting, DefaultMinWindowSize);
        return value.VariantType == Variant.Type.Vector2I && value.AsVector2I() is { X: > 0, Y: > 0 } size ? size : DefaultMinWindowSize;
    }
}
