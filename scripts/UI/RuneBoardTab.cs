using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Combat.Items;
using Ashgate.Items;
using Ashgate.Skills;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// The skill window's rune board tab (design.md, Runes): each board slot with its rune and whether it counts, each runed
/// skill's item totals after the caps (each part the rune and set cap cut marked), a line while a run locks the board, the inventory's
/// runes with a place button each, and the preview of every set on the board with its reached bonuses marked. It only shows
/// <see cref="RuneBoardView"/>'s rows; the window does the placing and removing. Placeholder look and text (PROVENANCE.md).
/// </summary>
public sealed class RuneBoardTab
{
    private readonly List<SlotNodes> _slots = [];
    private readonly List<InventoryNodes> _inventory = [];
    private readonly List<SetNodes> _sets = [];
    private readonly List<Label> _totals = [];
    private readonly VBoxContainer _slotBox = new() { Name = "BoardSlots" };
    private readonly VBoxContainer _totalBox = new() { Name = "SkillTotals" };
    private readonly Label _noTotals = new() { Name = "NoTotals", Text = "No rune counts yet.", Modulate = Dim };
    private readonly VBoxContainer _inventoryBox = new() { Name = "InventoryRunes" };
    private readonly VBoxContainer _setBox = new() { Name = "SetPreview" };
    private readonly Label _noRunes = new() { Name = "NoRunes", Text = "No runes in the inventory.", Modulate = Dim };
    private readonly Label _noSets = new() { Name = "NoSets", Text = "Place a rune to preview its set's bonuses.", Modulate = Dim };

    private static readonly Color Dim = new(0.6f, 0.6f, 0.65f);
    private static readonly Color Gold = new(0.85f, 0.8f, 0.6f);
    private static readonly Color Reached = new(0.55f, 0.9f, 0.55f);

    public RuneBoardTab()
    {
        Root.AddThemeConstantOverride("separation", 8);
        Root.AddChild(Header("Board"));
        Root.AddChild(_slotBox);
        Root.AddChild(Header("Runed skills with all items, after caps"));
        Root.AddChild(_totalBox);
        Root.AddChild(_noTotals);
        Root.AddChild(Header("Runes in the inventory"));
        Root.AddChild(_inventoryBox);
        Root.AddChild(_noRunes);
        Root.AddChild(Header("Set bonuses"));
        Root.AddChild(_setBox);
        Root.AddChild(_noSets);
    }

    /// <summary>The tab's content, inside the window's scrolling area.</summary>
    public VBoxContainer Root { get; } = new() { Name = "RuneBoard", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };

    /// <summary>Raised with an inventory slot when its rune's place button is pressed.</summary>
    public event System.Action<int>? PlacePressed;

    /// <summary>Raised with a board slot when its remove button is pressed.</summary>
    public event System.Action<int>? RemovePressed;

    /// <summary>The rows as last shown.</summary>
    public RuneBoardShown? Shown { get; private set; }

    /// <summary>What board slot <paramref name="boardSlot"/> (0-based) shows, or "".</summary>
    public string SlotText(int boardSlot) => boardSlot >= 0 && boardSlot < _slots.Count ? _slots[boardSlot].Label.Text : "";

    /// <summary>The reason line under board slot <paramref name="boardSlot"/> (0-based) when its rune can't be removed, else "".</summary>
    public string SlotReason(int boardSlot) =>
        boardSlot >= 0 && boardSlot < _slots.Count && _slots[boardSlot].Reason.Visible ? _slots[boardSlot].Reason.Text : "";

    /// <summary>The totals line shown for <paramref name="skillId"/>, or "" when its rune doesn't count.</summary>
    public string TotalText(string skillId)
    {
        var i = ShownTotals.ToList().FindIndex(t => t.SkillId == skillId);
        return i < 0 ? "" : _totals[i].Text;
    }

    /// <summary>The totals lines as last shown.</summary>
    public IReadOnlyList<RuneSkillTotal> ShownTotals { get; private set; } = [];

