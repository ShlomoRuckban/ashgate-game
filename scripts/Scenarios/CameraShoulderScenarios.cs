using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The swap action moves the camera to the right shoulder and back, eased rather than
/// snapped, and a wall on the new side still pulls it in. Scenarios save nothing, so the
/// player's own settings file is never read or written.
/// </summary>
public sealed class CameraShoulderSwapScenario : Scenario
{
    private string? _userFileBefore;

    public override string Name => "camera_shoulder_swap";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => _userFileBefore = ReadOrNull(CameraSettings.UserPath), "remember the player's own settings file")
        .Check(0, "scenarios save no camera settings", ctx => Rig(ctx).SettingsPath is null)
        .Check(0, "starts on the left shoulder", ctx =>
            Rig(ctx).Side == ShoulderSide.Left && Mathf.IsEqualApprox(Rig(ctx).ShoulderNow, -Mathf.Abs(Rig(ctx).ShoulderOffset)))
        .Screenshot(1, "left")

        .Tap(10, InputActions.CameraSwapShoulder)
        .Check(11, "the swap key picks the right shoulder", ctx => Rig(ctx).Side == ShoulderSide.Right)
        .Check(11, "the camera eases across instead of jumping", ctx => Rig(ctx).ShoulderNow < 0f)
        .Check(70, "it arrives on the right shoulder", ctx => Near(Rig(ctx).ShoulderNow, Mathf.Abs(Rig(ctx).ShoulderOffset)))
        .Check(70, "the camera is to the player's right", ctx => SideOfPlayer(ctx) > 0.5f)
        .Screenshot(70, "right")

        .Tap(80, InputActions.CameraSwapShoulder)
        .Check(81, "pressing it again goes back to the left shoulder", ctx => Rig(ctx).Side == ShoulderSide.Left)
        .Check(140, "it arrives on the left shoulder", ctx => Near(Rig(ctx).ShoulderNow, -Mathf.Abs(Rig(ctx).ShoulderOffset)))
        .Check(140, "the camera is to the player's left", ctx => SideOfPlayer(ctx) < -0.5f)

        // East wall 0.5 m to the right: the right shoulder has about 0.25 m of room.
        .At(150, ctx =>
        {
            PlayerMovementScenario.Player(ctx).Teleport(new Vector3(4.5f, 0f, -1f));
            Rig(ctx).SetLook(0f, Mathf.DegToRad(-15));
        }, "stand next to the east wall, looking north")
        .Check(151, "setup: the left shoulder is free there", ctx => Near(Rig(ctx).ShoulderNow, -Mathf.Abs(Rig(ctx).ShoulderOffset)))
        .Tap(155, InputActions.CameraSwapShoulder)
        .Check(156, "a blocked right side doesn't make the camera jump across", ctx => Rig(ctx).ShoulderNow < 0f)
        .Check(220, "the camera stops short of the wall on the right", ctx =>
            Rig(ctx).ShoulderNow is > 0f and < 0.5f && Cam(ctx).GlobalPosition.X < 5f - Rig(ctx).CollisionRadius + 0.01f)
        .Check(220, "nothing solid between the camera and the player's head", ctx =>
        {
            var space = ((Node3D)ctx.Scene).GetWorld3D().DirectSpaceState;
            var head = PlayerMovementScenario.Player(ctx).GlobalPosition + Vector3.Up * 1.6f;
            return space.IntersectRay(PhysicsRayQueryParameters3D.Create(Cam(ctx).GlobalPosition, head, 1)).Count == 0;
        })
        .Screenshot(220, "right_against_wall")
        .Check(221, "the player's own settings file is untouched", _ => ReadOrNull(CameraSettings.UserPath) == _userFileBefore)
        .End(221);

    internal static ThirdPersonCamera Rig(ScenarioContext ctx) => PlayerMovementScenario.Camera(ctx);
    private static Camera3D Cam(ScenarioContext ctx) => ctx.Get<Camera3D>("PlayerCamera/Camera");
    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.02f;

    /// <summary>Camera position along the rig's right axis, measured from the player.</summary>
    private static float SideOfPlayer(ScenarioContext ctx) =>
        (Cam(ctx).GlobalPosition - PlayerMovementScenario.Player(ctx).GlobalPosition).Dot(Rig(ctx).GlobalBasis.X);

    internal static string? ReadOrNull(string path) => FileAccess.FileExists(path) ? FileAccess.GetFileAsString(path) : null;
}

/// <summary>
/// The side is saved when it changes and restored on the next start; a missing, corrupt or
/// odd file falls back to the left shoulder. Uses its own file, deleted when the scene ends.
/// </summary>
public sealed class CameraShoulderSavedScenario : Scenario
{
    private const string TestPath = "user://scenario_camera_settings.json";
    private string? _userFileBefore;

