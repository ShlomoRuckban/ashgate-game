using System;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Runs <see cref="Step"/> on every physics tick at its <see cref="Node.ProcessPhysicsPriority"/> until it returns true, then
/// frees itself: lets a scenario act between gameplay nodes inside one tick, which its steps (before every node) can't.
/// </summary>
public partial class MidTickProbe : Node
{
    public Func<bool>? Step { get; set; }

    public override void _PhysicsProcess(double delta)
    {
        if (Step?.Invoke() ?? true) QueueFree();
    }
}