    /// <summary>The remove button of board slot <paramref name="boardSlot"/> (0-based), or null.</summary>
    public Button? RemoveButton(int boardSlot) => boardSlot >= 0 && boardSlot < _slots.Count ? _slots[boardSlot].Remove : null;

    /// <summary>The place button of the rune in <paramref name="inventorySlot"/> as last shown, or null when that slot holds no rune.</summary>
    public Button? PlaceButton(int inventorySlot)
    {
        var i = Shown?.InventoryRunes.ToList().FindIndex(r => r.InventorySlot == inventorySlot) ?? -1;
        return i < 0 ? null : _inventory[i].Place;
    }

    /// <summary>The text shown for the rune in <paramref name="inventorySlot"/>, or "".</summary>
    public string InventoryText(int inventorySlot)
    {
        var i = Shown?.InventoryRunes.ToList().FindIndex(r => r.InventorySlot == inventorySlot) ?? -1;
        return i < 0 ? "" : _inventory[i].Label.Text;
    }

    /// <summary>The reason line under the rune in <paramref name="inventorySlot"/> when it can't be placed, else "".</summary>
    public string InventoryReason(int inventorySlot)
    {
        var i = Shown?.InventoryRunes.ToList().FindIndex(r => r.InventorySlot == inventorySlot) ?? -1;
        return i < 0 || !_inventory[i].Reason.Visible ? "" : _inventory[i].Reason.Text;
    }

    /// <summary>The preview's header for <paramref name="setId"/> and its four bonus lines, or null when the preview doesn't show it.</summary>
    public (string Header, IReadOnlyList<string> Bonuses)? SetText(string setId)
    {
        var i = Shown?.Sets.ToList().FindIndex(p => p.SetId == setId) ?? -1;
        return i < 0 ? null : (_sets[i].Header.Text, _sets[i].Bonuses.Select(b => b.Text).ToList());
    }

