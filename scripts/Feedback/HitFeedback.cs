using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Feedback;
using Ashgate.Hits;
using Godot;

namespace Ashgate.Feedback;

/// <summary>
/// Autoload that turns resolved hit events into presentation: a camera shake
/// for landed hits the local player caused, a spark at the struck side of the
/// target's hurtbox and a floating damage number over it, or a flash at the shield for a guarded hit. It only reads
/// <see cref="HitPipeline.HitResolved"/> (ADR 0004) and changes no gameplay state.
/// The shake counts physics ticks, so hit-stop (which pauses gameplay clocks) doesn't stretch it.
/// </summary>
public partial class HitFeedback : Node
{
    /// <summary>After the <see cref="HitPipeline"/>, so a hit's shake starts on the hit's own tick.</summary>
    public const int PhysicsPriority = HitPipeline.PhysicsPriority + 10;

    public const string DataPath = "res://config/hit_feedback.tres";

    private const float FallbackHeight = 1.6f;
    private static readonly float[] NumberJitter = [0f, 0.18f, -0.18f, 0.09f, -0.09f];

    /// <summary>A new number starts at most this many steps above the base, then starts again at the bottom.</summary>
    public const int MaxNumberStack = 4;

    public static HitFeedback? Instance { get; private set; }

    /// <summary>Camera shake on hits. On in the game; off in scenarios until a scenario turns it on.</summary>
    [Export] public bool ShakeEnabled { get; set; } = true;

    public ScreenShake Shake { get; private set; } = new(new ShakeTuning());

    public float SparkSeconds { get; private set; } = 0.3f;
    public float NumberSeconds { get; private set; } = 0.8f;
    public float NumberRise { get; private set; } = 0.7f;
    public float NumberHeight { get; private set; } = 0.65f;
    public float NumberStep { get; private set; } = 0.3f;

