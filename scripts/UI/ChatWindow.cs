using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;
using Ashgate.Online.Town;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The chat at the bottom left, above the HUD bars, shown while there is a local player: its box only while open,
/// otherwise just the last few lines (<see cref="ApplyLook"/>). Enter (<see cref="InputActions.Chat"/>)
/// opens the input line, which takes the <see cref="UiInputGate"/> (gameplay reads nothing while typing); Enter sends and closes,
/// Esc cancels. Tab (<see cref="InputActions.ChatChannel"/>) switches between nearby and party in town (party is greyed out
/// when not in a party); in a dungeon every line goes to the party. Online a line goes to the server the player is on, the town
/// or the dungeon (<see cref="ClientConnection.SendChat"/>), which routes it; the client shows only what the server sends back (the sender's own line included) and a refusal as a system
/// line. Game notices (a chest that doesn't fit) are system lines too (<see cref="SystemLine"/>). Every line is added as plain
/// text, never parsed as BBCode: the channel and its colour come from the line's channel field, never from its text. Lines are
/// kept for the session, at most <see cref="MaxLines"/>. While another panel is open (a window, a menu, a run-end panel) the
/// chat hides and shows new lines in a strip under it (<see cref="Covered"/>). Placeholder look and text (PROVENANCE.md).
/// </summary>
public partial class ChatWindow : GatedPanel
{
    public const string Group = "chat_window";

    /// <summary>Lines kept and shown; older ones go.</summary>
    public const int MaxLines = 100;

    private const float Width = 440f;
    private const float LogHeight = 170f;

    /// <summary>About five lines: what stays on screen while the chat is closed.</summary>
    private const float ClosedLogHeight = 90f;

    /// <summary>The input row and the box's margins, in the bottom margin under a run-end panel (the lines above it add their own height).</summary>
    private const float InputOnlyHeight = 44f;

    /// <summary>About three lines: the newest lines kept above the input line while typing over a run-end or revive panel.</summary>
    private const float InputOnlyLogHeight = 54f;

    /// <summary>The box's width while typing over a panel; it keeps clear of the panel's box by <see cref="OverPanelBox"/>, not by its width.</summary>
    private const float InputOnlyWidth = 360f;

    /// <summary>One line of the log's 13 px font with its spacing (estimate).</summary>
    private const float LineHeight = 18f;

    /// <summary>Space kept between the box and a panel's box.</summary>
    private const float CoverGap = 4f;

    /// <summary>The narrowest column left of a panel that still holds the party tab and a usable input line.</summary>
    private const float MinColumnWidth = 120f;
    private const float Margin = 24f;

    /// <summary>Above the HUD bars at the bottom left (HP, MP, level and Wrath reach about 180 px up).</summary>
    private const float BottomOffset = 196f;

    /// <summary>Fits under the inventory and skill windows, which end 24 px above the screen's bottom.</summary>
    private const float NoticeStripHeight = 20f;

    public static readonly Color NearbyColor = new(0.92f, 0.92f, 0.92f);
    public static readonly Color PartyColor = new(0.55f, 0.8f, 1f);
    public static readonly Color SystemColor = new(1f, 0.8f, 0.4f);
    private static readonly Color Greyed = new(0.45f, 0.45f, 0.5f);

    private readonly Control _root = new() { Name = "Root" };
    private readonly HBoxContainer _inputRow = new() { Name = "InputRow", Visible = false };
    private readonly List<ChatLineMessage> _lines = [];
    private ClientConnection? _connection;

    /// <summary>The shown lines, oldest first.</summary>
    public RichTextLabel Log { get; } = new() { Name = "Log", BbcodeEnabled = false, ScrollFollowing = true, SelectionEnabled = false };

    /// <summary>The input line, shown while the chat is open; it takes at most <see cref="MaxChars"/> characters.</summary>
    public LineEdit InputLine { get; } = new() { Name = "InputLine", MaxLength = ChatLimits.DefaultMaxMessageChars, ContextMenuEnabled = false };

