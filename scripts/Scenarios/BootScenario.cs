using Ashgate.Characters;
using Ashgate.Login;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The boot scene loads into the login screen and the physics frame count advances.</summary>
public sealed class BootScenario : Scenario
{
    private const int Frames = 30;
    private ulong _startFrame;

    public override string Name => "boot";

    public override void Build(ScenarioScript s) => s
        .Check(0, "the boot scene is Main", ctx => ctx.Scene is Main)
        .Check(0, "Main boots into the login view, with no player or camera", ctx =>
            ctx.Get<LoginScreen>("LoginScreen").Shown == LoginScreen.View.Login
            && ctx.Tree.GetNodesInGroup(PlayerController.Group).Count == 0
            && ctx.Tree.GetNodesInGroup(ThirdPersonCamera.Group).Count == 0)
#if DEBUG
        .Check(0, "a debug build shows the offline test room button", ctx => ctx.Get<LoginScreen>("LoginScreen").OfflineButton is not null)
#else
        .Check(0, "a release build has no offline test room button", ctx => ctx.Get<LoginScreen>("LoginScreen").OfflineButton is null)
#endif
        .At(0, _ => _startFrame = Engine.GetPhysicsFrames(), "record start frame")
        .Screenshot(Frames, "booted")
        .Check(Frames, $"{Frames} physics frames advanced", _ => Engine.GetPhysicsFrames() - _startFrame == Frames)
        .Check(Frames, "the scenario's scene is still the live current scene",
            ctx => GodotObject.IsInstanceValid(ctx.Scene) && ctx.Scene == ctx.Tree.CurrentScene)
        .End(Frames);
}
