using System.Globalization;
using Ashgate.Characters;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The local player's Wrath gauge (design.md, Combat: resources), bottom left above the level and EXP bar, read
/// from the player's session record every frame: hidden until the advanced branch unlocks it, a bar that glows when full,
/// and the running ultimate buff's time left next to it. Changes nothing. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class WrathHud : CanvasLayer
{
    public const string Group = "wrath_hud";

    private const float BarWidth = 260f;
    private const float BarHeight = 8f;
    private const float BarTop = 20f;

    // Above LevelHud's block: its bottom (24 + 86 + 8) plus its 26 px of text and bar, and a gap.
    private const float BlockBottom = 24f + 86f + 8f + 26f + 8f;

    private static readonly Color FillColor = new(0.75f, 0.12f, 0.08f);
    private static readonly Color FullColor = new(1f, 0.35f, 0.1f);

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _title = new() { Name = "Title", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _buff = new() { Name = "Buff", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect _fill = new() { Name = "WrathFill", MouseFilter = Control.MouseFilterEnum.Ignore };
    private (int Current, int Max, int BuffSeconds)? _shown;

    /// <summary>The gauge's points and max, and the buff's whole seconds left (0 without one), on the latest frame; null while hidden.</summary>
    public (int Current, int Max, int BuffSeconds)? Shown => _root.Visible ? _shown : null;

    public bool IsShown => _root.Visible;

    /// <summary>The bar's filled part, 0 to 1, on the latest rendered frame.</summary>
    public float FillRatio => _fill.Size.X / BarWidth;

    /// <summary>The bar shows the full colour.</summary>
    public bool ShowsFull => _fill.Color == FullColor;

    public string ShownTitle => _title.Text;

    /// <summary>The buff's text while one runs, else null.</summary>
    public string? ShownBuff => _buff.Visible ? _buff.Text : null;

    /// <summary>Where the title, the buff text and the bar are on the screen.</summary>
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
        _root.Position += new Vector2(24, -BlockBottom - BarTop - BarHeight);
        AddChild(_root);

        _title.Size = new Vector2(BarWidth, 18);
        _title.Text = Title;
        Outline(_title, 15);
        _root.AddChild(_title);
        _buff.Size = new Vector2(BarWidth, 18);
        _buff.HorizontalAlignment = HorizontalAlignment.Right;
        _buff.AddThemeColorOverride("font_color", new Color(1f, 0.8f, 0.4f));
        Outline(_buff, 13);
        _root.AddChild(_buff);

        var back = new ColorRect { Name = "WrathBack", Color = new Color(0.05f, 0.05f, 0.06f, 0.8f), MouseFilter = Control.MouseFilterEnum.Ignore };
        back.Position = new Vector2(0, BarTop);
        back.Size = new Vector2(BarWidth, BarHeight);
        _root.AddChild(back);
        _fill.Position = back.Position;
        _fill.Size = new Vector2(0, BarHeight);
        _fill.Color = FillColor;
        _root.AddChild(_fill);
        _root.Visible = false;
    }

    public override void _Process(double delta)
    {
        var wrath = PlayerController.Local?.Wrath;
        _root.Visible = wrath is { Gauge.IsUnlocked: true };
        if (wrath is null || !_root.Visible) return;
        var gauge = wrath.Gauge;
        var seconds = wrath.Buff is null ? 0 : (int)System.Math.Ceiling(wrath.BuffTicksLeft / (double)Engine.PhysicsTicksPerSecond);
        var now = (gauge.Current, gauge.Max, seconds);
        if (_shown == now) return;
        _shown = now;
        _fill.Size = new Vector2(BarWidth * gauge.Fraction, BarHeight);
        _fill.Color = gauge.IsFull ? FullColor : FillColor;
        _buff.Visible = wrath.Buff is not null;
        _buff.Text = BuffText(wrath.Buff?.DamagePercent ?? 0, wrath.Buff?.DamageResistancePercent ?? 0, seconds);
        _title.Text = gauge.IsFull ? FullTitle : Title;
    }

    private static void Outline(Label label, int size)
    {
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 4);
    }

    /// <summary>The gauge's title (placeholder, see PROVENANCE.md).</summary>
    public const string Title = "Wrath";

    /// <summary>The gauge's title when full (placeholder, see PROVENANCE.md).</summary>
    public const string FullTitle = "Wrath full";

    /// <summary>The buff's text with its whole seconds left (placeholder, see PROVENANCE.md).</summary>
    public static string BuffText(int damagePercent, int resistancePercent, int seconds)
    {
        var c = CultureInfo.InvariantCulture;
        var what = damagePercent > 0 ? $"damage +{damagePercent.ToString(c)}%" : $"damage taken -{resistancePercent.ToString(c)}%";
        return $"{what} {seconds.ToString(c)} s";
    }
}
