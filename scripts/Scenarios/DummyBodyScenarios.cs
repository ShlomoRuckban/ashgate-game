using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared numbers and helpers for the dummy body scenarios.</summary>
internal static class DummySetup
{
    /// <summary>Player capsule radius plus dummy capsule radius: the closest the two centres get.</summary>
    public const float ContactDistance = 0.35f + 0.35f;

    public static TrainingDummy Dummy(ScenarioContext ctx) => ctx.Get<TrainingDummy>("TrainingDummy");

    /// <summary>Moves the room's dummy off the open floor the movement scenarios use (it would block them).</summary>
    public static void MoveAside(ScenarioContext ctx) => Dummy(ctx).Teleport(new Vector3(-2f, 0f, -3.5f));
}

/// <summary>
/// The player runs straight at the dummy and is stopped by it; then a dodge
/// into it stops at it instead of carrying through. The dummy doesn't move.
/// </summary>
public sealed class DummyBlocksPlayerScenario : Scenario
{
    private const int RunUntil = 80;
    private const int DodgeAt = 100;
    private const int Last = 160;

    private Vector3 _dummyStart;
    private float _contactZ;
    private float _minRunZ = float.MaxValue;
    private bool _runBlocked;
    private int _dodgeStart = -1;
    private int _dodgeEnd = -1;
    private float _minDodgeZ = float.MaxValue;

    public override string Name => "dummy_blocks_player";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, Vector3.Zero);
                _dummyStart = DummySetup.Dummy(ctx).GlobalPosition;
                _contactZ = _dummyStart.Z + DummySetup.ContactDistance;
            }, "player 3 m in front of the dummy, facing it")
            .Check(1, "the dummy stands straight ahead on the enemies layer, colliding with world, player and blockers", ctx =>
                Mathf.Abs(_dummyStart.X) < 0.01f && _dummyStart.Z < -2.5f
                && DummySetup.Dummy(ctx).CollisionLayer == TrainingDummy.EnemiesLayer
                && DummySetup.Dummy(ctx).CollisionMask == TrainingDummy.BodyMask
                && (DodgeSetup.Player(ctx).CollisionMask & TrainingDummy.EnemiesLayer) != 0)
            .Press(2, InputActions.MoveForward);

        for (var f = 3; f <= RunUntil; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx);
                _minRunZ = Mathf.Min(_minRunZ, p.GlobalPosition.Z);
                // Moved a good way toward the dummy, W still held, and no longer moving: blocked.
                if (p.GlobalPosition.Z < -1f && p.Velocity.Length() < 0.01f) _runBlocked = true;
            }, "watch the run");

        s.Release(RunUntil, InputActions.MoveForward)
            .Check(RunUntil + 1, "the run stopped at the dummy with W held and never passed into it", ctx =>
                _runBlocked && _minRunZ > _contactZ - 0.02f
                && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.Z - _contactZ) < 0.05f
                && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.X) < 0.05f)
            .Screenshot(RunUntil + 1, "run_blocked")
            .Check(RunUntil + 1, "the dummy didn't move", ctx => DummySetup.Dummy(ctx).GlobalPosition.DistanceTo(_dummyStart) < 0.001f)

            // A 4 m dodge from 3 m away would carry past the dummy without collision.
            .At(RunUntil + 5, ctx => DodgeSetup.Place(ctx, Vector3.Zero), "back to 3 m in front")
            .Check(DodgeAt - 1, "standing, ready to dodge, with the default 4 m dodge", ctx =>
                DodgeSetup.FramesAreDefault(ctx) && DodgeSetup.Player(ctx).Motor.State == MotorState.Grounded)
            .Press(DodgeAt, InputActions.MoveForward)
            .Tap(DodgeAt, InputActions.Dodge)
            .Release(DodgeAt + 2, InputActions.MoveForward);

        for (var f = DodgeAt; f <= Last; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx);
                var dodging = p.Motor.State == MotorState.Dodging;
                if (dodging && _dodgeStart < 0) _dodgeStart = ctx.Frame;
                if (!dodging && _dodgeStart >= 0 && _dodgeEnd < 0) _dodgeEnd = ctx.Frame;
                if (_dodgeStart >= 0) _minDodgeZ = Mathf.Min(_minDodgeZ, p.GlobalPosition.Z);
            }, "watch the dodge");

        s.Check(Last, "the dodge started and ended", _ => _dodgeStart >= 0 && _dodgeEnd > _dodgeStart)
            .Check(Last, "the dodge stopped at the dummy and never passed into it", ctx =>
                _minDodgeZ > _contactZ - 0.02f
                && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.Z - _contactZ) < 0.05f
                && Mathf.Abs(DodgeSetup.Player(ctx).GlobalPosition.X) < 0.05f)
            .Check(Last, "the dummy still didn't move", ctx => DummySetup.Dummy(ctx).GlobalPosition.DistanceTo(_dummyStart) < 0.001f)
            .End(Last);
    }
}

