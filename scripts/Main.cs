using Godot;

namespace Ashgate;

/// <summary>The boot scene: the login screen (<see cref="Login.LoginScreen"/>), which leads on to the game.</summary>
public partial class Main : Node
{
    /// <summary>Project setting with the smallest window size the HUD is laid out for.</summary>
    public const string MinWindowSizeSetting = "ashgate/window/min_size";

    /// <summary>Used when <see cref="MinWindowSizeSetting"/> is missing or not a size.</summary>
    public static readonly Vector2I DefaultMinWindowSize = new(1152, 648);

    public override void _Ready()
    {
        // Narrower windows put the skillbar over the HP/MP block.
        GetTree().Root.MinSize = MinWindowSize();
        // Loaded at boot so a bad item file or drop table is reported in every run's log, not first at a kill.
        _ = Items.ItemLibrary.Current;
        GD.Print("Ashgate boot OK");
    }

    public static Vector2I MinWindowSize()
    {
        var value = ProjectSettings.GetSetting(MinWindowSizeSetting, DefaultMinWindowSize);
        if (value.VariantType == Variant.Type.Vector2I && value.AsVector2I() is { X: > 0, Y: > 0 } size) return size;
        GD.PushWarning($"[window] {MinWindowSizeSetting} is {value.VariantType} {value}, not a positive Vector2i; using {DefaultMinWindowSize}");
        return DefaultMinWindowSize;
    }
}
