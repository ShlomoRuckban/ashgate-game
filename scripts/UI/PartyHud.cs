using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Online;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. The party as the town sends it (<see cref="PartyView"/>, fed by the game's connection): a frame at the top left with
/// the other members' names, levels and HP and who leads, each with a Trade button that sends the same request as
/// <c>/trade name</c>, shown while in a party; and the invite prompt at the top centre with
/// Accept and Decline (hold Ctrl for the cursor; <c>/accept</c> and <c>/decline</c> in chat do the same), shown while an invite
/// waits; and the dungeon's ready check under it (each member's answer, the countdown, Ready and Not now), shown while a start
/// runs. Party notices and refusals go to the chat as system lines, and the chat's party tab follows <see cref="PartyView.InParty"/>.
/// In a dungeon the frame stays, greyed (<see cref="Stale"/>). Takes no input gate. Emptied when a new session begins. Placeholder
/// look and text (PROVENANCE.md).
/// </summary>
public partial class PartyHud : CanvasLayer
{
    public const string Group = "party_hud";

    private const float FrameWidth = 230f, TradeWidth = 52f;
    private const int TradeGap = 6;
    private const float BarWidth = FrameWidth - 20 - TradeWidth - TradeGap;

    private ClientConnection? _connection;
    private int _drawn = -1;
    private readonly Control _root = new() { Name = "Root", MouseFilter = Control.MouseFilterEnum.Ignore };
    private readonly VBoxContainer _rows = new() { Name = "Rows", MouseFilter = Control.MouseFilterEnum.Ignore };

    public PartyView View { get; } = new();

    /// <summary>The party frame, shown while in a party.</summary>
    public PanelContainer Frame { get; } = new() { Name = "Frame", MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>The frame's first line: the party's size, and whether this player leads.</summary>
    public Label Header { get; } = new() { Name = "Header", MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>The invite prompt, shown while an invite waits for an answer (the oldest first).</summary>
    public PanelContainer Prompt { get; } = new() { Name = "Prompt" };

    public Label PromptText { get; } = new() { Name = "PromptText", MouseFilter = Control.MouseFilterEnum.Ignore };

    public Button AcceptButton { get; } = new() { Name = "Accept", Text = "Accept", FocusMode = Control.FocusModeEnum.None };

    public Button DeclineButton { get; } = new() { Name = "Decline", Text = "Decline", FocusMode = Control.FocusModeEnum.None };

    /// <summary>The dungeon's ready check (a party's or a solo start): who answered, the countdown, Ready and Not now.</summary>
    public PanelContainer ReadyPanel { get; } = new() { Name = "ReadyPanel" };

    /// <summary>One line per member of the start: its name and whether it answered ready.</summary>
    public Label ReadyMembers { get; } = new() { Name = "ReadyMembers", MouseFilter = Control.MouseFilterEnum.Ignore };

    /// <summary>Waiting for answers, the countdown, or the launch.</summary>
    public Label ReadyStatus { get; } = new() { Name = "ReadyStatus", MouseFilter = Control.MouseFilterEnum.Ignore };

    public Button ReadyButton { get; } = new() { Name = "Ready", Text = "Ready", FocusMode = Control.FocusModeEnum.None };

    public Button NotNowButton { get; } = new() { Name = "NotNow", Text = "Not now", FocusMode = Control.FocusModeEnum.None };

    /// <summary>What each member row says, in the frame's order (the other members, in join order).</summary>
    public IReadOnlyList<string> RowTexts => [.. _rows.GetChildren().OfType<Control>().Select(r => r.GetNode<Label>("Name").Text + " " + r.GetNode<Label>("Vitals/Bar/Hp").Text)];

    /// <summary>Whether the invite prompt shows this frame (read before this node's own process sets it).</summary>
    public bool PromptShown => PlayerController.Local is not null && View.Invites.Count > 0;

    /// <summary>The invite prompt's bottom edge, in screen pixels.</summary>
    public float PromptBottom => Prompt.OffsetTop + Prompt.GetCombinedMinimumSize().Y;

    /// <summary>The Trade button on member <paramref name="player"/>'s row, or null.</summary>
    public Button? TradeButton(long player) => _rows.GetNodeOrNull<Button>($"Member{player}/Vitals/Trade");

    /// <summary>The party HUD in <paramref name="tree"/>, or null.</summary>
    public static PartyHud? In(SceneTree tree) => tree.GetFirstNodeInGroup(Group) as PartyHud;

    public override void _Ready()
    {
        Layer = 41; // with the HUD, under the windows and the chat
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
        _connection = WorldEntry.Connection(GetTree());
        if (_connection is null) return;
        _connection.MessageReceived += OnMessage;
        _connection.SessionStarted += OnSessionStarted;
        _connection.Hopped += OnHopped;
    }

    public override void _ExitTree()
    {
        if (_connection is not null)
        {
            _connection.MessageReceived -= OnMessage;
            _connection.SessionStarted -= OnSessionStarted;
            _connection.Hopped -= OnHopped;
        }
        _connection = null;
    }

    public override void _Process(double delta)
    {
        var shown = PlayerController.Local is not null;
        _root.Visible = shown;
        if (ChatWindow.In(GetTree()) is { } chat) chat.InParty = View.InParty;
        Frame.Visible = shown && View.InParty;
        Prompt.Visible = PromptShown;
        ReadyPanel.Visible = shown && View.Start != StartView.None;
        if (ReadyPanel.Visible) DrawReady();
        var stale = OnDungeonLink;
        if (_drawn == View.Applied && stale == Stale) return;
        _drawn = View.Applied;
        Stale = stale;
        Redraw();
    }

    /// <summary>
    /// The frame shows the party as the town last sent it, greyed: on a dungeon (or on the way there) no party state comes, so the
    /// members' HP and the lead may have changed since.
    /// </summary>
    public bool Stale { get; private set; }

    public override void _PhysicsProcess(double delta) => View.Step();

    /// <summary>Answers the running ready check, through the town.</summary>
    public void AnswerReady(bool ready)
    {
        if (View.StartId == 0) return;
        if (_connection?.SendPartyCommand(ready ? PartyCommand.Ready : PartyCommand.NotNow, View.StartId) is null)
            ChatWindow.SystemLine(GetTree(), ChatWindow.NoConnectionText);
    }

    private void DrawReady()
    {
        var self = View.Self;
        var members = View.InParty
            ? View.State.Members.Select(m => PartyText.MemberAnswer(m.Player == self ? "You" : m.Name, View.IsReady(m.Player)))
            : [PartyText.MemberAnswer("You", View.IsReady(self))];
        ReadyMembers.Text = string.Join("\n", members);
        ReadyStatus.Text = View.Start switch
        {
            StartView.Countdown => PartyText.Countdown((View.CountdownTicks + Engine.PhysicsTicksPerSecond - 1) / Engine.PhysicsTicksPerSecond),
            StartView.Launching => PartyText.Launching,
            _ => ReadyHint,
        };
        // "Not now" still cancels during the countdown; once the launch began answers change nothing.
        ReadyButton.Visible = View.Start == StartView.ReadyCheck;
        ReadyButton.Disabled = View.IsReady(self);
        NotNowButton.Visible = View.Start is StartView.ReadyCheck or StartView.Countdown;
    }

    /// <summary>The ready check's line while answers are awaited (placeholder text).</summary>
    public const string ReadyHint = "Hold Ctrl to click.";

    private void OnSessionStarted()
    {
        View.Clear();
        View.Self = 0;
        _drawn = -1;
    }

    // The frame stays both ways; the town's join state replaces it on the way back.
    private void OnHopped()
    {
        View.Hopped();
        _drawn = -1;
    }

    // The connection is on a dungeon, or on its way there.
    private bool OnDungeonLink => WorldTravel.In(GetTree()) is { } travel ? travel.Leg == Online.Sessions.TravelLeg.ToDungeon : WorldEntry.InDungeon;

    private void OnMessage(IMessage message)
    {
        // The party's ids are the town's: a dungeon's player id would make the player a row of their own frame.
        if (_connection?.JoinResult is { Joined: true } joined && !OnDungeonLink && View.Self != joined.PlayerId)
        {
            View.Self = joined.PlayerId;
            _drawn = -1;
        }
        if (View.Apply(message) is { } line) ChatWindow.SystemLine(GetTree(), line);
    }

    /// <summary>Accepts or declines the invite the prompt shows, through the town.</summary>
    public void Answer(bool accept)
    {
        if (View.Invites.Count == 0) return;
        var inviter = View.Invites[0].Inviter;
        if (_connection?.SendPartyCommand(accept ? PartyCommand.Accept : PartyCommand.Decline, inviter) is { } sequence)
            View.Answering(sequence, inviter);
        else ChatWindow.SystemLine(GetTree(), ChatWindow.NoConnectionText);
    }

    private void Redraw()
    {
        var state = View.State;
        Header.Text = Stale ? $"{HeaderText(state.Members.Count, View.IsLeader)}\n{StaleNote}" : HeaderText(state.Members.Count, View.IsLeader);
        Frame.Modulate = Stale ? StaleTint : Colors.White;
        foreach (var child in _rows.GetChildren())
        {
            _rows.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var m in View.Others)
        {
            var row = Row(m, m.Player == state.Leader);
            // Trades are the town's only.
            row.GetNode<Button>("Vitals/Trade").Disabled = Stale;
            _rows.AddChild(row);
        }
        if (View.Invites.Count > 0) PromptText.Text = PromptLine(View.Invites[0].InviterName);
    }

    private static Control Row(PartyMemberEntry m, bool leads)
    {
        var row = new VBoxContainer { Name = $"Member{m.Player}", MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 1);
        var name = new Label { Name = "Name", Text = MemberLine(m.Name, m.Level, leads), MouseFilter = Control.MouseFilterEnum.Ignore };
        name.AddThemeFontSizeOverride("font_size", 14);
        row.AddChild(name);
        // The Trade button shares the HP bar's line, so the name line keeps its full width for the lead mark.
        var vitals = new HBoxContainer { Name = "Vitals", MouseFilter = Control.MouseFilterEnum.Ignore };
        vitals.AddThemeConstantOverride("separation", TradeGap);
        var bar = new Control
        {
            Name = "Bar", CustomMinimumSize = new Vector2(BarWidth, 14), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        bar.AddChild(new ColorRect { Name = "Back", Color = new Color(0.05f, 0.05f, 0.06f, 0.9f), Size = new Vector2(BarWidth, 14), MouseFilter = Control.MouseFilterEnum.Ignore });
        var ratio = m.MaxHp > 0 ? (float)m.Hp / m.MaxHp : 0f;
        bar.AddChild(new ColorRect { Name = "Fill", Color = new Color(0.75f, 0.12f, 0.1f), Size = new Vector2(BarWidth * ratio, 14), MouseFilter = Control.MouseFilterEnum.Ignore });
        var hp = new Label { Name = "Hp", Text = HpHud.Text(m.Hp, m.MaxHp), HorizontalAlignment = HorizontalAlignment.Center, Size = new Vector2(BarWidth, 14), MouseFilter = Control.MouseFilterEnum.Ignore };
        hp.AddThemeFontSizeOverride("font_size", 11);
        hp.AddThemeColorOverride("font_outline_color", Colors.Black);
        hp.AddThemeConstantOverride("outline_size", 3);
        bar.AddChild(hp);
        vitals.AddChild(bar);
        var trade = new Button
        {
            Name = "Trade", Text = TradeButtonText, FocusMode = Control.FocusModeEnum.None, TooltipText = TradeTip(m.Name),
            CustomMinimumSize = new Vector2(TradeWidth, 0),
        };
        trade.AddThemeFontSizeOverride("font_size", 11);
        var member = m.Name;
        trade.Pressed += () => TradeWindow.In(trade.GetTree())?.Ask(member);
        vitals.AddChild(trade);
        row.AddChild(vitals);
        return row;
    }

    /// <summary>The frame's header (placeholder text).</summary>
    public static string HeaderText(int members, bool leader) => leader ? $"Party ({members}) - you lead" : $"Party ({members})";

    /// <summary>The greyed frame's second header line (placeholder text).</summary>
    public const string StaleNote = "As last seen in town";

    private static readonly Color StaleTint = new(0.6f, 0.6f, 0.65f, 0.7f);

    /// <summary>A member's line: name, level and a lead mark (placeholder text).</summary>
    public static string MemberLine(string name, int level, bool leads) => $"{name}  Lv {level}{(leads ? "  (leader)" : "")}";

    /// <summary>A member row's trade button and its tooltip (placeholder text).</summary>
    public const string TradeButtonText = "Trade";

    public static string TradeTip(string name) => $"Ask {name} to trade (hold Ctrl to click)";

    /// <summary>The invite prompt's line (placeholder text).</summary>
    public static string PromptLine(string inviter) => $"{inviter} invites you to a party.\nHold Ctrl to click, or type /accept or /decline.";

    private void BuildUi()
    {
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        // Under the dungeon's grade badge (top left, about 20 to 60 px).
        Frame.Position = new Vector2(24, 80);
        Frame.CustomMinimumSize = new Vector2(FrameWidth, 0);
        Frame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.04f, 0.06f, 0.6f),
            ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 6, ContentMarginBottom = 8,
        });
        var box = new VBoxContainer { Name = "Box", MouseFilter = Control.MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 6);
        Header.AddThemeFontSizeOverride("font_size", 15);
        Header.AddThemeColorOverride("font_color", ChatWindow.PartyColor);
        box.AddChild(Header);
        _rows.AddThemeConstantOverride("separation", 6);
        box.AddChild(_rows);
        Frame.AddChild(box);
        Frame.Visible = false;
        _root.AddChild(Frame);

        Prompt.AnchorLeft = 0.5f;
        Prompt.AnchorRight = 0.5f;
        Prompt.OffsetLeft = -190;
        Prompt.OffsetRight = 190;
        Prompt.OffsetTop = 120;
        Prompt.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.09f, 0.85f),
            BorderColor = ChatWindow.PartyColor, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 10, ContentMarginBottom = 10,
        });
        var prompt = new VBoxContainer { Name = "Box" };
        prompt.AddThemeConstantOverride("separation", 8);
        PromptText.HorizontalAlignment = HorizontalAlignment.Center;
        PromptText.AddThemeFontSizeOverride("font_size", 14);
        prompt.AddChild(PromptText);
        var buttons = new HBoxContainer { Name = "Buttons", Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 16);
        AcceptButton.Pressed += () => Answer(true);
        DeclineButton.Pressed += () => Answer(false);
        buttons.AddChild(AcceptButton);
        buttons.AddChild(DeclineButton);
        prompt.AddChild(buttons);
        Prompt.AddChild(prompt);
        Prompt.Visible = false;
        _root.AddChild(Prompt);

        // Under the invite prompt, which can still be up from before the check.
        ReadyPanel.AnchorLeft = 0.5f;
        ReadyPanel.AnchorRight = 0.5f;
        ReadyPanel.OffsetLeft = -150;
        ReadyPanel.OffsetRight = 150;
        ReadyPanel.OffsetTop = 230;
        ReadyPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.09f, 0.85f),
            BorderColor = ChatWindow.PartyColor, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 10, ContentMarginBottom = 10,
        });
        var ready = new VBoxContainer { Name = "Box" };
        ready.AddThemeConstantOverride("separation", 6);
        var title = new Label { Name = "Title", Text = PartyText.ReadyCheckTitle, HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore };
        title.AddThemeFontSizeOverride("font_size", 15);
        title.AddThemeColorOverride("font_color", ChatWindow.PartyColor);
        ready.AddChild(title);
        ReadyMembers.HorizontalAlignment = HorizontalAlignment.Center;
        ReadyMembers.AddThemeFontSizeOverride("font_size", 14);
        ready.AddChild(ReadyMembers);
        ReadyStatus.HorizontalAlignment = HorizontalAlignment.Center;
        ReadyStatus.AddThemeFontSizeOverride("font_size", 13);
        ready.AddChild(ReadyStatus);
        var readyButtons = new HBoxContainer { Name = "Buttons", Alignment = BoxContainer.AlignmentMode.Center };
        readyButtons.AddThemeConstantOverride("separation", 16);
        ReadyButton.Pressed += () => AnswerReady(true);
        NotNowButton.Pressed += () => AnswerReady(false);
        readyButtons.AddChild(ReadyButton);
        readyButtons.AddChild(NotNowButton);
        ready.AddChild(readyButtons);
        ReadyPanel.AddChild(ready);
        ReadyPanel.Visible = false;
        _root.AddChild(ReadyPanel);
    }
}
