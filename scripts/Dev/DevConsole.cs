#if DEBUG
using System.Collections.Generic;
using Ashgate.Combat.Commands;
using Godot;

namespace Ashgate.Dev;

/// <summary>
/// Dev-build cheat console, toggled with the key left of 1 (<see cref="ToggleAction"/>).
/// Every line goes through <see cref="Registry"/>. While it is open its text
/// field has focus, which turns <c>PlayerInput</c> off, so typing doesn't move
/// the character. Compiled out of release exports.
/// </summary>
public partial class DevConsole : CanvasLayer
{
    /// <summary>InputMap action that opens and closes the console. Added at runtime, so it isn't in the bindings file.</summary>
    public const string ToggleAction = "dev_console";

    public const int MaxOutputLines = 200;

    public CommandRegistry Registry { get; } = new();

    public HitboxOverlay Hitboxes { get; } = new() { Name = nameof(HitboxOverlay) };

    public bool IsOpen => Visible;

    /// <summary>The console's text, oldest line first (at most <see cref="MaxOutputLines"/>).</summary>
    public IReadOnlyList<string> Output => _output;

    public LineEdit InputField { get; } = new() { Name = "Input" };

    private readonly List<string> _output = [];
    private readonly RichTextLabel _log = new() { Name = "Log" };
    private Input.MouseModeEnum _mouseModeBeforeOpen = Input.MouseModeEnum.Visible;

    public override void _Ready()
    {
        Layer = 100;
        Visible = false;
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
        Visible = true;
        _mouseModeBeforeOpen = Input.MouseMode;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        InputField.GrabFocus();
    }

    public void Close()
    {
        if (!IsOpen) return;
        InputField.ReleaseFocus();
        Visible = false;
        Input.MouseMode = _mouseModeBeforeOpen;
    }

    /// <summary>Runs one line as if typed and submitted, and prints it with its result.</summary>
    public CommandResult Submit(string line)
    {
        Print($"> {line}");
        var result = Registry.Execute(line);
        if (result.Message.Length > 0) Print(result.Message);
        return result;
    }

    public void Print(string text)
    {
        foreach (var line in text.Split('\n')) _output.Add(line);
        if (_output.Count > MaxOutputLines) _output.RemoveRange(0, _output.Count - MaxOutputLines);
        _log.Text = string.Join('\n', _output);
    }

    private void BuildUi()
    {
        var panel = new PanelContainer { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Stop };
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
    }

    private void OnSubmitted(string text)
    {
        InputField.Clear();
        if (text.Trim().Length > 0) Submit(text);
    }
}
#endif
