using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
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

    /// <summary>How long a prompt shows without an answer: the trade rules' request timeout.</summary>
    public const double PromptSeconds = TradeLimits.DefaultRequestTimeoutTicks / 60.0;

    /// <summary>Prompts shown at once; an older one goes for a newer.</summary>
    public const int MaxPrompts = 4;

    private const float PanelWidth = 760f;
    private static readonly Color Dim = new(0.6f, 0.6f, 0.65f);
    private static readonly Color Gold = new(0.85f, 0.8f, 0.6f);

    private readonly Control _root = new() { Name = "Root" };
    private readonly VBoxContainer _promptBox = new() { Name = "Prompts" };
    private readonly VBoxContainer _mineBox = new() { Name = "Mine" };
    private readonly VBoxContainer _theirsBox = new() { Name = "Theirs" };
    private readonly GridContainer _bagGrid = new() { Name = "Bag", Columns = 3 };
    private readonly List<Prompt> _prompts = [];
    private readonly Dictionary<int, Button> _bagButtons = [];
    private ClientConnection? _connection;
    private bool _cancelling;
    private (TradeViewMessage?, PlayerItems?, int) _shown;
    private int _promptsShown = -1;

    /// <summary>A request waiting for this player's answer: who asked, and how long the prompt still shows.</summary>
    public sealed class Prompt(string name)
    {
        public string Name { get; } = name;

        public double SecondsLeft { get; set; } = PromptSeconds;
    }

    public PanelContainer Panel { get; } = new() { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Stop };

    public PanelContainer PromptPanel { get; } = new() { Name = "PromptPanel", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };

    public Label Title { get; } = new() { Name = "Title" };

    public Label MineStatus { get; } = new() { Name = "MineStatus" };

    public Label TheirsStatus { get; } = new() { Name = "TheirsStatus" };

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

    private static PlayerItems? Items => PlayerController.Local?.Items;

    public override void _Ready()
    {
        Layer = 84; // under the inventory window (86), so an offered item's refusal shows over it, and under the chat (87)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
        _connection = WorldEntry.Connection(GetTree());
        if (_connection is not null) _connection.MessageReceived += OnMessage;
    }

    public override void _ExitTree()
    {
        if (_connection is not null) _connection.MessageReceived -= OnMessage;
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
        ShowPrompts();
        if (IsOpen) Refresh();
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

    public void LockOffer() => Act(TradeAction.Lock, 0);

    public void ConfirmOffer() => Act(TradeAction.Confirm, 0);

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
                _prompts.Add(new Prompt(asked.FromName));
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
                View = view;
                _prompts.RemoveAll(p => p.Name == view.PartnerName);
                if (!IsOpen) Open();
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
        // Rebuilt only when the prompts change; the seconds left are updated in place.
        var key = _prompts.Aggregate(_prompts.Count, (h, p) => System.HashCode.Combine(h, p.Name));
        if (key != _promptsShown)
        {
            _promptsShown = key;
            Empty(_promptBox);
            foreach (var prompt in _prompts) _promptBox.AddChild(PromptRow(prompt));
            var hint = new Label { Name = "Hint", Text = "Hold Ctrl for the cursor.", Modulate = Dim };
            hint.AddThemeFontSizeOverride("font_size", 12);
            _promptBox.AddChild(hint);
        }
        foreach (var row in _promptBox.GetChildren().OfType<HBoxContainer>())
            if (row.GetNodeOrNull<Label>("Text") is { } label && _prompts.FirstOrDefault(p => p.Name == (string)row.GetMeta("name")) is { } p)
                label.Text = $"{TradeText.Asked(p.Name)} ({System.Math.Ceiling(p.SecondsLeft):0} s)";
    }

    private HBoxContainer PromptRow(Prompt prompt)
    {
        var row = new HBoxContainer { Name = $"Prompt_{prompt.Name}" };
        row.SetMeta("name", prompt.Name);
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(new Label { Name = "Text", Text = TradeText.Asked(prompt.Name), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var accept = new Button { Name = "Accept", Text = "Accept", FocusMode = Control.FocusModeEnum.None };
        accept.Pressed += () => Accept(prompt.Name);
        row.AddChild(accept);
        var decline = new Button { Name = "Decline", Text = "Decline", FocusMode = Control.FocusModeEnum.None };
        decline.Pressed += () => Decline(prompt.Name);
        row.AddChild(decline);
        return row;
    }

    /// <summary>The Accept or Decline button of <paramref name="name"/>'s prompt, or null.</summary>
    public Button? PromptButton(string name, bool accept) =>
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
            var button = new Button { Name = $"Offered_{id}", Text = Line(catalog, item), FocusMode = Control.FocusModeEnum.None, TooltipText = "Take it back" };
            button.Pressed += () => Withdraw(id);
            _mineBox.AddChild(button);
        }
        if (view.Mine.Count == 0) _mineBox.AddChild(new Label { Text = "Nothing yet. Click a bag item to offer it.", Modulate = Dim });

        Empty(_theirsBox);
        foreach (var item in view.Theirs) _theirsBox.AddChild(new Label { Name = $"Theirs_{item.Id}", Text = Line(catalog, item), Modulate = Gold });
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
                Disabled = items.Inventory.IsUnusable(slot), ClipText = true, CustomMinimumSize = new Vector2(150, 0),
            };
            button.Pressed += () => OfferBag(s);
            _bagGrid.AddChild(button);
            _bagButtons[slot] = button;
        }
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

    /// <summary>An item as the window lists it: name, count and level (placeholder text).</summary>
    public static string Line(ItemCatalog catalog, ItemInstance item)
    {
        var name = catalog.TryGet(item.DefinitionId, out var definition) && definition.Name.Length > 0 ? definition.Name : item.DefinitionId;
        return $"{name}{(item.Count > 1 ? $" x{item.Count}" : "")}{(item.Level > 0 ? $" +{item.Level}" : "")}";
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

        var offers = new HBoxContainer { Name = "Offers" };
        offers.AddThemeConstantOverride("separation", 16);
        var mine = new VBoxContainer { Name = "MineColumn", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        mine.AddChild(MineStatus);
        mine.AddChild(_mineBox);
        offers.AddChild(mine);
        var theirs = new VBoxContainer { Name = "TheirsColumn", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        theirs.AddChild(TheirsStatus);
        theirs.AddChild(_theirsBox);
        offers.AddChild(theirs);
        box.AddChild(offers);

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
        PromptPanel.OffsetTop = 70f;
        PromptPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.08f, 0.85f),
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 8, ContentMarginBottom = 8,
        });
        _promptBox.AddThemeConstantOverride("separation", 6);
        PromptPanel.AddChild(_promptBox);
        AddChild(PromptPanel);
    }
}
