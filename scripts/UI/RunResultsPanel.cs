using System.Collections.Generic;
using System.Globalization;
using Ashgate.Characters;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Run;
using Ashgate.Dungeon;
using Ashgate.Items;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// The results screen: opens when the run ends (the final room cleared) and shows the local player's grades from the run's
/// tracker (<see cref="DungeonRun.FinalGrade"/>): each category with its value, the overall grade, the EXP the run gave
/// (with the grade's multiplier) and the chest count, then the player's level. Chests are only shown; nothing is given yet.
/// It reads everything again every physics frame while open, so the finishing blow's combo, which may come in a tick after
/// the clear, is shown. When it is due while ground drops lie in the final room (M6 plan, assumption 14), it shows only a banner
/// at the top of the screen that leaves the game playable (no input gate, not in <see cref="RunEndPanel.AnyOpen"/>), so those
/// drops can still be picked up; it opens fully a short data delay after none is left there, or when the banner is clicked
/// (Ctrl shows the cursor). Placeholder text (PROVENANCE.md).
/// </summary>
public partial class RunResultsPanel : RunEndPanel
{
    public const string Group = "run_results_panel";

    public const string BannerText = "Dungeon cleared. Pick up the drops, or click here for the results (hold Ctrl for the cursor)";

    /// <summary>The banner shown while the panel waits for the final room's drops; clicking it opens the panel.</summary>
    public Button Banner { get; } = new() { Name = "Banner", Text = BannerText, FocusMode = Control.FocusModeEnum.None, Visible = false };

    /// <summary>Whether the banner shows now.</summary>
    public bool BannerShown => Banner.Visible;

    /// <summary>The world tick the banner first showed on (-1 before).</summary>
    public long BannerShownOnTick { get; private set; } = -1;

    /// <summary>
    /// The banner's own layer, under the revive panel (80), so a death after the clear shows the revive panel over it; the
    /// panel itself (85) still opens over the revive panel.
    /// </summary>
    public CanvasLayer BannerLayer { get; } = new() { Name = "BannerLayer", Layer = 79 };

    private bool _bannerClicked;

    /// <summary>The first tick the final room was seen empty after the banner showed (-1 while drops are left).</summary>
    private long _emptySinceTick = -1;

    private static readonly GradeCategory[] Categories =
        [GradeCategory.ClearTime, GradeCategory.MaxCombo, GradeCategory.DamageTaken, GradeCategory.RevivesUsed];

    private readonly Dictionary<GradeCategory, (Label Value, Label Grade)> _rows = [];

    public Label OverallLabel { get; } = new() { Name = "Overall", HorizontalAlignment = HorizontalAlignment.Center };

