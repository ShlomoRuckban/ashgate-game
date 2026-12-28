using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Run;
using Ashgate.Dungeon;
using Ashgate.Items;
using Ashgate.World;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// The results screen: opens when the run ends (the final room cleared) and shows the local player's grades from the run's
/// tracker (<see cref="DungeonRun.FinalGrade"/>, then the report the chests were counted from once they are claimed): each
/// category with its value, the overall grade, the EXP the run gave (with the grade's multiplier) and the chest count, then the
/// player's level, then the player's reward chests from this run (<see cref="DungeonRun.Chests"/>) with an Open button each.
/// Opening puts a chest's contents into the player's inventory and shows them; a chest that doesn't fit stays unopened in the
/// player's pending chests, which the inventory window opens later, and so does every chest not opened here.
/// It reads everything again every physics frame while open, so the finishing blow's combo, which may come in a tick after
/// the clear, and the chests, rolled two ticks after it, are shown. When it is due while ground drops lie in the final room (M6 plan, assumption 14), it shows only a banner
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

    /// <summary>"Reward chests", or why there are none to show yet (placeholder text).</summary>
    public Label ChestsLabel { get; } = new() { Name = "Chests", HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The answer to the last Open press (what the chest held, or why it stayed shut).</summary>
    public Label ChestMessage { get; } = new() { Name = "ChestMessage", HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The local player's chests from this run, in claim order (empty before the claim).</summary>
    public IReadOnlyList<RewardChest> ShownChests => _shownChests;

    /// <summary>The Open button of this run's chest <paramref name="i"/> (0-based), or null.</summary>
    public Button? ChestButton(int i) => i >= 0 && i < _shownChests.Count && i < _chestRows.Count ? _chestRows[i].Open : null;

    /// <summary>The line shown beside this run's chest <paramref name="i"/> (0-based), or "".</summary>
    public string ChestRowText(int i) => i >= 0 && i < _shownChests.Count && i < _chestRows.Count ? _chestRows[i].Text.Text : "";

    /// <summary>Chest row <paramref name="i"/> (0-based), or null.</summary>
    public Control? ChestRowControl(int i) => i >= 0 && i < _shownChests.Count && i < _chestRows.Count ? _chestRows[i].Row : null;

    /// <summary>The scrolling box around the chest rows, and the rows' list inside it.</summary>
    public ScrollContainer ChestScroll => _chestScroll;

    public VBoxContainer ChestList => _chestList;

    /// <summary>Chest rows shown before the list scrolls.</summary>
    public const int ChestRowsShown = 5;

    /// <summary>The height each chest row is given; a row's text must fit it on one line.</summary>
    public const float ChestRowHeight = 34f;

    // Wide enough for a chest of three items with the longest shipped names on one line (reward_chests_open_on_results).
    private const float ChestListWidth = 760f;

    private readonly ScrollContainer _chestScroll = new() { Name = "ChestScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private readonly VBoxContainer _chestList = new() { Name = "ChestList", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly List<(HBoxContainer Row, Button Open, Label Text)> _chestRows = [];
    private readonly List<RewardChest> _shownChests = [];
    private (long, int, int, int, bool) _chestState = (-1, -1, -1, -1, false);
    // The run whose chest cap notice went to the chat, so it goes once per run.
    private DungeonRun? _capNoticeRun;
    // The pending chests' and inventory's revisions the press message was written for; any other change clears it.
    private int _messageRevision = -1;
    private int _messageInventoryRevision = -1;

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
        var now = WorldClock.Tick;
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
        // Once claimed, the report the chests were counted from, so the grade shown always agrees with the chest count.
        Report = Run is not null && player is not null ? Run.Chests?.ClaimedReport(player.PlayerId) ?? Run.FinalGrade(player) : null;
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
                CappedAtStart(Run?.LevelAtStart(player), atCapNow), atCapNow, withChests: false);
        LevelLabel.Text = player?.SkillProgress is { } progress ? LevelText(progress.Level.Level, Run?.LevelAtStart(player!)) : "";
        RefreshChests(player?.Items);
        PostCapNotice(player?.Items);
    }

    // Only once open: the chat then shows it in its strip under the panel, not in its log behind it.
    private void PostCapNotice(PlayerItems? items)
    {
        if (!IsOpen || ReferenceEquals(_capNoticeRun, Run) || items is null || Run?.Chests is not { } chests) return;
        if (chests.ClaimedRefusedForCap(items.PlayerId) is not { } refused || refused <= 0) return;
        _capNoticeRun = Run;
        ChatWindow.SystemLine(GetTree(), ChestCapNoticeText(refused));
    }

    /// <summary>
    /// Opens this run's chest <paramref name="i"/> (0-based, as listed) into the local player's inventory through the player's
    /// pending chests (the rules decide), and says what it held or why it stayed shut.
    /// </summary>
    public void OpenChest(int i)
    {
        if (PlayerController.Local?.Items is not { } items || i < 0 || i >= _shownChests.Count) return;
        var pending = items.PendingChests;
        var index = IndexIn(pending, _shownChests[i]);
        var refusal = index < 0 ? ItemRefusal.NoSuchChest : pending.TryOpen(index, items.Inventory, out _);
        ChestMessage.Text = refusal == ItemRefusal.None
            ? $"Chest {i + 1}: {ContentsText(_shownChests[i], items.Inventory.Catalog)}. Now in your inventory."
            : index < 0 ? $"Chest {i + 1} is already open."
            : $"Chest {i + 1} stays shut: {ChestRefusalText(refusal)}.";
        _messageRevision = pending.Revision;
        _messageInventoryRevision = items.Inventory.Revision;
        RefreshChests(items);
    }

    /// <summary>Where <paramref name="chest"/> sits among <paramref name="pending"/>'s chests (the same object), or -1 once opened.</summary>
    public static int IndexIn(PendingChests pending, RewardChest chest)
    {
        for (var i = 0; i < pending.Chests.Count; i++)
            if (ReferenceEquals(pending.Chests[i], chest)) return i;
        return -1;
    }

    /// <summary>
    /// A chest's contents as shown, rows of one item and rarity added up, in roll order: for example "Worn Sword (Rare),
    /// Enhancement Stone (Common) x9" (placeholder text).
    /// </summary>
    public static string ContentsText(RewardChest chest, ItemCatalog catalog) =>
        ContentsText(chest.Contents.Select(d => (d.DefinitionId, d.Rarity, d.Count)), catalog);

    /// <summary>The items a chest gave (<see cref="ContentsText(RewardChest, ItemCatalog)"/>'s lines, from the issued items).</summary>
    public static string ContentsText(IEnumerable<ItemInstance> items, ItemCatalog catalog) =>
        ContentsText(items.Select(i => (i.DefinitionId, i.Rarity, i.Count)), catalog);

    private static string ContentsText(IEnumerable<(string DefinitionId, Rarity Rarity, int Count)> rows, ItemCatalog catalog) =>
        string.Join(", ", rows.GroupBy(d => (d.DefinitionId, d.Rarity)).Select(g =>
        {
            var (id, rarity) = g.Key;
            var count = g.Sum(d => d.Count);
            var name = catalog.TryGet(id, out var definition) && definition.Name.Length > 0 ? definition.Name : id;
            return $"{name} ({rarity}){(count > 1 ? " x" + count.ToString(CultureInfo.InvariantCulture) : "")}";
        }));

    /// <summary>Why a chest stays shut (placeholder text, PROVENANCE.md).</summary>
    public static string ChestRefusalText(ItemRefusal refusal) => refusal == ItemRefusal.InventoryFull ? PendingText : InventoryWindow.Refusal(refusal);

    /// <summary>Why a chest that doesn't fit waits (placeholder text).</summary>
    public const string PendingText = "it doesn't fit, so it waits; it opens from the inventory window (I) once you have room";

    /// <summary>A row's short line for a chest that doesn't fit; the list's line says the rest once (placeholder text).</summary>
    public const string WaitsText = "waits (no room)";

    /// <summary>The list's line for <paramref name="count"/> chests (placeholder text).</summary>
    public static string ChestsHeaderText(int count) => $"Reward chests ({count.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>
    /// The chat notice when the pending chest cap kept this run's chests from being given (placeholder text; SR 2026-12-23:
    /// "the inventory has no space, clean it").
    /// </summary>
    public static string ChestCapNoticeText(int refused) =>
        $"You hold the most unopened chests already, so {(refused == 1 ? "1 chest from this run wasn't" : $"{refused} chests from this run weren't")} given. "
        + "Open some from the inventory (I) to make room.";

    /// <summary>The list's line for <paramref name="count"/> chests when one doesn't fit, kept to one line (placeholder text).</summary>
    public static string WaitsNoteText(int count) => $"{ChestsHeaderText(count)}: no room for some; open them later from the inventory (I)";

    /// <summary>A row's line for a chest that can't be opened now.</summary>
    private static string RowRefusalText(ItemRefusal refusal) => refusal == ItemRefusal.InventoryFull ? WaitsText : InventoryWindow.Refusal(refusal);

    /// <summary>
    /// The chest rows: this run's chests for the player (<see cref="RunChests.ClaimedChests"/>), each opened (its contents) or not
    /// (an Open button, disabled with the reason while the rules would refuse it). Redrawn only after a change to the claim, the
    /// pending chests or the inventory.
    /// </summary>
    private void RefreshChests(PlayerItems? items)
    {
        var chests = Run?.Chests;
        var claimed = items is not null ? chests?.ClaimedChests(items.PlayerId) : null;
        var state = (items?.PlayerId ?? -1, claimed?.Count ?? -1, items?.PendingChests.Revision ?? -1, items?.Inventory.Revision ?? -1, chests is null);
        if (state == _chestState) return;
        _chestState = state;
        if (items is not null && ChestMessage.Text.Length > 0
            && (items.PendingChests.Revision != _messageRevision || items.Inventory.Revision != _messageInventoryRevision)) ChestMessage.Text = "";

        _shownChests.Clear();
        if (claimed is not null) _shownChests.AddRange(claimed);
        ChestsLabel.Text = chests is null ? "Reward chests: none in this dungeon"
            : claimed is null ? "Reward chests: rolled when the grade is final"
            : claimed.Count == 0 && chests.ClaimedRefusedForCap(items!.PlayerId) > 0 ? "Reward chests: none, too many unopened chests"
            : claimed.Count == 0 ? "Reward chests: none for this grade"
            : ChestsHeaderText(claimed.Count);
        var waits = false;
        for (var i = 0; i < _shownChests.Count; i++)
        {
            if (i == _chestRows.Count) AddChestRow(i);
            var (row, open, text) = _chestRows[i];
            row.Visible = true;
            var chest = _shownChests[i];
            var index = IndexIn(items!.PendingChests, chest);
            if (index < 0)
            {
                open.Visible = false;
                text.Text = $"Chest {i + 1}: {ContentsText(chest, items.Inventory.Catalog)}";
                text.TooltipText = text.Text;
                continue;
            }
            var refusal = items.PendingChests.CanOpen(index, items.Inventory);
            open.Visible = true;
            open.Disabled = refusal != ItemRefusal.None;
            open.TooltipText = refusal == ItemRefusal.None ? "Into your inventory" : ChestRefusalText(refusal);
            text.Text = refusal == ItemRefusal.None ? $"Chest {i + 1}: unopened" : $"Chest {i + 1}: {RowRefusalText(refusal)}";
            text.TooltipText = "";
            waits |= refusal == ItemRefusal.InventoryFull;
        }
        if (waits) ChestsLabel.Text = WaitsNoteText(_shownChests.Count);
        for (var i = _shownChests.Count; i < _chestRows.Count; i++) _chestRows[i].Row.Visible = false;
        _chestScroll.Visible = _shownChests.Count > 0;
        _chestScroll.CustomMinimumSize = new Vector2(ChestListWidth, ChestRowHeight * System.Math.Min(_shownChests.Count, ChestRowsShown));
    }

    private void AddChestRow(int i)
    {
        var index = i;
        var row = new HBoxContainer { Name = $"Chest{i + 1}", CustomMinimumSize = new Vector2(0, ChestRowHeight - 4) };
        var open = new Button { Name = "Open", Text = "Open", FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(72, 0) };
        open.Pressed += () => OpenChest(index);
        var text = new Label
        {
            // One line per row, cut with an ellipsis, so the list keeps its row height; the tooltip has the whole line.
            Name = "Text", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };
        text.AddThemeFontSizeOverride("font_size", 14);
        row.AddChild(open);
        row.AddChild(text);
        _chestList.AddChild(row);
        _chestRows.Add((row, open, text));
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
    /// already at the cap when the run started (<paramref name="cappedAtStart"/>). Then the chest count, unless the chest line
    /// below gives it (<paramref name="withChests"/> false; the results panel always has that line).
    /// </summary>
    public static string RewardText(GradeReward reward, int? runExp, int killExp, bool cappedAtStart, bool atCapNow, bool withChests = true)
    {
        var multiplier = $"x{reward.ExpMultiplier.ToString("0.##", CultureInfo.InvariantCulture)}";
        var kills = killExp > 0 ? $" + {killExp.ToString(CultureInfo.InvariantCulture)} from kills" : "";
        var max = atCapNow ? " (max level)" : "";
        var gained = cappedAtStart ? LevelHud.MaxText
            : runExp is { } e ? $"EXP +{e.ToString(CultureInfo.InvariantCulture)} ({multiplier}){kills}{max}"
            : $"EXP {multiplier}{kills}{max}";
        return withChests ? $"{gained}   Reward chests: {reward.Chests}" : gained;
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
        ChestsLabel.CustomMinimumSize = new Vector2(ChestListWidth, 0);
        Body.AddChild(ChestsLabel);
        _chestScroll.AddChild(_chestList);
        _chestScroll.Visible = false;
        Body.AddChild(_chestScroll);
        ChestMessage.CustomMinimumSize = new Vector2(ChestListWidth, 0);
        ChestMessage.Modulate = new Color(1f, 0.85f, 0.55f);
        Body.AddChild(ChestMessage);
    }
}
