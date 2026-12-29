using System.Collections.Generic;
using System.Linq;
using Ashgate.Dungeon;
using Ashgate.World;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Base of the panels that end a dungeon run (results, run failed): a <see cref="GatedPanel"/> in the dungeon scene, so the
/// cursor is shown and no gameplay input passes while it is open, with a title, a body the subclass fills and a button that
/// sends the player back to the test room (<see cref="DungeonRun.ReturnToTestRoom"/>). It shows <see cref="ShowDelayTicks"/>
/// after the run event, so the killing blow's feedback and the death fall play first. It takes no keys, like the revive
/// panel: it opens under a menu or console already open, and Esc still opens and closes the menu over it. While one is open
/// the revive panel hides under it (<see cref="AnyOpen"/>). The button takes no keyboard focus and stays disabled for
/// <see cref="ButtonDelayFrames"/> after the panel shows, so clicks mashed through the run's last hit can't leave at once.
/// It can't be closed by the player; the scene change frees it. Placeholder look (PROVENANCE.md).
/// </summary>
public partial class RunEndPanel : GatedPanel
{
    [Export] public NodePath RunPath { get; set; } = "..";

    private static readonly HashSet<RunEndPanel> OpenPanels = [];

    /// <summary>World ticks from the run event to the panel showing.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:ticks")] public int ShowDelayTicks { get; set; } = 90;

    /// <summary>Physics frames after the panel shows before the button can be pressed.</summary>
    [Export(PropertyHint.Range, "0,600,1,suffix:frames")] public int ButtonDelayFrames { get; set; } = 60;

    public Button ReturnButton { get; } = new() { Name = "Return", Text = "Return to the test room", FocusMode = Control.FocusModeEnum.None };

    public Label TitleLabel { get; } = new() { Name = "Title", HorizontalAlignment = HorizontalAlignment.Center };

    /// <summary>The dungeon run the panel belongs to, or null if it isn't under one.</summary>
    public DungeonRun? Run { get; private set; }

    /// <summary>Physics frames since the panel opened.</summary>
    public int OpenFrames { get; private set; }

    /// <summary>True when the button can be pressed.</summary>
    public bool OffersReturn => IsOpen && !ReturnButton.Disabled;

    /// <summary>The world tick the panel is due to show on (-1 before the run event).</summary>
    public long ShowAtTick { get; private set; } = -1;

    /// <summary>The world tick the panel showed on (-1 before).</summary>
    public long ShownOnTick { get; private set; } = -1;

    /// <summary>True while any run end panel is open (the revive panel hides under it).</summary>
    public static bool AnyOpen => OpenPanels.Count > 0;

    /// <summary>The screen rectangles of the open run end panels' boxes (what the chat keeps clear of while typing over them).</summary>
    public static IEnumerable<Rect2> OpenFrameRects() =>
        OpenPanels.Where(p => IsInstanceValid(p) && p.Frame.IsVisibleInTree()).Select(p => p.Frame.GetGlobalRect());

    /// <summary>The physics frame the button was pressed on (-1 before).</summary>
    public long ReturnedOnTick { get; private set; } = -1;

    protected VBoxContainer Body { get; } = new() { Name = "Body" };

    /// <summary>The panel box in the middle of the screen, which must fit the screen.</summary>
    public PanelContainer Frame { get; } = new() { Name = "Panel" };

    private readonly Control _root = new() { Name = "Root" };