    public void Show(RuneBoardShown shown, RuneBoard board, IReadOnlyList<RuneSkillTotal> totals)
    {
        Shown = shown;
        ShownTotals = totals;
        var catalog = board.Inventory.Catalog;
        for (var i = 0; i < shown.Slots.Count; i++)
        {
            if (i == _slots.Count) AddSlot(i);
            var row = shown.Slots[i];
            var nodes = _slots[i];
            nodes.Label.Text = $"{i + 1}: {SlotLine(row, catalog, board)}";
            nodes.Label.Modulate = row.Shown switch
            {
                RuneSlotShown.Counts => Colors.White,
                RuneSlotShown.Empty => Dim,
                _ => new Color(1f, 0.7f, 0.5f),
            };
            nodes.Remove.Visible = row.Item is not null;
            nodes.Remove.Disabled = row.Remove != ItemRefusal.None;
            nodes.Remove.TooltipText = nodes.Remove.Disabled ? Refusal(row.Remove) : "Back into the inventory";
            // A run locks every row: the header line says so once instead.
            nodes.Reason.Visible = nodes.Remove.Visible && nodes.Remove.Disabled && row.Remove != ItemRefusal.RunActive;
            nodes.Reason.Text = nodes.Reason.Visible ? $"Can't remove: {Refusal(row.Remove)}." : "";
            nodes.Box.Visible = true;
        }
        for (var i = shown.Slots.Count; i < _slots.Count; i++) _slots[i].Box.Visible = false;

        for (var i = 0; i < totals.Count; i++)
        {
            if (i == _totals.Count)
            {
                var label = Line($"Total{i + 1}");
                label.AddThemeFontSizeOverride("font_size", 13);
                _totals.Add(label);
                _totalBox.AddChild(label);
            }
            var total = totals[i];
            _totals[i].Text = $"{SkillCatalog.Current.NameOf(total.SkillId)}: {TotalStatsText(total)}";
            _totals[i].Modulate = total.AnyCapped ? new Color(1f, 0.7f, 0.5f) : Colors.White;
            _totals[i].Visible = true;
        }
        for (var i = totals.Count; i < _totals.Count; i++) _totals[i].Visible = false;
        _noTotals.Visible = totals.Count == 0;

        for (var i = 0; i < shown.InventoryRunes.Count; i++)
        {
            if (i == _inventory.Count) AddInventoryRow(i);
            var row = shown.InventoryRunes[i];
            var nodes = _inventory[i];
            nodes.Label.Text = RuneLine(row.Item, row.Rune, catalog);
            nodes.Place.Disabled = row.Place != ItemRefusal.None;
            nodes.Place.TooltipText = nodes.Place.Disabled ? Refusal(row.Place) : "Into the first free board slot";
            nodes.Reason.Visible = nodes.Place.Disabled && row.Place != ItemRefusal.RunActive;
            nodes.Reason.Text = nodes.Reason.Visible ? $"Can't place: {Refusal(row.Place)}." : "";
            nodes.Box.Visible = true;
        }
        for (var i = shown.InventoryRunes.Count; i < _inventory.Count; i++) _inventory[i].Box.Visible = false;
        _noRunes.Visible = shown.InventoryRunes.Count == 0;
        LockedLine.Visible = shown.Slots.Any(r => r.Remove == ItemRefusal.RunActive) || shown.InventoryRunes.Any(r => r.Place == ItemRefusal.RunActive);

        for (var i = 0; i < shown.Sets.Count; i++)
        {
            if (i == _sets.Count) AddSet(i);
            var set = shown.Sets[i];
            var nodes = _sets[i];
            nodes.Header.Text = $"{set.Name}: {set.Count} counted";
            for (var b = 0; b < nodes.Bonuses.Count; b++)
            {
                var bonus = b < set.Bonuses.Count ? set.Bonuses[b] : null;
                nodes.Bonuses[b].Visible = bonus is not null;
                if (bonus is null) continue;
                nodes.Bonuses[b].Text = $"{bonus.Pieces} pieces: {StatsText(bonus.Bonus)}{(bonus.Reached ? " (reached)" : "")}";
                nodes.Bonuses[b].Modulate = bonus.Reached ? Reached : Dim;
            }
            nodes.Box.Visible = true;
        }
        for (var i = shown.Sets.Count; i < _sets.Count; i++) _sets[i].Box.Visible = false;
        _noSets.Visible = shown.Sets.Count == 0;
    }

    /// <summary>Placeholder text for a board refusal (PROVENANCE.md).</summary>
    public static string Refusal(ItemRefusal refusal) => refusal switch
    {
        ItemRefusal.RunActive => InventoryWindow.NotDuringRunText,
        ItemRefusal.SkillOnBoard => "the board already holds a rune for that skill",
        ItemRefusal.BoardFull => "every board slot is taken",
        ItemRefusal.LevelTooLow => "level too low",
        ItemRefusal.InventoryFull => "the inventory is full",
        ItemRefusal.NotRune => "only runes go on the board",
        ItemRefusal.EmptySlot => "the slot is empty",
        var other => other.ToString(),
    };

    /// <summary>A runed skill's capped percents, each marked " (capped)" when the rune and set cap cut it (placeholder text).</summary>
    public static string TotalStatsText(RuneSkillTotal total)
    {
        var parts = total.Parts.Select(p => p.Kind switch
        {
            SkillPercentKind.Damage => $"damage +{p.Percent}%",
            SkillPercentKind.MpCostCut => $"MP cost -{p.Percent}%",
            _ => $"cooldown -{p.Percent}%",
        } + (p.Capped ? " (capped)" : "")).ToList();
        return parts.Count == 0 ? "no stat change" : string.Join(", ", parts);
    }

    /// <summary>
    /// The line shown while a run locks the board. The window places it outside the tab's scrolling area, so it stays in view
    /// beside the disabled buttons however far the list is scrolled; hidden while the tree tab shows.
    /// </summary>
    public Label LockedLine { get; } = new() { Name = "Locked", Text = "The board is locked during a dungeon run.", Visible = false, Modulate = new Color(1f, 0.7f, 0.5f) };

