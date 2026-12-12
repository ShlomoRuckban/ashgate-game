using Ashgate.Controls;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Over-the-shoulder camera rig (left shoulder by default, see <see cref="ShoulderOffset"/>). Mouse motion turns it, the wheel zooms, Ctrl
/// (held) shows the cursor and pauses mouse-look. While look isn't blocked it owns
/// the mouse capture; losing window focus frees the mouse until the player clicks
/// back in. It pulls in when a wall is
/// between the player and the camera. Its yaw goes to <see cref="PlayerInput"/>
/// so movement is camera-relative.
/// This node reads mouse motion and the zoom/cursor actions directly: they
/// only move the camera, never the character, so they are not gameplay commands.
/// The rig sits at the pivot (player head height) with yaw and pitch; the
/// <see cref="Camera3D"/> child is placed at the shoulder offset and arm length.
/// </summary>
public partial class ThirdPersonCamera : Node3D
{
    /// <summary>Group the camera rig is in, so tools can find it from any scene.</summary>
    public const string Group = "player_camera";

    [Export] public NodePath TargetPath { get; set; } = "../Player";
    [Export] public NodePath PlayerInputPath { get; set; } = "../PlayerInput";
    [Export] public NodePath CameraPath { get; set; } = "Camera";

    /// <summary>Player visual hidden when a wall pulls the camera very close.</summary>
    [Export] public NodePath TargetVisualPath { get; set; } = "../Player/Character";

    /// <summary>Pivot height above the player's feet.</summary>
    [ExportGroup("Framing")]
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float PivotHeight { get; set; } = 2.1f;
    /// <summary>
    /// Sideways offset (positive = right), so the player doesn't hide what's ahead.
    /// Left by default: the placeholder greatsword stands upright on the right.
    /// </summary>
    [Export(PropertyHint.Range, "-2,2,0.05,suffix:m")] public float ShoulderOffset { get; set; } = -0.9f;
    [Export(PropertyHint.Range, "-89,89,1,suffix:°")] public float StartPitchDegrees { get; set; } = -15f;
    [Export(PropertyHint.Range, "-89,0,1,suffix:°")] public float MinPitchDegrees { get; set; } = -65f;
    [Export(PropertyHint.Range, "0,89,1,suffix:°")] public float MaxPitchDegrees { get; set; } = 35f;
    /// <summary>How fast the pivot catches up with the player (1/s; 0 = locked on).</summary>
    [Export(PropertyHint.Range, "0,60,0.5")] public float FollowSharpness { get; set; } = 20f;

    [ExportGroup("Mouse")]
    [Export(PropertyHint.Range, "0.01,1,0.01,suffix:°/px")] public float MouseSensitivity { get; set; } = 0.12f;
    [Export] public bool InvertY { get; set; }

    [ExportGroup("Zoom")]
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m")] public float Distance { get; set; } = 4.5f;
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m")] public float MinDistance { get; set; } = 2f;
    [Export(PropertyHint.Range, "0.5,20,0.1,suffix:m")] public float MaxDistance { get; set; } = 8f;
    [Export(PropertyHint.Range, "0.1,5,0.1,suffix:m")] public float ZoomStep { get; set; } = 0.5f;
    /// <summary>How fast the arm eases to a new zoom or back out after a wall (1/s).</summary>
    [Export(PropertyHint.Range, "0.5,60,0.5")] public float ZoomSharpness { get; set; } = 10f;

    /// <summary>Arm length below which the player's visual is hidden (0 = never).</summary>
    [ExportGroup("Collision")]
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float HideTargetBelowArm { get; set; } = 1.2f;
    /// <summary>Radius of the sphere swept from the pivot to the camera.</summary>
    [Export(PropertyHint.Range, "0.05,1,0.01,suffix:m")] public float CollisionRadius { get; set; } = 0.25f;
    /// <summary>Layers that block the camera (world geometry only; not the player or invisible blockers).</summary>
    [Export(PropertyHint.Layers3DPhysics)] public uint CollisionMask { get; set; } = 1;

    private Node3D? _target;
    private Node3D? _targetVisual;
    private PlayerInput? _input;
    private Camera3D? _camera;
    private readonly SphereShape3D _probe = new();
    private float _yaw;
    private float _pitch;
    private float _zoomTarget;
    private float _arm;
    private float _shoulder;
    private bool _cursorShown;
    private bool _captureWanted = true;

