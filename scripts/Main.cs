using Godot;

namespace Ashgate;

public partial class Main : Node3D
{
    public override void _Ready()
    {
        // The engine loads the boot scene, not SceneCache; kept here like every other scene (see SceneCache).
        if (!string.IsNullOrEmpty(SceneFilePath)) SceneCache.Load(SceneFilePath);
        GD.Print("Ashgate boot OK");
    }
}