    public Label RewardLabel { get; } = new() { Name = "Reward", HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>The local player's level now, and the level the run started at when it rose.</summary>
    public Label LevelLabel { get; } = new() { Name = "Level", HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>The report shown, or null (no report: the run wasn't cleared or the local player isn't in it).</summary>
    public GradeReport? Report { get; private set; }

    public override void _Ready()
    {
        AddToGroup(Group);
        TitleLabel.Text = "Dungeon cleared";
        BuildRows();
        base._Ready();
        Banner.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        Banner.Size = new Vector2(760, 40);
        Banner.Position += new Vector2(-380, 24);
        Banner.Pressed += OnBannerPressed;
        BannerLayer.AddChild(Banner);
        AddChild(BannerLayer);
    }

    protected override void Listen(DungeonRun run) => run.RunEnded += OpenForRunEnd;

    /// <summary>Ground drops still lying in the run's final room (0 without a final room or ground drops in the scene).</summary>
    public int DropsLeft() =>
        Run is { Rooms.Count: > 0 } run && GroundDrops.Current is { } drops && drops.GetTree() == GetTree() ? drops.DropsIn(run.Rooms[^1]) : 0;

    /// <summary>
    /// Waits while drops lie in the final room, and once the banner has shown, for the data's delay after the last one is gone
    /// (<see cref="Combat.Loot.DropLook.ResultsDelayTicks"/>; a drop thrown meanwhile starts the wait over). A click ends it.
    /// </summary>
    protected override bool WaitsAsBanner()
    {
        var now = (long)Engine.GetPhysicsFrames();
        var left = DropsLeft();
        if (left > 0) _emptySinceTick = -1;
        else if (BannerShownOnTick >= 0 && _emptySinceTick < 0) _emptySinceTick = now;
        var delay = GroundDrops.Current?.Look.ResultsDelayTicks ?? 0;
        var waits = !_bannerClicked && (left > 0 || (_emptySinceTick >= 0 && now < _emptySinceTick + delay));
        if (waits && !Banner.Visible)
        {
            Banner.Visible = true;
            if (BannerShownOnTick < 0) BannerShownOnTick = now;
        }
        else if (!waits) Banner.Visible = false;
        return waits;
    }

    /// <summary>The banner's click: the panel opens now, drops or not.</summary>
    public void OnBannerPressed()
    {
        if (!Banner.Visible) return;
        _bannerClicked = true;
        TryShowForRunEnd();
    }

    /// <summary>The value and grade shown for <paramref name="category"/>, as "value | grade".</summary>
    public string RowText(GradeCategory category) =>
        _rows.TryGetValue(category, out var row) ? $"{row.Value.Text} | {row.Grade.Text}" : "";

    protected override void Refresh()
    {
        var player = PlayerController.Local;
        Report = Run is not null && player is not null ? Run.FinalGrade(player) : null;
        foreach (var category in Categories)
        {
            var (value, grade) = _rows[category];
            value.Text = Report is null ? "-" : ValueText(category, Report.Values);
            grade.Text = Report is null ? "-" : Report.For(category).ToString();
        }
        OverallLabel.Text = Report is null ? "No grade" : OverallText(Report.Overall);
        var atCapNow = player?.SkillProgress?.Level.AtCap ?? false;
        RewardLabel.Text = Report is null || player is null ? ""
            : RewardText(Report.Reward, Run?.RunExpOf(player), Run?.KillExpOf(player) ?? 0,
                CappedAtStart(Run?.LevelAtStart(player), atCapNow), atCapNow);
        LevelLabel.Text = player?.SkillProgress is { } progress ? LevelText(progress.Level.Level, Run?.LevelAtStart(player!)) : "";
    }

    /// <summary>A category's label (placeholder, see PROVENANCE.md).</summary>
    public static string CategoryText(GradeCategory category) => category switch
    {
        GradeCategory.ClearTime => "Clear time",
        GradeCategory.MaxCombo => "Max combo",
        GradeCategory.DamageTaken => "Damage taken",
        GradeCategory.RevivesUsed => "Revives used",
        _ => category.ToString(),
    };

    /// <summary>
    /// A category's value as shown: clear time as m:ss, damage taken as a whole percentage of max HP. Both round toward the
    /// worse grade (up), so a shown value never reads as a better grade than it got: 18001 ticks show 5:01, not 5:00.
    /// </summary>
    public static string ValueText(GradeCategory category, GradeInput values) => category switch
    {
        GradeCategory.ClearTime => ClearTimeText(values.ClearTimeTicks),
        GradeCategory.MaxCombo => values.MaxCombo.ToString(CultureInfo.InvariantCulture),
        GradeCategory.DamageTaken => DamagePercent(values.DamageTaken).ToString(CultureInfo.InvariantCulture) + "% of max HP",
        GradeCategory.RevivesUsed => values.RevivesUsed.ToString(CultureInfo.InvariantCulture),
        _ => "",
    };

    /// <summary>World ticks (60 per second) as m:ss, whole seconds rounded up.</summary>
    public static string ClearTimeText(long ticks)
    {
        var seconds = (System.Math.Max(0, ticks) + 59) / 60;
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    /// <summary>
    /// Damage taken (fraction of max HP) as a whole percentage, rounded up; within the grade limits' tolerance of a whole
    /// percentage it counts as that percentage, as the grade does.
    /// </summary>
    public static long DamagePercent(double fraction)
    {
        if (!double.IsFinite(fraction) || fraction <= 0) return 0;
        return (long)System.Math.Ceiling(fraction * 100 - GradeLimits.Tolerance * 100);
    }

    public static string OverallText(Grade overall) => $"Overall grade: {overall}";

    /// <summary>
    /// The reward line: the clear's EXP with the grade's multiplier and the run's kill EXP ("EXP +270 (x0.9) + 100 from kills"),
    /// the multiplier alone before the clear's EXP is given (<paramref name="runExp"/> null), with " (max level)" when the
    /// player is at the level cap now (<paramref name="atCapNow"/>); "EXP max" instead, as the HUD says, when the player was
    /// already at the cap when the run started (<paramref name="cappedAtStart"/>). Then the chest count.
    /// </summary>
    public static string RewardText(GradeReward reward, int? runExp, int killExp, bool cappedAtStart, bool atCapNow)
    {
        var multiplier = $"x{reward.ExpMultiplier.ToString("0.##", CultureInfo.InvariantCulture)}";
        var kills = killExp > 0 ? $" + {killExp.ToString(CultureInfo.InvariantCulture)} from kills" : "";
        var max = atCapNow ? " (max level)" : "";
        var gained = cappedAtStart ? LevelHud.MaxText
            : runExp is { } e ? $"EXP +{e.ToString(CultureInfo.InvariantCulture)} ({multiplier}){kills}{max}"
            : $"EXP {multiplier}{kills}{max}";
        return $"{gained}   Reward chests: {reward.Chests}";
    }

    /// <summary>Whether the player was at the level cap when the run started; with no start level known, whether they are now.</summary>
    public static bool CappedAtStart(int? levelAtStart, bool atCapNow) =>
        levelAtStart is { } start ? start >= LevelTuning.LevelCap : atCapNow;

    /// <summary>"Level 3", or "Level 3 (up from 1)" when it rose since <paramref name="atStart"/>.</summary>
    public static string LevelText(int level, int? atStart) =>
        atStart is { } start && level > start ? $"Level {level} (up from {start})" : $"Level {level}";

    private void BuildRows()
    {
        var grid = new GridContainer { Name = "Grades", Columns = 3 };
        grid.AddThemeConstantOverride("h_separation", 24);
        grid.AddThemeConstantOverride("v_separation", 6);
        Body.AddChild(grid);
        foreach (var category in Categories)
        {
            grid.AddChild(new Label { Name = $"{category}Name", Text = CategoryText(category), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var value = new Label { Name = $"{category}Value", HorizontalAlignment = HorizontalAlignment.Right };
            var grade = new Label { Name = $"{category}Grade", HorizontalAlignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(32, 0) };
            grade.AddThemeFontSizeOverride("font_size", 20);
            grid.AddChild(value);
            grid.AddChild(grade);
            _rows[category] = (value, grade);
        }
        Body.AddChild(new HSeparator { Name = "Separator" });
        OverallLabel.AddThemeFontSizeOverride("font_size", 26);
        Body.AddChild(OverallLabel);
        Body.AddChild(RewardLabel);
        Body.AddChild(LevelLabel);
    }
}
