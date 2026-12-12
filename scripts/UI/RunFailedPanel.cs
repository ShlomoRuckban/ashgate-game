using Ashgate.Dungeon;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// The run failed panel: opens when the run fails (every player out), with no grade, and its button sends the player back to
/// the test room. It opens over the revive panel, which then shows "No revives left". Placeholder text (PROVENANCE.md).
/// </summary>
public partial class RunFailedPanel : RunEndPanel
{
    public const string Group = "run_failed_panel";

    public Label DetailLabel { get; } = new() { Name = "Detail", Text = "Every player is out. No grade.", HorizontalAlignment = HorizontalAlignment.Center };

    public override void _Ready()
    {
        AddToGroup(Group);
        TitleLabel.Text = "Run failed";
        Body.AddChild(DetailLabel);
        base._Ready();
    }

    protected override void Listen(DungeonRun run) => run.RunFailed += _ => OpenForRunEnd();
}
