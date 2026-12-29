using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Players;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Online.Trading;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. Trading in town: the prompts for requests other players sent (top centre, with Accept and Decline; they take no
/// input, so hold Ctrl for the cursor) and the trade window, which opens when the town sends the first view of an open trade:
/// both offers, the player's bag to offer from (click an item to offer it, click it in the offer to take it back), Lock,
/// Confirm and Cancel. Esc cancels. The window shows only what the town sends (<see cref="TradeViewMessage"/>); a refusal shows
/// in the window, and a refused request or answer and the trade's end as chat system lines. The request itself is the chat
/// command <c>/trade name</c>. A prompt goes when its request is withdrawn or answered, or after the request's timeout; a newer
/// prompt from the same name replaces it and starts its timer over. Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class TradeWindow : GatedPanel
{
    public const string Group = "trade_window";

    /// <summary>Prompts shown at once; an older one goes for a newer.</summary>
    public const int MaxPrompts = 4;

    /// <summary>Lock and Confirm stay off this long after the partner's offer changed, so a click aimed at the old offer can't land.</summary>
    public const double LockDelaySeconds = 1.0;

    /// <summary>The prompts' own layer: over the item and skill windows (86) and the chat (87), under the system menu (90).</summary>
    public const int PromptLayer = 88;

    private const float PromptTop = 70f, PromptGap = 8f;

    private const float PanelWidth = 760f;
    private static readonly Color Dim = new(0.6f, 0.6f, 0.65f);
    private const float OffersHeight = 150f;

    private readonly Control _root = new() { Name = "Root" };
    private readonly VBoxContainer _promptBox = new() { Name = "Prompts" };
    private readonly VBoxContainer _mineBox = new() { Name = "Mine" };
    private readonly VBoxContainer _theirsBox = new() { Name = "Theirs" };
    private readonly GridContainer _bagGrid = new() { Name = "Bag", Columns = 3 };
    private readonly List<Prompt> _prompts = [];
    private readonly Dictionary<int, Button> _bagButtons = [];
    private readonly HashSet<long> _changed = [];
    private readonly List<ItemInstance> _takenBack = [];
    private readonly CanvasLayer _promptLayer = new() { Name = "PromptLayer", Layer = PromptLayer };
    private ClientConnection? _connection;
    private bool _cancelling;
    private bool _waitNoted;
    private double _sinceTheirChange = double.MaxValue;
    private (TradeViewMessage?, PlayerItems?, int) _shown;
    private int _promptsShown = -1;

    /// <summary>A request waiting for this player's answer: who asked, and how long the prompt still shows (the server's time left).</summary>
    public sealed class Prompt(string name, double seconds)
    {
        public string Name { get; } = name;

        public double SecondsLeft { get; set; } = seconds;
    }

    /// <summary>Whether Lock and Confirm are held off because the partner's offer just changed.</summary>
    public bool LockHeld => _sinceTheirChange < LockDelaySeconds;

    public PanelContainer Panel { get; } = new() { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Stop };

    public PanelContainer PromptPanel { get; } = new() { Name = "PromptPanel", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };

    public Label Title { get; } = new() { Name = "Title" };

    public Label MineStatus { get; } = new() { Name = "MineStatus" };

    public Label TheirsStatus { get; } = new() { Name = "TheirsStatus" };

    /// <summary>Says the partner changed its offer after a side had locked; empty otherwise, and again once this player locks.</summary>
    public Label OfferNote { get; } = new() { Name = "OfferNote", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    /// <summary>The window's answer to the last action: a refusal, or empty.</summary>
    public Label Message { get; } = new() { Name = "Message", AutowrapMode = TextServer.AutowrapMode.WordSmart };

    public Button LockButton { get; } = new() { Name = "Lock", Text = "Lock", FocusMode = Control.FocusModeEnum.None };

    public Button ConfirmButton { get; } = new() { Name = "Confirm", Text = "Confirm", FocusMode = Control.FocusModeEnum.None };

    public Button CancelButton { get; } = new() { Name = "Cancel", Text = "Cancel trade", FocusMode = Control.FocusModeEnum.None };

    /// <summary>The open trade as the town last sent it; null with none.</summary>
    public TradeViewMessage? View { get; private set; }

    /// <summary>The prompts shown, oldest first.</summary>
    public IReadOnlyList<Prompt> Prompts => _prompts;

    /// <summary>Trade actions sent since the window was last emptied.</summary>
    public int ActionsSent { get; private set; }

    public static TradeWindow? In(SceneTree tree) => tree.GetFirstNodeInGroup(Group) as TradeWindow;

    /// <summary>Drops the prompts and the trade shown in <paramref name="tree"/> (the session ended or began).</summary>
    public static void ClearIn(SceneTree tree) => In(tree)?.Clear();

    /// <summary>Whether item <paramref name="itemId"/> is in this player's offer.</summary>
    public bool Offered(long itemId) => View?.Mine.Any(i => i.Id == itemId) == true;

    /// <summary>The button of bag slot <paramref name="slot"/> (0-based), or null when the slot is empty or its item offered.</summary>
    public Button? BagButton(int slot) => _bagButtons.GetValueOrDefault(slot);

    /// <summary>The label of the partner's offered item <paramref name="itemId"/>, or null.</summary>
    public Label? TheirsLabel(long itemId) => _theirsBox.GetNodeOrNull<Label>($"Theirs_{itemId}");

    private static PlayerItems? Items => PlayerController.Local?.Items;

    public override void _Ready()
    {
        Layer = 84; // under the inventory window (86), so an offered item's refusal shows over it, and under the chat (87)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
        _connection = WorldEntry.Connection(GetTree());
        if (_connection is null) return;
        _connection.MessageReceived += OnMessage;
        // Cleared when a session begins, not at Enter world, as the chat is: a prompt can arrive before the town loads.
        _connection.SessionStarted += Clear;
        _connection.Hopped += Clear;
    }

    public override void _ExitTree()
    {
        if (_connection is not null)
        {
            _connection.MessageReceived -= OnMessage;
            _connection.SessionStarted -= Clear;
            _connection.Hopped -= Clear;
        }
        _connection = null;
        base._ExitTree();
    }

    public override void _Input(InputEvent @event)
    {
        // Before the system menu's unhandled Esc: one Esc cancels the trade and no more.
        if (!IsOpen || !IsTop || @event.IsEcho() || !SystemMenu.IsToggle(@event)) return;
        CancelTrade();
        GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta)
    {
        if (!WorldEntry.InTown || PlayerController.Local is null)
        {
            if (View is not null || _prompts.Count > 0 || IsOpen) Clear();
            return;
        }
        for (var i = _prompts.Count - 1; i >= 0; i--)
        {
            _prompts[i].SecondsLeft -= delta;
            if (_prompts[i].SecondsLeft <= 0) _prompts.RemoveAt(i);
        }
        if (_sinceTheirChange < LockDelaySeconds) _sinceTheirChange += delta;
        ShowPrompts();
        if (!IsOpen && View is not null) OpenWhenFree();
        if (!IsOpen || View is not { } view) return;
        Refresh();
        LockButton.Disabled = view.MineLocked || LockHeld;
        ConfirmButton.Disabled = !(view.MineLocked && view.TheirsLocked) || view.MineConfirmed || LockHeld;
    }

    // The window draws under the menus, so it never opens under one that holds the keys: the item and skill windows close
    // (the trade shows the bag), and any other such panel is waited out.
    private void OpenWhenFree()
    {
        if (IsOpen || View is not { } view || _cancelling) return;
        foreach (var group in new[] { InventoryWindow.Group, SkillWindow.Group })
            if (GetTree().GetFirstNodeInGroup(group) is GatedPanel { IsOpen: true } panel) panel.Close();
        if (UiInputGate.Top is GatedPanel { HandlesKeys: true } other && other != this)
        {
            if (!_waitNoted) ChatWindow.SystemLine(GetTree(), TradeText.Waiting(view.PartnerName));
            _waitNoted = true;
            return;
        }
        _waitNoted = false;
        Open();
    }

    // Any change to the partner's offer holds Lock and Confirm off for a moment. After a side had locked, the window also
    // marks what came in and names what was taken back, until this player locks again.
    private void NoteChanges(TradeViewMessage? before, TradeViewMessage view)
    {
        if (before is null || (view.MineLocked && !before.MineLocked))
        {
            _changed.Clear();
            _takenBack.Clear();
            OfferNote.Text = "";
            if (before is null)
            {
                _sinceTheirChange = double.MaxValue;
                return;
            }
        }
        var old = before.Theirs.Select(i => i.Id).ToHashSet();
        var now = view.Theirs.Select(i => i.Id).ToHashSet();
        if (!old.SetEquals(now)) _sinceTheirChange = 0;
        if (!old.SetEquals(now) && (before.MineLocked || before.TheirsLocked || OfferNote.Text.Length > 0))
        {
            foreach (var item in view.Theirs)
                if (!old.Contains(item.Id)) _changed.Add(item.Id);
            foreach (var item in before.Theirs)
                if (!now.Contains(item.Id) && _takenBack.All(t => t.Id != item.Id)) _takenBack.Add(item);
            _takenBack.RemoveAll(t => now.Contains(t.Id));
            var catalog = Items?.Inventory.Catalog;
            OfferNote.Text = TradeText.OfferChanged(view.PartnerName,
                [.. _takenBack.Select(t => catalog is null ? t.DefinitionId : Line(catalog, t))]);
        }
        _changed.IntersectWith(now);
    }

    /// <summary>Asks <paramref name="name"/> to trade, as typing <c>/trade name</c> does (the party frame's Trade button).</summary>
    public void Ask(string name)
    {
        if (ChatWindow.InDungeon) ChatWindow.SystemLine(GetTree(), TradeText.NotInTownText);
        else if (!WorldEntry.InTown || _connection?.SendTradeRequest(name) != true) ChatWindow.SystemLine(GetTree(), ChatWindow.NoConnectionText);
    }

    /// <summary>Accepts the request from <paramref name="name"/>; the window opens when the town sends the trade.</summary>
    public void Accept(string name) => Answer(name, true);

    public void Decline(string name) => Answer(name, false);

    private void Answer(string name, bool accept)
    {
        // The rows are rebuilt on the next frame, not inside the pressed button's own signal.
        _prompts.RemoveAll(p => p.Name == name);
        if (_connection?.SendTradeAnswer(name, accept) != true) ChatWindow.SystemLine(GetTree(), ChatWindow.NoConnectionText);
    }

    /// <summary>Offers the item in bag slot <paramref name="slot"/> (0-based).</summary>
    public void OfferBag(int slot)
    {
        if (View is null || Items is not { } items || slot < 0 || slot >= items.Inventory.Slots.Count || items.Inventory.Slots[slot] is not { } item) return;
        Act(TradeAction.Offer, item.Id);
    }

    /// <summary>Takes item <paramref name="itemId"/> back out of the offer.</summary>
    public void Withdraw(long itemId) => Act(TradeAction.Withdraw, itemId);

    public void LockOffer()
    {
        if (!LockHeld) Act(TradeAction.Lock, 0);
    }

    public void ConfirmOffer()
    {
        if (!LockHeld) Act(TradeAction.Confirm, 0);
    }

    /// <summary>Cancels the trade and closes the window at once; the town's end follows.</summary>
    public void CancelTrade()
    {
        if (View is null) return;
        Act(TradeAction.Cancel, 0);
        _cancelling = true;
        Close();
    }

    private void Act(TradeAction action, long itemId)
    {
        if (View is not { } view) return;
        Message.Text = "";
        if (_connection?.SendTradeAction(action, itemId, view.OfferRevision) == true) ActionsSent++;
        else Message.Text = ChatWindow.NoConnectionText;
    }

    protected override bool CanOpen() => PlayerController.Local is not null && View is not null;

    protected override void ShowPanel(bool shown)
    {
        _root.Visible = shown;
        if (!shown) return;
        _shown = default;
        Refresh();
        ShowPrompts();
    }

    protected override void OnClosed()
    {
        ShowPrompts();
        foreach (var node in GetTree().GetNodesInGroup(ThirdPersonCamera.Group))
            if (node is ThirdPersonCamera camera) camera.Recapture();
    }

    private void Clear()
    {
        View = null;
        _cancelling = false;
        _waitNoted = false;
        _changed.Clear();
        _takenBack.Clear();
        _sinceTheirChange = double.MaxValue;
        OfferNote.Text = "";
        _prompts.Clear();
        Message.Text = "";
        ActionsSent = 0;
        Close();
        ShowPrompts();
    }

    private void OnMessage(IMessage message)
    {
        switch (message)
        {
            case TradeAskedMessage asked:
                _prompts.RemoveAll(p => p.Name == asked.FromName);
                _prompts.Add(new Prompt(asked.FromName, asked.TicksLeft / (double)MpTuning.TicksPerSecond));
                if (_prompts.Count > MaxPrompts) _prompts.RemoveAt(0);
                ChatWindow.SystemLine(GetTree(), TradeText.Asked(asked.FromName));
                ShowPrompts();
                break;
            case TradeWithdrawnMessage withdrawn:
                _prompts.RemoveAll(p => p.Name == withdrawn.FromName);
                ShowPrompts();
                break;
            case TradeViewMessage view:
                // A view sent before this player's cancel reached the town; its end follows.
                if (_cancelling) break;
                var before = View;
                View = view;
                NoteChanges(before, view);
                _prompts.RemoveAll(p => p.Name == view.PartnerName);
                if (!IsOpen) OpenWhenFree();
                else Refresh();
                ShowPrompts();
                break;
            case TradeRefusedMessage refused:
                var text = RefusalText(refused.Reason);
                if (refused.Action == TradeAction.None || !IsOpen) ChatWindow.SystemLine(GetTree(), text);
                else Message.Text = text;
                break;
            case TradeEndedMessage ended:
                View = null;
                _cancelling = false;
                _waitNoted = false;
                _changed.Clear();
                _takenBack.Clear();
                _sinceTheirChange = double.MaxValue;
                OfferNote.Text = "";
                Message.Text = "";
                Close();
                ChatWindow.SystemLine(GetTree(), TradeText.Ended(ended.Reason));
                break;
        }
    }

    /// <summary>A refusal in this player's words: a bag refusal says whether a free slot would do (the save's rule) or the bag is full.</summary>
    public string RefusalText(TradeRefusal reason)
    {
        var freeSlotWouldDo = reason == TradeRefusal.OwnBagFull && View is { } view && Items is { } items
            && items.Inventory.FreeSlots + view.Mine.Count >= view.Theirs.Count;
        return TradeText.Refusal(reason, View?.PartnerName ?? "", freeSlotWouldDo);
    }

    private void ShowPrompts()
    {
        var shown = _prompts.Count > 0 && !IsOpen && PlayerController.Local is not null;
        PromptPanel.Visible = shown;
        if (!shown) return;
        // One column at the top centre: the party invite first, the trade prompts under it, so neither covers the other's buttons.
        PromptPanel.OffsetTop = PartyHud.In(GetTree()) is { PromptShown: true } party ? party.PromptBottom + PromptGap : PromptTop;
        // Over a window that holds the keys the prompts only show: nothing in them takes a click meant for that window.
        var answerable = PromptsAnswerable;
        PromptPanel.MouseFilter = answerable ? Control.MouseFilterEnum.Stop : Control.MouseFilterEnum.Ignore;
        _promptBox.MouseFilter = answerable ? Control.MouseFilterEnum.Pass : Control.MouseFilterEnum.Ignore;
        // Rebuilt only when the prompts or whether they can be answered change; the seconds left are updated in place.
        var key = _prompts.Aggregate(System.HashCode.Combine(_prompts.Count, answerable), (h, p) => System.HashCode.Combine(h, p.Name));
        if (key != _promptsShown)
        {
            _promptsShown = key;
            Empty(_promptBox);
            foreach (var prompt in _prompts) _promptBox.AddChild(PromptRow(prompt, answerable));
            var hint = new Label { Name = "Hint", Text = answerable ? "Hold Ctrl for the cursor." : "Close the open window to answer.", Modulate = Dim };
            hint.AddThemeFontSizeOverride("font_size", 12);
            _promptBox.AddChild(hint);
        }
        foreach (var row in _promptBox.GetChildren().OfType<HBoxContainer>())
            if (row.GetNodeOrNull<Label>("Text") is { } label && _prompts.FirstOrDefault(p => p.Name == (string)row.GetMeta("name")) is { } p)
                label.Text = $"{TradeText.Asked(p.Name)} ({System.Math.Ceiling(p.SecondsLeft):0} s)";
    }

    private HBoxContainer PromptRow(Prompt prompt, bool answerable)
    {
        var row = new HBoxContainer
        {
            Name = $"Prompt_{prompt.Name}", MouseFilter = answerable ? Control.MouseFilterEnum.Pass : Control.MouseFilterEnum.Ignore,
        };
        row.SetMeta("name", prompt.Name);
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(new Label { Name = "Text", Text = TradeText.Asked(prompt.Name), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        if (!answerable) return row;
        var accept = new Button { Name = "Accept", Text = "Accept", FocusMode = Control.FocusModeEnum.None };
        accept.Pressed += () => Accept(prompt.Name);
        row.AddChild(accept);
        var decline = new Button { Name = "Decline", Text = "Decline", FocusMode = Control.FocusModeEnum.None };
        decline.Pressed += () => Decline(prompt.Name);
        row.AddChild(decline);
        return row;
    }

    /// <summary>Whether the prompts take answers: not while another panel holds the keys (the window, menu or chat the player is in).</summary>
    public bool PromptsAnswerable => !(UiInputGate.Top is GatedPanel { HandlesKeys: true } other && other != this);

    /// <summary>The Accept or Decline button of <paramref name="name"/>'s prompt as shown, or null (no such prompt, or it can't be answered now).</summary>
    public Button? PromptButton(string name, bool accept) => _prompts.All(p => p.Name != name) || !PromptPanel.Visible ? null :
        _promptBox.GetNodeOrNull<HBoxContainer>($"Prompt_{name}")?.GetNodeOrNull<Button>(accept ? "Accept" : "Decline");

    // Redrawn only when the view or the bag changed.
    private void Refresh()
    {
        if (View is not { } view || Items is not { } items) return;
        var state = (view, items, items.Inventory.Revision);
        if (state == _shown) return;
        _shown = state;
        var catalog = items.Inventory.Catalog;
        Title.Text = $"Trade with {view.PartnerName}";
        MineStatus.Text = $"Your offer{Status(view.MineLocked, view.MineConfirmed)}";
        TheirsStatus.Text = $"{view.PartnerName}'s offer{Status(view.TheirsLocked, view.TheirsConfirmed)}";
        LockButton.Disabled = view.MineLocked;
        LockButton.Text = view.MineLocked ? "Locked" : "Lock";
        ConfirmButton.Disabled = !(view.MineLocked && view.TheirsLocked) || view.MineConfirmed;
        ConfirmButton.Text = view.MineConfirmed ? "Confirmed" : "Confirm";

        Empty(_mineBox);
        foreach (var item in view.Mine)
        {
            var id = item.Id;
            var button = new Button
            {
                Name = $"Offered_{id}", Text = Line(catalog, item), FocusMode = Control.FocusModeEnum.None, TooltipText = $"{Line(catalog, item)} · click to take it back",
            };
            Colour(button, item);
            button.Pressed += () => Withdraw(id);
            _mineBox.AddChild(button);
        }
        if (view.Mine.Count == 0) _mineBox.AddChild(new Label { Text = "Nothing yet. Click a bag item to offer it.", Modulate = Dim });

        Empty(_theirsBox);
        foreach (var item in view.Theirs)
        {
            var isNew = _changed.Contains(item.Id);
            var label = new Label
            {
                Name = $"Theirs_{item.Id}", Text = isNew ? $"{Line(catalog, item)} · new" : Line(catalog, item),
                TooltipText = Line(catalog, item), MouseFilter = Control.MouseFilterEnum.Pass,
            };
            label.AddThemeColorOverride("font_color", InventoryWindow.RarityColor(item.Rarity));
            _theirsBox.AddChild(label);
        }
        if (view.Theirs.Count == 0) _theirsBox.AddChild(new Label { Text = "Nothing yet.", Modulate = Dim });

        Empty(_bagGrid);
        _bagButtons.Clear();
        var offered = view.Mine.Select(i => i.Id).ToHashSet();
        for (var slot = 0; slot < items.Inventory.Slots.Count; slot++)
        {
            if (items.Inventory.Slots[slot] is not { } item || offered.Contains(item.Id)) continue;
            var s = slot;
            var button = new Button
            {
                Name = $"Bag_{slot}", Text = Line(catalog, item), FocusMode = Control.FocusModeEnum.None,
                Disabled = items.Inventory.IsUnusable(slot), ClipText = true, CustomMinimumSize = new Vector2(150, 0), TooltipText = Line(catalog, item),
            };
            Colour(button, item);
            button.Pressed += () => OfferBag(s);
            _bagGrid.AddChild(button);
            _bagButtons[slot] = button;
        }
    }

    private static VBoxContainer Column(string name, Label status, VBoxContainer items)
    {
        var column = new VBoxContainer { Name = name, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        column.AddChild(status);
        var scroll = new ScrollContainer
        {
            Name = $"{name}Scroll", SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        items.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(items);
        column.AddChild(scroll);
        return column;
    }

    private static void Colour(Button button, ItemInstance item)
    {
        var colour = InventoryWindow.RarityColor(item.Rarity);
        button.AddThemeColorOverride("font_color", colour);
        button.AddThemeColorOverride("font_hover_color", colour);
        button.AddThemeColorOverride("font_pressed_color", colour);
    }

    private static string Status(bool locked, bool confirmed) => confirmed ? " · confirmed" : locked ? " · locked" : "";

    // Removed at once, so a new row can take the old one's name (a queued node keeps it until the frame ends).
    private static void Empty(Node box)
    {
        foreach (var child in box.GetChildren())
        {
            box.RemoveChild(child);
            child.QueueFree();
        }
    }

    /// <summary>An item as the window lists it: name, rarity, count and level (placeholder text).</summary>
    public static string Line(ItemCatalog catalog, ItemInstance item)
    {
        var name = catalog.TryGet(item.DefinitionId, out var definition) && definition.Name.Length > 0 ? definition.Name : item.DefinitionId;
        return $"{name} ({item.Rarity}){(item.Count > 1 ? $" x{item.Count}" : "")}{(item.Level > 0 ? $" +{item.Level}" : "")}";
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
        panel.AnchorTop = 0.5f;
        panel.AnchorBottom = 0.5f;
        panel.OffsetLeft = -PanelWidth / 2f;
        panel.OffsetRight = PanelWidth / 2f;
        panel.OffsetTop = -230f;
        panel.OffsetBottom = 230f;
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.08f, 1f),
            ContentMarginLeft = 18, ContentMarginRight = 18, ContentMarginTop = 12, ContentMarginBottom = 12,
        });
        _root.AddChild(panel);

        var box = new VBoxContainer { Name = "Box" };
        box.AddThemeConstantOverride("separation", 8);
        panel.AddChild(box);
        box.AddChild(Title);

        // The offers scroll inside a fixed height, so a full offer never pushes the bag and the buttons off the panel.
        var offers = new HBoxContainer { Name = "Offers", CustomMinimumSize = new Vector2(0, OffersHeight) };
        offers.AddThemeConstantOverride("separation", 16);
        offers.AddChild(Column("MineColumn", MineStatus, _mineBox));
        offers.AddChild(Column("TheirsColumn", TheirsStatus, _theirsBox));
        box.AddChild(offers);
        OfferNote.Modulate = new Color(1f, 0.6f, 0.35f);
        OfferNote.MaxLinesVisible = 2; // the bag and the buttons keep their room whatever the note says
        box.AddChild(OfferNote);

        box.AddChild(new Label { Name = "BagHeader", Text = "Your bag (click to offer)", Modulate = Dim });
        var scroll = new ScrollContainer
        {
            Name = "BagScroll", SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        _bagGrid.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(_bagGrid);
        box.AddChild(scroll);

        Message.CustomMinimumSize = new Vector2(0, 22);
        Message.Modulate = new Color(1f, 0.85f, 0.55f);
        box.AddChild(Message);

        var buttons = new HBoxContainer { Name = "Buttons" };
        LockButton.Pressed += LockOffer;
        buttons.AddChild(LockButton);
        ConfirmButton.Pressed += ConfirmOffer;
        buttons.AddChild(ConfirmButton);
        buttons.AddChild(new Control { Name = "Gap", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        CancelButton.Pressed += CancelTrade;
        buttons.AddChild(CancelButton);
        box.AddChild(buttons);

        // The prompts: top centre, over the world, never holding the input gate.
        PromptPanel.AnchorLeft = 0.5f;
        PromptPanel.AnchorRight = 0.5f;
        PromptPanel.OffsetLeft = -230f;
        PromptPanel.OffsetRight = 230f;
        PromptPanel.OffsetTop = PromptTop;
        PromptPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.08f, 0.85f),
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 8, ContentMarginBottom = 8,
        });
        _promptBox.AddThemeConstantOverride("separation", 6);
        PromptPanel.AddChild(_promptBox);
        _promptLayer.AddChild(PromptPanel);
        AddChild(_promptLayer);
    }
}
