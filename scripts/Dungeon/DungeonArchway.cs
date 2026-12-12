using Ashgate.Characters;
using Godot;

namespace Ashgate.Dungeon;

/// <summary>
/// The archway in the test room (the town's stand-in until M8): a player body overlapping its area loads the dungeon
/// (<see cref="DungeonScene"/>), once.
/// </summary>
public partial class DungeonArchway : Area3D
{
    [Export(PropertyHint.File, "*.tscn")] public string DungeonScene { get; set; } = DungeonRun.DungeonScene;

    private bool _leaving;

    public override void _Ready()
    {
        CollisionLayer = 0;
        CollisionMask = 1u << 1; // "player"
        Monitorable = false;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_leaving) return;
        foreach (var body in GetOverlappingBodies())
        {
            if (body is not PlayerController) continue;
            _leaving = true;
            var err = GetTree().ChangeSceneToFile(DungeonScene);
            if (err != Error.Ok) GD.PushError($"[archway] {Name}: could not load {DungeonScene}: {err}");
            return;
        }
    }
}
