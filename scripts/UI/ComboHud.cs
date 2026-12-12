using Ashgate.Hits;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// HUD text with the current combo and the max combo, read from a
/// <see cref="ComboTracker"/> every frame. Changes nothing.
/// </summary>
public partial class ComboHud : CanvasLayer
{
    [Export] public NodePath TrackerPath { get; set; } = "../ComboTracker";

    private ComboTracker? _tracker;
    private Label? _label;
    private (int Count, int Max)? _shown;

    /// <summary>The text shown on the latest rendered frame.</summary>
    public string ShownText => _label?.Text ?? "";

    public override void _Ready()
    {
        Layer = 40;
        _tracker = GetNodeOrNull<ComboTracker>(TrackerPath);
        if (_tracker is null) GD.PushError($"[combo] {Name}: no ComboTracker at '{TrackerPath}'");
        _label = new Label
        {
            Name = "Label",
            HorizontalAlignment = HorizontalAlignment.Right,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        _label.GrowHorizontal = Control.GrowDirection.Begin;
        _label.Position += new Vector2(-24, 20);
        _label.AddThemeFontSizeOverride("font_size", 22);
        _label.AddThemeColorOverride("font_outline_color", Colors.Black);
        _label.AddThemeConstantOverride("outline_size", 5);
        AddChild(_label);
    }

    public override void _Process(double delta)
    {
        if (_label is null || _tracker is null) return;
        var now = (_tracker.Count, _tracker.Max);
        if (_shown == now) return;
        _shown = now;
        _label.Text = Text(now.Count, now.Max);
    }

    /// <summary>The HUD text (placeholder, see PROVENANCE.md).</summary>
    public static string Text(int count, int max) => $"Combo {count}\nMax combo {max}";
}
