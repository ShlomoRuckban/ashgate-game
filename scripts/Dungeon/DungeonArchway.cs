using Ashgate.Characters;
using Godot;

namespace Ashgate.Dungeon;

/// <summary>
/// The archway in the test room (the town's stand-in until M8): a living player overlapping its area loads the dungeon
/// (<see cref="DungeonScene"/>), once; a dead one doesn't. Its layer and mask (the player layer) are set in the scene.
/// </summary>
public partial class DungeonArchway : Area3D
{
    [Export(PropertyHint.File, "*.tscn")] public string DungeonScene { get; set; } = DungeonRun.DungeonScene;

    private bool _leaving;
    private bool _reported;

    public override void _PhysicsProcess(double delta)
    {
        if (_leaving) return;
        foreach (var body in GetOverlappingBodies())
        {
            if (body is not PlayerController { IsLiving: true }) continue;
            var err = SceneCache.ChangeTo(GetTree(), DungeonScene);
            // A failed load leaves the player here; the next tick tries again.
            _leaving = err == Error.Ok;
            if (!_leaving && !_reported) GD.PushError($"[archway] {Name}: could not load {DungeonScene}: {err}");
            _reported |= !_leaving;
            return;
        }
    }
}
