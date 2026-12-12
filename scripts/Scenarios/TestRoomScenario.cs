using System.Linq;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The greybox test room loads with the character, the torch lighting and a closed, solid room.</summary>
public sealed class TestRoomScenario : Scenario
{
    private const int Frames = 10;

    public override string Name => "test_room";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, DummySetup.MoveAside, "move the dummy off the wall rays")
        .Check(0, "the character body is a visible capsule", ctx =>
        {
            var body = ctx.Get<MeshInstance3D>("Player/Character/Body");
            return body.Mesh is CapsuleMesh && body.IsVisibleInTree();
        })
        .Check(0, "the character holds a sword and a shield", ctx =>
            ctx.Get<MeshInstance3D>("Player/Character/WeaponSocket/Sword/Blade").Mesh is not null
            && ctx.Get<MeshInstance3D>("Player/Character/ShieldSocket/Shield/Face").Mesh is not null)
        .Check(0, "the training dummy is in the room", ctx =>
            ctx.Get<MeshInstance3D>("TrainingDummy/Torso").IsVisibleInTree())
        .Check(0, "the dark environment is set", ctx =>
            ctx.Get<WorldEnvironment>("Lighting/WorldEnvironment").Environment is { BackgroundMode: Environment.BGMode.Color })
        .Check(0, "a lit torch reaches the character", ctx =>
        {
            var character = ctx.Get<Node3D>("Player").GlobalPosition;
            return Torches(ctx).Any(l => l.IsVisibleInTree() && l.LightEnergy > 0
                && l.GlobalPosition.DistanceTo(character) < l.OmniRange);
        })
        .Check(0, "the camera is current and sees the character", ctx =>
        {
            var camera = ctx.Get<Camera3D>("PlayerCamera/Camera");
            return camera.Current && camera.IsPositionInFrustum(ctx.Get<Node3D>("Player/Character/Body").GlobalPosition);
        })
        .Check(1, "the character stands on a floor tile", ctx =>
            Ray(ctx, new Vector3(0, 1, 0), new Vector3(0, -1, 0)) is { } hit && hit.GetParent().Name == "Floor")
        .Check(1, "walls close the room on all four sides", ctx =>
            new[] { Vector3.Forward, Vector3.Back, Vector3.Left, Vector3.Right }.All(dir =>
                Ray(ctx, new Vector3(0, 1, 0), new Vector3(0, 1, 0) + dir * 20) is { } hit && hit.GetParent().Name == "Walls"))
        .Screenshot(Frames, "test_room")
        .End(Frames);

    private static OmniLight3D[] Torches(ScenarioContext ctx) =>
        ctx.Get<Node>("Room/Torches").FindChildren("*", nameof(OmniLight3D), true, false).OfType<OmniLight3D>().ToArray();

    /// <summary>The collider a ray from <paramref name="from"/> to <paramref name="to"/> hits first, or null.</summary>
    private static Node? Ray(ScenarioContext ctx, Vector3 from, Vector3 to)
    {
        var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to));
        return hit.Count > 0 ? hit["collider"].As<Node>() : null;
    }
}
