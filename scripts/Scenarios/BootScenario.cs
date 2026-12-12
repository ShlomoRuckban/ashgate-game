using Ashgate.Characters;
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
        .Check(0, "Main boots into a playable room: one player and its camera", ctx =>
            ctx.Tree.GetNodesInGroup(PlayerController.Group).Count == 1
            && ctx.Tree.GetNodesInGroup(ThirdPersonCamera.Group).Count == 1
            && ctx.Get<Node>("TestRoom/Player") is PlayerController)
        .At(0, _ => _startFrame = Engine.GetPhysicsFrames(), "record start frame")
        .Screenshot(Frames, "booted")
        .Check(Frames, $"{Frames} physics frames advanced", _ => Engine.GetPhysicsFrames() - _startFrame == Frames)
        .Check(Frames, "the scenario's scene is still the live current scene",
            ctx => GodotObject.IsInstanceValid(ctx.Scene) && ctx.Scene == ctx.Tree.CurrentScene)
        .End(Frames);
}
