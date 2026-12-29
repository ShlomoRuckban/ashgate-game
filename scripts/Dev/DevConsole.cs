using System.Collections.Generic;
#if DEBUG
using Ashgate.Combat.Commands;
#endif
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.UI;
using Godot;

namespace Ashgate.Dev;

/// <summary>
/// The console, toggled with the key left of 1 (<see cref="ToggleAction"/>). Online (joined to a server) every line goes to the
/// server, which checks the role it holds for the account and runs it (<see cref="ClientConnection.SendConsole"/>); the console
/// opens only when the town's console setup lists a command for that role (<see cref="ClientConnection.ConsoleCommands"/>), and
/// this part ships in release builds (plan assumption 12). Offline, in debug builds only, the lines run on the local cheat
/// <see cref="Registry"/> (the offline test room's cheats, compiled out of release exports with the hitbox overlay and the cheat
/// tag). It is a <see cref="GatedPanel"/>: while it is open every <see cref="PlayerInput"/> reads nothing, so typing doesn't move
/// the character, and its text field has focus while it is the top panel.
/// </summary>
public partial class DevConsole : GatedPanel
{
    /// <summary>InputMap action that opens and closes the console. Added at runtime, so it isn't in the bindings file.</summary>
    public const string ToggleAction = "dev_console";

    public const int MaxOutputLines = 200;

    /// <summary>The reply to a line typed in a dungeon: the dungeon process runs no command yet.</summary>
    public const string TownOnlyText = "Commands run only in town for now.";

    /// <summary>How the console runs lines now.</summary>
    public enum ConsoleMode
    {
        /// <summary>It doesn't open: online with no command for the role, or offline in a release build.</summary>
        Closed,
        /// <summary>Lines go to the server.</summary>
        Online,
        /// <summary>Offline in a debug build: the local cheats.</summary>
        Local,
    }

#if DEBUG
    public CommandRegistry Registry { get; } = new();

    public HitboxOverlay Hitboxes { get; } = new() { Name = nameof(HitboxOverlay) };

    /// <summary>Corner tag listing the cheats not at their default (empty when none), so nobody playtests in slow motion by accident.</summary>
    public Label CheatTag { get; } = new() { Name = "CheatTag" };

    private (double TimeScale, bool God, bool Hitboxes)? _tagState;
#endif

    /// <summary>The console's text, oldest line first (at most <see cref="MaxOutputLines"/>).</summary>
    public IReadOnlyList<string> Output => _output;

    public LineEdit InputField { get; } = new() { Name = "Input", MaxLength = ConsoleWire.MaxLineChars };

    /// <summary>Lines sent to the server since start (online mode).</summary>
    public int SentToServer { get; private set; }

    private readonly List<string> _output = [];
    private readonly RichTextLabel _log = new() { Name = "Log" };
    private readonly PanelContainer _panel = new() { Name = "Panel" };
    private ClientConnection? _connection;

    /// <summary>How lines run now: online once joined to a server (open only with a command for the role), local offline in debug builds.</summary>
    public ConsoleMode Mode
    {
        get
        {
            if (WorldEntry.Online)
                return Connection() is { ConsoleCommands.Count: > 0 } ? ConsoleMode.Online : ConsoleMode.Closed;
#if DEBUG
            return ConsoleMode.Local;
#else
            return ConsoleMode.Closed;
#endif
        }
    }

    public override void _Ready()
    {
        Layer = 100;
        ProcessMode = ProcessModeEnum.Always;

        if (!InputMap.HasAction(ToggleAction))
        {
            InputMap.AddAction(ToggleAction);
            InputMap.ActionAddEvent(ToggleAction, new InputEventKey { PhysicalKeycode = Key.Quoteleft });
        }

        BuildUi();
#if DEBUG
        AddChild(Hitboxes);
        DevCheats.Register(Registry, this);
        Print("Dev console. Type 'help' for commands.");
        RefreshCheatTag();
#endif
    }

    public override void _ExitTree()
    {
        if (_connection is not null) _connection.MessageReceived -= OnMessage;
        _connection = null;
        base._ExitTree();
    }

    /// <summary>The connection autoload, found once it exists (it is added after this one) and then listened to for answers.</summary>
    private ClientConnection? Connection()
    {
        if (_connection is null && IsInsideTree() && WorldEntry.Connection(GetTree()) is { } found)
        {
            _connection = found;
            _connection.MessageReceived += OnMessage;
        }
        return _connection;
    }

    public override void _Process(double delta)
    {
        Connection();
        // Leaving the world (or a role with no command) shuts a console that can't run lines any more.
        if (IsOpen && Mode == ConsoleMode.Closed) Close();
#if DEBUG
        RefreshCheatTag();
#endif
    }