    /// <summary>The locked line's text while it shows, else "".</summary>
    public string LockedText => LockedLine.Visible ? LockedLine.Text : "";

    /// <summary>What a stat change does, for example "damage +3%, cooldown -3%"; "no stat change" for none (placeholder text).</summary>
    public static string StatsText(ItemStats stats)
    {
        var parts = new List<string>();
        if (stats.SkillDamagePercent != 0) parts.Add($"damage +{stats.SkillDamagePercent}%");
        if (stats.SkillMpCostCutPercent != 0) parts.Add($"MP cost -{stats.SkillMpCostCutPercent}%");
        if (stats.SkillCooldownCutPercent != 0) parts.Add($"cooldown -{stats.SkillCooldownCutPercent}%");
        if (stats.MaxMp != 0) parts.Add($"max MP +{stats.MaxMp}");
        // Named ends, not "+30 to +20", which reads like a range going down.
        if (stats.WrathRollMinAdd != 0 || stats.WrathRollMaxAdd != 0) parts.Add($"Wrath roll low end +{stats.WrathRollMinAdd}, high end +{stats.WrathRollMaxAdd}");
        return parts.Count == 0 ? "no stat change" : string.Join(", ", parts);
    }

    /// <summary>
    /// A rune's line: its name and rarity, its skill, its stats at that rarity, and what it does to the skill's hits (a Rare or
    /// Epic change, or the Mythic variant's name and description). Placeholder text.
    /// </summary>
    public static string RuneLine(ItemInstance item, RuneData rune, ItemCatalog catalog)
    {
        var name = catalog.TryGet(item.DefinitionId, out var definition) && definition.Name.Length > 0 ? definition.Name : item.DefinitionId;
        var line = $"{name} ({item.Rarity}) · {SkillCatalog.Current.NameOf(rune.SkillId)} · {StatsText(rune.StatsAt(item.Rarity))}";
        // From the checked data: a Mythic variant refused at load falls back to Epic's change, and so does its line.
        if (LootSession.RuneSkills.SkillAt(item.DefinitionId, item.Rarity)?.Rune is not { } resolved) return line;
        if (resolved.Change is { } change) return $"{line} · {ChangeText(change)}";
        var (variantName, description) = ItemLibrary.Current.VariantTexts.GetValueOrDefault(item.DefinitionId);
        if (string.IsNullOrEmpty(variantName)) variantName = SkillCatalog.Current.NameOf(rune.SkillId);
        return string.IsNullOrEmpty(description) ? $"{line} · becomes {variantName}" : $"{line} · becomes {variantName}: {description}";
    }

