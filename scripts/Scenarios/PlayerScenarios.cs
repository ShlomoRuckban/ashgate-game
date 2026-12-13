using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Walks a 2.5 m square with WASD on the room's floor (facing follows
/// each leg, the feet never leave the floor), then moves 3 m from the ledge,
/// turns the camera a quarter left, runs at the ledge with W and jumps onto it.
/// </summary>
public sealed class PlayerMovementScenario : Scenario
{
    private const float LedgeTop = TestRoomLayout.LedgeTop;

    private Vector3 _start;
    private int _airTicksOnFlat;
    private float _maxFlatDrift;
    private bool _sawLanding;
    private float _peakY;

    public override string Name => "player_movement";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, DummySetup.MoveAside, "move the dummy off the square")
            .At(0, ctx => _start = Player(ctx).GlobalPosition, "record the start")
            .Check(8, "the player settles on the floor", ctx =>
                Player(ctx) is var p && p.IsOnFloor() && p.Motor.State == MotorState.Grounded && Mathf.Abs(p.GlobalPosition.Y) < 0.01f);

        // The square: D, W, A, S, each held for 30 ticks, with 10 ticks to stop in between.
        s.Press(10, InputActions.MoveRight).Release(40, InputActions.MoveRight)
            .Press(50, InputActions.MoveForward).Release(80, InputActions.MoveForward)
            .Press(90, InputActions.MoveLeft).Release(120, InputActions.MoveLeft)
            .Press(130, InputActions.MoveBack).Release(160, InputActions.MoveBack);
        for (var f = 10; f <= 170; f++)
            s.At(f, ctx =>
            {
                var p = Player(ctx);
                if (!p.IsOnFloor()) _airTicksOnFlat++;
                _maxFlatDrift = Mathf.Max(_maxFlatDrift, Mathf.Abs(p.GlobalPosition.Y - _start.Y));
            }, "track floor contact");
        s.Check(25, "D runs right at full speed", ctx => Player(ctx).Velocity is var v && v.X > 5.9f && Mathf.Abs(v.Z) < 0.01f)
            .Screenshot(30, "running_right")
            .Check(40, "facing turned right (+X)", ctx => Facing(ctx, -Mathf.Pi / 2))
            .Check(48, "stopped after the right leg", ctx => Offset(ctx) is var o && o.X > 2.5f && Mathf.Abs(o.Z) < 0.01f && Stopped(ctx))
            .Check(80, "facing turned forward (-Z)", ctx => Facing(ctx, 0))
            .Check(88, "stopped after the forward leg", ctx => Offset(ctx) is var o && o.Z < -2.5f && o.X > 2.5f && Stopped(ctx))
            .Check(120, "facing turned left (-X)", ctx => Facing(ctx, Mathf.Pi / 2))
            .Check(128, "stopped after the left leg", ctx => Offset(ctx) is var o && Mathf.Abs(o.X) < 0.01f && o.Z < -2.5f && Stopped(ctx))
            .Check(160, "facing turned back (+Z)", ctx => Facing(ctx, Mathf.Pi))
            .Check(170, "back at the start", ctx => Offset(ctx).Length() < 0.01f && Stopped(ctx))
            .Check(170, "the feet never left the floor", _ => _airTicksOnFlat == 0 && _maxFlatDrift < 0.01f);

        // 3 m east of the ledge's edge, then turn the camera a quarter left: W now runs toward -X, where the ledge is.
        s.At(172, ctx => Player(ctx).Teleport(new Vector3(TestRoomLayout.LedgeEdgeX + 3f, 0, 0)), "move 3 m from the ledge")
            .At(175, ctx => Camera(ctx).SetLook(Mathf.Pi / 2, Mathf.DegToRad(-15)), "look toward the ledge")
            .Press(180, InputActions.MoveForward)
            .Check(190, "W runs where the camera looks (-X)", ctx => Player(ctx).Velocity is var v && v.X < -5.9f && Mathf.Abs(v.Z) < 0.01f)
            .Tap(192, InputActions.Jump, holdFrames: 20)
            .Check(193, "the jump left the ground", ctx =>
                Player(ctx) is var p && p.LastEvents.HasFlag(MotorEvents.Jumped) && p.Motor.State == MotorState.Airborne && p.Velocity.Y > 0)
            .Screenshot(206, "jumping")
            .Release(235, InputActions.MoveForward);
        for (var f = 192; f <= 260; f++)
            s.At(f, ctx =>
            {
                var p = Player(ctx);
                _peakY = Mathf.Max(_peakY, p.GlobalPosition.Y);
                _sawLanding |= p.Motor.State == MotorState.Landing;
            }, "track the jump");
        s.Check(260, "standing on the ledge", ctx =>
                Player(ctx) is var p && p.IsOnFloor() && p.Motor.State == MotorState.Grounded
                && Mathf.Abs(p.GlobalPosition.Y - LedgeTop) < 0.02f && p.GlobalPosition.X < TestRoomLayout.LedgeEdgeX - 0.2f && Mathf.Abs(p.GlobalPosition.Z) < 0.05f)
            .Check(260, "the jump peaked near the jump height and landed without the landing slowdown", ctx =>
                Mathf.Abs(_peakY - Player(ctx).JumpHeight) < 0.1f && !_sawLanding)
            .Screenshot(260, "on_ledge")
            .End(260);
    }

    private static bool Stopped(ScenarioContext ctx) => Player(ctx).Velocity.Length() < 0.01f;

    private Vector3 Offset(ScenarioContext ctx) => Player(ctx).GlobalPosition - _start;

    private static bool Facing(ScenarioContext ctx, float yaw) =>
        Mathf.Abs(MoveMath.WrapAngle(Player(ctx).Rotation.Y - yaw)) < 0.01f;

    internal static PlayerController Player(ScenarioContext ctx) => ctx.Get<PlayerController>("Player");

    internal static ThirdPersonCamera Camera(ScenarioContext ctx) => ctx.Get<ThirdPersonCamera>("PlayerCamera");
}