    /// <summary>The log and the input line; while <see cref="Covered"/>, hidden, or the input line under the newest lines while open.</summary>
    public PanelContainer Panel { get; } = new() { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>
    /// While <see cref="Covered"/> and closed, the newest line since the cover came, alone, in the screen's bottom margin: the
    /// inventory and skill windows leave 24 px free under them and the run-end panels more, so a notice shows without covering them.
    /// </summary>
    public Label NoticeStrip { get; } = new() { Name = "NoticeStrip", Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>
    /// Another panel holds the input gate (a window or menu, or a run-end or revive panel): new lines show in <see cref="NoticeStrip"/>
    /// instead of over it. The chat can still open over a panel that takes no keys, as the input line under the newest lines.
    /// </summary>
    public bool Covered { get; private set; }

    /// <summary>The longest line the town takes (its chat setup), or the default before one came or with no town.</summary>
    public int MaxChars => _connection?.ChatMaxChars ?? ChatLimits.DefaultMaxMessageChars;

    public Label NearbyTab { get; } = new() { Name = "Nearby", Text = "Nearby" };

    public Label PartyTab { get; } = new() { Name = "Party", Text = "Party" };

    /// <summary>The lines shown, oldest first (system lines have no sender).</summary>
    public IReadOnlyList<ChatLineMessage> Lines => _lines;

    /// <summary>The channel chosen in town with Tab.</summary>
    public ChatChannel TownChannel { get; private set; } = ChatChannel.Nearby;

    /// <summary>Lines handed to the town since the chat was last emptied.</summary>
    public int Sent { get; private set; }

    /// <summary>
    /// Whether the player is in a party (set by the party HUD); out of one, party is greyed out and the channel is nearby again
    /// once the input line is closed.
    /// </summary>
    public bool InParty
    {
        get => _inParty;
        set
        {
            if (_inParty == value) return;
            _inParty = value;
            // A line typed for the party stays a party line, refused by the town, never sent to whoever stands nearby.
            if (!value && !IsOpen) TownChannel = ChatChannel.Nearby;
            ShowTabs();
        }
    }

    private bool _inParty;

    /// <summary>In a dungeon every line goes to the party.</summary>
    public static bool InDungeon => DungeonRun.Current is not null;

    /// <summary>The channel the next line goes on: in town the one picked with Tab.</summary>
    public ChatChannel Channel => InDungeon ? ChatChannel.Party : TownChannel;

    /// <summary>The chat window in <paramref name="tree"/>, or null.</summary>
    public static ChatWindow? In(SceneTree tree) => tree.GetFirstNodeInGroup(Group) as ChatWindow;

    /// <summary>Shows a game notice as a system line in <paramref name="tree"/>'s chat.</summary>
    public static void SystemLine(SceneTree tree, string text) => In(tree)?.Add(new ChatLineMessage(ChatChannel.System, "", text));

    /// <summary>Empties the chat in <paramref name="tree"/> (the session's lines end when the player leaves the world).</summary>
    public static void ClearIn(SceneTree tree) => In(tree)?.Clear();

    public override void _Ready()
    {
        Layer = 87; // over the inventory and skill windows (86), so a notice they cause shows; under the system menu (90)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
        _connection = WorldEntry.Connection(GetTree());
        if (_connection is null) return;
        _connection.MessageReceived += OnMessage;
        // Cleared when a session begins, not at Enter world: chat has its own channel, so a line can arrive before the join's state.
        // A hop between the town and a dungeon keeps the log.
        _connection.SessionStarted += Clear;
    }

    public override void _ExitTree()
    {
        if (_connection is not null)
        {
            _connection.MessageReceived -= OnMessage;
            _connection.SessionStarted -= Clear;
        }
        _connection = null;
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        var shown = PlayerController.Local is not null;
        _root.Visible = shown;
        if (!shown && IsOpen) Close();
        if (shown) ShowTabs();
        ApplyLook();
        if (InputLine.MaxLength != MaxChars) InputLine.MaxLength = MaxChars;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (IsOpen || @event.IsEcho() || !_root.Visible) return;
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit || KeysTakenElsewhere()) return;
        // Tab switches only while open, where the tabs show what it did.
        if (!@event.IsActionPressed(InputActions.Chat)) return;
        Open();
        GetViewport().SetInputAsHandled();
    }

    public override void _Input(InputEvent @event)
    {
        // Before the input line and the system menu: Enter sends, Esc cancels, Tab switches instead of moving the focus.
        if (!IsOpen || !IsTop || @event.IsEcho()) return;
        if (@event.IsActionPressed(InputActions.Chat)) Submit();
        else if (SystemMenu.IsToggle(@event)) Cancel();
        else if (@event.IsActionPressed(InputActions.ChatChannel)) SwitchChannel();
        else return;
        GetViewport().SetInputAsHandled();
    }

    /// <summary>Sends the typed line on <see cref="Channel"/> and closes; an empty line only closes.</summary>
    public void Submit()
    {
        var text = InputLine.Text;
        var channel = Channel;
        InputLine.Clear();
        Close();
        if (text.Trim().Length == 0) return;
        if (InDungeon && IsTradeCommand(text))
        {
            Add(new ChatLineMessage(ChatChannel.System, "", TradeText.NotInTownText));
            return;
        }
        // During a hop the connection is between servers: the line would land on whichever one joined first, or nowhere.
        if (!WorldEntry.Online || WorldTravel.Active(GetTree()) || _connection is null || !_connection.SendChat(channel, text))
        {
            Add(new ChatLineMessage(ChatChannel.System, "", NoConnectionText));
            return;
        }
        Sent++;
    }

    /// <summary>The trade command, as the server reads a command's name (case folded, then whitespace).</summary>
    public static bool IsTradeCommand(string text)
    {
        var line = text.Trim();
        if (!line.StartsWith('/')) return false;
        var name = line[1..].Split((char[]?)null, 2)[0];
        return string.Equals(name, TownTrades.CommandName, System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Closes without sending; the typed text is dropped.</summary>
    public void Cancel()
    {
        InputLine.Clear();
        Close();
    }

    /// <summary>Tab: nearby and party in town when in a party, or back to nearby from a party that ended; nothing to switch otherwise.</summary>
    public void SwitchChannel()
    {
        if (InDungeon || (!InParty && TownChannel == ChatChannel.Nearby)) return;
        TownChannel = TownChannel == ChatChannel.Party ? ChatChannel.Nearby : ChatChannel.Party;
        ShowTabs();
    }

    public override void TakeFocus() => InputLine.GrabFocus();

    protected override bool CanOpen() => PlayerController.Local is not null && !KeysTakenElsewhere();

    protected override void ShowPanel(bool shown)
    {
        _inputRow.Visible = shown;
        if (!shown && !_inParty) TownChannel = ChatChannel.Nearby;
        ShowTabs();
        ApplyLook();
    }

    protected override void OnClosed()
    {
        foreach (var node in GetTree().GetNodesInGroup(ThirdPersonCamera.Group))
            if (node is ThirdPersonCamera camera) camera.Recapture();
    }

    /// <summary>Another panel holding the gate takes the keys (a window, the menu, the console).</summary>
    private static bool KeysTakenElsewhere() => UiInputGate.Top is GatedPanel { HandlesKeys: true } top && top is not ChatWindow;

    private void OnMessage(IMessage message)
    {
        switch (message)
        {
            case ChatLineMessage line:
                Add(line);
                break;
            case ChatRefusedMessage refused:
                Add(new ChatLineMessage(ChatChannel.System, "", RefusalText(refused.Reason)));
                break;
        }
    }

    private void Add(ChatLineMessage line)
    {
        _lines.Add(line);
        ApplyLook();
        if (Covered)
        {
            // A Label never parses BBCode either.
            NoticeStrip.Text = Plain(line);
            NoticeStrip.Modulate = ColorOf(line.Channel);
            NoticeStrip.Visible = !IsOpen;
        }
        // Dropped a batch at a time, so the log is redrawn once per batch, not on every line.
        if (_lines.Count > MaxLines + MaxLines / 5)
        {
            _lines.RemoveRange(0, _lines.Count - MaxLines);
            Redraw();
            return;
        }
        Write(line, _lines.Count > 1);
    }

    private void Clear()
    {
        _lines.Clear();
        Log.Clear();
        NoticeStrip.Text = "";
        NoticeStrip.Visible = false;
        Sent = 0;
        ApplyLook();
    }

    private void Redraw()
    {
        Log.Clear();
        for (var i = 0; i < _lines.Count; i++) Write(_lines[i], i > 0);
    }

    // Plain text inside a colour: AddText never parses BBCode, so "[color=...]" in a line shows as typed.
    private void Write(ChatLineMessage line, bool newline)
    {
        if (newline) Log.Newline();
        Log.PushColor(ColorOf(line.Channel));
        Log.AddText(Plain(line));
        Log.Pop();
    }

    /// <summary>How a line reads: its channel, its sender (none for a system line) and its text.</summary>
    public static string Plain(ChatLineMessage line) =>
        line.SenderName.Length > 0 ? $"[{ChannelName(line.Channel)}] {line.SenderName}: {line.Text}" : $"[{ChannelName(line.Channel)}] {line.Text}";

    private void ShowTabs()
    {
        var channel = Channel;
        NearbyTab.Visible = !InDungeon;
        NearbyTab.Modulate = channel == ChatChannel.Nearby ? NearbyColor : Greyed;
        PartyTab.Modulate = channel == ChatChannel.Party ? PartyColor : Greyed;
        PartyTab.TooltipText = InDungeon || InParty ? "" : NotInPartyTip;
    }

    public static Color ColorOf(ChatChannel channel) => channel switch
    {
        ChatChannel.Party => PartyColor,
        ChatChannel.System => SystemColor,
        _ => NearbyColor,
    };

    /// <summary>The channel's name in a line (placeholder text).</summary>
    public static string ChannelName(ChatChannel channel) => channel switch
    {
        ChatChannel.Nearby => "Nearby",
        ChatChannel.Party => "Party",
        ChatChannel.System => "System",
        var other => other.ToString(),
    };

    /// <summary>Shown when a line can't reach a server (placeholder text).</summary>
    public const string NoConnectionText = "Chat needs a connection to a server.";

    /// <summary>The greyed party tab's tooltip (placeholder text).</summary>
    public const string NotInPartyTip = "Not in a party";

    /// <summary>Why the server refused a line (placeholder text).</summary>
    public static string RefusalText(ChatRefusal reason) => reason switch
    {
        ChatRefusal.RateLimited => "You are sending messages too fast. Wait a moment.",
        ChatRefusal.Empty => "There is nothing to send.",
        ChatRefusal.TooLong => "That message is too long.",
        ChatRefusal.ControlCharacters => "That message has characters chat can't send.",
        ChatRefusal.Muted => "You are muted.",
        ChatRefusal.NotInParty => "You are not in a party.",
        ChatRefusal.NotInWorld => "Your message couldn't be sent from here. Try again.",
        ChatRefusal.WrongChannel => "That channel can't be used.",
        ChatRefusal.TooManyMarks => "That message stacks too many marks on one letter.",
        var other => $"The message was refused ({other}).",
    };

    private void BuildUi()
    {
        _root.MouseFilter = Control.MouseFilterEnum.Ignore;
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var panel = Panel;
        panel.AnchorLeft = 0f;
        panel.AnchorRight = 0f;
        panel.AnchorTop = 1f;
        panel.AnchorBottom = 1f;
        panel.OffsetLeft = Margin;
        panel.OffsetRight = Margin + Width;
        panel.OffsetBottom = -BottomOffset;
        _root.AddChild(panel);

        var box = new VBoxContainer { Name = "Box", MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 4);
        panel.AddChild(box);

        Log.MouseFilter = Control.MouseFilterEnum.Ignore;
        Log.FocusMode = Control.FocusModeEnum.None;
        Log.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        Log.AddThemeFontSizeOverride("normal_font_size", 13);
        // Readable over the world when the box isn't drawn.
        Log.AddThemeConstantOverride("outline_size", 4);
        Log.AddThemeColorOverride("font_outline_color", Colors.Black);
        box.AddChild(Log);

        _inputRow.AddThemeConstantOverride("separation", 6);
        NearbyTab.AddThemeFontSizeOverride("font_size", 12);
        PartyTab.AddThemeFontSizeOverride("font_size", 12);
        PartyTab.MouseFilter = Control.MouseFilterEnum.Pass;
        _inputRow.AddChild(NearbyTab);
        _inputRow.AddChild(PartyTab);
        InputLine.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        InputLine.PlaceholderText = "Say something";
        InputLine.TextSubmitted += _ => Submit();
        _inputRow.AddChild(InputLine);
        box.AddChild(_inputRow);

        // One line in the bottom margin, from the left margin to the right one; clipped with an ellipsis, never wrapped.
        NoticeStrip.AnchorLeft = 0f;
        NoticeStrip.AnchorRight = 1f;
        NoticeStrip.AnchorTop = 1f;
        NoticeStrip.AnchorBottom = 1f;
        NoticeStrip.OffsetLeft = Margin;
        NoticeStrip.OffsetRight = -Margin;
        NoticeStrip.OffsetTop = -NoticeStripHeight - 2f;
        NoticeStrip.OffsetBottom = -2f;
        NoticeStrip.VerticalAlignment = VerticalAlignment.Center;
        NoticeStrip.AutowrapMode = TextServer.AutowrapMode.Off;
        NoticeStrip.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        NoticeStrip.AddThemeFontSizeOverride("font_size", 13);
        NoticeStrip.AddThemeConstantOverride("outline_size", 4);
        NoticeStrip.AddThemeColorOverride("font_outline_color", Colors.Black);
        _root.AddChild(NoticeStrip);
        ApplyLook();
    }

    /// <summary>
    /// Open: the box and the full log. Closed: no box, only the last few lines over the world, and nothing at all with no
    /// lines, so an idle chat never darkens the view in a fight.
    /// While <see cref="Covered"/>: closed, no panel at all (lines go to <see cref="NoticeStrip"/>); open (over a run-end panel,
    /// which takes no keys), the input line under the newest lines from the bottom margin where the strip sits, placed clear of the
    /// panel's box (<see cref="OverPanelBox"/>).
    /// </summary>
    private void ApplyLook()
    {
        var covered = _root.Visible && OthersHoldGate();
        if (covered != Covered)
        {
            Covered = covered;
            NoticeStrip.Text = "";
        }
        NoticeStrip.Visible = covered && !IsOpen && NoticeStrip.Text.Length > 0;
        if (NoticeStrip.Visible) PlaceNoticeStrip();
        var look = (IsOpen, covered) switch
        {
            (true, true) => Look.InputOnly,
            (true, false) => Look.Open,
            (false, true) => Look.Hidden,
            _ => _lines.Count > 0 ? Look.Lines : Look.Empty,
        };
        // The panel's box can change size while it is open (its chests appear), so the box over it is placed again every frame.
        var over = look == Look.InputOnly ? OverPanelBox() : default;
        if (look == _look && over == _over) return;
        _look = look;
        _over = over;
        Panel.Visible = look != Look.Hidden;
        Panel.AddThemeStyleboxOverride("panel", IsOpen ? _openBox : _closedBox);
        Log.Visible = look is Look.Open or Look.Lines || (look == Look.InputOnly && over.LogHeight > 0);
        var height = look switch
        {
            Look.Open => LogHeight,
            Look.InputOnly => over.LogHeight,
            _ => ClosedLogHeight,
        };
        Log.CustomMinimumSize = new Vector2(0, height);
        if (look == Look.InputOnly)
        {
            Panel.OffsetRight = Margin + over.Width;
            Panel.OffsetBottom = -2f;
            Panel.OffsetTop = -2f - InputOnlyHeight - height;
            return;
        }
        Panel.OffsetRight = Margin + Width;
        Panel.OffsetBottom = -BottomOffset;
        Panel.OffsetTop = -BottomOffset - height - (IsOpen ? 34f : 12f);
    }

    /// <summary>The chat's box while typing over a run-end or revive panel: its width and the height of the lines above the input.</summary>
    private readonly record struct OverBox(float Width, float LogHeight);

    private OverBox _over;

    /// <summary>
    /// Where the box over a panel goes, from the bottom left: the full box (360 px, about three lines) if it is clear of every open
    /// run-end or revive panel box; else as many whole lines as fit under the lowest one in its way; else, when not even the input
    /// row fits under it (a results panel with a long chest list reaches the screen's bottom margin), a column left of it with the
    /// lines; else the full box over the panel, as nothing fits beside it.
    /// </summary>
    private OverBox OverPanelBox()
    {
        var screen = GetViewport().GetVisibleRect().Size;
        var covers = Covers();
        var full = new OverBox(InputOnlyWidth, InputOnlyLogHeight);
        if (Clear(full)) return full;
        for (var lines = InputOnlyLogHeight - LineHeight; lines >= 0f; lines -= LineHeight)
        {
            var fewer = new OverBox(InputOnlyWidth, lines < LineHeight ? 0f : lines);
            if (Clear(fewer)) return fewer;
        }
        var left = Margin + InputOnlyWidth;
        foreach (var cover in covers)
            if (cover.Intersects(Rect(full))) left = Mathf.Min(left, cover.Position.X - CoverGap);
        var column = new OverBox(left - Margin, InputOnlyLogHeight);
        return column.Width >= MinColumnWidth && Clear(column) ? column : full;

        Rect2 Rect(OverBox box)
        {
            var height = InputOnlyHeight + box.LogHeight;
            return new Rect2(Margin, screen.Y - 2f - height - CoverGap, box.Width + CoverGap, height + CoverGap);
        }

        bool Clear(OverBox box)
        {
            var rect = Rect(box);
            foreach (var cover in covers)
                if (cover.Intersects(rect)) return false;
            return true;
        }
    }

    /// <summary>The screen boxes of the open run-end and revive panels, which the chat keeps clear of while they cover it.</summary>
    private List<Rect2> Covers()
    {
        var covers = new List<Rect2>(RunEndPanel.OpenFrameRects());
        if (GetTree().GetFirstNodeInGroup(RevivePanel.Group) is RevivePanel { Shown: true } revive && revive.Frame.IsVisibleInTree())
            covers.Add(revive.Frame.GetGlobalRect());
        return covers;
    }

    /// <summary>
    /// The strip spans the bottom margin; a panel reaching into it (a results panel with a long chest list) narrows it to the
    /// space left of the panel, or leaves it full width when that space is too narrow to read.
    /// </summary>
    private void PlaceNoticeStrip()
    {
        var screen = GetViewport().GetVisibleRect().Size;
        var full = new Rect2(Margin, screen.Y - 2f - NoticeStripHeight - CoverGap, screen.X - 2f * Margin, NoticeStripHeight + CoverGap);
        var right = screen.X - Margin;
        foreach (var cover in Covers())
            if (cover.Intersects(full)) right = Mathf.Min(right, cover.Position.X - CoverGap);
        NoticeStrip.OffsetRight = right - Margin >= MinColumnWidth ? right - screen.X : -Margin;
    }

    /// <summary>Another panel holds the input gate: a window or menu that takes the keys, or a run-end or revive panel.</summary>
    private bool OthersHoldGate() => UiInputGate.OwnerCount > (UiInputGate.IsOpenBy(this) ? 1 : 0);

    private enum Look { Unset, Empty, Lines, Open, Hidden, InputOnly }

    private Look _look = Look.Unset;

    private readonly StyleBoxFlat _openBox = new()
    {
        BgColor = new Color(0.04f, 0.04f, 0.06f, 0.55f),
        ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 6, ContentMarginBottom = 6,
    };

    // Same margins as the open box, so the lines don't jump when it opens.
    private readonly StyleBoxEmpty _closedBox = new()
    {
        ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 6, ContentMarginBottom = 6,
    };
}
