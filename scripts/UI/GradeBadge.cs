using Ashgate.Characters;
using Ashgate.Combat.Run;
using Ashgate.Dungeon;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// HUD badge, top left, during a dungeon run: the local player's live overall grade, the grade the run would get if it ended
/// now (<see cref="DungeonRun.LiveGrade"/>, with the clear time so far). Hidden before the run starts and once it is over.
/// Read every physics frame after the hits are resolved. Changes nothing. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class GradeBadge : CanvasLayer
{
    public const string Group = "grade_badge";

    // After the hit pipeline (200), so the badge shows the tick's damage and combo.
    private const int PhysicsPriority = 1000;

    [Export] public NodePath RunPath { get; set; } = "..";

    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly Label _label = new() { Name = "Label", MouseFilter = Control.MouseFilterEnum.Ignore };
    private DungeonRun? _run;

    /// <summary>The grade shown, or null while hidden.</summary>
    public Grade? Shown { get; private set; }

    public string ShownText => _root.Visible ? _label.Text : "";

    /// <summary>How many times the shown grade changed while visible (hiding doesn't count).</summary>
    public int Changes { get; private set; }

    public override void _Ready()
    {
        Layer = 40;
        ProcessPhysicsPriority = PhysicsPriority;
        AddToGroup(Group);
        _run = GetNodeOrNull<DungeonRun>(RunPath);
        if (_run is null) GD.PushError($"[run] {Name}: no DungeonRun at '{RunPath}'; the badge stays hidden");

        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        _root.Position = new Vector2(24, 20);
        AddChild(_root);
        var back = new PanelContainer { Name = "Back", MouseFilter = Control.MouseFilterEnum.Ignore };
        back.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.05f, 0.06f, 0.75f),
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 6, ContentMarginBottom = 6,
        });
        _root.AddChild(back);
        _label.AddThemeFontSizeOverride("font_size", 24);
        _label.AddThemeColorOverride("font_outline_color", Colors.Black);
        _label.AddThemeConstantOverride("outline_size", 5);
        back.AddChild(_label);
        _root.Visible = false;
    }

    public override void _PhysicsProcess(double delta)
    {
        var report = _run is not null && PlayerController.Local is { } player ? _run.LiveGrade(player) : null;
        _root.Visible = report is not null;
        var now = report?.Overall;
        if (now == Shown) return;
        if (now is not null && Shown is not null) Changes++;
        Shown = now;
        if (now is { } grade) _label.Text = Text(grade);
    }

    /// <summary>The badge text (placeholder, see PROVENANCE.md).</summary>
    public static string Text(Grade grade) => $"Grade {grade}";
}