    public override void _Ready()
    {
        Layer = 85; // over the revive panel (80), under the system menu (90) and the dev console (100)
        ProcessMode = ProcessModeEnum.Always;
        Run = GetNodeOrNull<DungeonRun>(RunPath);
        if (Run is null) GD.PushError($"[run] {Name}: no DungeonRun at '{RunPath}'; the panel never opens");
        BuildUi();
        if (Run is not null) Listen(Run);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsOpen && ShowAtTick >= 0 && ShownOnTick < 0 && WorldClock.Tick >= ShowAtTick)
        {
            TryShowForRunEnd();
            return;
        }
        if (!IsOpen) return;
        OpenFrames++;
        ReturnButton.Disabled = OpenFrames < ButtonDelayFrames;
        Refresh();
    }

    /// <summary>Subscribes to the run event that opens the panel.</summary>
    protected virtual void Listen(DungeonRun run)
    {
    }

    /// <summary>Fills the body from the run; called on opening and on every physics frame while open.</summary>
    protected virtual void Refresh()
    {
    }

    /// <summary>
    /// Schedules the panel to show <see cref="ShowDelayTicks"/> after <paramref name="tick"/> (the run event's tick). It never opens
    /// here: the run event comes from inside the killing blow's death event, before the death's ground drops exist, so even at a
    /// beat of 0 the panel decides in its own physics step.
    /// </summary>
    protected void OpenForRunEnd(long tick)
    {
        if (ShowAtTick >= 0) return;
        ShowAtTick = tick + System.Math.Max(0, ShowDelayTicks);
    }

    /// <summary>
    /// True while the panel, though due, waits as something smaller that doesn't take the input gate (the results banner while
    /// ground drops are left); asked on every physics frame until it is false. Not open meanwhile, so not in <see cref="AnyOpen"/>.
    /// </summary>
    protected virtual bool WaitsAsBanner() => false;

    /// <summary>Opens the panel unless it waits as a banner.</summary>
    protected void TryShowForRunEnd()
    {
        if (!WaitsAsBanner()) ShowForRunEnd();
    }

    /// <summary>Opens the panel with its button waiting on the delay.</summary>
    private void ShowForRunEnd()
    {
        if (IsOpen) return;
        ShownOnTick = WorldClock.Tick;
        OpenFrames = 0;
        ReturnButton.Disabled = ButtonDelayFrames > 0;
        Refresh();
        Open();
        if (IsOpen) OpenPanels.Add(this);
    }

    protected override void OnClosed() => OpenPanels.Remove(this);

    public override void _ExitTree()
    {
        OpenPanels.Remove(this);
        base._ExitTree();
    }

    private void OnReturnButton()
    {
        if (ReturnButton.Disabled || !IsOpen || Run is null) return;
        ReturnedOnTick = WorldClock.Tick;
        Run.ReturnToTestRoom();
    }

    protected override bool TakesKeys => false;

    protected override void ShowPanel(bool shown) => _root.Visible = shown;

    private void BuildUi()
    {
        _root.Visible = false;
        _root.MouseFilter = Control.MouseFilterEnum.Stop; // clicks on the dim area don't reach the game
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        var dim = new ColorRect { Name = "Dim", Color = new Color(0f, 0f, 0f, 0.5f), MouseFilter = Control.MouseFilterEnum.Ignore };
        dim.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(dim);

        var center = new CenterContainer { Name = "Center", MouseFilter = Control.MouseFilterEnum.Ignore };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.AddChild(center);

        var panel = Frame;
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            // Opaque: HUD and dev overlay text behind the panel showed through and read as overlapping the panel's own lines.
            BgColor = new Color(0.06f, 0.06f, 0.08f, 1f),
            ContentMarginLeft = 32, ContentMarginRight = 32, ContentMarginTop = 20, ContentMarginBottom = 20,
        });
        center.AddChild(panel);

        var box = new VBoxContainer { Name = "Box", CustomMinimumSize = new Vector2(360, 0) };
        box.AddThemeConstantOverride("separation", 12);
        panel.AddChild(box);

        TitleLabel.AddThemeFontSizeOverride("font_size", 30);
        box.AddChild(TitleLabel);
        Body.AddThemeConstantOverride("separation", 6);
        box.AddChild(Body);
        ReturnButton.Pressed += OnReturnButton;
        box.AddChild(ReturnButton);
    }
}
