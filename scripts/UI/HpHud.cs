using Ashgate.Characters;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The local player's HP as a bar with its numbers, bottom left, read from <see cref="PlayerController.Local"/>
/// every frame; hidden while there is no local player. Changes nothing. Placeholder look (PROVENANCE.md).
/// </summary>
public partial class HpHud : CanvasLayer
{
    public const string Group = "hp_hud";

    private const float BarWidth = 260f;
    private const float BarHeight = 18f;

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect _fill = new() { Name = "Fill", Color = new Color(0.75f, 0.12f, 0.1f), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _label = new() { Name = "Label", MouseFilter = Control.MouseFilterEnum.Ignore };
    private (int Hp, int Max)? _shown;

    /// <summary>The HP and max HP on the latest rendered frame, or null while hidden.</summary>
    public (int Hp, int Max)? Shown => _root.Visible ? _shown : null;

    /// <summary>The bar's filled part, 0 to 1, on the latest rendered frame.</summary>
    public float FillRatio => _fill.Size.X / BarWidth;

    public string ShownText => _label.Text;

    public override void _Ready()
    {
        Layer = 40;
        AddToGroup(Group);
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        _root.Position += new Vector2(24, -24 - BarHeight - 28);
        AddChild(_root);

        var back = new ColorRect { Name = "Back", Color = new Color(0.05f, 0.05f, 0.06f, 0.8f), MouseFilter = Control.MouseFilterEnum.Ignore };
        back.Position = new Vector2(0, 28);
        back.Size = new Vector2(BarWidth, BarHeight);
        _root.AddChild(back);
        _fill.Position = back.Position;
        _fill.Size = back.Size;
        _root.AddChild(_fill);

        _label.AddThemeFontSizeOverride("font_size", 20);
        _label.AddThemeColorOverride("font_outline_color", Colors.Black);
        _label.AddThemeConstantOverride("outline_size", 5);
        _root.AddChild(_label);
        _root.Visible = false;
    }

    public override void _Process(double delta)
    {
        var player = PlayerController.Local;
        _root.Visible = player is not null;
        if (player is null) return;
        var now = (player.Life.Hp, player.Life.MaxHp);
        if (_shown == now) return;
        _shown = now;
        _fill.Size = new Vector2(BarWidth * (now.MaxHp > 0 ? (float)now.Hp / now.MaxHp : 0f), BarHeight);
        _label.Text = Text(now.Hp, now.MaxHp);
    }

    /// <summary>The HUD text (placeholder, see PROVENANCE.md).</summary>
    public static string Text(int hp, int max) => $"HP {hp} / {max}";
}
