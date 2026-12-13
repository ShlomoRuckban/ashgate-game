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
        .Check(0, "a lit light is well within range of the player start and of the dummy's spot (under 0.7 x its range)", ctx =>
        {
            var start = ctx.Get<Node3D>("Player").GlobalPosition;
            return new[] { start, AttackWatch.DummyHome }.All(spot => Lights(ctx).Any(l => l.IsVisibleInTree() && l.LightEnergy > 0
                && l.GlobalPosition.DistanceTo(spot) < 0.7f * l.OmniRange));
        })
        .Check(0, "the camera is current and sees the character", ctx =>
        {
            var camera = ctx.Get<Camera3D>("PlayerCamera/Camera");
            return camera.Current && camera.IsPositionInFrustum(ctx.Get<Node3D>("Player/Character/Body").GlobalPosition);
        })
        .Check(1, "the character stands on the room's floor collider", ctx =>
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
        .Check(1, "open floor around the dummy's spot: nothing solid within 6.5 m of it, up to the wall tops", ctx =>
        {
            var dummy = DummySetup.Dummy(ctx);
            using var clear = new CylinderShape3D { Radius = ClearRadius, Height = 5.9f };
            using var query = new PhysicsShapeQueryParameters3D
            {
                Shape = clear,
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

    /// <summary>How far around the dummy's spot the floor stays clear (the camera arm must not catch on anything there).</summary>
    public const float ClearRadius = 6.5f;

    private static OmniLight3D[] Lights(ScenarioContext ctx) =>
        ctx.Get<Node>("Room").FindChildren("*", nameof(OmniLight3D), true, false).OfType<OmniLight3D>().ToArray();

    private const uint WorldLayer = 1;
    private const uint BlockersLayer = 1 << 2;

    /// <summary>Where a ray on <paramref name="mask"/> from <paramref name="from"/> to <paramref name="to"/> first hits, or null.</summary>
    private static Vector3? HitPoint(ScenarioContext ctx, Vector3 from, Vector3 to, uint mask)
    {
        var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
        using var query = PhysicsRayQueryParameters3D.Create(from, to, mask);
        var hit = space.IntersectRay(query);
        return hit.Count > 0 ? (Vector3)hit["position"] : null;
    }

    /// <summary>The collider a ray from <paramref name="from"/> to <paramref name="to"/> hits first, or null.</summary>
    private static Node? Ray(ScenarioContext ctx, Vector3 from, Vector3 to)
    {
        var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
        using var query = PhysicsRayQueryParameters3D.Create(from, to);
        var hit = space.IntersectRay(query);
        return hit.Count > 0 ? hit["collider"].As<Node>() : null;
    }
}

/// <summary>
/// Fighting the dummy, the camera arm stays out at the default zoom: standing 1 m
/// from the dummy on each of 8 sides (north-west first) and looking at it, nothing
/// in the room pulls the camera in.
/// </summary>
public sealed class TestRoomCameraClearScenario : Scenario
{
    private const int Settle = 10;
    private const int Step = 15;
    private const int Sides = 8;

    public override string Name => "test_room_camera_clear";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        for (var i = 0; i < Sides; i++)
        {
            // Side 0 is north-west; the player faces the dummy. Forward is (-sin yaw, 0, -cos yaw).
            var angle = Mathf.Pi / 4 + i * Mathf.Tau / Sides;
            var offset = new Vector3(-Mathf.Sin(angle), 0, -Mathf.Cos(angle));
            var yaw = angle + Mathf.Pi;
            var start = i * Step;
            s.At(start, ctx =>
                {
                    PlayerMovementScenario.Player(ctx).Teleport(AttackWatch.DummyHome + offset, yaw);
                    PlayerMovementScenario.Camera(ctx).SetLook(yaw, Mathf.DegToRad(-15));
                }, $"player 1 m from the dummy at {Mathf.RadToDeg(angle):0} degrees, camera looking at it")
                .Check(start + 1, "setup: the camera is at the default zoom", ctx =>
                {
                    var rig = PlayerMovementScenario.Camera(ctx);
                    if (Mathf.Abs(rig.ZoomTarget - rig.Distance) > 0.001f) ScenarioContext.Fail($"setup error: zoom target {rig.ZoomTarget}, default {rig.Distance}");
                    return true;
                })
                .Check(start + Settle, "the arm is out at the zoom target: nothing pulled it in", ctx =>
                {
                    var rig = PlayerMovementScenario.Camera(ctx);
                    ctx.Log($"side {Mathf.RadToDeg(angle):0}: arm {rig.ArmLength:0.00} m, zoom target {rig.ZoomTarget:0.00} m");
                    return rig.ArmLength >= rig.ZoomTarget - 0.1f;
                });
        }
        s.Screenshot(Settle, "camera_clear").End((Sides - 1) * Step + Settle);
    }
}
