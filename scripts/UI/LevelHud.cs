using System.Globalization;
using Ashgate.Characters;
using Ashgate.Skills;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The local player's level and an EXP bar toward the next level, bottom left above the HP bar, read from the
/// player's session record (<see cref="PlayerSkills.Level"/>) every frame; hidden while there is no local player. When the
/// level rises, a short notice shows in the upper middle of the screen. Changes nothing. Placeholder look and text
/// (PROVENANCE.md).
/// </summary>
public partial class LevelHud : CanvasLayer
{
    public const string Group = "level_hud";

    private const float BarWidth = 260f;
    private const float BarHeight = 6f;
    private const float BarTop = 20f;

    // Above the HP block's top edge (HpHud: 24 px margin plus its 86 px block, text included).
    private const float BlockBottom = 24f + 86f + 8f;

    /// <summary>How long the level-up notice stays, in seconds.</summary>
    [Export(PropertyHint.Range, "0.5,10,0.1,suffix:s")] public double NoticeSeconds { get; set; } = 2.5;

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _level = new() { Name = "Level", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _exp = new() { Name = "Exp", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly ColorRect _fill = new() { Name = "ExpFill", Color = new Color(0.85f, 0.7f, 0.2f), MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _notice = new() { Name = "LevelUpNotice", MouseFilter = Control.MouseFilterEnum.Ignore };
    private PlayerSkills? _record;
    private int _lastLevel;
    private (int Level, long Exp, int Next)? _shown;
    private double _noticeLeft;

    /// <summary>The level, EXP and EXP to the next level (0 at the cap) on the latest rendered frame, or null while hidden.</summary>
    public (int Level, long Exp, int Next)? Shown => _root.Visible ? _shown : null;

    public string ShownLevelText => _level.Text;

    public string ShownExpText => _exp.Text;

    /// <summary>The EXP bar's filled part, 0 to 1, on the latest rendered frame.</summary>
    public float ExpFillRatio => _fill.Size.X / BarWidth;

    /// <summary>The level-up notice's text while it shows, else null.</summary>
    public string? NoticeShown => _notice.Visible ? _notice.Text : null;

    /// <summary>Level-up notices shown since the game started.</summary>
    public int Notices { get; private set; }

    /// <summary>Where the level text, the EXP text and the bar are on the screen.</summary>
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

        _level.Position = Vector2.Zero;
        _level.Size = new Vector2(BarWidth, 18);
        Outline(_level, 15);
        _root.AddChild(_level);
        _exp.Position = Vector2.Zero;
        _exp.Size = new Vector2(BarWidth, 18);
        _exp.HorizontalAlignment = HorizontalAlignment.Right;
        Outline(_exp, 13);
        _root.AddChild(_exp);

        var back = new ColorRect { Name = "ExpBack", Color = new Color(0.05f, 0.05f, 0.06f, 0.8f), MouseFilter = Control.MouseFilterEnum.Ignore };
        back.Position = new Vector2(0, BarTop);
        back.Size = new Vector2(BarWidth, BarHeight);
        _root.AddChild(back);
        _fill.Position = back.Position;
        _fill.Size = new Vector2(0, BarHeight);
        _root.AddChild(_fill);
        _root.Visible = false;

        _notice.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _notice.Size = new Vector2(480, 40);
        _notice.Position += new Vector2(-240, 120);
        _notice.HorizontalAlignment = HorizontalAlignment.Center;
        _notice.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.3f));
        Outline(_notice, 30);
        _notice.Visible = false;
        AddChild(_notice);
    }

    public override void _Process(double delta)
    {
        if (_notice.Visible)
        {
            _noticeLeft -= delta;
            if (_noticeLeft <= 0) _notice.Visible = false;
        }
        var record = PlayerController.Local?.SkillProgress;
        _root.Visible = record is not null;
        if (record is null) return;
        var level = record.Level;
        // A new record (a new session or a scenario's reset) starts the count again without a notice.
        if (!ReferenceEquals(record, _record))
        {
            _record = record;
            _lastLevel = level.Level;
        }
        if (level.Level > _lastLevel) ShowNotice(level.Level);
        _lastLevel = level.Level;

        var now = (level.Level, level.Exp, level.ExpToNext);
        if (_shown == now) return;
        _shown = now;
        _level.Text = LevelText(now.Level);
        _exp.Text = level.AtCap ? MaxText : ExpText(now.Exp, now.ExpToNext);
        _fill.Size = new Vector2(BarWidth * (level.AtCap ? 1f : now.ExpToNext > 0 ? (float)now.Exp / now.ExpToNext : 0f), BarHeight);
    }

    private void ShowNotice(int level)
    {
        _notice.Text = NoticeText(level);
        _notice.Visible = true;
        _noticeLeft = NoticeSeconds;
        Notices++;
    }

    private static void Outline(Label label, int size)
    {
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 4);
    }

    /// <summary>The level text (placeholder, see PROVENANCE.md).</summary>
    public static string LevelText(int level) => $"Level {level.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The EXP text (placeholder, see PROVENANCE.md).</summary>
    public static string ExpText(long exp, int next) =>
        $"EXP {exp.ToString(CultureInfo.InvariantCulture)} / {next.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The EXP text at the level cap (placeholder, see PROVENANCE.md).</summary>
    public const string MaxText = "EXP max";

    /// <summary>The level-up notice (placeholder, see PROVENANCE.md).</summary>
    public static string NoticeText(int level) => $"Level up! Level {level.ToString(CultureInfo.InvariantCulture)}";
}
