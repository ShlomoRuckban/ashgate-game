using Ashgate.Characters;
using Ashgate.Run;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Autoload. Opens on the tick the local player dies: a <see cref="GatedPanel"/>, so the cursor is shown and no gameplay
/// input passes while it is open. With a revive offered its button revives the player in place (inside a run it says how
/// many revives are left, the one on offer included; outside a run they are unlimited). With none left it shows no button:
/// the player is out. It also opens on any physics frame the player is found dead with it closed. It takes no keys, so it
/// opens under a menu or console already open. It closes when the player is revived, and also if the player leaves the
/// tree. While a run end panel (results, run failed) is open it stays open but hidden under it. The button stays disabled for
/// <see cref="ButtonDelayFrames"/> after the death, so a click mashed through the death can't revive at once.
/// Placeholder text and look (PROVENANCE.md).
/// </summary>
public partial class RevivePanel : GatedPanel
{
    public const string Group = "revive_panel";

    /// <summary>Physics frames after the death before the button can be pressed.</summary>
    [Export(PropertyHint.Range, "0,300,1,suffix:frames")] public int ButtonDelayFrames { get; set; } = 30;

    // No keyboard focus: Space or Enter mashed through a death must not press it.
    public Button ReviveButton { get; } = new() { Name = "Revive", Text = "Revive", FocusMode = Control.FocusModeEnum.None };

    public Label TitleLabel { get; } = new() { Name = "Title", Text = "You have fallen", HorizontalAlignment = HorizontalAlignment.Center };

    public Label DetailLabel { get; } = new() { Name = "Detail", HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>The player the panel follows (the local player), or null.</summary>
    public PlayerController? Player { get; private set; }

    /// <summary>Physics frames since the panel opened.</summary>
    public int OpenFrames { get; private set; }

    /// <summary>True when the button is shown and can be pressed.</summary>
    public bool OffersRevive => IsOpen && ReviveButton.Visible && !ReviveButton.Disabled;

    /// <summary>True when the panel is drawn: open and no run end panel over it.</summary>
    public bool Shown => _root.Visible;

    /// <summary>The panel's box below the middle of the screen.</summary>
    public PanelContainer Frame { get; } = new() { Name = "Panel" };

    private readonly Control _root = new() { Name = "Root" };

    public override void _Ready()
    {
        Layer = 80; // under the system menu (90) and the dev console (100)
        ProcessMode = ProcessModeEnum.Always;
        AddToGroup(Group);
        BuildUi();
    }

    public override void _PhysicsProcess(double delta)
    {
        Follow();
        // A missed Died event must not leave a dead player without the panel.
        if (!IsOpen && Player is { } p && IsInstanceValid(p) && p.IsInsideTree() && !p.IsLiving) OnDied();
        if (!IsOpen) return;
        _root.Visible = !RunEndPanel.AnyOpen;
        OpenFrames++;
        ReviveButton.Disabled = OpenFrames < ButtonDelayFrames;
        if (Player is null || !IsInstanceValid(Player) || !Player.IsInsideTree() || Player.IsLiving) Close();
    }

    public override void _Process(double delta)
    {
        Follow();
        if (IsOpen) _root.Visible = !RunEndPanel.AnyOpen;
    }

    /// <summary>Follows <see cref="PlayerController.Local"/>: a new local player (a scene change) gets the panel's listeners.</summary>
    private void Follow()
    {
        var local = PlayerController.Local;
        if (local == Player) return;
        if (Player is not null)
        {
            Player.Died -= OnDied;
            Player.WentOut -= Refresh;
            Player.Revived -= Close;
        }
        Player = local;
        if (Player is null) return;
        Player.Died += OnDied;
        Player.WentOut += Refresh;
        Player.Revived += Close;
    }

    private void OnDied()
    {
        OpenFrames = 0;
        ReviveButton.Disabled = ButtonDelayFrames > 0;
        Refresh();
        Open();
    }

    private void Refresh()
    {
        if (Player is null) return;
        var canRevive = Player.Life.CanRevive;
        ReviveButton.Visible = canRevive;
        DetailLabel.Text = DetailText(canRevive, Player.Life.RevivesLeft(RunState.Current));
    }

    /// <summary>
    /// The line under the title (placeholder, see PROVENANCE.md). <paramref name="revivesLeft"/> is the run's count, which
    /// already took the revive on offer at the death, so the text adds it back: the third death of a 3-revive run says 1.
    /// </summary>
    public static string DetailText(bool canRevive, int? revivesLeft) =>
        !canRevive ? "No revives left" : revivesLeft is { } left ? $"Revives left: {left + 1}" : "Revives: unlimited";

    private void OnReviveButton()
    {
        if (ReviveButton.Disabled) return;
        Player?.Revive();
    }

    // It handles no keys, so dying under the menu or the console leaves them the keys and the focus.
    protected override bool TakesKeys => false;

    protected override void ShowPanel(bool shown) => _root.Visible = shown && !RunEndPanel.AnyOpen;

    protected override void OnClosed()
    {
        // A close while the player is still dead (it reopens) must not capture the mouse for a frame.
        if (Player is { } p && IsInstanceValid(p) && !p.IsLiving) return;
        // The camera takes the mouse back on its next frame, once no other panel is open.
        foreach (var node in GetTree().GetNodesInGroup(ThirdPersonCamera.Group))
            if (node is ThirdPersonCamera camera) camera.Recapture();
    }

    private void BuildUi()
    {
        _root.Visible = false;
        _root.MouseFilter = Control.MouseFilterEnum.Stop; // clicks on the dim area don't reach the game
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var dim = new ColorRect { Name = "Dim", Color = new Color(0.15f, 0f, 0f, 0.35f), MouseFilter = Control.MouseFilterEnum.Ignore };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);

        // Below the middle of the screen, where the cursor shows up when the mouse is freed.
        var anchor = new Control { Name = "Anchor", MouseFilter = Control.MouseFilterEnum.Ignore };
        anchor.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        anchor.AnchorTop = 0.6f;
        _root.AddChild(anchor);

        var center = new CenterContainer { Name = "Center", MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.TopWide);
        anchor.AddChild(center);

        var panel = Frame;
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.06f, 0.08f, 0.95f),
            ContentMarginLeft = 24, ContentMarginRight = 24, ContentMarginTop = 16, ContentMarginBottom = 16,
        });
        center.AddChild(panel);

        var box = new VBoxContainer { Name = "Box", CustomMinimumSize = new Vector2(240, 0) };
        box.AddThemeConstantOverride("separation", 10);
        panel.AddChild(box);

        TitleLabel.AddThemeFontSizeOverride("font_size", 26);
        box.AddChild(TitleLabel);
        box.AddChild(DetailLabel);
        ReviveButton.Pressed += OnReviveButton;
        box.AddChild(ReviveButton);
    }
}
