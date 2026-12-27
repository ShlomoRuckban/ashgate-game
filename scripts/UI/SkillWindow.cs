using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Controls;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Skills;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The skill window on K (<see cref="InputActions.Skills"/>): the local player's class tree by section, each skill
/// with its rank, point cost, MP, cooldown, damage and description, the points available, and unlock, rank-up, modifier pick
/// and reset buttons. From the advanced level each branch section offers its choose button, confirmed in a second step since
/// the choice is final; the chosen section opens and the other stays locked. Selecting a learned skill and pressing 1 to 9 puts it in that skillbar slot; each slot has a clear
/// button. It is a <see cref="GatedPanel"/>: while open the cursor shows and gameplay reads no input. K or Esc closes it
/// (Esc never opens the menu in the same press); it doesn't open while the inventory window is open. Every change goes through the player's <see cref="SkillTree"/> and
/// <see cref="Skillbar"/>, which the skillbar HUD and the next skill start read at once. A second tab shows the player's rune
/// board (<see cref="RuneBoardTab"/>): placing and removing runes goes through the player's <see cref="RuneBoard"/>, refused
/// during a run, and the player takes the change up at once (<see cref="PlayerController.SyncItems"/>). Placeholder look and
/// text (PROVENANCE.md).
/// </summary>
public partial class SkillWindow : GatedPanel
{
    public const string Group = "skill_window";

    private const float PanelWidth = 820f;
    private const float ScreenMargin = 24f;

    private readonly Control _root = new() { Name = "Root" };
    private readonly VBoxContainer _sections = new() { Name = "Sections" };
    private readonly Dictionary<SkillSection, SectionNodes> _sectionNodes = [];
    private readonly Dictionary<string, SkillRow> _rows = [];
    private readonly SlotNodes[] _slots = new SlotNodes[Skillbar.SlotCount];
    private PlayerSkills? _builtFor;
    private (PlayerSkills?, int, int, int, int, bool, string?, SkillSection?) _shownState;
    private (RuneBoard?, int, int, int, int, bool, int) _shownBoardState;

    /// <summary>The skills tab's content: the tree, the branch question and the skillbar slots.</summary>
    public VBoxContainer SkillsPage { get; } = new() { Name = "SkillsPage", SizeFlagsVertical = Control.SizeFlags.ExpandFill };

    /// <summary>The rune board tab's scrolling content (<see cref="RuneTab"/>), hidden until its tab is chosen.</summary>
    public ScrollContainer RunesPage { get; } = new()
    {
        Name = "RunesPage", Visible = false, SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
    };

    /// <summary>The rune board tab (design.md: the board is a second tab of the skill window).</summary>
    public RuneBoardTab RuneTab { get; } = new();

    public Button SkillsTabButton { get; } = new() { Name = "SkillsTab", Text = "Skill tree", ToggleMode = true, ButtonPressed = true, FocusMode = Control.FocusModeEnum.None };

    public Button RunesTabButton { get; } = new() { Name = "RunesTab", Text = "Rune board", ToggleMode = true, FocusMode = Control.FocusModeEnum.None };

    /// <summary>True while the rune board tab shows.</summary>
    public bool ShowingRunes => RunesPage.Visible;

    /// <summary>Level and points available, for example "Level 1 · Skill points: 0".</summary>
    public Label PointsLabel { get; } = new() { Name = "Points", MouseFilter = Control.MouseFilterEnum.Pass };

