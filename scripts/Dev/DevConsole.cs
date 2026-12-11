#if DEBUG
using System.Collections.Generic;
using Ashgate.Combat.Commands;
using Ashgate.Controls;
using Godot;

namespace Ashgate.Dev;

/// <summary>
/// Dev-build cheat console, toggled with the key left of 1 (<see cref="ToggleAction"/>).
/// Every line goes through <see cref="Registry"/>. While it is open its text
/// field has focus and every <see cref="PlayerInput"/> is disabled, so typing
/// doesn't move the character. Compiled out of release exports.
/// </summary>
public partial class DevConsole : CanvasLayer
{
    /// <summary>InputMap action that opens and closes the console. Added at runtime, so it isn't in the bindings file.</summary>
    public const string ToggleAction = "dev_console";

    public const int MaxOutputLines = 200;

    public CommandRegistry Registry { get; } = new();

    public HitboxOverlay Hitboxes { get; } = new() { Name = nameof(HitboxOverlay) };

    public bool IsOpen => _panel.Visible;

    /// <summary>Corner tag listing the cheats not at their default (empty when none), so nobody playtests in slow motion by accident.</summary>
    public Label CheatTag { get; } = new() { Name = "CheatTag" };

    /// <summary>The console's text, oldest line first (at most <see cref="MaxOutputLines"/>).</summary>
    public IReadOnlyList<string> Output => _output;

    public LineEdit InputField { get; } = new() { Name = "Input" };

    private readonly List<string> _output = [];
    private readonly RichTextLabel _log = new() { Name = "Log" };
    private readonly PanelContainer _panel = new() { Name = "Panel" };
    private (double TimeScale, bool God, bool Hitboxes)? _tagState;
    private Input.MouseModeEnum _mouseModeBeforeOpen = Input.MouseModeEnum.Visible;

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
        AddChild(Hitboxes);
        DevCheats.Register(Registry, this);
        Print("Dev console. Type 'help' for commands.");
        RefreshCheatTag();
    }

    public override void _Process(double delta) => RefreshCheatTag();

    public override void _ExitTree()
    {
        if (IsOpen) SetPlayerInputEnabled(true);
    }

    public override void _Input(InputEvent @event)
    {
        if (@event.IsActionPressed(ToggleAction) && !@event.IsEcho())
        {
            if (IsOpen) Close();
            else Open();
            GetViewport().SetInputAsHandled();
        }
        else if (IsOpen && @event is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    public void Open()
    {
        if (IsOpen) return;
        _panel.Visible = true;
        SetPlayerInputEnabled(false);
        _mouseModeBeforeOpen = Input.MouseMode;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        InputField.GrabFocus();
    }

    public void Close()
    {
        if (!IsOpen) return;
        InputField.ReleaseFocus();
        _panel.Visible = false;
        SetPlayerInputEnabled(true);
        Input.MouseMode = _mouseModeBeforeOpen;
    }

    private void SetPlayerInputEnabled(bool enabled)
    {
        var tree = GetTree();
        foreach (var node in tree.GetNodesInGroup(PlayerInput.Group))
            if (node is PlayerInput input) input.Enabled = enabled;
        // A scene loaded while the console is open brings a new PlayerInput.
        if (enabled) tree.NodeAdded -= DisableNewPlayerInput;
        else tree.NodeAdded += DisableNewPlayerInput;
    }

    private static void DisableNewPlayerInput(Node node)
    {
        if (node is PlayerInput input) input.Enabled = false;
    }

    /// <summary>Runs one line as if typed and submitted, and prints it with its result.</summary>
    public CommandResult Submit(string line)
    {
        Print($"> {line}");
        var result = Registry.Execute(line);
        if (result.Message.Length > 0) Print(result.Message);
        RefreshCheatTag();
        return result;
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

    public void Print(string text)
    {
        foreach (var line in text.Split('\n')) _output.Add(line);
        if (_output.Count > MaxOutputLines) _output.RemoveRange(0, _output.Count - MaxOutputLines);
        _log.Text = string.Join('\n', _output);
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

        CheatTag.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        CheatTag.GrowVertical = Control.GrowDirection.Begin;
        CheatTag.Position += new Vector2(8, -8);
        CheatTag.MouseFilter = Control.MouseFilterEnum.Ignore;
        CheatTag.AddThemeColorOverride("font_color", new Color(1f, 0.8f, 0.2f));
        CheatTag.AddThemeColorOverride("font_outline_color", Colors.Black);
        CheatTag.AddThemeConstantOverride("outline_size", 4);
        AddChild(CheatTag);
    }

    private void OnSubmitted(string text)
    {
        InputField.Clear();
        if (text.Trim().Length > 0) Submit(text);
    }
}
#endif
