using Godot;

namespace Ashgate;

public partial class Main : Node3D
{
    public override void _Ready()
    {
        GD.Print("Ashgate boot OK");
    }
}