/// <summary>
/// A running jump on flat ground keeps its pace: no landing slowdown after an
/// ordinary jump, only after falls longer than a full jump.
/// </summary>
public sealed class PlayerRunningJumpScenario : Scenario
{
    private const float MinSpeed = 5.5f;
    private const int AfterLandingTicks = 15;

    private int _landedFrame = -1;
    private float _minSpeed = float.MaxValue;

    public override string Name => "player_running_jump";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => PlayerMovementScenario.Player(ctx).Teleport(new Vector3(2, 0, 4.5f)), "start at the south side")
            .Press(10, InputActions.MoveForward)
            .Tap(40, InputActions.Jump)
            .Release(110, InputActions.MoveForward);
        for (var f = 41; f <= 110; f++)
            s.At(f, ctx =>
            {
                var p = PlayerMovementScenario.Player(ctx);
                if (_landedFrame < 0 && p.LastEvents.HasFlag(Combat.Movement.MotorEvents.Landed)) _landedFrame = ctx.Frame;
                if (_landedFrame >= 0 && ctx.Frame <= _landedFrame + AfterLandingTicks)
                    _minSpeed = Mathf.Min(_minSpeed, new Vector2(p.Velocity.X, p.Velocity.Z).Length());
            }, "track speed after landing");
        s.Check(110, "the jump landed", _ => _landedFrame > 0 && _landedFrame + AfterLandingTicks <= 110)
            .Check(110, $"running speed stays above {MinSpeed} m/s for {AfterLandingTicks} ticks after landing", ctx =>
            {
                ctx.Log($"landed on frame {_landedFrame}, lowest speed after {_minSpeed:F2} m/s");
                return _minSpeed >= MinSpeed;
            })
            .End(110);
    }
}

/// <summary>
/// The camera starts behind the player's shoulder with the dummy ahead
/// in view, turns with scripted mouse motion (clamped pitch), hands its yaw to
/// movement, ignores the mouse while Ctrl shows the cursor, zooms with the
/// wheel, and pulls in in front of a wall.
/// </summary>
public sealed class PlayerCameraScenario : Scenario
{
    private float _yaw;
    private float _pitch;

