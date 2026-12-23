using Godot;

namespace Ashgate.Items;

/// <summary>
/// A short line in the upper middle of the screen naming what the local player picked up, or "Inventory full" when nothing in
/// range fitted. It stays for a number of physics ticks (<see cref="Combat.Loot.DropLook.CueTicks"/>); a new line replaces the
/// old one. Made by <see cref="GroundDrops"/>, so it goes with the scene. Changes nothing. Placeholder look and text
/// (PROVENANCE.md).
/// </summary>
public partial class LootHud : CanvasLayer
{
    public const string FullText = "Inventory full";

    private readonly Label _line = new() { Name = "Line", MouseFilter = Control.MouseFilterEnum.Ignore };
    private int _ticksLeft;

    /// <summary>Physics ticks a line stays.</summary>
    public int CueTicks { get; set; } = 120;

    /// <summary>The line while it shows, else null.</summary>
    public string? Shown => _line.Visible ? _line.Text : null;

    /// <summary>Lines shown since the scene started.</summary>
    public int Shows { get; private set; }

    /// <summary>"Picked up Worn sword (Rare)", with " x3" when more than one was taken.</summary>
    public static string PickedUpText(string name, string rarity, int count) =>
        $"Picked up {name} ({rarity}){(count > 1 ? $" x{count}" : "")}";

    public override void _Ready()
    {
        Layer = 41;
        _line.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _line.Size = new Vector2(560, 32);
        _line.Position += new Vector2(-280, 170);
        _line.HorizontalAlignment = HorizontalAlignment.Center;
        _line.AddThemeFontSizeOverride("font_size", 22);
        _line.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0));
        _line.AddThemeConstantOverride("outline_size", 6);
        _line.Visible = false;
        AddChild(_line);
    }

    public void Show(string text)
    {
        _line.Text = text;
        _line.Visible = true;
        _ticksLeft = System.Math.Max(1, CueTicks);
        Shows++;
    }

    /// <summary>One physics tick: the line hides once its time is up.</summary>
    public void Step()
    {
        if (!_line.Visible) return;
        if (--_ticksLeft <= 0) _line.Visible = false;
    }
}
