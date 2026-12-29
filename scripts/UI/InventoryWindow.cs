using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Items;
using Ashgate.Online;
using Ashgate.Online.Requests;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The inventory window on I (<see cref="InputActions.Inventory"/>): the local player's inventory grid, the equipment
/// slots, the selected item's stats, and the worn gear's totals after the gear caps with the perfect-guard Wrath roll. Click an
/// item to select it; Equip, Unequip, Drop (to the floor at the player's feet, shown through <see cref="GroundDrops.Show"/>; refused
/// once the run has failed or a run end panel is open, since leaving the dungeon clears the floor), Split and Enhance (gear,
/// outside a dungeon run, rolled on the player's one enhancement generator for the session)
/// act on the selection, Drop and Split on the count in the count box. No drag and drop. It is a <see cref="GatedPanel"/>: while
/// open the cursor shows and gameplay reads no input. I or Esc closes it. It never opens over the skill window, nor the skill
/// window over it. Every action is a request (<see cref="OwnRequests"/>): in town the server decides and the window shows its
/// state once it arrives; offline a local handler runs the same rules. Drop is refused in town. The player's pending reward
/// chests (every chest not opened on the results panel) are counted under the bag and open from there, the oldest that fits
/// first. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class InventoryWindow : GatedPanel
{
    public const string Group = "inventory_window";

    private const float PanelWidth = 980f;
    private const float ScreenMargin = 24f;
    private const int GridColumns = 6;

    private static readonly Color Dim = new(0.6f, 0.6f, 0.65f);
    private static readonly Color Gold = new(0.85f, 0.8f, 0.6f);
    private static readonly Color Amber = new(1f, 0.7f, 0.5f);

    private readonly Control _root = new() { Name = "Root" };
    private readonly GridContainer _grid = new() { Name = "Grid", Columns = GridColumns };
    private readonly VBoxContainer _wornBox = new() { Name = "Worn" };
    private readonly List<Button> _bagButtons = [];
    private readonly List<Button> _wornButtons = [];
    private (PlayerItems?, int, int, int, long?, ItemTotals?, (int, int), int, bool, bool, (bool, bool), bool) _shownState;

    /// <summary>"N of M slots free".</summary>
    public Label SlotsLabel { get; } = new() { Name = "Slots" };

    /// <summary>The worn gear's totals after the gear caps, each capped kind marked.</summary>
    public Label TotalsLabel { get; } = new() { Name = "Totals", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The perfect-guard Wrath roll's range now (gear, passives and runes, after the caps).</summary>
    public Label WrathLabel { get; } = new() { Name = "Wrath", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The selected item: name, rarity, kind, what it needs and its stats; "Select an item." with none.</summary>
    public Label Details { get; } = new() { Name = "Details", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>Why the selected item can't be equipped (or taken off) now, else hidden.</summary>
    public Label Reason { get; } = new() { Name = "Reason", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The window's answer to the last action (what changed, or why nothing did).</summary>
    public Label Message { get; } = new() { Name = "Message", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    public Button EquipButton { get; } = new() { Name = "Equip", Text = "Equip", FocusMode = Control.FocusModeEnum.None };

    public Button UnequipButton { get; } = new() { Name = "Unequip", Text = "Unequip", FocusMode = Control.FocusModeEnum.None };

    public Button DropButton { get; } = new() { Name = "Drop", Text = "Drop", FocusMode = Control.FocusModeEnum.None };

    public Button SplitButton { get; } = new() { Name = "Split", Text = "Split", FocusMode = Control.FocusModeEnum.None };

    /// <summary>One enhancement attempt on the selected gear; disabled with its reason as the tooltip when it would be refused.</summary>
    public Button EnhanceButton { get; } = new() { Name = "Enhance", Text = "Enhance", FocusMode = Control.FocusModeEnum.None };

    /// <summary>For selected gear: its level, the next attempt's chance and cost, the materials held and what a failure costs; else hidden.</summary>
    public Label EnhanceInfo { get; } = new() { Name = "EnhanceInfo", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>What an attempt on the selected item would be now, or null with nothing selected.</summary>
    public EnhanceOffer? Offer { get; private set; }

    public Button CloseButton { get; } = new() { Name = "Close", Text = "Close", FocusMode = Control.FocusModeEnum.None };

    /// <summary>How many of the selected stack Drop and Split take (1 to the stack).</summary>
    public SpinBox CountBox { get; } = new() { Name = "Count", MinValue = 1, MaxValue = 1, Value = 1, Rounded = true, Editable = false };

    /// <summary>"Pending chests: N", and why none can be opened now.</summary>
    public Label ChestsLabel { get; } = new() { Name = "PendingChests", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>Opens the oldest pending reward chest that fits into the inventory.</summary>
    public Button OpenChestButton { get; } = new() { Name = "OpenChest", Text = "Open chest", FocusMode = Control.FocusModeEnum.None };

    private (PendingChests?, int, int, bool, int, int) _chestState;

    /// <summary>How many stored items the town keeps aside past the game data's slot counts; hidden with none.</summary>
    public Label KeptAsideLabel { get; } = new() { Name = "KeptAside", Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The kept-aside line (placeholder text): stored items kept, not shown, because the data has fewer slots now.</summary>
    public static string KeptAsideText(int count) =>
        count == 1 ? "1 stored item is kept aside: the game data has no slot for it now."
            : $"{count} stored items are kept aside: the game data has no slot for them now.";

    /// <summary>The window's panel, which must fit the screen.</summary>
    public PanelContainer Panel { get; } = new() { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Stop };

    /// <summary>The selected item's id (in the inventory or worn), or null.</summary>
    public long? SelectedId { get; private set; }

    /// <summary>What the window last showed, or null before it was shown.</summary>
    public InventoryShown? Shown { get; private set; }

    /// <summary>True when an inventory window in <paramref name="tree"/> is open.</summary>
    public static bool IsOpenIn(SceneTree tree) => tree.GetFirstNodeInGroup(Group) is InventoryWindow { IsOpen: true };

    /// <summary>The button of inventory slot <paramref name="slot"/> (0-based), or null.</summary>
    public Button? BagButton(int slot) => slot >= 0 && slot < _bagButtons.Count ? _bagButtons[slot] : null;

    /// <summary>The button of equipment slot <paramref name="slot"/>, or null.</summary>
    public Button? WornButton(string slot)
    {
        var i = Shown?.Worn.ToList().FindIndex(w => w.Slot == slot) ?? -1;
        return i < 0 || i >= _wornButtons.Count ? null : _wornButtons[i];
    }

    private static PlayerController? Player => PlayerController.Local;

    private static PlayerItems? Items => Player?.Items;

    public override void _Ready()
    {
        Layer = 86; // as the skill window: over the revive (80) and results (85) panels, under the system menu (90) and the dev console (100)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!@event.IsActionPressed(InputActions.Inventory) || @event.IsEcho()) return;
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return;
        if (IsOpen && !IsTop) return;
        if (IsOpen) Close();
        else Open();
        GetViewport().SetInputAsHandled();
    }

    public override void _Input(InputEvent @event)
    {
        // Handled here, before the system menu's unhandled Esc, so one Esc closes the window and no more.
        if (!IsOpen || !IsTop || @event.IsEcho() || !SystemMenu.IsToggle(@event)) return;
        Close();
        GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        if (!IsOpen) return;
        if (Items is null)
        {
            Close();
            return;
        }
        // A press refused while the skill window's request was out: that answer redraws only the skill window.
        if (OwnRequests.Pending == 0 && Message.Text == RequestText.WaitingText) Message.Text = "";
        Refresh();
    }

    protected override bool CanOpen() => !SystemMenu.IsOpenIn(GetTree()) && !SkillWindow.IsOpenIn(GetTree()) && Items is not null;

    protected override void ShowPanel(bool shown)
    {
        _root.Visible = shown;
        if (!shown) return;
        SelectedId = null;
        Message.Text = "";
        Redraw();
    }

    protected override void OnClosed()
    {
        foreach (var node in GetTree().GetNodesInGroup(ThirdPersonCamera.Group))
            if (node is ThirdPersonCamera camera) camera.Recapture();
    }

    /// <summary>Redraws everything now, changed or not.</summary>
    public void Redraw()
    {
        _shownState = default;
        _chestState = default;
        Refresh();
    }

    /// <summary>
    /// Asks to open the oldest pending reward chest that fits into the inventory (the rules decide; when none fits, the oldest's
    /// refusal is shown) and says what it held or why it stayed shut.
    /// </summary>
    public void OpenOldestChest()
    {
        if (Items is not { } items) return;
        var catalog = items.Inventory.Catalog;
        Request(new OpenChestRequest(null), answer =>
        {
            _chestRefusal = null;
            if (answer.Done) Message.Text = $"Chest opened: {RunResultsPanel.ContentsText(answer.Result.Opened, catalog)}.";
            else if (answer.Refusal == RequestRefusal.NoSuchChest) Message.Text = "No chest is waiting.";
            else if (answer.Refusal == RequestRefusal.InventoryFull && Items is { } now)
            {
                // The server says InventoryFull whenever no chest fits; the free slots tell a full bag from too few of them. The
                // notice goes to the chat; the chest line keeps the reason until the bag changes.
                Message.Text = "";
                ChatWindow.SystemLine(GetTree(), now.Inventory.FreeSlots == 0 ? FullBagNoticeText : NoRoomNoticeText);
                _chestRefusal = (now, now.Inventory.Revision, RoomReason(now));
            }
            else if (answer is { Refusal: RequestRefusal.ItemFrozen, Result.Freeze: FreezeReason.Trade })
                Message.Text = $"The chest stays shut: {RequestText.ChestStackOfferedText}.";
            else Message.Text = $"The chest stays shut: {ItemReason(answer)}.";
        });
    }

    /// <summary>The chat notice for a chest that doesn't fit a full bag (placeholder text; SR 2026-12-23: "the inventory has no space, clean it").</summary>
    public const string FullBagNoticeText = "The inventory has no space for the chest. Clean it up to open the chest.";

    /// <summary>The chat notice when the bag has a free slot or two but no waiting chest fits (placeholder text).</summary>
    public const string NoRoomNoticeText = "Not enough free inventory slots for any waiting chest. Clean the inventory up to open one.";

    // Online the chests' contents never reach the client: a refusal for room stands for them until the bag changes. Other
    // refusals (a freeze, the rate limit) lift without a new state, so they show only in the message.
    private (PlayerItems Items, int Revision, string Reason)? _chestRefusal;

    private static string RoomReason(PlayerItems items) => items.Inventory.FreeSlots == 0 ? Refusal(ItemRefusal.InventoryFull) : NoRoomForChestText;

    /// <summary>Selects the item in inventory slot <paramref name="slot"/> (0-based); selecting it again clears the selection.</summary>
    public void SelectBag(int slot)
    {
        if (Items is not { } items || slot < 0 || slot >= items.Inventory.Slots.Count || items.Inventory.Slots[slot] is not { } item) return;
        Select(item);
    }

    /// <summary>Selects the item worn in <paramref name="slot"/>; selecting it again clears the selection.</summary>
    public void SelectWorn(string slot)
    {
        if (Items?.Equipment.In(slot) is { } item) Select(item);
    }

    private void Select(ItemInstance item)
    {
        SelectedId = SelectedId == item.Id ? null : item.Id;
        CountBox.MaxValue = Mathf.Max(1, item.Count);
        SetCount(item.Count);
        Message.Text = "";
        Redraw();
    }

    /// <summary>Asks to wear the selected inventory item and says what happened.</summary>
    public void EquipSelected()
    {
        if (Items is not { } items || BagSlotOf(items) is not { } slot) return;
        var item = items.Inventory.Slots[slot]!;
        var name = NameOf(items, item);
        var slotName = SlotName(Definition(items, item)?.Slot ?? "");
        Request(new EquipRequest(item.Id), answer => Message.Text = answer.Done
            ? $"{name} is worn ({slotName})."
            : $"{name} can't be worn: {ItemReason(answer)}.");
    }

    /// <summary>Asks to take the selected worn item off into the inventory and says what happened.</summary>
    public void UnequipSelected()
    {
        if (Items is not { } items || WornSlotOf(items) is not { } slot) return;
        var item = items.Equipment.In(slot)!;
        var name = NameOf(items, item);
        Request(new UnequipRequest(item.Id), answer => Message.Text = answer.Done
            ? $"{name} is back in the inventory."
            : $"{name} can't be taken off: {ItemReason(answer)}.");
    }

    /// <summary>Asks to drop the count box's number of the selected inventory item at the player's feet and says what happened.</summary>
    public void DropSelected()
    {
        if (Items is not { } items || BagSlotOf(items) is not { } slot) return;
        var item = items.Inventory.Slots[slot]!;
        var name = NameOf(items, item);
        // Text typed into the count box counts only once applied, and the buttons never take focus from it.
        CountBox.Apply();
        var count = Mathf.Clamp((int)CountBox.Value, 1, item.Count);
        Request(new DropRequest(item.Id, count), answer =>
        {
            Message.Text = answer.Done
                ? $"{name}{(count > 1 ? $" x{count}" : "")} is on the floor."
                : $"{name} can't be dropped: {ItemReason(answer)}.";
            if (Items is { } now) ResetCount(now);
        });
    }

    /// <summary>Asks to split the count box's number off the selected stack into the first free slot and says what happened.</summary>
    public void SplitSelected()
    {
        if (Items is not { } items || BagSlotOf(items) is not { } slot) return;
        var item = items.Inventory.Slots[slot]!;
        var name = NameOf(items, item);
        CountBox.Apply();
        var count = (int)CountBox.Value;
        Request(new SplitRequest(item.Id, count), answer =>
        {
            Message.Text = answer.Done ? $"{count} {name} split into slot {answer.Result.Slot + 1}."
                : answer.Refusal == RequestRefusal.BadCount ? $"{name} can't be split: {SplitCountText}."
                : $"{name} can't be split: {ItemReason(answer)}.";
            if (Items is { } now) ResetCount(now);
        });
    }

    /// <summary>
    /// Asks for one enhancement attempt on the selected gear, in the inventory or worn, paid from the inventory and rolled on the
    /// player's enhancement generator for the session (<see cref="ItemSession.EnhancementOf"/>), and says what happened.
    /// </summary>
    public void EnhanceSelected()
    {
        if (Items is not { } items || SelectedItem(items) is not { } item) return;
        var name = NameOf(items, item);
        var material = MaterialName(items.Inventory.Catalog);
        Request(new EnhanceRequest(item.Id), answer => Message.Text = answer.Result.Enhance is { } outcome
            ? EnhanceResultText(name, outcome, material)
            : $"{name} can't be enhanced: {RequestText.Enhance(answer.Refusal, answer.Result.Freeze, TradeWindow.In(GetTree())?.Offered(item.Id) ?? false)}.");
    }

    /// <summary>
    /// Sends <paramref name="request"/> (<see cref="OwnRequests"/>): <paramref name="shown"/> sets the message from the answer,
    /// which online comes once the server's new state is shown, and the window redraws.
    /// </summary>
    private void Request(PlayerRequest request, System.Action<OwnRequests.Answer> shown)
    {
        if (Player is not { } player) return;
        // One request at a time: a second press would act again on the state the first one is about to change.
        if (OwnRequests.Pending > 0)
        {
            Message.Text = RequestText.WaitingText;
            return;
        }
        var sent = OwnRequests.Send(player, request, new OwnRequests.LocalFacts(RunActive, FloorClosing), answer =>
        {
            shown(answer);
            Redraw();
        });
        Message.Text = !sent ? RequestText.NotSentText : OwnRequests.Pending > 0 ? RequestText.WaitingText : Message.Text;
        Redraw();
    }

    private static string ItemReason(OwnRequests.Answer answer) => RequestText.Item(answer.Refusal, answer.Result.Freeze, Refusal);

    /// <summary>What an attempt the server made did (placeholder text).</summary>
    public static string EnhanceResultText(string name, EnhanceOutcome outcome, string material)
    {
        var text = outcome.Succeeded ? $"success, now +{outcome.LevelAfter}"
            : outcome.LevelAfter < outcome.LevelBefore ? $"failed, drops to +{outcome.LevelAfter}" : $"failed, stays +{outcome.LevelAfter}";
        return $"{name} +{outcome.LevelBefore} to +{outcome.LevelBefore + 1}: {text}. Used {outcome.MaterialsUsed} {material}.";
    }

    /// <summary>What an attempt did (placeholder text).</summary>
    public static string EnhanceResultText(string name, EnhanceResult result, string material)
    {
        if (!result.Attempted) return $"{name} can't be enhanced: {EnhanceRefusalText(result.Refusal)}.";
        return EnhanceResultText(name, EnhanceOutcome.From(result), material);
    }

    /// <summary>Added to the enhance line when the item's levels add only the Wrath roll and the gauge is locked (placeholder text).</summary>
    public const string WrathOnlyLockedNote = " · adds only the Wrath roll, locked until you choose an advanced class";

    /// <summary>
    /// The enhance line for selected gear (placeholder text). <paramref name="wrathLocked"/>: the item's levels add only the Wrath
    /// roll and the gauge is locked.
    /// </summary>
    public static string EnhanceInfoText(EnhanceOffer offer, string material, bool wrathLocked = false) => offer.Refusal switch
    {
        EnhanceRefusal.MaxLevel => $"Enhance: +{offer.Level} is the highest level.",
        EnhanceRefusal.NoChance => $"Enhance: no chance to reach +{offer.Level + 1}.",
        _ => $"Enhance +{offer.Level} to +{offer.Level + 1}: {offer.ChancePercent}% chance · costs {offer.Materials} {material} (you have {offer.MaterialsHeld}) · "
            + (offer.FailureLosesLevel ? $"a failure drops it to +{offer.LevelOnFailure}" : $"a failure keeps +{offer.Level}")
            + (wrathLocked ? WrathOnlyLockedNote : ""),
    };

    /// <summary>Placeholder text for an enhancement refusal (PROVENANCE.md); the run gate shares the rune board's text.</summary>
    public static string EnhanceRefusalText(EnhanceRefusal refusal) => refusal switch
    {
        EnhanceRefusal.DuringRun => NotDuringRunText,
        EnhanceRefusal.MaxLevel => "already at the highest level",
        EnhanceRefusal.NoChance => "no chance to reach the next level",
        EnhanceRefusal.NotEnoughMaterials => "not enough enhancement materials",
        EnhanceRefusal.NotGear => "only gear can be enhanced",
        EnhanceRefusal.UnknownMaterial => "the enhancement material is missing from the item data",
        EnhanceRefusal.EmptySlot or EnhanceRefusal.NoSuchSlot => "the slot is empty",
        EnhanceRefusal.UnknownEquipmentSlot => "it has no equipment slot",
        EnhanceRefusal.UnknownItem => "unknown item",
        var other => other.ToString(),
    };

    /// <summary>
    /// The run gate's one text, for the rune board's <see cref="ItemRefusal.RunActive"/> and enhancement's
    /// <see cref="EnhanceRefusal.DuringRun"/> (placeholder).
    /// </summary>
    public const string NotDuringRunText = "not during a dungeon run";

    /// <summary>
    /// Enhancing is refused from the moment the dungeon run starts until its scene is left, the results panel included (M6 plan,
    /// assumption 11: outside a run only).
    /// </summary>
    private static bool RunActive => DungeonRun.Current?.Run is not null;

    private static string MaterialName(ItemCatalog catalog) =>
        catalog.TryGet(catalog.Enhancement.MaterialId, out var material) && material.Name.Length > 0 ? material.Name : catalog.Enhancement.MaterialId;

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private ItemInstance? SelectedItem(PlayerItems items) =>
        BagSlotOf(items) is { } slot ? items.Inventory.Slots[slot] : WornSlotOf(items) is { } worn ? items.Equipment.In(worn) : null;

    /// <summary>After a drop or split the count box offers the selected stack's new size, all of it.</summary>
    private void ResetCount(PlayerItems items)
    {
        if (BagSlotOf(items) is not { } slot) return;
        var count = items.Inventory.Slots[slot]!.Count;
        CountBox.MaxValue = Mathf.Max(1, count);
        SetCount(count);
    }

    /// <summary>
    /// Keeps the count box's range on the selected stack, which can change while it stays selected (a chest opened into it): a
    /// count at the whole stack follows it, a count above the new size drops to it, any other count stays.
    /// </summary>
    private void FollowStack(int count)
    {
        var max = Mathf.Max(1, count);
        var oldMax = (int)CountBox.MaxValue;
        if (oldMax == max) return;
        // A count typed but not committed yet stays: Drop and Split apply it. Only the range follows, if that clamps nothing.
        if (TypedCount() != (int)CountBox.Value && (int)CountBox.Value <= max && TypedCount() <= max)
        {
            var typed = CountBox.GetLineEdit().Text;
            CountBox.MaxValue = max;
            CountBox.GetLineEdit().Text = typed;
            return;
        }
        var value = (int)CountBox.Value >= oldMax || (int)CountBox.Value > max ? max : (int)CountBox.Value;
        // No value signal: this runs inside a redraw, and the signal would redraw again. Lowering the max first would clamp with one.
        if (max < oldMax) CountBox.SetValueNoSignal(value);
        CountBox.MaxValue = max;
        CountBox.SetValueNoSignal(value);
        CountBox.GetLineEdit().Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Sets the count box and its text together: Drop and Split apply the text first, and the box may redraw its text only later,
    /// so a count set without its text would be overwritten by the old one.
    /// </summary>
    public void SetCount(int count)
    {
        CountBox.Value = count;
        CountBox.GetLineEdit().Text = ((int)CountBox.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// True once the floor is about to go: a run end panel is open, or the run has failed (its panel shows after a beat, and a
    /// failed run offers only Return).
    /// </summary>
    private static bool FloorClosing => RunEndPanel.AnyOpen || DungeonRun.Current?.Run?.Outcome == RunOutcome.Failed;

    /// <summary>The count box's text as a number when it is one, else its value: typed text reaches the value only on Enter.</summary>
    private int TypedCount() =>
        int.TryParse(CountBox.GetLineEdit().Text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n : (int)CountBox.Value;

    private const string SplitCountText = "choose a count that leaves at least one in the stack";

    /// <summary>The Wrath line before the advanced branch unlocks the gauge (placeholder text).</summary>
    public const string WrathLockedText = "Perfect-guard Wrath roll: Wrath gauge locked";

    /// <summary>Placeholder text for an inventory or equipment refusal (PROVENANCE.md).</summary>
    public static string Refusal(ItemRefusal refusal) => refusal switch
    {
        ItemRefusal.NotGear => "only gear can be worn",
        ItemRefusal.LevelTooLow => "level too low",
        ItemRefusal.InventoryFull => "the inventory is full",
        ItemRefusal.ThrowLimit => "too many of your drops already lie in this area",
        ItemRefusal.NoGroundHere => "there is no floor here to drop it on",
        ItemRefusal.BadCount => "choose a count from 1 to the stack",
        ItemRefusal.EmptySlot => "the slot is empty",
        ItemRefusal.UnknownEquipmentSlot => "it has no equipment slot",
        ItemRefusal.UnknownItem => "unknown item",
        ItemRefusal.RunActive => NotDuringRunText,
        var other => other.ToString(),
    };

    /// <summary>An equipment slot id as shown, for example "off_hand" as "Off hand" (placeholder text).</summary>
    public static string SlotName(string slot) =>
        string.IsNullOrEmpty(slot) ? "no slot" : char.ToUpperInvariant(slot[0]) + slot[1..].Replace('_', ' ');

    /// <summary>The perfect-guard roll line, each end its Wrath cap cut marked " (capped)" (placeholder text).</summary>
    public static string WrathText((int Min, int Max) range, (bool Low, bool High) capped) =>
        $"Perfect-guard Wrath roll now: {range.Min}{(capped.Low ? " (capped)" : "")} to {range.Max}{(capped.High ? " (capped)" : "")} (with passives and runes, after caps)";

    /// <summary>The worn gear's totals, each value the gear caps cut marked " (capped)" (placeholder text).</summary>
    public static string TotalsText(GearTotals totals)
    {
        var c = totals.Capped;
        static string Mark(bool capped) => capped ? " (capped)" : "";
        return $"Max MP +{c.MaxMp}{Mark(totals.MaxMpCapped)} · skill damage +{c.SkillDamagePercent}%{Mark(totals.DamageCapped)} · "
            + $"MP cost -{c.SkillMpCostCutPercent}%{Mark(totals.MpCostCapped)} · cooldown -{c.SkillCooldownCutPercent}%{Mark(totals.CooldownCapped)} · "
            + $"Wrath roll +{c.WrathRollMinAdd} low, +{c.WrathRollMaxAdd} high";
    }

    private int? BagSlotOf(PlayerItems items)
    {
        if (SelectedId is not { } id) return null;
        var slots = items.Inventory.Slots;
        for (var i = 0; i < slots.Count; i++)
            if (slots[i]?.Id == id) return i;
        return null;
    }

    private string? WornSlotOf(PlayerItems items)
    {
        if (SelectedId is not { } id) return null;
        foreach (var slot in items.Equipment.SlotIds)
            if (items.Equipment.In(slot)?.Id == id) return slot;
        return null;
    }

    private static ItemData? Definition(PlayerItems items, ItemInstance item) =>
        items.Inventory.Catalog.TryGet(item.DefinitionId, out var definition) ? definition : null;

    private static string NameOf(PlayerItems items, ItemInstance item) =>
        Definition(items, item) is { Name.Length: > 0 } definition ? definition.Name : item.DefinitionId;

    private static bool WrathUnlocked(PlayerController player) => player.SkillProgress?.Wrath.Gauge.IsUnlocked == true;

    public static Color RarityColor(Rarity rarity)
    {
        var c = (GroundDrops.Current?.Look ?? new DropLook()).BeamColor(rarity);
        return new Color(c.R, c.G, c.B);
    }

    /// <summary>Shows the current state; redraws only after a change to the items, the level, the selection, the totals or the count.</summary>
    private void Refresh()
    {
        if (Player is not { } player || player.Items is not { } items) return;
        // Only a level the gear hasn't taken yet is synced here (once), so Equip never shows the old level for a frame.
        SyncLevelIfBehind(player, items);
        if (SelectedId is { } id && !items.Inventory.Holds(id)) SelectedId = null;
        ShowChests(items);
        var state = (items, items.Inventory.Revision, items.Equipment.Revision, items.Equipment.Level, SelectedId, player.ItemTotals,
            player.PerfectGuardRange, TypedCount(), FloorClosing, WrathUnlocked(player), player.PerfectGuardRangeCapped, RunActive);
        if (state == _shownState) return;
        _shownState = state;

        var mp = player.SkillProgress?.User.Mp;
        var shown = InventoryView.Build(items.Equipment, mp?.Tuning.MaxMp ?? 0);
        Shown = shown;
        SlotsLabel.Text = $"{items.Inventory.FreeSlots} of {items.Inventory.Slots.Count} slots free";
        ShowBag(items, shown);
        ShowWorn(items, shown);
        TotalsLabel.Text = TotalsText(shown.Totals);
        WrathLabel.Text = WrathUnlocked(player) ? WrathText(player.PerfectGuardRange, player.PerfectGuardRangeCapped) : WrathLockedText;
        ShowSelection(items, shown);
    }

    /// <summary>Syncs the player's items once when the equipment or the board is behind the player's level; else nothing.</summary>
    internal static void SyncLevelIfBehind(PlayerController player, PlayerItems items)
    {
        if (player.SkillProgress?.Level.Level is { } level && (items.Equipment.Level != level || items.RuneBoard.Level != level)) player.SyncItems();
    }

    /// <summary>
    /// The pending chests line and the Open button, redrawn only after a change to the chests or the inventory. In town the
    /// server's chest count is shown (their contents never reach the client), and the server decides at Open which one fits.
    /// </summary>
    private void ShowChests(PlayerItems items)
    {
        var pending = items.PendingChests;
        var state = (pending, pending.Revision, items.Inventory.Revision, OwnRequests.Online, OwnRequests.ChestCount, OwnRequests.KeptAside);
        if (state == _chestState) return;
        _chestState = state;
        KeptAsideLabel.Text = KeptAsideText(OwnRequests.KeptAside);
        KeptAsideLabel.Visible = OwnRequests.KeptAside > 0;
        if (OwnRequests.Online)
        {
            var waiting = OwnRequests.ChestCount;
            var refused = waiting > 0 && _chestRefusal is { } r && ReferenceEquals(r.Items, items) && r.Revision == items.Inventory.Revision ? r.Reason : null;
            ChestsLabel.Text = waiting == 0 ? "Pending chests: none"
                : refused is null ? $"Pending chests: {waiting}"
                : $"Pending chests: {waiting} · none can be opened: {refused}";
            OpenChestButton.Disabled = waiting == 0 || refused is not null;
            OpenChestButton.TooltipText = waiting == 0 ? "No chest is waiting" : refused ?? OpenChestTip;
            return;
        }
        var count = pending.Chests.Count;
        var index = FirstOpenable(items);
        var refusal = pending.CanOpen(index, items.Inventory);
        // When none fits, room is the reason worth showing if any chest only lacks room; else the oldest's own reason.
        var forRoom = refusal != ItemRefusal.None && Enumerable.Range(0, count).Any(i => pending.CanOpen(i, items.Inventory) == ItemRefusal.InventoryFull);
        var reason = !forRoom ? Refusal(refusal) : RoomReason(items);
        ChestsLabel.Text = count == 0 ? "Pending chests: none"
            : refusal == ItemRefusal.None ? $"Pending chests: {count}"
            : $"Pending chests: {count} · none can be opened: {reason}";
        OpenChestButton.Disabled = refusal != ItemRefusal.None;
        OpenChestButton.TooltipText = count == 0 ? "No chest is waiting" : refusal == ItemRefusal.None ? OpenChestTip : reason;
    }

    /// <summary>Why no waiting chest opens while the bag still has a free slot or two (placeholder text).</summary>
    public const string NoRoomForChestText = "not enough free slots for any waiting chest";

    /// <summary>The Open chest button's rule (placeholder text).</summary>
    public const string OpenChestTip = "Opens the oldest waiting chest that fits into the inventory";

    /// <summary>The oldest pending chest that fits the inventory now; 0 when none fits (the oldest, or no chest at all).</summary>
    private static int FirstOpenable(PlayerItems items)
    {
        var pending = items.PendingChests;
        for (var i = 0; i < pending.Chests.Count; i++)
            if (pending.CanOpen(i, items.Inventory) == ItemRefusal.None) return i;
        return 0;
    }

    private void ShowBag(PlayerItems items, InventoryShown shown)
    {
        for (var i = 0; i < shown.Slots.Count; i++)
        {
            if (i == _bagButtons.Count) AddBagButton(i);
            var row = shown.Slots[i];
            var button = _bagButtons[i];
            button.Visible = true;
            button.Disabled = row.Item is null;
            button.SetPressedNoSignal(row.Item is not null && row.Item.Id == SelectedId);
            if (row.Item is not { } item)
            {
                button.Text = "";
                button.TooltipText = "";
                continue;
            }
            button.Text = item.Count > 1 ? $"{NameOf(items, item)} x{item.Count}" : item.Level > 0 ? $"{NameOf(items, item)} +{item.Level}" : NameOf(items, item);
            button.TooltipText = $"{NameOf(items, item)} ({item.Rarity})";
            button.AddThemeColorOverride("font_color", RarityColor(item.Rarity));
            button.AddThemeColorOverride("font_pressed_color", RarityColor(item.Rarity));
        }
        for (var i = shown.Slots.Count; i < _bagButtons.Count; i++) _bagButtons[i].Visible = false;
    }

    private void ShowWorn(PlayerItems items, InventoryShown shown)
    {
        for (var i = 0; i < shown.Worn.Count; i++)
        {
            if (i == _wornButtons.Count) AddWornButton(i);
            var row = shown.Worn[i];
            var button = _wornButtons[i];
            button.Visible = true;
            button.Disabled = row.Item is null;
            button.SetPressedNoSignal(row.Item is not null && row.Item.Id == SelectedId);
            if (row.Item is not { } item)
            {
                button.Text = $"{SlotName(row.Slot)}: empty";
                button.RemoveThemeColorOverride("font_color");
                continue;
            }
            var text = $"{SlotName(row.Slot)}: {NameOf(items, item)} ({item.Rarity}){(item.Level > 0 ? $" +{item.Level}" : "")}";
            button.Text = row.Counts ? text : $"{text} · adds nothing below level {row.Definition?.RequiredLevel ?? 0}";
            button.AddThemeColorOverride("font_color", row.Counts ? RarityColor(item.Rarity) : Amber);
        }
        for (var i = shown.Worn.Count; i < _wornButtons.Count; i++) _wornButtons[i].Visible = false;
    }

    private void ShowSelection(PlayerItems items, InventoryShown shown)
    {
        var bag = shown.Slots.FirstOrDefault(r => r.Item is not null && r.Item.Id == SelectedId);
        var worn = shown.Worn.FirstOrDefault(r => r.Item is not null && r.Item.Id == SelectedId);
        var item = bag?.Item ?? worn?.Item;
        var definition = bag?.Definition ?? worn?.Definition;

        EquipButton.Disabled = bag is null || bag.Equip != ItemRefusal.None;
        EquipButton.TooltipText = bag is null ? "Select an item in the inventory" : bag.Equip == ItemRefusal.None ? "Wear it" : Refusal(bag.Equip);
        UnequipButton.Disabled = worn is null || worn.Unequip != ItemRefusal.None;
        UnequipButton.TooltipText = worn is null ? "Select a worn item" : worn.Unequip == ItemRefusal.None ? "Back into the inventory" : Refusal(worn.Unequip);
        DropButton.Disabled = bag is null || FloorClosing || WorldEntry.Online;
        DropButton.TooltipText = worn is not null ? "Take it off first" : bag is null ? "Select an item in the inventory"
            : WorldEntry.InTown ? Capitalized(RequestText.DropInTownText) : WorldEntry.InDungeon ? Capitalized(RequestText.DropInDungeonText) : FloorClosing ? RequestText.FloorClearsText : "To the floor at your feet";
        if (bag?.Item is { } selected) FollowStack(selected.Count);
        var stack = bag?.Item is { Count: > 1 } s ? s.Count : 0;
        SplitButton.Disabled = stack == 0 || TypedCount() >= stack;
        SplitButton.TooltipText = stack == 0 ? "Only a stack of 2 or more splits" : SplitButton.Disabled ? SplitCountText : "Into the first free slot";
        CountBox.Editable = bag?.Item is { Count: > 1 };

        var offer = item is null ? null : Enhancement.Offer(items.Inventory, item, RunActive);
        Offer = offer;
        EnhanceButton.Disabled = offer is not { CanAttempt: true };
        EnhanceButton.TooltipText = offer is null ? "Select gear" : offer.CanAttempt ? "Try to raise it one level" : Capitalized(EnhanceRefusalText(offer.Refusal));
        EnhanceInfo.Visible = offer is not null && definition is { Kind: ItemKind.Gear };
        var wrathLocked = definition is { StatsPerLevel.IsOnlyWrath: true } && Player is { } player && !WrathUnlocked(player);
        EnhanceInfo.Text = EnhanceInfo.Visible ? EnhanceInfoText(offer!, MaterialName(items.Inventory.Catalog), wrathLocked) : "";

        if (item is null)
        {
            Details.Text = "Select an item.";
            Reason.Visible = false;
            return;
        }
        Details.Text = DetailsText(items, item, definition, worn is not null);
        var reason = bag is not null && bag.Equip is not (ItemRefusal.None or ItemRefusal.NotGear)
            ? $"Can't equip: {Refusal(bag.Equip)}{(bag.Equip == ItemRefusal.LevelTooLow && definition is not null ? $" (needs level {definition.RequiredLevel}, level {items.Equipment.Level})" : "")}."
            : worn is not null && worn.Unequip != ItemRefusal.None ? $"Can't take off: {Refusal(worn.Unequip)}."
            : worn is { Counts: false } && definition is not null ? $"Adds nothing until level {definition.RequiredLevel} (level {items.Equipment.Level})."
            : "";
        Reason.Text = reason;
        Reason.Visible = reason.Length > 0;
    }

    /// <summary>The selected item's lines: name, rarity and kind; what it needs; its stats (placeholder text).</summary>
    private static string DetailsText(PlayerItems items, ItemInstance item, ItemData? definition, bool worn)
    {
        var name = NameOf(items, item);
        if (definition is null) return $"{name} ({item.Rarity}) · unknown item";
        var catalog = items.Inventory.Catalog;
        switch (definition.Kind)
        {
            case ItemKind.Rune when definition.Rune is { } rune:
                return $"{RuneBoardTab.RuneLine(item, rune, catalog)}\nRune · needs level {definition.RequiredLevel} · placed from the skill window's rune board";
            case ItemKind.Material:
                return $"{name} ({item.Rarity}) · material · x{item.Count} (stacks to {definition.MaxStack ?? ItemData.DefaultMaxStack})";
            default:
                var level = item.Level > 0 ? $" +{item.Level}" : "";
                var where = worn ? "worn" : "in the inventory";
                return $"{name} ({item.Rarity}){level} · {SlotName(definition.Slot)} · needs level {definition.RequiredLevel} · {where}\n"
                    + RuneBoardTab.StatsText(item.Stats(definition, catalog.Enhancement));
        }
    }

    private void AddBagButton(int i)
    {
        var slot = i;
        var button = new Button
        {
            Name = $"Bag{i + 1}", ToggleMode = true, FocusMode = Control.FocusModeEnum.None, ClipText = true,
            CustomMinimumSize = new Vector2(92, 36), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        button.AddThemeFontSizeOverride("font_size", 12);
        button.Pressed += () => SelectBag(slot);
        _bagButtons.Add(button);
        _grid.AddChild(button);
    }

    private void AddWornButton(int i)
    {
        var index = i;
        var button = new Button
        {
            Name = $"Worn{i + 1}", ToggleMode = true, FocusMode = Control.FocusModeEnum.None, ClipText = true,
            Alignment = HorizontalAlignment.Left, CustomMinimumSize = new Vector2(300, 28),
        };
        button.AddThemeFontSizeOverride("font_size", 13);
        button.Pressed += () =>
        {
            if (Shown is { } shown && index < shown.Worn.Count) SelectWorn(shown.Worn[index].Slot);
        };
        _wornButtons.Add(button);
        _wornBox.AddChild(button);
    }

    private static Label Header(string text)
    {
        var label = new Label { Name = text.Replace(' ', '_'), Text = text };
        label.AddThemeColorOverride("font_color", Gold);
        return label;
    }

    private void BuildUi()
    {
        _root.Visible = false;
        _root.MouseFilter = Control.MouseFilterEnum.Ignore;
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var panel = Panel;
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
        top.AddChild(new Label { Name = "Title", Text = "Inventory", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        top.AddChild(SlotsLabel);
        box.AddChild(top);

        var middle = new HBoxContainer { Name = "Middle", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        middle.AddThemeConstantOverride("separation", 16);
        box.AddChild(middle);

        var left = new VBoxContainer { Name = "Left", CustomMinimumSize = new Vector2(300, 0) };
        left.AddThemeConstantOverride("separation", 6);
        left.AddChild(Header("Equipment"));
        _wornBox.AddThemeConstantOverride("separation", 4);
        left.AddChild(_wornBox);
        left.AddChild(Header("Worn gear, after caps"));
        TotalsLabel.AddThemeFontSizeOverride("font_size", 13);
        left.AddChild(TotalsLabel);
        WrathLabel.AddThemeFontSizeOverride("font_size", 13);
        left.AddChild(WrathLabel);
        middle.AddChild(left);

        var right = new VBoxContainer { Name = "Right", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        right.AddChild(Header("Bag"));
        var scroll = new ScrollContainer
        {
            Name = "Scroll", SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _grid.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _grid.AddThemeConstantOverride("h_separation", 4);
        _grid.AddThemeConstantOverride("v_separation", 4);
        scroll.AddChild(_grid);
        right.AddChild(scroll);
        // Under the bag, whose scroll gives up the height: the left column is already the window's tallest.
        right.AddChild(Header("Reward chests"));
        ChestsLabel.AddThemeFontSizeOverride("font_size", 13);
        right.AddChild(ChestsLabel);
        OpenChestButton.SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin;
        OpenChestButton.Pressed += OpenOldestChest;
        right.AddChild(OpenChestButton);
        KeptAsideLabel.AddThemeFontSizeOverride("font_size", 13);
        KeptAsideLabel.Modulate = Amber;
        right.AddChild(KeptAsideLabel);
        middle.AddChild(right);

        box.AddChild(Header("Selected"));
        Details.CustomMinimumSize = new Vector2(0, 44);
        box.AddChild(Details);
        Reason.Modulate = Amber;
        box.AddChild(Reason);
        EnhanceInfo.AddThemeFontSizeOverride("font_size", 13);
        box.AddChild(EnhanceInfo);

        Message.CustomMinimumSize = new Vector2(0, 22);
        Message.Modulate = new Color(1f, 0.85f, 0.55f);
        box.AddChild(Message);

        var buttons = new HBoxContainer { Name = "Buttons" };
        EquipButton.Pressed += EquipSelected;
        buttons.AddChild(EquipButton);
        UnequipButton.Pressed += UnequipSelected;
        buttons.AddChild(UnequipButton);
        CountBox.CustomMinimumSize = new Vector2(90, 0);
        CountBox.ValueChanged += _ => Refresh();
        buttons.AddChild(new Label { Name = "CountLabel", Text = "Count" });
        buttons.AddChild(CountBox);
        DropButton.Pressed += DropSelected;
        buttons.AddChild(DropButton);
        SplitButton.Pressed += SplitSelected;
        buttons.AddChild(SplitButton);
        EnhanceButton.Pressed += EnhanceSelected;
        buttons.AddChild(EnhanceButton);
        buttons.AddChild(new Control { Name = "Gap", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        CloseButton.Pressed += Close;
        buttons.AddChild(CloseButton);
        box.AddChild(buttons);
        SlotsLabel.Modulate = Dim;
    }
}