    public override string Name => "player_camera";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(0, "the camera is behind the player, above and off to the shoulder side", ctx =>
        {
            var cam = Cam(ctx).GlobalPosition;
            var player = Player(ctx).GlobalPosition;
            var side = Mathf.Sign(Rig(ctx).ShoulderTarget);
            return cam.Z > player.Z + 3f && (cam.X - player.X) * side > 0.3f && cam.Y > 2f;
        })
        .Check(1, "the dummy's torso is on screen, clear of the player's body, sword and shield", ctx =>
        {
            var cam = Cam(ctx);
            var torso = ctx.Get<Node3D>("TrainingDummy/Torso").GlobalPosition;
            var shapes = ScreenHulls(cam, ctx.Get<Node>("Player/Character/Body"))
                .Concat(ScreenHulls(cam, ctx.Get<Node>("Player/Character/WeaponSocket/Sword")))
                .Concat(ScreenHulls(cam, ctx.Get<Node>("Player/Character/ShieldSocket/Shield"))).ToList();
            // A 3 x 3 grid over the torso (0.8 m tall, about 0.5 m wide), sideways as the camera sees it.
            var right = cam.GlobalBasis.X;
            foreach (var y in new[] { -0.25f, 0f, 0.25f })
            foreach (var x in new[] { -0.2f, 0f, 0.2f })
            {
                var point = torso + Vector3.Up * y + right * x;
                var screen = cam.UnprojectPosition(point);
                if (!cam.IsPositionInFrustum(point) || shapes.Any(h => Geometry2D.IsPointInPolygon(screen, h)))
                {
                    ctx.Log($"torso point {point} at {screen} is hidden behind the player");
                    return false;
                }
            }
            return true;
        })
        .Screenshot(2, "start")

        // Mouse right turns right (yaw down), mouse down looks down; pitch is clamped.
        .At(2, ctx => (_yaw, _pitch) = (Rig(ctx).Yaw, Rig(ctx).Pitch), "record the look")
        .MouseMotion(3, new Vector2(100, 0))
        .Check(3, "100 px right turns right by 100 x sensitivity", ctx =>
            Near(Rig(ctx).Yaw, _yaw - Mathf.DegToRad(100 * Rig(ctx).MouseSensitivity)) && Near(Rig(ctx).Pitch, _pitch))
        .Check(3, "the yaw went to PlayerInput", ctx => Near(Pi(ctx).CameraYaw, Rig(ctx).Yaw))
        .Check(4, "one event turns once, and the frame carries the yaw", ctx =>
            Near(Rig(ctx).Yaw, _yaw - Mathf.DegToRad(100 * Rig(ctx).MouseSensitivity)) && Near(Pi(ctx).Frame.CameraYaw, Rig(ctx).Yaw))
        .MouseMotion(5, new Vector2(0, 40))
        .Check(5, "40 px down looks down", ctx => Near(Rig(ctx).Pitch, _pitch - Mathf.DegToRad(40 * Rig(ctx).MouseSensitivity)))
        .MouseMotion(6, new Vector2(0, 100000))
        .Check(6, "pitch stops at the lowest angle", ctx => Near(Rig(ctx).Pitch, Mathf.DegToRad(Rig(ctx).MinPitchDegrees)))
        .MouseMotion(7, new Vector2(0, -100000))
        .Check(7, "pitch stops at the highest angle", ctx => Near(Rig(ctx).Pitch, Mathf.DegToRad(Rig(ctx).MaxPitchDegrees)))
        .At(8, ctx => Rig(ctx).SetLook(Rig(ctx).Yaw, _pitch), "level the pitch again")

        // W runs where the camera looks.
        .Press(10, InputActions.MoveForward)
        .Check(30, "W runs along the camera's forward", ctx =>
        {
            var want = MoveMath.ToWorld(new System.Numerics.Vector2(0, 1), Rig(ctx).Yaw);
            var v = Player(ctx).Velocity;
            return new Vector2(v.X, v.Z).Normalized().Dot(new Vector2(want.X, want.Y)) > 0.999f;
        })
        .Release(30, InputActions.MoveForward)

        // Ctrl shows the cursor and pauses mouse-look.
        .Press(40, InputActions.ShowCursor)
        .Check(41, "Ctrl shows the cursor", ctx => Rig(ctx).CursorShown)
        .At(41, ctx => _yaw = Rig(ctx).Yaw, "record the yaw")
        .MouseMotion(42, new Vector2(300, 0))
        .Check(42, "the mouse doesn't turn the camera while the cursor shows", ctx => Near(Rig(ctx).Yaw, _yaw))
        .Release(43, InputActions.ShowCursor)
        .Check(44, "releasing Ctrl hides it again", ctx => !Rig(ctx).CursorShown)
        .MouseMotion(45, new Vector2(10, 0))
        .Check(45, "mouse-look is back", ctx => !Near(Rig(ctx).Yaw, _yaw))