    /// <summary>The window's answer to the last action (what changed, or why nothing did).</summary>
    public Label Message { get; } = new() { Name = "Message", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    public Button ResetButton { get; } = new() { Name = "Reset", Text = "Reset skills", FocusMode = Control.FocusModeEnum.None };

    public Button CloseButton { get; } = new() { Name = "Close", Text = "Close", FocusMode = Control.FocusModeEnum.None };

    /// <summary>The selected learned skill that 1 to 9 put on the skillbar, or null.</summary>
    public string? Selected { get; private set; }

    /// <summary>The branch whose choose button was pressed and waits for <see cref="ConfirmBranchButton"/>, or null.</summary>
    public SkillSection? PendingBranch { get; private set; }

    /// <summary>Shown while a branch choice waits: the question, confirm and cancel.</summary>
    public HBoxContainer BranchConfirm { get; } = new() { Name = "BranchConfirm", Visible = false };

    public Label BranchQuestion { get; } = new() { Name = "Question", AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };

    public Button ConfirmBranchButton { get; } = new() { Name = "Confirm", Text = "Confirm", FocusMode = Control.FocusModeEnum.None };

    public Button CancelBranchButton { get; } = new() { Name = "Cancel", Text = "Cancel", FocusMode = Control.FocusModeEnum.None };

    /// <summary>The choose button of <paramref name="branch"/>'s section, or null for the base section.</summary>
    public Button? ChooseButton(SkillSection branch) => _sectionNodes.TryGetValue(branch, out var nodes) ? nodes.Choose : null;

    /// <summary>True when a skill window in <paramref name="tree"/> is open.</summary>
    public static bool IsOpenIn(SceneTree tree) => tree.GetFirstNodeInGroup(Group) is SkillWindow { IsOpen: true };

    /// <summary>The row of <paramref name="skillId"/> as last shown, or null when the tree has no such skill.</summary>
    public SkillRow? Row(string skillId) => _rows.GetValueOrDefault(skillId);

    /// <summary>The clear button of skillbar slot 1 to 9.</summary>
    public Button ClearButton(int slot) => _slots[slot - 1].Clear;

    /// <summary>What the window shows for skillbar slot 1 to 9: its key and the skill's name, or "empty".</summary>
    public string SlotText(int slot) => _slots[slot - 1].Label.Text;

    /// <summary>The header text of <paramref name="section"/>, which says when it is locked.</summary>
    public string SectionHeader(SkillSection section) => _sectionNodes.TryGetValue(section, out var nodes) ? nodes.Header.Text : "";

    /// <summary>The header label of <paramref name="section"/>, or null before the window is built.</summary>
    public Label? SectionHeaderLabel(SkillSection section) => _sectionNodes.TryGetValue(section, out var nodes) ? nodes.Header : null;

    /// <summary>The scrolling list of the tree's sections.</summary>
    public ScrollContainer Scroll { get; } = new()
    {
        Name = "Scroll", SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
    };

    private static PlayerSkills? Progress => PlayerController.Local?.SkillProgress;

    private static bool RunActive => RunState.Current is not null;

    public override void _Ready()
    {
        Layer = 86; // over the revive (80) and results (85) panels, under the system menu (90) and the dev console (100)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!@event.IsActionPressed(InputActions.Skills) || @event.IsEcho()) return;
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return;
        if (IsOpen && !IsTop) return;
        if (IsOpen) Close();
        else Open();
        GetViewport().SetInputAsHandled();
    }

    public override void _Input(InputEvent @event)
    {
        // Handled here, before the system menu's unhandled Esc, so one Esc closes the window and no more.
        if (!IsOpen || !IsTop || @event.IsEcho()) return;
        if (SystemMenu.IsToggle(@event))
        {
            Close();
            GetViewport().SetInputAsHandled();
            return;
        }
        // 1 to 9 put the selected skill on the skillbar, which only the skill tree tab offers.
        if (ShowingRunes) return;
        for (var slot = 1; slot <= Skillbar.SlotCount; slot++)
        {
            if (!@event.IsActionPressed(InputActions.Skill(slot))) continue;
            AssignSelected(slot);
            GetViewport().SetInputAsHandled();
            return;
        }
    }

    public override void _Process(double delta)
    {
        if (!IsOpen) return;
        if (Progress is null)
        {
            Close();
            return;
        }
        Refresh();
    }

    protected override bool CanOpen() => !SystemMenu.IsOpenIn(GetTree()) && !InventoryWindow.IsOpenIn(GetTree()) && Progress is not null;

    protected override void ShowPanel(bool shown)
    {
        _root.Visible = shown;
        if (!shown) return;
        Selected = null;
        PendingBranch = null;
        Message.Text = "";
        ShowTab(runes: false);
    }

    protected override void OnClosed()
    {
        foreach (var node in GetTree().GetNodesInGroup(ThirdPersonCamera.Group))
            if (node is ThirdPersonCamera camera) camera.Recapture();
    }

    /// <summary>Shows the skill tree tab (the tab every opening starts on).</summary>
    public void ShowSkills() => ShowTab(runes: false);

    /// <summary>Shows the rune board tab.</summary>
    public void ShowRunes() => ShowTab(runes: true);

    private void ShowTab(bool runes)
    {
        SkillsPage.Visible = !runes;
        RunesPage.Visible = runes;
        // The tab sets it again on its next redraw; the tree tab never shows it.
        RuneTab.LockedLine.Visible = false;
        SkillsTabButton.SetPressedNoSignal(!runes);
        RunesTabButton.SetPressedNoSignal(runes);
        ResetButton.Visible = !runes;
        Selected = null;
        PendingBranch = null;
        Message.Text = "";
        _shownState = default;
        _shownBoardState = default;
        Refresh();
    }

    private static RuneBoard? Board => PlayerController.Local?.Items?.RuneBoard;

    /// <summary>Places the rune in <paramref name="inventorySlot"/> on the board (refused during a run) and says what happened.</summary>
    public void PlaceRune(int inventorySlot)
    {
        if (Board is not { } board) return;
        var item = inventorySlot >= 0 && inventorySlot < board.Inventory.Slots.Count ? board.Inventory.Slots[inventorySlot] : null;
        var name = item is null ? "That rune" : RuneName(board, item);
        // The board learns the player's level only in SyncItems, so a level reached this tick would refuse the rune.
        PlayerController.Local?.SyncItems();
        var refusal = board.TryPlace(inventorySlot, RunActive, out var boardSlot);
        PlayerController.Local?.SyncItems();
        Message.Text = refusal == ItemRefusal.None ? $"{name} is on the board in slot {boardSlot + 1}." : $"{name} can't be placed: {RuneBoardTab.Refusal(refusal)}.";
        Refresh();
    }

    /// <summary>Takes the rune in board slot <paramref name="boardSlot"/> (0-based) back into the inventory and says what happened.</summary>
    public void RemoveRune(int boardSlot)
    {
        if (Board is not { } board) return;
        var item = boardSlot >= 0 && boardSlot < board.Slots.Count ? board.Slots[boardSlot] : null;
        var name = item is null ? "That rune" : RuneName(board, item);
        var refusal = board.TryRemove(boardSlot, RunActive);
        PlayerController.Local?.SyncItems();
        Message.Text = refusal == ItemRefusal.None ? $"{name} is back in the inventory." : $"{name} can't be removed: {RuneBoardTab.Refusal(refusal)}.";
        Refresh();
    }

    private static string RuneName(RuneBoard board, ItemInstance item) =>
        board.Inventory.Catalog.TryGet(item.DefinitionId, out var definition) && definition.Name.Length > 0 ? definition.Name : item.DefinitionId;

    /// <summary>Selects a learned skill for 1 to 9; selecting it again clears the selection.</summary>
    public void Select(string skillId)
    {
        if (Progress is not { } p || !p.Tree.IsLearned(skillId)) return;
        Selected = Selected == skillId ? null : skillId;
        Message.Text = Selected is null ? "" : $"{NameOf(skillId)} selected: press 1 to 9 to put it on the skillbar.";
        Refresh();
    }

    /// <summary>Puts the selected skill in <paramref name="slot"/> (the 1 to 9 keys) and says what happened.</summary>
    public void AssignSelected(int slot)
    {
        if (Progress is not { } p) return;
        if (Selected is not { } id)
        {
            Message.Text = "Select a learned skill first, then press 1 to 9.";
            return;
        }
        Message.Text = p.Bar.Assign(slot, id) switch
        {
            SkillbarResult.Done => $"{NameOf(id)} is in slot {slot}.",
            SkillbarResult.NotSlottable when p.Tree.SkillOf(id)?.IsPassive == true => $"{NameOf(id)} is a passive: it is always active and never goes on the skillbar.",
            SkillbarResult.NotSlottable => $"{NameOf(id)} can't go on the skillbar: it needs A or D held, so a key can't fire it.",
            SkillbarResult.NotLearned => $"{NameOf(id)} is not learned.",
            var refused => $"{NameOf(id)} can't go in slot {slot}: {refused}.",
        };
        Refresh();
    }

    private void Unlock(string skillId) => Act(skillId, p => p.Tree.Unlock(skillId, p.Level.Level, p.Level.SkillPointsEarned), "learned");

    private void RankUp(string skillId) => Act(skillId, p => p.Tree.RankUp(skillId, p.Level.Level, p.Level.SkillPointsEarned), "ranked up");

    private void Pick(string skillId, string modifierId) => Act(skillId, p => p.Tree.Pick(skillId, modifierId), $"takes {SkillCatalog.NameFromId(modifierId)}");

    /// <summary>First step of the branch choice: asks for confirmation, since the choice is final.</summary>
    private void AskBranch(SkillSection branch)
    {
        if (Progress is not { } p) return;
        var result = p.Tree.CanChooseBranch(branch, p.Level.Level);
        if (result != SkillTreeResult.Done)
        {
            PendingBranch = null;
            Message.Text = $"{BranchName(p, branch)}: {Refusal(result)}.";
        }
        else
        {
            PendingBranch = branch;
            Message.Text = "";
        }
        Refresh();
    }

    /// <summary>Chooses the branch that waits for confirmation; its section opens and the other one stays locked.</summary>
    private void ConfirmBranch()
    {
        if (Progress is not { } p || PendingBranch is not { } branch) return;
        PendingBranch = null;
        Message.Text = p.Tree.ChooseBranch(branch, p.Level.Level) == SkillTreeResult.Done
            ? $"{BranchName(p, branch)} chosen: its skills can be learned now."
            : $"{BranchName(p, branch)}: {Refusal(p.Tree.CanChooseBranch(branch, p.Level.Level))}.";
        // The Wrath gauge shows, empty, from the tick the branch is chosen.
        PlayerController.Local?.SyncWrath();
        Refresh();
    }

    private void CancelBranch()
    {
        PendingBranch = null;
        Message.Text = "";
        Refresh();
    }

    private static string BranchName(PlayerSkills p, SkillSection branch) => p.Tree.Data.BranchInfo(branch).Name;

    private void ClearSlot(int slot)
    {
        if (Progress is not { } p) return;
        Message.Text = p.Bar.Clear(slot) ? $"Slot {slot} is empty." : $"Slot {slot} was already empty.";
        Refresh();
    }

    private void Reset()
    {
        if (Progress is not { } p) return;
        Message.Text = p.Tree.Reset(RunActive, out _) != SkillTreeResult.Done
            ? "Skills can't be reset during a dungeon run."
            : p.Tree.ReservedPoints > 0
                ? $"Skills reset: every point is back except the {p.Tree.ReservedPoints} held by stored skills."
                : "Skills reset: every point is back.";
        PlayerController.Local?.SyncPassives();
        if (Selected is { } id && !p.Tree.IsLearned(id)) Selected = null;
        Refresh();
    }

    private void Act(string skillId, System.Func<PlayerSkills, SkillTreeResult> action, string done)
    {
        if (Progress is not { } p) return;
        // A prerequisite's rank can take a kept row's held points, which lets that row go; the player is told which.
        var heldBefore = new Dictionary<string, int>(p.Tree.Reserved);
        var letGo = new List<string>();
        void OnReleased(string id, bool restored)
        {
            if (!restored) letGo.Add(id);
        }
        p.Tree.KeptRowReleased += OnReleased;
        SkillTreeResult result;
        try
        {
            result = action(p);
        }
        finally
        {
            p.Tree.KeptRowReleased -= OnReleased;
        }
        PlayerController.Local?.SyncPassives();
        Message.Text = result == SkillTreeResult.Done ? $"{NameOf(skillId)} {done}." : $"{NameOf(skillId)}: {Refusal(result)}.";
        foreach (var id in letGo)
            Message.Text += " " + LetGoText(NameOf(id), StoredRank(p.Tree, id, heldBefore.GetValueOrDefault(id)));
        Refresh();
    }

    /// <summary>The message for a kept row a prerequisite's rank let go. Placeholder text (PROVENANCE.md).</summary>
    public static string LetGoText(string name, int storedRank) => $"{name}'s stored rank {storedRank} was let go: its points are free again.";

    // A kept row holds its ranks' points, a basic-set skill's rank 1 being free.
    private static int StoredRank(SkillTree tree, string id, int held) =>
        held / System.Math.Max(1, tree.Data.PointsPerRank) + (tree.SkillOf(id)?.Role == SkillRole.BasicSet ? 1 : 0);

    /// <summary>
    /// The status of a row kept as stored (one holding points in <see cref="SkillTree.Reserved"/>): its stored rank and what it
    /// waits on, or null for any other row.
    /// </summary>
    private static string? StoredStatus(PlayerSkills p, SkillWindowRow row, bool sectionOpen)
    {
        if (row.Learned || p.Tree.Reserved.GetValueOrDefault(row.SkillId) is not (> 0 and var held)) return null;
        var waits = new List<string>();
        if (!sectionOpen) waits.Add(WaitsForBranch);
        if (p.Level.Level < row.RequiredLevel) waits.Add(WaitsForLevel(row.RequiredLevel));
        if (row.Prerequisite is { } pre && (p.Tree.Find(pre.SkillId)?.Rank ?? 0) < pre.Rank)
            waits.Add($"needs {NameOf(pre.SkillId)} rank {pre.Rank}");
        return StoredText(StoredRank(p.Tree, row.SkillId, held), waits);
    }

    /// <summary>A kept row's status, for example "Stored at rank 2 · waits for level 6". Placeholder text (PROVENANCE.md).</summary>
    public static string StoredText(int storedRank, IEnumerable<string> waits) =>
        string.Join(" · ", waits.Prepend($"Stored at rank {storedRank}"));

    /// <summary>Placeholder text (PROVENANCE.md).</summary>
    public static string WaitsForLevel(int level) => $"waits for level {level}";

    /// <summary>Placeholder text (PROVENANCE.md).</summary>
    public const string WaitsForBranch = "waits for its branch to be chosen";

    /// <summary>
    /// The points line: the level and the points left, with the points stored skills hold when any do (skills the data can't
    /// use yet, kept with their ranks until they fit or the player changes them). Placeholder text (PROVENANCE.md).
    /// </summary>
    public static string PointsText(int level, int available, int held) =>
        held > 0 ? $"Level {level} · Skill points: {available} ({held} held by stored skills)" : $"Level {level} · Skill points: {available}";

    /// <summary>Placeholder text (PROVENANCE.md).</summary>
    public const string HeldTooltip = "Stored skills this character can't use yet keep their ranks and hold their points, also after a reset.";

    /// <summary>Placeholder text for a tree refusal (PROVENANCE.md).</summary>
    public static string Refusal(SkillTreeResult result) => result switch
    {
        SkillTreeResult.NotEnoughPoints => "not enough skill points",
        SkillTreeResult.LevelTooLow => "level too low",
        SkillTreeResult.PrerequisiteMissing => "needs another skill first",
        SkillTreeResult.BranchLocked => "its section is locked",
        SkillTreeResult.MaxRank => "already at max rank",
        SkillTreeResult.PickNeeded => "pick a modifier first",
        SkillTreeResult.AlreadyLearned => "already learned",
        SkillTreeResult.NotLearned => "not learned",
        SkillTreeResult.AlreadyPicked => "a modifier is already picked",
        SkillTreeResult.RunActive => "not during a dungeon run",
        SkillTreeResult.BranchAlreadyChosen => "the advanced branch is already chosen",
        var other => other.ToString(),
    };

    private static string NameOf(string skillId) => SkillCatalog.Current.NameOf(skillId);

    /// <summary>Shows the rune board tab's state; rebuilds only after a change to the board, the inventory, the tree, the level, the run or the worn gear.</summary>
    private void RefreshBoard(PlayerSkills p)
    {
        if (Board is not { } board || PlayerController.Local is not { Items: { } items } player) return;
        var state = (board, board.Revision, board.Inventory.Revision, p.Tree.Revision, p.Level.Level, RunActive, items.Equipment.Revision);
        if (state == _shownBoardState) return;
        _shownBoardState = state;
        var shown = RuneBoardView.Build(board, p.Tree.IsLearned, RunActive);
        var totals = RuneBoardView.SkillTotals(shown, board.Effects(p.Tree.IsLearned), LootSession.Current.Catalog.Tuning, player.ItemTotals);
        RuneTab.Show(shown, board, totals);
    }

    /// <summary>Shows the current state; rebuilds only what changed since the last call.</summary>
    private void Refresh()
    {
        // Brings the board's level up to date first, so the Place buttons never show the old level for a frame.
        PlayerController.Local?.SyncItems();
        if (ShowingRunes && Progress is { } shownFor) RefreshBoard(shownFor);
        if (Progress is not { } p) return;
        // A pending choice the tree no longer allows (a level change, a branch chosen elsewhere) is dropped.
        if (PendingBranch is { } pending && p.Tree.CanChooseBranch(pending, p.Level.Level) != SkillTreeResult.Done) PendingBranch = null;
        var state = (p, p.Tree.Revision, p.Bar.Revision, p.Level.Level, p.Level.SkillPointsEarned, RunActive, Selected, PendingBranch);
        if (state == _shownState) return;
        _shownState = state;
        if (!ReferenceEquals(_builtFor, p)) BuildRows(p);

        var earned = p.Level.SkillPointsEarned;
        PointsLabel.Text = PointsText(p.Level.Level, p.Tree.AvailablePoints(earned), p.Tree.ReservedPoints);
        PointsLabel.TooltipText = p.Tree.ReservedPoints > 0 ? HeldTooltip : "";
        var view = SkillWindowView.Build(p.Bar, p.Level.Level, earned);
        var advanced = p.Tree.Data.AdvancedLevel;
        foreach (var section in view)
        {
            var nodes = _sectionNodes[section.Section];
            nodes.Header.Text = SectionHeaderText(section, p.Tree.Branch is not null, advanced);
            nodes.Description.Text = section.Info?.Description ?? "";
            nodes.Description.Visible = nodes.Description.Text.Length > 0;
            // The choice is offered until a branch is chosen: disabled below the advanced level, with the reason.
            nodes.Choose.Visible = section.Info is not null && p.Tree.Branch is null;
            nodes.Choose.Text = section.Info is { } info ? $"Choose {info.Name}" : "";
            nodes.Choose.Disabled = section.Choose != SkillTreeResult.Done;
            nodes.Choose.TooltipText = section.Choose switch
            {
                SkillTreeResult.Done => "Final: the other branch stays locked for this character",
                SkillTreeResult.LevelTooLow => $"Opens at level {advanced}",
                var other => Refusal(other),
            };
            nodes.Empty.Visible = section.Rows.Count == 0;
            foreach (var row in section.Rows)
                _rows[row.SkillId].Show(row, Selected == row.SkillId, section.Open, StoredStatus(p, row, section.Open));
        }
        BranchConfirm.Visible = PendingBranch is not null;
        if (PendingBranch is { } asked)
            BranchQuestion.Text = $"Choose {BranchName(p, asked)}? The choice is final: the other branch stays locked for this character.";
        for (var slot = 1; slot <= Skillbar.SlotCount; slot++)
        {
            var id = p.Bar.SkillAt(slot);
            _slots[slot - 1].Label.Text = $"{SkillbarHud.KeyText(slot)}: {(id is null ? "empty" : NameOf(id))}";
            _slots[slot - 1].Clear.Disabled = id is null;
        }
        ResetButton.Disabled = !SkillWindowView.CanReset(RunActive);
        ResetButton.TooltipText = ResetButton.Disabled ? "Not during a dungeon run" : "Refunds every point and clears the picks";
    }

    /// <summary>
    /// "Base skills", or a branch's "Branch A: name" with its state: chosen, locked until the advanced level, open to choose,
    /// or locked for good once the other branch is chosen. Placeholder text (PROVENANCE.md).
    /// </summary>
    private static string SectionHeaderText(SkillWindowSection section, bool anyChosen, int advancedLevel)
    {
        if (section.Info is not { } info) return "Base skills";
        var title = $"{SkillBranchInfo.DefaultName(section.Section)}: {info.Name}";
        if (section.Chosen) return $"{title} (chosen)";
        if (anyChosen) return $"{title} (locked: the other branch is chosen)";
        return section.Choose == SkillTreeResult.LevelTooLow
            ? $"{title} (locked: opens with the advanced class at level {advancedLevel})"
            : $"{title} (locked: choose one branch, final)";
    }

    private void BuildRows(PlayerSkills progress)
    {
        _builtFor = progress;
        foreach (var row in _rows.Values) row.Box.QueueFree();
        _rows.Clear();
        foreach (var entry in progress.Tree.Data.Entries)
        {
            if (progress.Tree.SkillOf(entry.SkillId) is not { } skill) continue;
            var row = new SkillRow(skill.Id, NameOf(skill.Id), SkillCatalog.Current.DescriptionOf(skill.Id));
            row.UnlockButton.Pressed += () => Unlock(row.SkillId);
            row.RankUpButton.Pressed += () => RankUp(row.SkillId);
            row.SelectButton.Pressed += () => Select(row.SkillId);
            row.PickPressed += modifier => Pick(row.SkillId, modifier);
            _sectionNodes[skill.Section].Rows.AddChild(row.Box);
            _rows[skill.Id] = row;
        }
    }

    private void BuildUi()
    {
        _root.Visible = false;
        _root.MouseFilter = Control.MouseFilterEnum.Ignore;
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        // Centred, a fixed width, and the screen's height less a margin: only the tree list scrolls, so the slots and the
        // bottom buttons always stay on screen.
        var panel = new PanelContainer { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Stop };
        panel.AnchorLeft = 0.5f;
        panel.AnchorRight = 0.5f;
        panel.AnchorTop = 0f;
        panel.AnchorBottom = 1f;
        panel.OffsetLeft = -PanelWidth / 2f;
        panel.OffsetRight = PanelWidth / 2f;
        panel.OffsetTop = ScreenMargin;
        panel.OffsetBottom = -ScreenMargin;
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.08f, 1f),
            ContentMarginLeft = 18, ContentMarginRight = 18, ContentMarginTop = 12, ContentMarginBottom = 12,
        });
        _root.AddChild(panel);

        var box = new VBoxContainer { Name = "Box" };
        box.AddThemeConstantOverride("separation", 8);
        panel.AddChild(box);

        var top = new HBoxContainer { Name = "Top" };
        top.AddChild(new Label { Name = "Title", Text = "Skills", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        top.AddChild(PointsLabel);
        box.AddChild(top);

        // The skills tab: the tree, the branch question, and the skillbar slots.
        var skillsPage = SkillsPage;
        skillsPage.AddThemeConstantOverride("separation", 8);
        box.AddChild(skillsPage);
        _sections.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _sections.AddThemeConstantOverride("separation", 10);
        Scroll.AddChild(_sections);
        skillsPage.AddChild(Scroll);

        // The rune board tab, shown instead of the skills tab.
        RunesPage.AddChild(RuneTab.Root);
        RuneTab.PlacePressed += PlaceRune;
        RuneTab.RemovePressed += RemoveRune;
        box.AddChild(RuneTab.LockedLine);
        box.AddChild(RunesPage);
        foreach (var section in SkillWindowView.Sections)
        {
            var nodes = new SectionNodes(section);
            if (section != SkillSection.Base) nodes.Choose.Pressed += () => AskBranch(section);
            _sections.AddChild(nodes.Box);
            _sectionNodes[section] = nodes;
        }

        BranchConfirm.AddChild(BranchQuestion);
        ConfirmBranchButton.Pressed += ConfirmBranch;
        BranchConfirm.AddChild(ConfirmBranchButton);
        CancelBranchButton.Pressed += CancelBranch;
        BranchConfirm.AddChild(CancelBranchButton);
        skillsPage.AddChild(BranchConfirm);

        skillsPage.AddChild(new Label
        {
            Name = "Hint", Text = "Select a learned skill, then press 1 to 9 to put it on the skillbar.", Modulate = new Color(0.75f, 0.75f, 0.8f),
        });
        var slots = new GridContainer { Name = "Slots", Columns = 3 };
        slots.AddThemeConstantOverride("h_separation", 12);
        for (var i = 0; i < _slots.Length; i++)
        {
            var slot = i + 1;
            _slots[i] = new SlotNodes(slot);
            _slots[i].Clear.Pressed += () => ClearSlot(slot);
            slots.AddChild(_slots[i].Box);
        }
        skillsPage.AddChild(slots);

        Message.CustomMinimumSize = new Vector2(0, 22);
        Message.Modulate = new Color(1f, 0.85f, 0.55f);
        box.AddChild(Message);

        // The tab buttons share the bottom row with Reset and Close, so the tree list keeps its height.
        var buttons = new HBoxContainer { Name = "Buttons" };
        SkillsTabButton.Pressed += ShowSkills;
        buttons.AddChild(SkillsTabButton);
        RunesTabButton.Pressed += ShowRunes;
        buttons.AddChild(RunesTabButton);
        buttons.AddChild(new Control { Name = "Gap", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        ResetButton.Pressed += Reset;
        buttons.AddChild(ResetButton);
        CloseButton.Pressed += Close;
        buttons.AddChild(CloseButton);
        box.AddChild(buttons);
    }

    private sealed class SectionNodes
    {
        public SectionNodes(SkillSection section)
        {
            Box = new VBoxContainer { Name = section.ToString() };
            var top = new HBoxContainer { Name = "Top" };
            Header = new Label { Name = "Header", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            Header.AddThemeColorOverride("font_color", new Color(0.85f, 0.8f, 0.6f));
            top.AddChild(Header);
            Choose = new Button { Name = "Choose", Visible = false, FocusMode = Control.FocusModeEnum.None };
            top.AddChild(Choose);
            Box.AddChild(top);
            Description = new Label
            {
                Name = "Description", Visible = false, Modulate = new Color(0.7f, 0.7f, 0.75f), AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            Description.AddThemeFontSizeOverride("font_size", 12);
            Box.AddChild(Description);
            Rows = new VBoxContainer { Name = "Rows" };
            Rows.AddThemeConstantOverride("separation", 6);
            Box.AddChild(Rows);
            Empty = new Label { Name = "Empty", Text = "No skills yet.", Modulate = new Color(0.6f, 0.6f, 0.65f) };
            Box.AddChild(Empty);
        }

        public VBoxContainer Box { get; }

        public Label Header { get; }

        /// <summary>A branch's one-line description; hidden for the base section.</summary>
        public Label Description { get; }

        /// <summary>A branch's choose button, shown until a branch is chosen.</summary>
        public Button Choose { get; }

        public VBoxContainer Rows { get; }

        public Label Empty { get; }
    }

    private sealed class SlotNodes
    {
        public SlotNodes(int slot)
        {
            Box = new HBoxContainer { Name = $"Slot{slot}", CustomMinimumSize = new Vector2(240, 0) };
            Label = new Label { Name = "Label", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true };
            Box.AddChild(Label);
            Clear = new Button { Name = "Clear", Text = "Clear", FocusMode = Control.FocusModeEnum.None };
            Box.AddChild(Clear);
        }

        public HBoxContainer Box { get; }

        public Label Label { get; }

        public Button Clear { get; }
    }

    /// <summary>One skill's nodes in the window and what they last showed.</summary>
    public sealed class SkillRow
    {
        private readonly List<Button> _pickButtons = [];
        private readonly List<string> _pickIds = [];

        public SkillRow(string skillId, string name, string description)
        {
            SkillId = skillId;
            Box = new VBoxContainer { Name = skillId.Replace('.', '_') };
            var line = new HBoxContainer { Name = "Line" };
            NameLabel = new Label { Name = "Name", Text = name, CustomMinimumSize = new Vector2(150, 0) };
            line.AddChild(NameLabel);
            Info = new Label { Name = "Info", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            Info.AddThemeFontSizeOverride("font_size", 13);
            line.AddChild(Info);
            line.AddChild(UnlockButton);
            line.AddChild(RankUpButton);
            line.AddChild(SelectButton);
            Box.AddChild(line);
            Description = new Label
            {
                Name = "Description", Text = description, Visible = description.Length > 0, Modulate = new Color(0.7f, 0.7f, 0.75f),
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            Description.AddThemeFontSizeOverride("font_size", 12);
            Box.AddChild(Description);
            Picks = new HBoxContainer { Name = "Picks", Visible = false };
            Picks.AddChild(new Label { Name = "Ask", Text = "Pick a modifier:" });
            Box.AddChild(Picks);
        }

        public string SkillId { get; }

        public VBoxContainer Box { get; }

        public Label NameLabel { get; }

        /// <summary>Rank, cost, MP, cooldown, damage, slot and picks, or what learning it needs.</summary>
        public Label Info { get; }

        public Label Description { get; }

        /// <summary>Shown while the skill's rank is a milestone without a pick.</summary>
        public HBoxContainer Picks { get; }

        public Button UnlockButton { get; } = new() { Name = "Unlock", Text = "Unlock", FocusMode = Control.FocusModeEnum.None };

        public Button RankUpButton { get; } = new() { Name = "RankUp", Text = "Rank up", FocusMode = Control.FocusModeEnum.None };

        public Button SelectButton { get; } = new() { Name = "Select", Text = "Select", ToggleMode = true, FocusMode = Control.FocusModeEnum.None };

        /// <summary>Raised with the modifier id when one of <see cref="Picks"/>' buttons is pressed.</summary>
        public event System.Action<string>? PickPressed;

        /// <summary>The modifier ids the pick buttons offer now, in order; empty while no pick is asked.</summary>
        public IReadOnlyList<string> PickIds => Picks.Visible ? _pickIds : [];

        /// <summary>The pick button for <paramref name="modifierId"/> while a pick is asked, else null.</summary>
        public Button? PickButton(string modifierId)
        {
            var i = PickIds.ToList().IndexOf(modifierId);
            return i < 0 ? null : _pickButtons[i];
        }

        /// <summary>Shows <paramref name="row"/>; <paramref name="stored"/> is a kept row's status, shown instead of the unlock line.</summary>
        public void Show(SkillWindowRow row, bool selected, bool sectionOpen, string? stored)
        {
            var c = CultureInfo.InvariantCulture;
            var parts = new List<string>();
            if (stored is not null) parts.Add(stored);
            else if (row.Learned)
            {
                parts.Add($"Rank {row.Rank}/{row.MaxRank}");
                if (row.Rank < row.MaxRank) parts.Add(row.PointCost == 1 ? "next rank: 1 point" : $"next rank: {row.PointCost} points");
            }
            else
            {
                parts.Add(row.PointCost == 1 ? "Not learned · unlock: 1 point" : $"Not learned · unlock: {row.PointCost} points");
                if (row.RequiredLevel > 1) parts.Add($"level {row.RequiredLevel}");
                if (row.Prerequisite is { } pre) parts.Add($"needs {SkillCatalog.Current.NameOf(pre.SkillId)} rank {pre.Rank}");
            }
            if (row.Passive is { } passive)
            {
                // A passive has no cost, cooldown or hits: its line lists what it does (rank 1's until learned) and the next rank's.
                var wrathMax = Progress?.Wrath.Gauge.Max ?? SkillCatalog.Current.Wrath.Max;
                parts.Add("passive: " + SkillWindowView.Describe(passive, wrathMax));
                if (row.NextPassive is { } next) parts.Add($"at rank {row.Rank + 1}: " + SkillWindowView.Describe(next, wrathMax));
            }
            else
            {
                parts.Add($"MP {row.MpCost}");
                parts.Add(string.Create(c, $"cooldown {row.CooldownTicks / (float)GameTime.BaseTicksPerSecond:0.#} s"));
                if (row.Damage > 0) parts.Add($"damage {row.Damage}");
                if (row.Picks.Count > 0) parts.Add("picks: " + string.Join(", ", row.Picks.Select(SkillCatalog.NameFromId)));
                if (!row.Slottable) parts.Add("not for the skillbar");
                else if (row.Slot > 0) parts.Add($"slot {row.Slot}");
            }
            Info.Text = string.Join(" · ", parts);

            UnlockButton.Visible = !row.Learned;
            UnlockButton.Disabled = row.Unlock != SkillTreeResult.Done;
            UnlockButton.TooltipText = UnlockButton.Disabled ? Refusal(row.Unlock) : "";
            RankUpButton.Visible = row.Learned;
            RankUpButton.Disabled = row.RankUp != SkillTreeResult.Done;
            RankUpButton.TooltipText = RankUpButton.Disabled ? Refusal(row.RankUp) : "";
            // A passive is always active and never goes on the skillbar, so there is nothing to select it for.
            SelectButton.Visible = row.Learned && row.Passive is null;
            SelectButton.SetPressedNoSignal(selected);
            NameLabel.Modulate = sectionOpen ? Colors.White : new Color(0.55f, 0.55f, 0.6f);

            Picks.Visible = row.PickNeeded is not null;
            _pickIds.Clear();
            var options = row.PickNeeded?.Options ?? [];
            for (var i = 0; i < options.Count; i++)
            {
                if (i == _pickButtons.Count)
                {
                    var index = i;
                    var button = new Button { Name = $"Pick{i + 1}", FocusMode = Control.FocusModeEnum.None };
                    button.Pressed += () => PickPressed?.Invoke(_pickIds[index]);
                    _pickButtons.Add(button);
                    Picks.AddChild(button);
                }
                _pickIds.Add(options[i].Id);
                _pickButtons[i].Text = $"{SkillCatalog.NameFromId(options[i].Id)} ({SkillWindowView.Describe(options[i])})";
                _pickButtons[i].Visible = true;
            }
            for (var i = options.Count; i < _pickButtons.Count; i++) _pickButtons[i].Visible = false;
        }
    }
}
