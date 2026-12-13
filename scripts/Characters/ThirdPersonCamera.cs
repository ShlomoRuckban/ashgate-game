using System.Linq;
using Ashgate.Controls;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Over-the-shoulder camera rig (left shoulder by default; the swap action moves it to the other
/// shoulder and back, remembered in <see cref="CameraSettings"/>). Mouse motion turns it, the wheel zooms, Ctrl
/// (held) shows the cursor and pauses mouse-look. While look isn't blocked it owns
/// the mouse capture; losing window focus frees the mouse until the player clicks
/// back in. It pulls in when a wall is
/// between the player and the camera (not for see-through bodies such as room gates). Its yaw goes to <see cref="PlayerInput"/>
/// so movement is camera-relative.
/// This node reads mouse motion and the zoom/cursor actions directly: they
/// only move the camera, never the character, so they are not gameplay commands.
/// The rig sits at the pivot (player head height) with yaw and pitch; the
/// <see cref="Camera3D"/> child is placed at the shoulder offset and arm length.
/// </summary>
public partial class ThirdPersonCamera : Node3D, IMouseCapture
{
    /// <summary>Group the camera rig is in, so tools can find it from any scene.</summary>
    public const string Group = "player_camera";

    private static readonly System.Collections.Generic.HashSet<Rid> SeeThroughBodies = [];
    private static Godot.Collections.Array<Rid> _seeThrough = [];

    /// <summary>
    /// Registers a body the camera sweeps through (a see-through gate): it still blocks players and enemies, but never
    /// pulls the arm in. Call <see cref="RemoveSeeThrough"/> when it leaves the tree.
    /// </summary>
    public static void AddSeeThrough(Rid body)
    {
        if (SeeThroughBodies.Add(body)) _seeThrough = new Godot.Collections.Array<Rid>(SeeThroughBodies);
    }

    public static void RemoveSeeThrough(Rid body)
    {
        if (SeeThroughBodies.Remove(body)) _seeThrough = new Godot.Collections.Array<Rid>(SeeThroughBodies);
    }

    /// <summary>The bodies registered with <see cref="AddSeeThrough"/>.</summary>
    public static Godot.Collections.Array<Rid> SeeThrough => _seeThrough;

    [Export] public NodePath TargetPath { get; set; } = "../Player";
    [Export] public NodePath PlayerInputPath { get; set; } = "../PlayerInput";
    [Export] public NodePath CameraPath { get; set; } = "Camera";

    /// <summary>Player visual hidden when a wall pulls the camera very close.</summary>
    [Export] public NodePath TargetVisualPath { get; set; } = "../Player/Character";

    /// <summary>Pivot height above the player's feet.</summary>
    [ExportGroup("Framing")]
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float PivotHeight { get; set; } = 2.1f;
    /// <summary>
    /// Sideways distance from the pivot to the shoulder, so the player doesn't hide what's ahead.
    /// <see cref="Side"/> picks the side (left by default: the placeholder sword stands upright on the right).
    /// </summary>
    [Export(PropertyHint.Range, "0,2,0.05,suffix:m")] public float ShoulderOffset { get; set; } = 0.9f;
    /// <summary>How fast the camera moves across to the other shoulder (1/s).</summary>
    [Export(PropertyHint.Range, "0.5,60,0.5")] public float ShoulderSwapSharpness { get; set; } = 10f;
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
    private ShoulderSide _side = CameraSettings.DefaultSide;
    private string? _settingsPath;
    private bool _swapping;

    // The last side chosen this run, so a failed save doesn't undo it on the next scene load.
    private static (string Path, ShoulderSide Side)? RememberedSide;

    /// <summary>Yaw in radians (0 looks toward -Z, positive turns left).</summary>
    public float Yaw => _yaw;

    /// <summary>Pitch in radians (negative looks down).</summary>
    public float Pitch => _pitch;

    /// <summary>The shoulder the camera is on, or moving to.</summary>
    public ShoulderSide Side => _side;

    /// <summary>Sideways offset the camera aims for on <see cref="Side"/> (positive = right), before collision.</summary>
    public float ShoulderTarget => _side == ShoulderSide.Right ? ShoulderOffset : -ShoulderOffset;

    /// <summary>Current sideways offset after easing and collision.</summary>
    public float ShoulderNow => _shoulder;

    /// <summary>File the side is read from and saved to; null when nothing is saved.</summary>
    public string? SettingsPath => _settingsPath;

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

    /// <inheritdoc/>
    public bool UiWantsCursor => UiInputGate.UiWantsCursor;

    /// <summary>
    /// The mouse mode this camera applies while look isn't blocked: captured only
    /// with no UI panel open, the window focused, capture wanted and Ctrl not held.
    /// </summary>
    public Input.MouseModeEnum WantedMouseMode =>
        !UiWantsCursor && _captureWanted && !_cursorShown && DisplayServer.WindowIsFocused()
            ? Input.MouseModeEnum.Captured
            : Input.MouseModeEnum.Visible;

    public Camera3D? Camera => _camera;

    /// <summary>
    /// True while a UI panel holds the input gate, gameplay input is off, or a text field
    /// has focus: the camera then ignores the mouse and wheel and leaves the
    /// cursor mode to whoever owns it.
    /// </summary>
    public bool LookBlocked =>
        UiWantsCursor || _input is { Enabled: false } || GetViewport()?.GuiGetFocusOwner() is LineEdit or TextEdit;

    public override void _Ready()
    {
        AddToGroup(Group);
        PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off; // moved every rendered frame
        _target = GetNodeOrNull<Node3D>(TargetPath);
        _input = GetNodeOrNull<PlayerInput>(PlayerInputPath);
        if (_input is not null) _input.MouseCapture = this;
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
        // Scenarios must neither depend on nor overwrite the player's saved side.
        LoadSettings(OS.GetCmdlineUserArgs().Contains("--scenario") ? null : CameraSettings.UserPath);
        PublishYaw();
        // A scene loaded under the open menu or console leaves the cursor to them.
        if (!LookBlocked) ApplyMouseMode();
        Snap();
    }

    public override void _ExitTree()
    {
        if (_target is PlayerController player) player.Teleported -= Snap;
        if (_input?.MouseCapture == this) _input.MouseCapture = null;
    }

    // Godot calls Dispose when the node is freed; left to the GC, a shape can still be waiting for its finalizer at exit
    // and is reported as a leaked RID.
    protected override void Dispose(bool disposing)
    {
        if (disposing) _probe.Dispose();
        base.Dispose(disposing);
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

    /// <summary>
    /// Takes the mouse again once look is unblocked and no UI panel is open (the system menu calls this
    /// when it closes, PlayerInput on a click into the game).
    /// </summary>
    public void Recapture() => _captureWanted = true;

    public override void _UnhandledInput(InputEvent @event)
    {
        if (LookBlocked) return;
        // The click that takes the mouse back after a focus loss is handled by PlayerInput (MouseCapture).
        if (@event is InputEventMouseMotion motion && WantedMouseMode == Input.MouseModeEnum.Captured)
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
        else if (@event.IsActionPressed(InputActions.CameraSwapShoulder) && _input?.IsIgnoredClick(@event) != true)
        {
            SwapShoulder();
        }
    }

    /// <summary>Moves to the other shoulder (eased, not snapped) and saves the new side.</summary>
    public void SwapShoulder()
    {
        _side = _side == ShoulderSide.Left ? ShoulderSide.Right : ShoulderSide.Left;
        _swapping = true;
        if (_settingsPath is null) return;
        RememberedSide = (_settingsPath, _side);
        CameraSettings.Save(_settingsPath, _side);
    }

    /// <summary>
    /// Takes the side last chosen this run for <paramref name="path"/>, else reads it from the file
    /// (missing or bad: the default side), and saves later swaps there; null keeps the default and
    /// saves nothing. Takes effect on the next <see cref="Snap"/> or eases over.
    /// </summary>
    public void LoadSettings(string? path)
    {
        _settingsPath = path;
        _swapping = false;
        if (path is null) _side = CameraSettings.DefaultSide;
        else if (RememberedSide is { } remembered && remembered.Path == path) _side = remembered.Side;
        else
        {
            _side = CameraSettings.Load(path);
            RememberedSide = (path, _side);
        }
    }

    /// <summary>Forgets the side chosen this run, as a new start of the game would.</summary>
    internal static void ForgetRememberedSide() => RememberedSide = null;

    public override void _Process(double delta)
    {
        // While look is blocked, the open UI panels (or a focused text field) own the cursor.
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
        _shoulder = ShoulderTarget;
        _swapping = false;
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
        var wanted = ShoulderTarget;
        var shoulderFree = SweepFraction(space, pivot, basis.X * wanted) * wanted;
        var ease = snap ? 1f : 1f - Mathf.Exp(-ZoomSharpness * delta);
        var swapEase = snap ? 1f : 1f - Mathf.Exp(-ShoulderSwapSharpness * delta);
        if (!snap && _shoulder * wanted < 0f)
        {
            // Still on the shoulder being left (the new side may have no room at all): ease across,
            // and stay clear of walls on the old side.
            var next = Mathf.Lerp(_shoulder, shoulderFree, swapEase);
            if (next * _shoulder > 0f) next *= SweepFraction(space, pivot, basis.X * next);
            _shoulder = next;
        }
        else if (Mathf.Abs(shoulderFree) < Mathf.Abs(_shoulder))
        {
            _shoulder = shoulderFree;
            _swapping = false;
        }
        else
        {
            _shoulder = Mathf.Lerp(_shoulder, shoulderFree, _swapping ? swapEase : ease);
            if (Mathf.Abs(_shoulder - shoulderFree) < 0.01f) _swapping = false;
        }
        // The arm is swept from where the camera really is, which differs from the free shoulder mid-swap.
        var shoulderPoint = pivot + basis.X * _shoulder;
        var armFree = SweepFraction(space, shoulderPoint, basis.Z * _zoomTarget) * _zoomTarget;
        _arm = armFree < _arm ? armFree : Mathf.Lerp(_arm, armFree, ease);
        _camera!.Position = new Vector3(_shoulder, 0, _arm);
        if (_targetVisual is not null) _targetVisual.Visible = _arm >= HideTargetBelowArm;
    }

    /// <summary>Fraction of <paramref name="motion"/> a sphere can travel from <paramref name="from"/> without touching the world (see-through bodies aside).</summary>
    private float SweepFraction(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 motion)
    {
        if (motion.LengthSquared() < 1e-8f) return 1f;
        using var query = new PhysicsShapeQueryParameters3D // freed here, see BodyContacts.Probe
        {
            Shape = _probe,
            Transform = new Transform3D(Basis.Identity, from),
            Motion = motion,
            CollisionMask = CollisionMask,
            Exclude = _seeThrough,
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

    private void ApplyMouseMode()
    {
        var mode = WantedMouseMode;
        if (Input.MouseMode != mode) Input.MouseMode = mode;
    }
}
