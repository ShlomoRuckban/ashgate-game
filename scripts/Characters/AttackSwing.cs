using Ashgate.Combat.Attacks;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Placeholder swing motion (no animation assets): moves the sword and shield
/// sockets through a pose per chain step. Startup eases into a wind-up pose,
/// the active ticks sweep to the strike pose, and recovery eases back to rest,
/// so each step, its startup and its recovery read on their own. Set on the
/// player's gameplay tick, so a paused clock (hit-stop) freezes the pose.
/// </summary>
public sealed class AttackSwing
{
    /// <summary>A socket's place and rotation (degrees, Godot's YXZ order) in the character's space.</summary>
    private readonly record struct Pose(Vector3 Position, Vector3 Degrees)
    {
        public Transform3D ToTransform() =>
            new(Basis.FromEuler(new Vector3(Mathf.DegToRad(Degrees.X), Mathf.DegToRad(Degrees.Y), Mathf.DegToRad(Degrees.Z))), Position);

        public static Pose Lerp(Pose a, Pose b, float t) => new(a.Position.Lerp(b.Position, t), a.Degrees.Lerp(b.Degrees, t));
    }

    /// <summary>Wind-up and strike poses of both sockets; null keeps a socket at rest.</summary>
    private sealed record Swing(Pose? SwordWindup, Pose? SwordStrike, Pose? ShieldWindup, Pose? ShieldStrike);

    // The blade lies along the sword's +Y. Pitch -90 points it forward; yaw then sweeps it sideways.
    private static readonly Swing SlashRightToLeft = new(
        new Pose(new Vector3(0.6f, 1.35f, 0.05f), new Vector3(-90, -75, 0)),
        new Pose(new Vector3(-0.35f, 1.25f, -0.45f), new Vector3(-95, 80, 0)),
        null, null);

    private static readonly Swing SlashLeftToRight = new(
        new Pose(new Vector3(-0.3f, 1.4f, -0.15f), new Vector3(-80, 85, 0)),
        new Pose(new Vector3(0.65f, 1.2f, -0.35f), new Vector3(-100, -75, 0)),
        null, null);

    private static readonly Swing Overhead = new(
        new Pose(new Vector3(0.25f, 1.55f, 0.1f), new Vector3(25, 0, 0)),
        new Pose(new Vector3(0.12f, 0.8f, -0.6f), new Vector3(-150, 0, 0)),
        null, null);

    private static readonly Swing ShieldBash = new(
        new Pose(new Vector3(0.5f, 1.0f, 0.1f), new Vector3(-10, 0, 0)),
        null,
        new Pose(new Vector3(-0.35f, 1.0f, 0.05f), new Vector3(0, 40, 0)),
        new Pose(new Vector3(-0.05f, 1.05f, -0.75f), new Vector3(0, 0, 0)));

    private static readonly Swing Thrust = new(
        new Pose(new Vector3(0.4f, 1.1f, 0.3f), new Vector3(-90, 0, 0)),
        new Pose(new Vector3(0.15f, 1.1f, -0.85f), new Vector3(-90, 0, 0)),
        new Pose(new Vector3(-0.45f, 1.0f, -0.05f), new Vector3(0, 35, 0)),
        null);

    private static readonly Swing[] LeftSwings = [SlashRightToLeft, SlashLeftToRight, Overhead];
    private static readonly Swing[] RightSwings = [ShieldBash, Thrust];

    private readonly Node3D? _sword;
    private readonly Node3D? _shield;
    private readonly Pose _swordRest;
    private readonly Pose _shieldRest;

    public AttackSwing(Node3D? sword, Node3D? shield)
    {
        _sword = sword;
        _shield = shield;
        _swordRest = RestOf(sword);
        _shieldRest = RestOf(shield);
    }

    /// <summary>Poses both sockets for <paramref name="chain"/>'s current attack and tick (rest when not attacking).</summary>
    public void Apply(AttackChain chain)
    {
        if (chain is not { Step: { } step, Attack: { } attack })
        {
            Set(_sword, _swordRest);
            Set(_shield, _shieldRest);
            return;
        }
        var swings = step.Button == AttackButton.Left ? LeftSwings : RightSwings;
        var swing = swings[(step.Step - 1) % swings.Length];
        Set(_sword, PoseAt(attack, chain.Tick, _swordRest, swing.SwordWindup, swing.SwordStrike));
        Set(_shield, PoseAt(attack, chain.Tick, _shieldRest, swing.ShieldWindup, swing.ShieldStrike));
    }

    private static Pose PoseAt(AttackData a, int tick, Pose rest, Pose? windupPose, Pose? strikePose)
    {
        var windup = windupPose ?? rest;
        var strike = strikePose ?? windup;
        var activeEnd = a.StartupTicks + a.ActiveTicks;
        // Each phase ends exactly on its pose: wind-up on the last startup tick, strike on the last active tick.
        if (tick < a.StartupTicks) return Pose.Lerp(rest, windup, EaseOut((tick + 1f) / a.StartupTicks));
        if (tick < activeEnd) return Pose.Lerp(windup, strike, (tick - a.StartupTicks + 1f) / a.ActiveTicks);
        var t = a.RecoveryTicks > 0 ? (tick - activeEnd + 1f) / a.RecoveryTicks : 1f;
        return Pose.Lerp(strike, rest, EaseInOut(t));
    }

    private static float EaseOut(float t) => 1f - (1f - t) * (1f - t);

    private static float EaseInOut(float t) => t * t * (3f - 2f * t);

    private static Pose RestOf(Node3D? node)
    {
        if (node is null) return default;
        var degrees = node.Basis.GetEuler();
        return new Pose(node.Position, new Vector3(Mathf.RadToDeg(degrees.X), Mathf.RadToDeg(degrees.Y), Mathf.RadToDeg(degrees.Z)));
    }

    private static void Set(Node3D? node, Pose pose)
    {
        if (node is not null) node.Transform = pose.ToTransform();
    }
}