    public override void _Input(InputEvent @event)
    {
        // Open under another panel (the menu opened over it), the console leaves its keys to the top panel.
        if (IsOpen && !IsTop) return;
        if (@event.IsActionPressed(ToggleAction) && !@event.IsEcho())
        {
            if (IsOpen) Close();
            else Open();
            // A key that opens nothing (a Player's console) isn't taken from the game.
            if (IsOpen || Mode != ConsoleMode.Closed) GetViewport().SetInputAsHandled();
        }
        else if (IsOpen && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    // The console never opens over the menu, nor when it has nothing to run; the menu (or another panel) may open over it.
    protected override bool CanOpen() => Mode != ConsoleMode.Closed && !SystemMenu.IsOpenIn(GetTree());

    public override void TakeFocus() => InputField.GrabFocus();

    protected override void ShowPanel(bool shown) => _panel.Visible = shown;

    /// <summary>
    /// Takes one line as typed and submitted: online it goes to the server (its answer is printed when it comes), in a dungeon
    /// it is answered here with <see cref="TownOnlyText"/>; offline (debug builds) the local registry runs it.
    /// </summary>
    public void Enter(string line)
    {
        switch (Mode)
        {
            case ConsoleMode.Online:
                Print($"> {line}");
                if (WorldEntry.InDungeon) Print(TownOnlyText);
                else if (Connection()?.SendConsole(line) is null) Print("Not connected to the server.");
                else SentToServer++;
                break;
#if DEBUG
            case ConsoleMode.Local:
                Submit(line);
                break;
#endif
        }
    }

#if DEBUG
    /// <summary>Runs one line on the local cheats as if typed offline, and prints it with its result.</summary>
    public CommandResult Submit(string line)
    {
        Print($"> {line}");
        var result = Registry.Execute(line);
        if (result.Message.Length > 0) Print(result.Message);
        RefreshCheatTag();
        return result;
    }

    /// <summary>
    /// Turns off the local cheats that outlive a scene (the time scale and the hitbox overlay; god mode goes with the old
    /// player), for entering the online world: there the console sends lines to the server, so they couldn't be turned off.
    /// </summary>
    public static void EndLocalCheatsIn(SceneTree tree)
    {
        if (tree.Root.GetNodeOrNull<DevConsole>("DevTools/DevConsole") is { } console) console.EndLocalCheats();
        else DevCheats.SetTimeScale(1f);
    }

    public void EndLocalCheats()
    {
        var on = Engine.TimeScale != 1.0 || Hitboxes.Enabled;
        DevCheats.SetTimeScale(1f);
        Hitboxes.Enabled = false;
        RefreshCheatTag();
        if (on) Print("Local cheats turned off: the online world runs at normal time.");
    }

    /// <summary>Updates <see cref="CheatTag"/>; rebuilds its text only when a cheat changed.</summary>
    public void RefreshCheatTag()
    {
        var god = GetTree().GetFirstNodeInGroup(IDevCheatTarget.PlayerGroup) is IDevCheatTarget { GodMode: true };
        var state = (Engine.TimeScale, god, Hitboxes.Enabled);
        if (_tagState == state) return;
        _tagState = state;
        var parts = new List<string>();
        if (state.TimeScale != 1.0) parts.Add($"time x{state.TimeScale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}");
        if (god) parts.Add("god mode");
        if (state.Item3) parts.Add("hitboxes");
        CheatTag.Text = parts.Count == 0 ? "" : $"CHEATS: {string.Join(", ", parts)}";
        CheatTag.Visible = parts.Count > 0;
    }
#endif

    public void Print(string text)
    {
        foreach (var line in text.Split('\n')) _output.Add(line);
        if (_output.Count > MaxOutputLines) _output.RemoveRange(0, _output.Count - MaxOutputLines);
        _log.Text = string.Join('\n', _output);
    }

    private void OnMessage(IMessage message)
    {
        if (message is ConsoleResultMessage { Text.Length: > 0 } result) Print(result.Text);
    }

    private void BuildUi()
    {
        var panel = _panel;
        panel.Visible = false;
        panel.MouseFilter = Control.MouseFilterEnum.Stop;
        panel.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        panel.OffsetBottom = 280;
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.05f, 0.07f, 0.9f),
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 6, ContentMarginBottom = 6,
        });
        AddChild(panel);

        var box = new VBoxContainer();
        panel.AddChild(box);

        _log.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        _log.ScrollFollowing = true;
        _log.FocusMode = Control.FocusModeEnum.None;
        _log.BbcodeEnabled = false;
        box.AddChild(_log);

        InputField.PlaceholderText = "command (help lists them)";
        InputField.KeepEditingOnTextSubmit = true;
        InputField.TextSubmitted += OnSubmitted;
        box.AddChild(InputField);

#if DEBUG
        CheatTag.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        CheatTag.GrowVertical = Control.GrowDirection.Begin;
        CheatTag.Position += new Vector2(8, -8);
        CheatTag.MouseFilter = Control.MouseFilterEnum.Ignore;
        CheatTag.AddThemeColorOverride("font_color", new Color(1f, 0.8f, 0.2f));
        CheatTag.AddThemeColorOverride("font_outline_color", Colors.Black);
        CheatTag.AddThemeConstantOverride("outline_size", 4);
        AddChild(CheatTag);
#endif
    }

    private void OnSubmitted(string text)
    {
        InputField.Clear();
        if (text.Trim().Length > 0) Enter(text);
    }
}