    /// <summary>A Rare or Epic hit change, for example "hitboxes x1.15, launch +0.1" (placeholder text).</summary>
    public static string ChangeText(Combat.Skills.SkillModifier change)
    {
        var parts = new List<string>();
        if (change.ExtraHits.Count > 0) parts.Add(change.ExtraHits.Count == 1 ? "1 extra hit" : $"{change.ExtraHits.Count} extra hits");
        if (change.HitboxScale != 1f) parts.Add($"hitboxes x{change.HitboxScale.ToString("0.##", CultureInfo.InvariantCulture)}");
        if (change.LaunchHeightFactorAdd != 0f) parts.Add($"launch +{change.LaunchHeightFactorAdd.ToString("0.##", CultureInfo.InvariantCulture)}");
        if (change.PullIn is not null) parts.Add("pulls enemies in");
        return parts.Count == 0 ? "changes its hits" : string.Join(", ", parts);
    }

    private static string SlotLine(RuneBoardSlotRow row, ItemCatalog catalog, RuneBoard board)
    {
        if (row.Item is not { } item) return "empty";
        if (row.Rune is not { } rune) return $"{item.DefinitionId} (unknown rune: does nothing)";
        var line = RuneLine(item, rune, catalog);
        return row.Shown switch
        {
            RuneSlotShown.Counts => line,
            RuneSlotShown.SkillNotLearned => $"{line} · does nothing: {SkillCatalog.Current.NameOf(rune.SkillId)} not learned",
            RuneSlotShown.LevelTooLow => $"{line} · does nothing: needs level {(catalog.TryGet(item.DefinitionId, out var d) ? d.RequiredLevel : 0)} (level {board.Level})",
            _ => $"{line} · does nothing",
        };
    }

    private static Label Header(string text)
    {
        var label = new Label { Name = text.Replace(' ', '_'), Text = text };
        label.AddThemeColorOverride("font_color", Gold);
        return label;
    }

    private void AddSlot(int i)
    {
        var nodes = new SlotNodes(i);
        var slot = i;
        nodes.Remove.Pressed += () => RemovePressed?.Invoke(slot);
        _slots.Add(nodes);
        _slotBox.AddChild(nodes.Box);
    }

    private void AddInventoryRow(int i)
    {
        var nodes = new InventoryNodes(i);
        var index = i;
        nodes.Place.Pressed += () =>
        {
            if (Shown is { } shown && index < shown.InventoryRunes.Count) PlacePressed?.Invoke(shown.InventoryRunes[index].InventorySlot);
        };
        _inventory.Add(nodes);
        _inventoryBox.AddChild(nodes.Box);
    }

    private void AddSet(int i)
    {
        var nodes = new SetNodes(i);
        _sets.Add(nodes);
        _setBox.AddChild(nodes.Box);
    }

    private static Label Line(string name) =>
        new() { Name = name, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    private sealed class SlotNodes
    {
        public SlotNodes(int i)
        {
            Box = new VBoxContainer { Name = $"Slot{i + 1}" };
            var line = new HBoxContainer { Name = "Line" };
            Label = Line("Label");
            Label.AddThemeFontSizeOverride("font_size", 13);
            line.AddChild(Label);
            line.AddChild(Remove);
            Box.AddChild(line);
            Reason = new Label { Name = "Reason", Visible = false, Modulate = new Color(1f, 0.7f, 0.5f) };
            Reason.AddThemeFontSizeOverride("font_size", 12);
            Box.AddChild(Reason);
        }

        public VBoxContainer Box { get; }

        public Label Label { get; }

        public Label Reason { get; }

        public Button Remove { get; } = new() { Name = "Remove", Text = "Remove", FocusMode = Control.FocusModeEnum.None };
    }

    private sealed class InventoryNodes
    {
        public InventoryNodes(int i)
        {
            Box = new VBoxContainer { Name = $"Rune{i + 1}" };
            var line = new HBoxContainer { Name = "Line" };
            Label = Line("Label");
            Label.AddThemeFontSizeOverride("font_size", 13);
            line.AddChild(Label);
            line.AddChild(Place);
            Box.AddChild(line);
            Reason = new Label { Name = "Reason", Visible = false, Modulate = new Color(1f, 0.7f, 0.5f) };
            Reason.AddThemeFontSizeOverride("font_size", 12);
            Box.AddChild(Reason);
        }

        public VBoxContainer Box { get; }

        public Label Label { get; }

        public Label Reason { get; }

        public Button Place { get; } = new() { Name = "Place", Text = "Place", FocusMode = Control.FocusModeEnum.None };
    }

    private sealed class SetNodes
    {
        public SetNodes(int i)
        {
            Box = new VBoxContainer { Name = $"Set{i + 1}" };
            Header = new Label { Name = "Header" };
            Box.AddChild(Header);
            for (var b = 0; b < RuneSetData.Pieces.Count; b++)
            {
                var bonus = new Label { Name = $"Bonus{b + 1}" };
                bonus.AddThemeFontSizeOverride("font_size", 13);
                Bonuses.Add(bonus);
                Box.AddChild(bonus);
            }
        }

        public VBoxContainer Box { get; }

        public Label Header { get; }

        public List<Label> Bonuses { get; } = [];
    }
}