/// <summary>
/// With the dummy standing on the line between the player and the camera,
/// the camera arm doesn't pull in: the camera collides with the world only.
/// </summary>
public sealed class CameraIgnoresDummyScenario : Scenario
{
    private const int Place = 5;
    private const int Last = 60;

    private float _armBefore;
    private float _minArm = float.MaxValue;

    public override string Name => "camera_ignores_dummy";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        // Looking 15° up puts the camera low behind the player, so the arm crosses the dummy's body.
        s.At(0, ctx =>
            {
                DodgeSetup.Player(ctx).Teleport(Vector3.Zero);
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(15));
            }, "player in the middle, camera behind it looking slightly up")
            .At(Place - 1, ctx => _armBefore = PlayerMovementScenario.Camera(ctx).ArmLength, "record the free arm")
            .At(Place, ctx =>
            {
                var cam = PlayerMovementScenario.Camera(ctx);
                DummySetup.Dummy(ctx).Teleport(new Vector3(cam.ShoulderTarget, 0f, 2f));
            }, "put the dummy between the player and the camera");

        s.Check(Place + 2, "setup: the camera's line of sight runs through the dummy", ctx =>
            {
                var cam = PlayerMovementScenario.Camera(ctx);
                var from = cam.GlobalPosition + cam.GlobalBasis.X * cam.ShoulderTarget;
                var to = from + cam.GlobalBasis.Z * cam.ZoomTarget;
                using var query = PhysicsRayQueryParameters3D.Create(from, to, TrainingDummy.EnemiesLayer);
                var hit = cam.GetWorld3D().DirectSpaceState.IntersectRay(query);
                if (hit.Count == 0 || hit["collider"].As<Node>() != DummySetup.Dummy(ctx))
                    ScenarioContext.Fail($"setup error: the ray {from} -> {to} misses the dummy at {DummySetup.Dummy(ctx).GlobalPosition}");
                return true;
            })
            .Check(Place + 2, "the free arm was the zoom target", ctx =>
                Mathf.Abs(_armBefore - PlayerMovementScenario.Camera(ctx).ZoomTarget) < 0.001f);

        for (var f = Place; f <= Last; f++)
            s.At(f, ctx => _minArm = Mathf.Min(_minArm, PlayerMovementScenario.Camera(ctx).ArmLength), "watch the arm");

        s.Screenshot(Place + 2, "dummy_between")
            .Check(Last, "the arm length never changed", _ => Mathf.Abs(_minArm - _armBefore) < 0.001f)
            .End(Last);
    }
}

/// <summary>
/// A velocity set through the dummy's target-state machine moves it by the
/// expected distance and then it stops; a drive into a wall stops at the wall.
/// With no drive it stays put on the floor.
/// </summary>
public sealed class DummyMovesByVelocityScenario : Scenario
{
    private const int Settled = 10;
    private const int FreeDrive = 40;
    private const float FreeSpeed = 2f;
    private const int FreeTicks = 45;
    private const int WallDrive = 110;
    private const float WallSpeed = 3f;
    private const int WallTicks = 60;
    private const float NorthWallFace = TestRoomLayout.NorthWallFace;
    private const float DummyRadius = 0.35f;
    private const int Last = 190;
    private static readonly Vector3 DummyStart = new(0f, 0f, NorthWallFace + 2f);

    private Vector3 _rest;
    private bool _driftedAtRest;
    private Vector3 _freeStart;
    private int _freeStopped = -1;
    private Vector3 _wallStart;
    private int _wallStopped = -1;
    private bool _leftFloor;

