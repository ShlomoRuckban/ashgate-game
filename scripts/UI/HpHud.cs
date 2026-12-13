using Ashgate.Characters;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The local player's HP as a bar with its numbers, bottom left, and the MP bar under it, read from
/// <see cref="PlayerController.Local"/> every frame; hidden while there is no local player. Changes nothing.
/// Placeholder look (PROVENANCE.md).
/// </summary>
public partial class HpHud : CanvasLayer
{
    public const string Group = "hp_hud";

    private const float BarWidth = 260f;
    private const float BarHeight = 18f;
    private const float MpBarHeight = 10f;
    private const float MpBarTop = 28f + BarHeight + 6f;

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect _fill = new() { Name = "Fill", Color = new Color(0.75f, 0.12f, 0.1f), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _label = new() { Name = "Label", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect _mpFill = new() { Name = "MpFill", Color = new Color(0.15f, 0.35f, 0.85f), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _mpLabel = new() { Name = "MpLabel", MouseFilter = Control.MouseFilterEnum.Ignore };
    private (int Hp, int Max)? _shown;
    private (int Mp, int Max)? _shownMp;

    /// <summary>The HP and max HP on the latest rendered frame, or null while hidden.</summary>
    public (int Hp, int Max)? Shown => _root.Visible ? _shown : null;

    /// <summary>The bar's filled part, 0 to 1, on the latest rendered frame.</summary>
    public float FillRatio => _fill.Size.X / BarWidth;

    public string ShownText => _label.Text;

    /// <summary>The MP and max MP on the latest rendered frame, or null while hidden or before the player's skills are built.</summary>
    public (int Mp, int Max)? ShownMp => _root.Visible && _mpFill.Visible ? _shownMp : null;

    /// <summary>The MP bar's filled part, 0 to 1, on the latest rendered frame.</summary>
    public float MpFillRatio => _mpFill.Size.X / BarWidth;

    public string ShownMpText => _mpLabel.Text;

    /// <summary>Where the HP text, the MP text and the two bars are on the screen.</summary>
    public Rect2[] ScreenRects()
    {
        var rects = new Rect2[_root.GetChildCount()];
        for (var i = 0; i < rects.Length; i++) rects[i] = _root.GetChild<Control>(i).GetGlobalRect();
        return rects;
    }

    public override void _Ready()
    {
        Layer = 40;
        AddToGroup(Group);
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        _root.Position += new Vector2(24, -24 - MpBarTop - MpBarHeight);
        AddChild(_root);

        var back = new ColorRect { Name = "Back", Color = new Color(0.05f, 0.05f, 0.06f, 0.8f), MouseFilter = Control.MouseFilterEnum.Ignore };
        back.Position = new Vector2(0, 28);
        back.Size = new Vector2(BarWidth, BarHeight);
        _root.AddChild(back);
        _fill.Position = back.Position;
        _fill.Size = back.Size;
        _root.AddChild(_fill);

        var mpBack = new ColorRect { Name = "MpBack", Color = back.Color, MouseFilter = Control.MouseFilterEnum.Ignore };
        mpBack.Position = new Vector2(0, MpBarTop);
        mpBack.Size = new Vector2(BarWidth, MpBarHeight);
        _root.AddChild(mpBack);
        _mpFill.Position = mpBack.Position;
        _mpFill.Size = mpBack.Size;
        _root.AddChild(_mpFill);

        _label.AddThemeFontSizeOverride("font_size", 20);
        _label.AddThemeColorOverride("font_outline_color", Colors.Black);
        _label.AddThemeConstantOverride("outline_size", 5);
        _root.AddChild(_label);

        // On the HP text's line, right-aligned over the bars, inside the block's width; the skillbar clears the block
        // only down to the minimum window size (Main.MinWindowSize).
        _mpLabel.Position = new Vector2(0, 6);
        _mpLabel.Size = new Vector2(BarWidth, 20);
        _mpLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _mpLabel.AddThemeFontSizeOverride("font_size", 14);
        _mpLabel.AddThemeColorOverride("font_outline_color", Colors.Black);
        _mpLabel.AddThemeConstantOverride("outline_size", 4);
        _root.AddChild(_mpLabel);
        _root.Visible = false;
    }

    public override void _Process(double delta)
    {
        var player = PlayerController.Local;
        _root.Visible = player is not null;
        if (player is null) return;
        var now = (player.Life.Hp, player.Life.MaxHp);
        if (_shown != now)
        {
            _shown = now;
            _fill.Size = new Vector2(BarWidth * (now.MaxHp > 0 ? (float)now.Hp / now.MaxHp : 0f), BarHeight);
            _label.Text = Text(now.Hp, now.MaxHp);
        }
        var mp = player.SkillProgress?.User.Mp;
        _mpFill.Visible = _mpLabel.Visible = mp is not null;
        if (mp is null) return;
        var mpNow = (mp.Current, mp.Max);
        if (_shownMp == mpNow) return;
        _shownMp = mpNow;
        _mpFill.Size = new Vector2(BarWidth * (mpNow.Max > 0 ? (float)mpNow.Current / mpNow.Max : 0f), MpBarHeight);
        _mpLabel.Text = MpText(mpNow.Current, mpNow.Max);
    }

    /// <summary>The HUD text (placeholder, see PROVENANCE.md).</summary>
    public static string Text(int hp, int max) => $"HP {hp} / {max}";

    /// <summary>The MP bar's text (placeholder, see PROVENANCE.md).</summary>
    public static string MpText(int mp, int max) => $"MP {mp} / {max}";
}
