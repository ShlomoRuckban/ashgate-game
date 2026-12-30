using System;
using Ashgate.Characters;
using Ashgate.Controls;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. Esc (always, plus whatever <see cref="InputActions.SystemMenu"/> is bound to) opens a small menu with
/// Resume and Quit (online also Log out, and in a networked dungeon Leave run). It is a <see cref="GatedPanel"/>: while open the mouse is free and every
/// <see cref="PlayerInput"/> reads nothing, which also stops the camera. Esc again (while it is the top panel) or
/// Resume closes it and asks the camera to capture the mouse again, which happens once no other panel holds the
/// gate. Ships in release builds.
/// </summary>
public partial class SystemMenu : GatedPanel
{
    /// <summary>Group the menu is in, so other UI (the dev console) can see whether it is open.</summary>
    public const string Group = "system_menu";

    public Button ResumeButton { get; } = new() { Name = "Resume", Text = "Resume" };

    public Button QuitButton { get; } = new() { Name = "Quit", Text = "Quit" };

    /// <summary>Back to the login screen, logged out; shown only while playing online (<see cref="Online.WorldEntry.Online"/>).</summary>
    public Button LogoutButton { get; } = new() { Name = "Logout", Text = "Log out", Visible = false };

    /// <summary>
    /// Asks the dungeon to send the player back to town (plan assumption 18); shown only in a networked dungeon
    /// (<see cref="Online.WorldEntry.InDungeon"/>). Once sent, the chat says "Returning to town..." and the button stays disabled
    /// until the town is entered, also while the way back (<see cref="Online.WorldTravel"/>) runs.
    /// </summary>
    public Button LeaveRunButton { get; } = new() { Name = "LeaveRun", Text = "Leave run", Visible = false };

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

    public override void _UnhandledInput(InputEvent @event)
    {
        // Unhandled only: the dev console takes the Esc that closes it, so one press never does both.
        if (!IsToggle(@event) || @event.IsEcho()) return;
        if (GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit) return; // typing (console, later chat)
        if (IsOpen && !IsTop) return; // a panel over the menu takes the keys
        if (IsOpen) Close();
        else Open();
        GetViewport().SetInputAsHandled();
    }

    /// <summary>
    /// The menu action, or the physical Esc key whatever the player's bindings say,
    /// so a rebind can never leave the game without a way out.
    /// </summary>
    public static bool IsToggle(InputEvent @event) =>
        @event.IsActionPressed(InputActions.SystemMenu)
        || @event is InputEventKey { Pressed: true, PhysicalKeycode: Key.Escape };

    public override void TakeFocus() => ResumeButton.GrabFocus();

    protected override void ShowPanel(bool shown)
    {
        _root.Visible = shown;
        LogoutButton.Visible = Online.WorldEntry.Online;
        LeaveRunButton.Visible = Online.WorldEntry.InDungeon;
        LeaveRunButton.Disabled = IsInsideTree() && LeavingRun(GetTree());
    }

    /// <summary>Closes the system menu in <paramref name="tree"/> if it is open (a scene change makes its buttons stale).</summary>
    public static void CloseIn(SceneTree tree)
    {
        if (tree.GetFirstNodeInGroup(Group) is SystemMenu menu) menu.Close();
    }

    private void OnLogoutPressed()
    {
        Close();
        if (Online.WorldEntry.Online) Online.WorldEntry.Leave(GetTree(), "Logged out.", logout: true);
    }

    private void OnLeaveRunPressed()
    {
        Close();
        if (!Online.WorldEntry.InDungeon || Online.WorldEntry.Connection(GetTree()) is not { } connection) return;
        if (LeavingRun(GetTree())) return;
        if (connection.SendLeaveRun()) ChatWindow.SystemLine(GetTree(), Online.WorldTravel.ToTownText);
        else GD.Print("[world] Leave run couldn't be sent: the dungeon connection isn't joined");
    }

    // Leave run went out, or a hop is under way: the hop reuses the connection (clearing its flag) while the dungeon scene stays up.
    private static bool LeavingRun(SceneTree tree) =>
        Online.WorldEntry.Connection(tree)?.LeaveRunSent == true || Online.WorldTravel.Active(tree);

    protected override void OnClosed()
    {
        // The camera applies the capture on its next frame, once look is unblocked and no other panel is open.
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
        LeaveRunButton.Pressed += OnLeaveRunPressed;
        box.AddChild(LeaveRunButton);
        LogoutButton.Pressed += OnLogoutPressed;
        box.AddChild(LogoutButton);
        QuitButton.Pressed += () => QuitHandler?.Invoke();
        box.AddChild(QuitButton);
    }
}