    /// <summary>Yaw in radians (0 looks toward -Z, positive turns left).</summary>
    public float Yaw => _yaw;

    /// <summary>Pitch in radians (negative looks down).</summary>
    public float Pitch => _pitch;

    /// <summary>Distance the wheel asks for, before collision.</summary>
    public float ZoomTarget => _zoomTarget;

    /// <summary>Current arm length after easing and collision.</summary>
    public float ArmLength => _arm;

    /// <summary>True while Ctrl is held: cursor visible, no mouse-look.</summary>
    public bool CursorShown => _cursorShown;

    /// <summary>
    /// False after the window lost focus, until the player clicks into the game
    /// or <see cref="Recapture"/> is called (closing the system menu).
    /// </summary>
    public bool CaptureWanted => _captureWanted;

    /// <summary>
    /// The mouse mode this camera applies while look isn't blocked: captured only
    /// with the window focused, capture wanted and Ctrl not held.
    /// </summary>
    public Input.MouseModeEnum WantedMouseMode =>
        _captureWanted && !_cursorShown && DisplayServer.WindowIsFocused()
            ? Input.MouseModeEnum.Captured
            : Input.MouseModeEnum.Visible;

    public Camera3D? Camera => _camera;

    /// <summary>
    /// True while gameplay input is off (the dev console or system menu is open) or a text field
    /// has focus: the camera then ignores the mouse and wheel and leaves the
    /// cursor mode to whoever owns it.
    /// </summary>
    public bool LookBlocked =>
        _input is { Enabled: false } || GetViewport()?.GuiGetFocusOwner() is LineEdit or TextEdit;

    public override void _Ready()
    {
        AddToGroup(Group);
        PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off; // moved every rendered frame
        _target = GetNodeOrNull<Node3D>(TargetPath);
        _input = GetNodeOrNull<PlayerInput>(PlayerInputPath);
        _camera = GetNodeOrNull<Camera3D>(CameraPath);
        _targetVisual = GetNodeOrNull<Node3D>(TargetVisualPath);
        if (_target is null || _camera is null)
        {
            GD.PushError($"[camera] {Name}: needs a target at '{TargetPath}' and a Camera3D at '{CameraPath}'");
            SetProcess(false);
            SetProcessUnhandledInput(false);
            return;
        }
        if (_target is PlayerController player) player.Teleported += Snap;

        if (MinDistance > MaxDistance)
        {
            GD.PushWarning($"[camera] {Name}: MinDistance {MinDistance} > MaxDistance {MaxDistance}; swapping");
            (MinDistance, MaxDistance) = (MaxDistance, MinDistance);
        }
        _yaw = _target.GlobalRotation.Y;
        _pitch = ClampPitch(Mathf.DegToRad(StartPitchDegrees));
        _zoomTarget = Mathf.Clamp(Distance, MinDistance, MaxDistance);
        _probe.Radius = CollisionRadius;
        PublishYaw();
        // A scene loaded under the open menu or console leaves the cursor to them.
        if (!LookBlocked) ApplyMouseMode();
        Snap();
    }

    public override void _ExitTree()
    {
        if (_target is PlayerController player) player.Teleported -= Snap;
    }

    public override void _Notification(int what)
    {
        // On focus loss Godot only calls ReleaseCapture and leaves the cursor clipped to the
        // window (the Start menu doesn't reset the clip), so leave Captured mode ourselves.
        if (what == NotificationApplicationFocusOut) ReleaseForFocusLoss();
    }