    public override string Name => "dummy_moves_by_velocity";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, new Vector3(2f, 0f, 3f));
                DummySetup.Dummy(ctx).Teleport(DummyStart);
            }, "move the player out of the way, the dummy 2 m from the north wall")
            .Check(Settled, "the dummy stands on the floor at rest", ctx =>
                DummySetup.Dummy(ctx) is var d && d.IsOnFloor() && d.State.OnFloor
                && Mathf.Abs(d.GlobalPosition.Y) < 0.01f && d.Velocity == Vector3.Zero)
            .At(Settled, ctx => _rest = DummySetup.Dummy(ctx).GlobalPosition, "record where it rests");

        for (var f = Settled + 1; f < FreeDrive; f++)
            s.At(f, ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                if (d.GlobalPosition.DistanceTo(_rest) > 0.0001f || !d.IsOnFloor()) _driftedAtRest = true;
            }, "watch it at rest");
        s.Check(FreeDrive - 1, "with no velocity it stayed exactly where it was, on the floor", _ => !_driftedAtRest);

        // Free floor: 2 m/s west for 45 of its own ticks is 1.5 m.
        s.At(FreeDrive, ctx =>
        {
            var d = DummySetup.Dummy(ctx);
            _freeStart = d.GlobalPosition;
            d.State.Drive(new System.Numerics.Vector3(-FreeSpeed, 0f, 0f), FreeTicks);
        }, "drive it west");
        for (var f = FreeDrive + 1; f < WallDrive; f++)
            s.At(f, ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                if (!d.IsOnFloor()) _leftFloor = true;
                if (_freeStopped < 0 && d.State.DriveTicksLeft == 0 && d.Velocity == Vector3.Zero) _freeStopped = ctx.Frame;
            }, "watch the free drive");
        s.Check(WallDrive - 1, "it moved the expected 1.5 m west on the floor and stopped", ctx =>
            {
                var moved = DummySetup.Dummy(ctx).GlobalPosition - _freeStart;
                ctx.Log($"free drive moved {moved}, stopped on frame {_freeStopped}");
                return _freeStopped > FreeDrive && !_leftFloor
                    && Mathf.Abs(moved.X + FreeSpeed * FreeTicks / 60f) < 0.01f
                    && Mathf.Abs(moved.Z) < 0.001f && Mathf.Abs(moved.Y) < 0.001f;
            });

        // Toward the north wall: 3 m/s for 60 ticks would be 3 m, but the wall is about 1.65 m away.
        s.At(WallDrive, ctx =>
        {
            var d = DummySetup.Dummy(ctx);
            _wallStart = d.GlobalPosition;
            d.State.Drive(new System.Numerics.Vector3(0f, 0f, -WallSpeed), WallTicks);
        }, "drive it into the north wall");
        for (var f = WallDrive + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                if (!d.IsOnFloor()) _leftFloor = true;
                if (_wallStopped < 0 && d.Velocity == Vector3.Zero) _wallStopped = ctx.Frame;
            }, "watch the wall drive");
        s.Screenshot(Last, "dummy_at_wall")
            .Check(Last, "it stopped against the wall, not in or through it, and stayed on the floor", ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                var p = d.GlobalPosition;
                ctx.Log($"wall drive from {_wallStart} to {p}, stopped on frame {_wallStopped}");
                return _wallStopped > WallDrive && _wallStopped < WallDrive + WallTicks && !_leftFloor
                    && p.Z > NorthWallFace + DummyRadius - 0.02f && p.Z < NorthWallFace + DummyRadius + 0.05f
                    && Mathf.Abs(p.X - _wallStart.X) < 0.001f && d.Velocity == Vector3.Zero;
            })
            .End(Last);
    }
}

/// <summary>
/// Enemies are never floor for the player: dropped onto the dummy's head,
/// the player slides off and lands on the room's floor.
/// </summary>
public sealed class PlayerSlidesOffDummyHeadScenario : Scenario
{
    private const int Last = 60;

    private bool _touchedDummy;
    private bool _flooredHigh;

    public override string Name => "player_slides_off_dummy_head";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => DodgeSetup.Player(ctx).Teleport(new Vector3(0f, 2.3f, -3f)), "drop the player onto the dummy's head");
        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx);
                _touchedDummy |= BodyContacts.RestsOn(p, TrainingDummy.EnemiesLayer, out _);
                if (p.GlobalPosition.Y > 1f && (p.StandsOnFloor || p.Motor.State == MotorState.Grounded)) _flooredHigh = true;
            }, "watch the player");
        s.Check(Last, "setup: the player came down on the dummy", _ =>
            {
                if (!_touchedDummy) ScenarioContext.Fail("setup error: the player never rested on the dummy");
                return true;
            })
            .Check(Last, "the player never stood on the dummy (no floor flag, never grounded, above 1 m)", _ => !_flooredHigh)
            .Check(Last, "the player is on the room's floor, clear of the dummy", ctx =>
            {
                var p = DodgeSetup.Player(ctx);
                var d = DummySetup.Dummy(ctx);
                var apart = (p.GlobalPosition - d.GlobalPosition) with { Y = 0 };
                ctx.Log($"player at {p.GlobalPosition}, dummy at {d.GlobalPosition}");
                return p.StandsOnFloor && p.Motor.State == MotorState.Grounded && Mathf.Abs(p.GlobalPosition.Y) < 0.01f
                    && apart.Length() >= DummySetup.ContactDistance - 0.01f;
            })
            .End(Last);
    }
}

