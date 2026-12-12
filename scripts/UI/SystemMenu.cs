using System;
using Ashgate.Characters;
using Ashgate.Controls;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. Esc (<see cref="InputActions.SystemMenu"/>) opens a small menu with
/// Resume and Quit: it frees the mouse and disables every <see cref="PlayerInput"/>,
/// which also stops the camera. Esc again or Resume closes it and asks the camera
/// to capture the mouse again. Ships in release builds.
/// </summary>
public partial class SystemMenu : CanvasLayer
{
    /// <summary>Group the menu is in, so other UI (the dev console) can see whether it is open.</summary>
    public const string Group = "system_menu";

    public bool IsOpen => _root.Visible;

    public Button ResumeButton { get; } = new() { Name = "Resume", Text = "Resume" };

    public Button QuitButton { get; } = new() { Name = "Quit", Text = "Quit" };

    /// <summary>What Quit does; scenarios replace it so the test process isn't ended by the game.</summary>
    public Action? QuitHandler { get; set; }

    private readonly Control _root = new() { Name = "Root" };

    /// <summary>True when a system menu in <paramref name="tree"/> is open.</summary>
    public static bool IsOpenIn(SceneTree tree) => tree.GetFirstNodeInGroup(Group) is SystemMenu { IsOpen: true };

    public override void _Ready()
    {
        Layer = 90; // under the dev console (100)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
        QuitHandler ??= () => GetTree().Quit();
    }

    public override void _ExitTree()
    {
        if (IsOpen) PlayerInput.SetEnabledInTree(GetTree(), true);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        // Unhandled only: the dev console takes the Esc that closes it, so one press never does both.
        if (!@event.IsActionPressed(InputActions.SystemMenu) || @event.IsEcho()) return;
        if (IsOpen) Close();
        else Open();
        GetViewport().SetInputAsHandled();
    }

    public void Open()
    {
        if (IsOpen) return;
        _root.Visible = true;
        PlayerInput.SetEnabledInTree(GetTree(), false);
        Input.MouseMode = Input.MouseModeEnum.Visible;
        ResumeButton.GrabFocus();
    }

    public void Close()
    {
        if (!IsOpen) return;
        GetViewport().GuiReleaseFocus();
        _root.Visible = false;
        PlayerInput.SetEnabledInTree(GetTree(), true);
        // The camera applies the capture on its next frame, once look is unblocked.
        foreach (var node in GetTree().GetNodesInGroup(ThirdPersonCamera.Group))
            if (node is ThirdPersonCamera camera) camera.Recapture();
    }

    private void BuildUi()
    {
        _root.Visible = false;
        _root.MouseFilter = Control.MouseFilterEnum.Stop; // clicks on the dim area don't reach the game
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var dim = new ColorRect { Name = "Dim", Color = new Color(0, 0, 0, 0.5f), MouseFilter = Control.MouseFilterEnum.Ignore };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);

        var center = new CenterContainer { Name = "Center", MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var panel = new PanelContainer { Name = "Panel" };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.08f, 0.95f),
            ContentMarginLeft = 24, ContentMarginRight = 24, ContentMarginTop = 16, ContentMarginBottom = 16,
        });
        center.AddChild(panel);

        var box = new VBoxContainer { Name = "Box", CustomMinimumSize = new Vector2(220, 0) };
        box.AddThemeConstantOverride("separation", 10);
        panel.AddChild(box);

        box.AddChild(new Label { Name = "Title", Text = "Menu", HorizontalAlignment = HorizontalAlignment.Center });
        ResumeButton.Pressed += Close;
        box.AddChild(ResumeButton);
        QuitButton.Pressed += () => QuitHandler?.Invoke();
        box.AddChild(QuitButton);
    }
}