    /// <summary>Frees the mouse and waits for a click or <see cref="Recapture"/> before taking it again.</summary>
    public void ReleaseForFocusLoss()
    {
        _captureWanted = false;
        if (Input.MouseMode == Input.MouseModeEnum.Captured) Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    /// <summary>Takes the mouse again once look is unblocked (the system menu calls this when it closes).</summary>
    public void Recapture() => _captureWanted = true;

    public override void _UnhandledInput(InputEvent @event)
    {
        if (LookBlocked) return;
        if (@event is InputEventMouseButton { Pressed: true } button && IsClick(button.ButtonIndex) && !_captureWanted)
        {
            // Clicking into the game takes the mouse back after a focus loss. Not the wheel:
            // Windows sends it to an unfocused window under the cursor.
            _captureWanted = true;
            _input?.DropPress(@event);
        }
        else if (@event is InputEventMouseMotion motion && WantedMouseMode == Input.MouseModeEnum.Captured)
        {
            var delta = motion.ScreenRelative;
            var degrees = MouseSensitivity;
            _yaw = Mathf.Wrap(_yaw - Mathf.DegToRad(delta.X * degrees), -Mathf.Pi, Mathf.Pi);
            _pitch = ClampPitch(_pitch + Mathf.DegToRad(delta.Y * degrees) * (InvertY ? 1 : -1));
            PublishYaw();
        }
        else if (@event.IsActionPressed(InputActions.CameraZoomIn))
        {
            _zoomTarget = Mathf.Clamp(_zoomTarget - ZoomStep, MinDistance, MaxDistance);
        }
        else if (@event.IsActionPressed(InputActions.CameraZoomOut))
        {
            _zoomTarget = Mathf.Clamp(_zoomTarget + ZoomStep, MinDistance, MaxDistance);
        }
    }

    public override void _Process(double delta)
    {
        // While look is blocked, the console or the menu owns the cursor.
        if (!LookBlocked)
        {
            _cursorShown = Input.IsActionPressed(InputActions.ShowCursor);
            ApplyMouseMode();
        }
        Place((float)delta, snap: false);
    }

    /// <summary>Sets yaw and pitch directly (radians), for scripted shots and tools.</summary>
    public void SetLook(float yaw, float pitch)
    {
        _yaw = Mathf.Wrap(yaw, -Mathf.Pi, Mathf.Pi);
        _pitch = ClampPitch(pitch);
        PublishYaw();
        Place(0f, snap: true);
    }

    /// <summary>Jumps to the target with no easing (after a teleport or scene start).</summary>
    public void Snap()
    {
        _arm = _zoomTarget;
        _shoulder = ShoulderOffset;
        Place(0f, snap: true);
    }

    private void Place(float delta, bool snap)
    {
        var target = _target!.GetGlobalTransformInterpolated().Origin + Vector3.Up * PivotHeight;
        var pivot = snap || FollowSharpness <= 0
            ? target
            : GlobalPosition.Lerp(target, 1f - Mathf.Exp(-FollowSharpness * delta));
        var basis = Basis.FromEuler(new Vector3(_pitch, _yaw, 0));
        GlobalTransform = new Transform3D(basis, pivot);

        // Pull in at once when blocked, ease back out when clear.
        var space = GetWorld3D().DirectSpaceState;
        var shoulderFree = SweepFraction(space, pivot, basis.X * ShoulderOffset) * ShoulderOffset;
        var shoulderPoint = pivot + basis.X * shoulderFree;
        var armFree = SweepFraction(space, shoulderPoint, basis.Z * _zoomTarget) * _zoomTarget;
        var ease = snap ? 1f : 1f - Mathf.Exp(-ZoomSharpness * delta);
        _shoulder = Mathf.Abs(shoulderFree) < Mathf.Abs(_shoulder) ? shoulderFree : Mathf.Lerp(_shoulder, shoulderFree, ease);
        _arm = armFree < _arm ? armFree : Mathf.Lerp(_arm, armFree, ease);
        _camera!.Position = new Vector3(_shoulder, 0, _arm);
        if (_targetVisual is not null) _targetVisual.Visible = _arm >= HideTargetBelowArm;
    }

    /// <summary>Fraction of <paramref name="motion"/> a sphere can travel from <paramref name="from"/> without touching the world.</summary>
    private float SweepFraction(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 motion)
    {
        if (motion.LengthSquared() < 1e-8f) return 1f;
        var query = new PhysicsShapeQueryParameters3D
        {
            Shape = _probe,
            Transform = new Transform3D(Basis.Identity, from),
            Motion = motion,
            CollisionMask = CollisionMask,
        };
        var result = space.CastMotion(query);
        return result.Length > 0 ? Mathf.Clamp(result[0], 0f, 1f) : 1f;
    }

    private float ClampPitch(float pitch) =>
        Mathf.Clamp(pitch, Mathf.DegToRad(MinPitchDegrees), Mathf.DegToRad(MaxPitchDegrees));

    private void PublishYaw()
    {
        if (_input is not null) _input.CameraYaw = _yaw;
    }

    private static bool IsClick(MouseButton button) =>
        button is MouseButton.Left or MouseButton.Right or MouseButton.Middle or MouseButton.Xbutton1 or MouseButton.Xbutton2;

    private void ApplyMouseMode()
    {
        var mode = WantedMouseMode;
        if (Input.MouseMode != mode) Input.MouseMode = mode;
    }
}