/// <summary>
/// Collision is two-way: the dummy driven into a player pinned against the
/// north wall stops at the player, who stays in the room. Dropped onto the
/// player's head, the dummy slides off: the player is never floor for it.
/// </summary>
public sealed class KnockbackIntoPinnedPlayerScenario : Scenario
{
    private const float NorthWallFace = TestRoomLayout.NorthWallFace;
    private const int Drive = 20;
    private const int DriveTicks = 60;
    private const int Drop = 100;
    private const int Last = 170;

    private float _minPlayerZ = float.MaxValue;
    private float _minApart = float.MaxValue;
    private int _dummyStopped = -1;
    private bool _dummyFlooredHigh;
    private bool _dummyTouchedPlayer;

    public override string Name => "knockback_into_pinned_player";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, new Vector3(0f, 0f, NorthWallFace + 0.4f));
                DummySetup.Dummy(ctx).Teleport(new Vector3(0f, 0f, NorthWallFace + 2f));
            }, "player against the north wall, the dummy 1.6 m in front")
            .Check(Drive - 1, "the player stands pinned at the wall", ctx =>
                DodgeSetup.Player(ctx) is var p && p.StandsOnFloor && p.GlobalPosition.Z < NorthWallFace + 0.45f)
            .At(Drive, ctx => DummySetup.Dummy(ctx).State.Drive(new System.Numerics.Vector3(0f, 0f, -3f), DriveTicks),
                "drive the dummy into the player at 3 m/s");
        for (var f = Drive + 1; f < Drop; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx);
                var d = DummySetup.Dummy(ctx);
                _minPlayerZ = Mathf.Min(_minPlayerZ, p.GlobalPosition.Z);
                _minApart = Mathf.Min(_minApart, ((p.GlobalPosition - d.GlobalPosition) with { Y = 0 }).Length());
                if (_dummyStopped < 0 && d.Velocity == Vector3.Zero) _dummyStopped = ctx.Frame;
            }, "watch the pinned player");
        s.Check(Drop - 1, "the dummy stopped at the player before its drive ran out", _ =>
                _dummyStopped > Drive && _dummyStopped < Drive + DriveTicks)
            .Check(Drop - 1, "the player stayed inside the room and the centres stayed 0.69 m apart", ctx =>
            {
                ctx.Log($"closest player z {_minPlayerZ}, closest centres {_minApart}");
                return _minPlayerZ > NorthWallFace + 0.35f - 0.02f && _minApart >= 0.69f;
            })
            .Screenshot(Drop - 1, "dummy_at_pinned_player");

        // The dummy's bottom 0.5 m above the player's 1.8 m head.
        s.At(Drop, ctx =>
        {
            DodgeSetup.Place(ctx, new Vector3(-1.5f, 0f, 1f));
            DummySetup.Dummy(ctx).Teleport(new Vector3(-1.5f, 2.3f, 1f));
        }, "drop the dummy onto the player's head");
        for (var f = Drop + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                _dummyTouchedPlayer |= BodyContacts.RestsOn(d, TrainingDummy.PlayerLayer, out _);
                if (d.GlobalPosition.Y > 1f && d.State.OnFloor) _dummyFlooredHigh = true;
            }, "watch the dummy");
        s.Check(Last, "setup: the dummy came down on the player", _ =>
            {
                if (!_dummyTouchedPlayer) ScenarioContext.Fail("setup error: the dummy never rested on the player");
                return true;
            })
            .Check(Last, "the player was never floor for the dummy, and it slid off onto the room's floor", ctx =>
            {
                var d = DummySetup.Dummy(ctx);
                ctx.Log($"dummy at {d.GlobalPosition}");
                return !_dummyFlooredHigh && d.State.OnFloor && Mathf.Abs(d.GlobalPosition.Y) < 0.01f;
            })
            .End(Last);
    }
}
