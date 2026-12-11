using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The boot scene loads and the physics frame count advances.</summary>
public sealed class BootScenario : Scenario
{
    private const int Frames = 30;
    private ulong _startFrame;

    public override string Name => "boot";

    public override void Build(ScenarioScript s) => s
        .Check(0, "the boot scene is Main", ctx => ctx.Scene is Main)
        .At(0, _ => _startFrame = Engine.GetPhysicsFrames(), "record start frame")
        .Screenshot(Frames, "booted")
        .Check(Frames, $"{Frames} physics frames advanced", _ => Engine.GetPhysicsFrames() - _startFrame == Frames)
        .Check(Frames, "the scenario's scene is still the live current scene",
            ctx => GodotObject.IsInstanceValid(ctx.Scene) && ctx.Scene == ctx.Tree.CurrentScene)
        .End(Frames);
}