    public override string Name => "camera_shoulder_saved";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _userFileBefore = CameraShoulderSwapScenario.ReadOrNull(CameraSettings.UserPath);
            Delete();
            // Runs on a failed scenario too: the runner quits, which frees the scene.
            ctx.Scene.TreeExiting += Delete;
        }, "start without a test file, and delete it whenever the scene goes")

        // No file yet: the left shoulder.
        .At(1, ctx => Restart(ctx, TestPath), "start with the test file missing")
        .Check(1, "a missing file means the left shoulder", ctx => Rig(ctx).Side == ShoulderSide.Left)
        .Check(1, "the start saves nothing", _ => !FileAccess.FileExists(TestPath))

        // A swap writes the new side.
        .Tap(3, InputActions.CameraSwapShoulder)
        .Check(4, "the swap saved the right shoulder", _ =>
            CameraSettings.Parse(CameraShoulderSwapScenario.ReadOrNull(TestPath), out var problem) == ShoulderSide.Right && problem is null)

        // Next start: restored and placed there at once.
        .At(5, ctx => Restart(ctx, null), "a start that saves nothing goes back to the default")
        .Check(5, "setup: back on the left", ctx => Rig(ctx).Side == ShoulderSide.Left && Rig(ctx).ShoulderNow < 0f)
        .At(6, ctx => Restart(ctx, TestPath), "start again with the saved file")
        .Check(6, "the saved right shoulder is restored on start", ctx =>
            Rig(ctx).Side == ShoulderSide.Right && Mathf.IsEqualApprox(Rig(ctx).ShoulderNow, Mathf.Abs(Rig(ctx).ShoulderOffset)))
        .Tap(8, InputActions.CameraSwapShoulder)
        .Check(9, "swapping back saves the left shoulder", _ =>
            CameraSettings.Parse(CameraShoulderSwapScenario.ReadOrNull(TestPath), out var problem) == ShoulderSide.Left && problem is null)

        // A corrupt file: the left shoulder (with a warning), and the next swap repairs it.
        .At(10, ctx =>
        {
            Write("{ not json");
            Restart(ctx, TestPath);
        }, "start with a corrupt file")
        .Check(10, "a corrupt file means the left shoulder", ctx => Rig(ctx).Side == ShoulderSide.Left)
        .At(11, ctx =>
        {
            Write("""{"version": 1, "shoulder": "up"}""");
            Restart(ctx, TestPath);
        }, "start with an unknown side")
        .Check(11, "an unknown side means the left shoulder", ctx => Rig(ctx).Side == ShoulderSide.Left)
        .Tap(12, InputActions.CameraSwapShoulder)
        .Check(13, "the next swap writes a good file again", _ =>
            CameraSettings.Parse(CameraShoulderSwapScenario.ReadOrNull(TestPath), out var problem) == ShoulderSide.Right && problem is null)

        .Check(14, "bad contents all fall back to the left shoulder with a problem", _ =>
            FallsBack("") && FallsBack("   ") && FallsBack("{ not json") && FallsBack("[1, 2]") && FallsBack("\"right\"")
            && FallsBack("{}") && FallsBack("""{"shoulder": 3}""") && FallsBack("""{"shoulder": null}""")
            && FallsBack("""{"shoulder": "up"}""") && FallsBack("""{"version": 2, "shoulder": "right"}""")
            && FallsBack("""{"version": "1", "shoulder": "right"}"""))
        .Check(14, "good contents load without a problem", _ =>
            Loads("""{"version": 1, "shoulder": "right"}""", ShoulderSide.Right)
            && Loads("""{"shoulder": " Right "}""", ShoulderSide.Right)
            && Loads("""{"version": 1, "shoulder": "left"}""", ShoulderSide.Left)
            && Loads(CameraSettings.Format(ShoulderSide.Right), ShoulderSide.Right)
            && Loads(CameraSettings.Format(ShoulderSide.Left), ShoulderSide.Left))
        .Check(14, "a file that can't be written is a warning and the swap still happens", ctx =>
        {
            Rig(ctx).LoadSettings("user://no_such_folder/camera_settings.json");
            var before = Rig(ctx).Side;
            Rig(ctx).SwapShoulder();
            return Rig(ctx).Side != before;
        })

        .At(15, ctx =>
        {
            Restart(ctx, null);
            Delete();
        }, "clean up")
        .Check(15, "the test file is gone", _ => !FileAccess.FileExists(TestPath))
        .Check(15, "the player's own settings file is untouched", _ =>
            CameraShoulderSwapScenario.ReadOrNull(CameraSettings.UserPath) == _userFileBefore)
        .End(15);

    private static ThirdPersonCamera Rig(ScenarioContext ctx) => CameraShoulderSwapScenario.Rig(ctx);

    /// <summary>What the camera does on start: read the settings, then jump into place.</summary>
    private static void Restart(ScenarioContext ctx, string? path)
    {
        Rig(ctx).LoadSettings(path);
        Rig(ctx).Snap();
    }

    private static bool FallsBack(string json) =>
        CameraSettings.Parse(json, out var problem) == CameraSettings.DefaultSide && problem is not null;

    private static bool Loads(string json, ShoulderSide side) =>
        CameraSettings.Parse(json, out var problem) == side && problem is null;

    private static void Write(string text)
    {
        using var file = FileAccess.Open(TestPath, FileAccess.ModeFlags.Write);
        if (file is null) ScenarioContext.Fail($"setup error: could not write {TestPath}: {FileAccess.GetOpenError()}");
        file!.StoreString(text);
    }

    private static void Delete()
    {
        if (FileAccess.FileExists(TestPath)) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(TestPath));
    }
}