    private HitPipeline? _pipeline;
    private Camera3D? _shakenCamera;

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        ProcessPhysicsPriority = PhysicsPriority;
        if (OS.GetCmdlineUserArgs().Contains("--scenario")) ShakeEnabled = false;
        LoadData();
        _pipeline = HitPipeline.Instance;
        if (_pipeline is null)
        {
            GD.PushError("[feedback] no HitPipeline autoload; hits will show no feedback");
            return;
        }
        _pipeline.HitResolved += OnHitResolved;
    }

    public override void _ExitTree()
    {
        if (_pipeline is not null) _pipeline.HitResolved -= OnHitResolved;
        _pipeline = null;
        ApplyOffset(null, 0f, 0f);
        if (Instance == this) Instance = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!ShakeEnabled && Shake.Active) Shake.Stop();
        if (!Shake.Active && _shakenCamera is null) return;
        Shake.Step();
        var (x, y) = Shake.Offset;
        ApplyOffset(Shake.Active || x != 0f || y != 0f ? PlayerCamera() : null, x, y);
    }

    private void OnHitResolved(HitEvent hit)
    {
        var localPlayer = PlayerController.Local?.GetInstanceId();
        if (ShakeEnabled) Shake.Trigger(HitFeedbackRules.ShakeStrength(hit, localPlayer, Shake.Tuning));
        if (HitFeedbackRules.GuardFlashFor(hit) is var flash and not GuardFlash.None)
        {
            ShowGuardFlash(hit, flash == GuardFlash.Perfect);
            return;
        }
        if (!HitFeedbackRules.ShowsImpact(hit)) return;
        if (TargetBounds(hit.TargetId) is not { } bounds) return;
        var parent = GetTree().CurrentScene ?? this;
        var center = bounds.GetCenter();
        var outward = Outward(center, hit.AttackerId);

        parent.AddChild(new HitSpark
        {
            Name = "HitSpark",
            TopLevel = true,
            Position = center + outward * EdgeDistance(bounds, outward) + Vector3.Up * (bounds.Size.Y * 0.15f),
            Direction = outward + Vector3.Up * 0.35f,
            Seconds = SparkSeconds,
        });

        var targetWasEmpty = GodotObject.IsInstanceIdValid(hit.TargetId) && GodotObject.InstanceFromId(hit.TargetId) is IHittable { LastHitFoundNoHp: true };
        if (!HitFeedbackRules.ShowsNumber(hit, localPlayer, targetWasEmpty)) return;
        var baseY = bounds.End.Y + NumberHeight;
        var (y, stack) = NextNumberSpot(hit.TargetId, baseY);
        var right = PlayerCamera()?.GlobalBasis.X ?? Vector3.Right;
        parent.AddChild(new DamageNumber
        {
            Name = "DamageNumber",
            TopLevel = true,
            Position = new Vector3(center.X, y, center.Z) + right * NumberJitter[stack % NumberJitter.Length],
            TargetId = hit.TargetId,
            StackIndex = stack,
            Damage = hit.Damage,
            Seconds = NumberSeconds,
            Rise = NumberRise,
        });
    }

    /// <summary>A flash on the guarding target's shield face; on the hurtbox's attacker side when it has no shield socket.</summary>
    private void ShowGuardFlash(in HitEvent hit, bool perfect)
    {
        if (TargetBounds(hit.TargetId) is not { } bounds) return;
        var center = bounds.GetCenter();
        var outward = Outward(center, hit.AttackerId);
        Vector3 spot;
        if (GodotObject.IsInstanceIdValid(hit.TargetId) && GodotObject.InstanceFromId(hit.TargetId) is PlayerController pc && pc.GetNodeOrNull<Node3D>(pc.ShieldSocketPath) is { } shield)
        {
            var face = -pc.GlobalBasis.Z;
            face.Y = 0;
            outward = face.LengthSquared() > 1e-6f ? face.Normalized() : outward;
            spot = shield.GlobalPosition + outward * 0.12f;
        }
        else
        {
            spot = center + outward * EdgeDistance(bounds, outward);
        }
        (GetTree().CurrentScene ?? this).AddChild(new GuardSpark
        {
            Name = "GuardSpark",
            TopLevel = true,
            Position = spot,
            Direction = outward + Vector3.Up * 0.3f,
            Perfect = perfect,
            Seconds = SparkSeconds,
        });
    }

    /// <summary>
    /// Starts one step above where the highest number still showing on this target is now, so rapid hits
    /// don't pile into one blob; past <see cref="MaxNumberStack"/> steps it starts at the bottom again.
    /// </summary>
    private (float Y, int Stack) NextNumberSpot(ulong targetId, float baseY)
    {
        var highest = float.NegativeInfinity;
        var showing = 0;
        foreach (var node in GetTree().GetNodesInGroup(DamageNumber.Group))
        {
            if (node is not DamageNumber n || n.TargetId != targetId || n.IsQueuedForDeletion()) continue;
            showing++;
            highest = Mathf.Max(highest, n.GlobalPosition.Y);
        }
        if (showing == 0) return (baseY, 0);
        var y = Mathf.Max(baseY, highest + NumberStep);
        return (y > baseY + MaxNumberStack * NumberStep ? baseY : y, showing);
    }

    /// <summary>World box of the target's hurtbox shapes; falls back to a box over the target node.</summary>
    public static Aabb? TargetBounds(ulong targetId)
    {
        if (Hurtbox.ForTarget(targetId) is { } hurtbox)
        {
            Aabb? box = null;
            foreach (var shape in hurtbox.GetChildren().OfType<CollisionShape3D>())
            {
                if (LocalBounds(shape.Shape) is not { } local) continue;
                var world = shape.GlobalTransform * local;
                box = box is { } b ? b.Merge(world) : world;
            }
            if (box is not null) return box;
        }
        if (!GodotObject.IsInstanceIdValid(targetId) || GodotObject.InstanceFromId(targetId) is not Node3D node || !node.IsInsideTree())
            return null;
        return new Aabb(node.GlobalPosition + new Vector3(-0.3f, 0, -0.3f), new Vector3(0.6f, FallbackHeight, 0.6f));
    }

    private static Aabb? LocalBounds(Shape3D? shape) => shape switch
    {
        BoxShape3D b => new Aabb(-b.Size / 2, b.Size),
        CylinderShape3D c => new Aabb(new Vector3(-c.Radius, -c.Height / 2, -c.Radius), new Vector3(c.Radius * 2, c.Height, c.Radius * 2)),
        CapsuleShape3D c => new Aabb(new Vector3(-c.Radius, -c.Height / 2, -c.Radius), new Vector3(c.Radius * 2, c.Height, c.Radius * 2)),
        SphereShape3D s => new Aabb(-Vector3.One * s.Radius, Vector3.One * s.Radius * 2),
        null => null,
        _ => new Aabb(-Vector3.One * 0.5f, Vector3.One),
    };

    /// <summary>
    /// From the bounds' centre to the edge of the ellipse inscribed in their footprint, along the horizontal
    /// <paramref name="outward"/>: the radius for a round upright target, the near end for a long lying one.
    /// </summary>
    public static float EdgeDistance(Aabb bounds, Vector3 outward)
    {
        var a = Mathf.Max(bounds.Size.X / 2f, 0.01f);
        var b = Mathf.Max(bounds.Size.Z / 2f, 0.01f);
        var x = outward.X / a;
        var z = outward.Z / b;
        var k = x * x + z * z;
        return k > 1e-9f ? 1f / Mathf.Sqrt(k) : Mathf.Min(a, b);
    }

    /// <summary>Horizontal direction from the target toward the attacker, or toward the camera when the attacker sits inside it.</summary>
    private Vector3 Outward(Vector3 center, ulong attackerId)
    {
        if (GodotObject.IsInstanceIdValid(attackerId) && GodotObject.InstanceFromId(attackerId) is Node3D attacker && attacker.IsInsideTree())
        {
            var d = attacker.GlobalPosition - center;
            d.Y = 0;
            if (d.LengthSquared() > 0.01f) return d.Normalized();
        }
        if (PlayerCamera() is { } cam)
        {
            var d = cam.GlobalPosition - center;
            d.Y = 0;
            if (d.LengthSquared() > 0.01f) return d.Normalized();
        }
        return Vector3.Back;
    }

    private Camera3D? PlayerCamera() => (GetTree().GetFirstNodeInGroup(ThirdPersonCamera.Group) as ThirdPersonCamera)?.Camera;

    /// <summary>Puts the offset on <paramref name="camera"/>, and clears it from a camera shaken earlier.</summary>
    private void ApplyOffset(Camera3D? camera, float x, float y)
    {
        if (_shakenCamera is not null && _shakenCamera != camera && IsInstanceValid(_shakenCamera))
        {
            _shakenCamera.HOffset = 0f;
            _shakenCamera.VOffset = 0f;
        }
        _shakenCamera = camera is not null && IsInstanceValid(camera) ? camera : null;
        if (_shakenCamera is null) return;
        _shakenCamera.HOffset = x;
        _shakenCamera.VOffset = y;
    }

    private void LoadData()
    {
        var data = ResourceLoader.Exists(DataPath) ? ResourceLoader.Load<HitFeedbackData>(DataPath) : null;
        if (data is null)
        {
            GD.PushWarning($"[feedback] no {DataPath}; using the default hit feedback numbers");
            data = new HitFeedbackData();
        }
        var tuning = data.ToShakeTuning().Sanitized(out var problems);
        foreach (var p in problems) GD.PushWarning($"[feedback] shake {p}");
        Shake = new ScreenShake(tuning);
        SparkSeconds = Seconds(data.SparkSeconds, 0.3f, nameof(data.SparkSeconds));
        NumberSeconds = Seconds(data.NumberSeconds, 0.8f, nameof(data.NumberSeconds));
        NumberRise = Metres(data.NumberRise, 0.7f, nameof(data.NumberRise));
        NumberHeight = Metres(data.NumberHeight, 0.65f, nameof(data.NumberHeight));
        NumberStep = Metres(data.NumberStep, 0.3f, nameof(data.NumberStep));
    }

    private static float Seconds(float value, float fallback, string name) =>
        float.IsFinite(value) && value is > 0f and <= 5f ? value : Warn(fallback, name, value);

    private static float Metres(float value, float fallback, string name) =>
        float.IsFinite(value) && value is >= 0f and <= 3f ? value : Warn(fallback, name, value);

    private static float Warn(float fallback, string name, float value)
    {
        GD.PushWarning($"[feedback] {name} {value} is out of range; using {fallback}");
        return fallback;
    }
}