        // A wall right behind: the camera pulls in and still sees the player.
        .At(50, ctx =>
        {
            Player(ctx).Teleport(new Vector3(0, 0, TestRoomLayout.SouthWallFace - 0.8f));
            Rig(ctx).SetLook(0, Mathf.DegToRad(-15));
        }, "back the player up to the south wall")
        .Check(52, "the camera pulled in front of the wall", ctx =>
            Cam(ctx).GlobalPosition.Z < TestRoomLayout.SouthWallFace - 0.2f && Rig(ctx).ArmLength < Rig(ctx).ZoomTarget - 1f)
        .Check(52, "nothing solid between the camera and the player's head", ctx =>
            !Hits(ctx, Cam(ctx).GlobalPosition, Player(ctx).GlobalPosition + Vector3.Up * 1.6f, 1))
        .Check(52, "with the arm that short, the player's visual is hidden so it doesn't fill the screen", ctx =>
            Rig(ctx).ArmLength < Rig(ctx).HideTargetBelowArm && !ctx.Get<Node3D>("Player/Character").Visible)
        .Screenshot(52, "against_wall")
        .At(55, ctx => Player(ctx).Teleport(Vector3.Zero), "back to the middle")
        .Check(115, "the arm eases back out once clear", ctx => Mathf.Abs(Rig(ctx).ArmLength - Rig(ctx).ZoomTarget) < 0.05f)
        .Check(115, "the player's visual shows again", ctx => ctx.Get<Node3D>("Player/Character").Visible)

        // Wheel zoom, clamped. Stand at the north side so the south wall doesn't cut the arm short.
        .At(117, ctx => Player(ctx).Teleport(new Vector3(0, 0, -2)), "move north")
        .Tap(120, InputActions.CameraZoomOut)
        .Check(121, "wheel down zooms out one step", ctx => Near(Rig(ctx).ZoomTarget, Rig(ctx).Distance + Rig(ctx).ZoomStep))
        .Check(180, "the arm eased to the new zoom", ctx => Mathf.Abs(Rig(ctx).ArmLength - Rig(ctx).ZoomTarget) < 0.05f)
        .Screenshot(180, "zoomed_out")
        .Tap(182, InputActions.CameraZoomIn).Tap(184, InputActions.CameraZoomIn).Tap(186, InputActions.CameraZoomIn)
        .Tap(188, InputActions.CameraZoomIn).Tap(190, InputActions.CameraZoomIn).Tap(192, InputActions.CameraZoomIn)
        .Tap(194, InputActions.CameraZoomIn).Tap(196, InputActions.CameraZoomIn)
        .Check(198, "zoom stops at the minimum distance", ctx => Near(Rig(ctx).ZoomTarget, Rig(ctx).MinDistance))
        .End(198);

    private static bool Near(float a, float b) => Mathf.Abs(MoveMath.WrapAngle(a - b)) < 1e-4f;

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);
    private static ThirdPersonCamera Rig(ScenarioContext ctx) => PlayerMovementScenario.Camera(ctx);
    private static Camera3D Cam(ScenarioContext ctx) => ctx.Get<Camera3D>("PlayerCamera/Camera");
    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");

    /// <summary>
    /// Screen-space outline of each mesh at or under <paramref name="root"/>: the
    /// convex hull of its projected bounding-box corners (never smaller than the mesh).
    /// </summary>
    private static IEnumerable<Vector2[]> ScreenHulls(Camera3D cam, Node root)
    {
        foreach (var node in root.FindChildren("*", nameof(MeshInstance3D), true, false).Append(root))
        {
            if (node is not MeshInstance3D mesh) continue;
            var box = mesh.GetAabb();
            var corners = new Vector2[8];
            for (var i = 0; i < 8; i++) corners[i] = cam.UnprojectPosition(mesh.GlobalTransform * box.GetEndpoint(i));
            yield return Geometry2D.ConvexHull(corners);
        }
    }

    /// <summary>True if a ray on <paramref name="mask"/> layers hits something between the two points.</summary>
    private static bool Hits(ScenarioContext ctx, Vector3 from, Vector3 to, uint mask)
    {
        var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
        using var query = PhysicsRayQueryParameters3D.Create(from, to, mask);
        return space.IntersectRay(query).Count > 0;
    }
}
