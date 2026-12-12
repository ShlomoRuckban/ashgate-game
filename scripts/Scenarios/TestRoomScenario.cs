using System.Linq;
using Ashgate.Characters;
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
        .Check(1, "the room is 30 x 30 m: each wall's inner face is 15 m from the middle", ctx =>
            new[] { Vector3.Forward, Vector3.Back, Vector3.Left, Vector3.Right }.All(dir =>
                HitPoint(ctx, new Vector3(0, 1, 0), new Vector3(0, 1, 0) + dir * 20, WorldLayer) is { } at
                && Mathf.Abs(at.DistanceTo(new Vector3(0, 1, 0)) - 15f) < 0.01f))
        .Check(1, "the floor reaches the corners", ctx =>
            new[] { new Vector3(-14.5f, 1, -14.5f), new Vector3(14.5f, 1, -14.5f), new Vector3(-14.5f, 1, 14.5f), new Vector3(14.5f, 1, 14.5f) }.All(p =>
                Ray(ctx, p, p + Vector3.Down * 2) is { } hit && hit.GetParent().Name == "Floor"))
        .Check(1, "the walls stand 6 m and the invisible ceiling is 10 m up", ctx =>
            HitPoint(ctx, new Vector3(0, 5.9f, 0), new Vector3(0, 5.9f, -20), WorldLayer) is { } low && Mathf.Abs(low.Z + 15f) < 0.01f
            && HitPoint(ctx, new Vector3(0, 6.1f, 0), new Vector3(0, 6.1f, -20), WorldLayer) is null
            && HitPoint(ctx, new Vector3(0, 6.1f, 0), new Vector3(0, 6.1f, -20), BlockersLayer) is not null
            && HitPoint(ctx, new Vector3(0, 1, 0), new Vector3(0, 30, 0), BlockersLayer) is { } top && Mathf.Abs(top.Y - 10f) < 0.01f)
        .Check(1, "open floor around the dummy's spot: nothing solid within 5 m of it, up to the wall tops", ctx =>
        {
            var dummy = DummySetup.Dummy(ctx);
            var query = new PhysicsShapeQueryParameters3D
            {
                Shape = new CylinderShape3D { Radius = 5f, Height = 5.9f },
                Transform = new Transform3D(Basis.Identity, AttackWatch.DummyHome + Vector3.Up * 3f),
                CollisionMask = WorldLayer | BlockersLayer | TrainingDummy.EnemiesLayer,
                Exclude = [dummy.GetRid()],
            };
            var hits = dummy.GetWorld3D().DirectSpaceState.IntersectShape(query);
            foreach (var hit in hits) ctx.Log($"near the dummy: {hit["collider"].As<Node>().GetPath()}");
            return hits.Count == 0;
        })
        .Screenshot(Frames, "test_room")
        .End(Frames);

    private static OmniLight3D[] Torches(ScenarioContext ctx) =>
        ctx.Get<Node>("Room/Torches").FindChildren("*", nameof(OmniLight3D), true, false).OfType<OmniLight3D>().ToArray();

    private const uint WorldLayer = 1;
    private const uint BlockersLayer = 1 << 2;

    /// <summary>Where a ray on <paramref name="mask"/> from <paramref name="from"/> to <paramref name="to"/> first hits, or null.</summary>
    private static Vector3? HitPoint(ScenarioContext ctx, Vector3 from, Vector3 to, uint mask)
    {
        var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to, mask));
        return hit.Count > 0 ? (Vector3)hit["position"] : null;
    }

    /// <summary>The collider a ray from <paramref name="from"/> to <paramref name="to"/> hits first, or null.</summary>
    private static Node? Ray(ScenarioContext ctx, Vector3 from, Vector3 to)
    {
        var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
        var hit = space.IntersectRay(PhysicsRayQueryParameters3D.Create(from, to));
        return hit.Count > 0 ? hit["collider"].As<Node>() : null;
    }
}
