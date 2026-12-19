using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Input;
using Ashgate.Combat.Skills;
using Godot;

namespace Ashgate.Characters;

/// <summary>
/// Placeholder swing motion (no animation assets): moves the sword and shield
/// sockets through a pose per chain step (aerial steps included, an uppercut for the launcher, a ground stab for the down attack, a downward strike for the slam)
/// and per skill listed in <see cref="SkillSwings"/> (a skill not listed keeps the sockets at rest). The first part of startup eases into
/// a wind-up pose and the rest sweeps to the strike pose, which it reaches on
/// the first active tick (the tick a hit lands, and the one hit-stop freezes).
/// The active ticks follow through past it and recovery eases back to rest. A multi-hit skill whose swing has a return cut
/// swings once per hit, alternating strike and return cut, reaching each cut's pose on that hit's first live tick.
/// Set on the player's gameplay tick, so a paused clock freezes the pose.
/// It owns the sockets only during an attack: it puts them back to rest on the
/// tick the attack ends and doesn't write them otherwise, so another pose
/// (guard, stowed) can hold them while the player isn't attacking.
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

    /// <summary>
    /// Wind-up and strike poses of both sockets; null keeps a socket at rest. With <paramref name="SwordReturn"/> set, a multi-hit
    /// skill's sword cuts once per hit, alternating strike and return cut; without it the swing ignores the hits (one sweep).
    /// </summary>
    private sealed record Swing(Pose? SwordWindup, Pose? SwordStrike, Pose? ShieldWindup, Pose? ShieldStrike, Pose? SwordReturn = null);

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

    // The launcher: from low behind, the blade pointing down, up to high in front.
    private static readonly Swing Uppercut = new(
        new Pose(new Vector3(0.4f, 0.7f, 0.15f), new Vector3(160, 0, 0)),
        new Pose(new Vector3(0.2f, 1.6f, -0.4f), new Vector3(-30, 0, 0)),
        null, null);

    // The air slam: raised high behind, then driven straight down under the body.
    private static readonly Swing Slam = new(
        new Pose(new Vector3(0.2f, 1.7f, 0.2f), new Vector3(40, 0, 0)),
        new Pose(new Vector3(0.1f, 0.5f, -0.45f), new Vector3(-170, 0, 0)),
        null, null);

    // The down attack: raised at the shoulder, then stabbed down at the ground in front.
    private static readonly Swing GroundStab = new(
        new Pose(new Vector3(0.35f, 1.5f, 0.05f), new Vector3(-20, 0, 0)),
        new Pose(new Vector3(0.1f, 0.5f, -0.6f), new Vector3(-165, 0, 0)),
        null, null);

    // A wide shield sweep from the right to the left, the sword held back.
    private static readonly Swing ShieldSweep = new(
        new Pose(new Vector3(0.45f, 1.1f, 0.2f), new Vector3(-20, 0, 0)),
        null,
        new Pose(new Vector3(0.45f, 1.05f, -0.45f), new Vector3(0, -60, 0)),
        new Pose(new Vector3(-0.6f, 1.05f, -0.4f), new Vector3(0, 60, 0)));

    // The shield raised overhead, then driven edge first into the ground in front.
    private static readonly Swing ShieldDrive = new(
        new Pose(new Vector3(0.45f, 1.1f, 0.2f), new Vector3(-20, 0, 0)),
        null,
        new Pose(new Vector3(-0.05f, 1.75f, -0.2f), new Vector3(-60, 0, 0)),
        new Pose(new Vector3(-0.05f, 0.35f, -0.7f), new Vector3(20, 0, 0)));

    // Branch B's two-handed grip: the sword held in front of the chest's middle, the shield left at rest (on the back).
    // Their return cuts: a backhand sweep, the other diagonal, and a second thrust slightly off-line.
    private static readonly Swing TwoHandSlash = new(
        new Pose(new Vector3(0.35f, 1.35f, -0.1f), new Vector3(-90, -60, 0)),
        new Pose(new Vector3(-0.25f, 1.2f, -0.6f), new Vector3(-95, 70, 0)),
        null, null,
        new Pose(new Vector3(0.4f, 1.25f, -0.5f), new Vector3(-90, -65, 0)));

    private static readonly Swing TwoHandCross = new(
        new Pose(new Vector3(0.3f, 1.6f, 0f), new Vector3(-30, -40, 0)),
        new Pose(new Vector3(-0.2f, 0.9f, -0.6f), new Vector3(-140, 40, 0)),
        null, null,
        new Pose(new Vector3(0.3f, 0.9f, -0.6f), new Vector3(-140, -40, 0)));

    private static readonly Swing TwoHandThrust = new(
        new Pose(new Vector3(0.15f, 1.2f, 0.25f), new Vector3(-90, 0, 0)),
        new Pose(new Vector3(0f, 1.15f, -0.85f), new Vector3(-90, 0, 0)),
        null, null,
        new Pose(new Vector3(0.12f, 1.2f, -0.8f), new Vector3(-90, -10, 0)));

    // Skills by id; the side swing sweeps toward the held side (D mirrors A).
    private static readonly Dictionary<string, Func<Direction, Swing>> SkillSwings = new()
    {
        ["warrior.shield_blast"] = _ => ShieldBash,
        ["warrior.side_swing"] = side => side == Direction.Right ? SlashLeftToRight : SlashRightToLeft,
        ["warrior.lunge"] = _ => Thrust,
        ["warrior.whirl"] = _ => SlashRightToLeft,
        ["warrior.hook"] = _ => SlashLeftToRight,
        ["warrior.rising_slash"] = _ => Uppercut,
        ["warrior.shield_charge"] = _ => ShieldBash,
        ["warrior.bulwark_bash"] = _ => ShieldBash,
        ["warrior.shield_sweep"] = _ => ShieldSweep,
        ["warrior.heaving_stomp"] = _ => ShieldDrive,
        ["warrior.rapid_cuts"] = _ => TwoHandSlash,
        ["warrior.twin_cross"] = _ => TwoHandCross,
        ["warrior.dash_cut"] = _ => TwoHandThrust,
    };

    /// <summary>
    /// Skills whose swing cuts once per hit. The per-cut pose assumes the first hit starts on the first active tick, so each of
    /// their uses must start its earliest hit on <c>StartupTicks</c> (checked by a scenario).
    /// </summary>
    public static IEnumerable<string> PerCutSkillIds =>
        SkillSwings.Where(s => s.Value(Direction.Left).SwordReturn is not null || s.Value(Direction.Right).SwordReturn is not null).Select(s => s.Key);

    private static readonly Swing[] LeftSwings = [SlashRightToLeft, SlashLeftToRight, Overhead];
    private static readonly Swing[] AirSwings = [SlashRightToLeft, SlashLeftToRight];
    private static readonly Swing[] RightSwings = [ShieldBash, Thrust];

    private readonly Node3D? _sword;
    private readonly Node3D? _shield;
    private readonly Pose _swordRest;
    private Pose _shieldRest;
    private bool _attacking;

    /// <summary>Where the shield rests between swings (in hand, or on the back for a branch that carries it there).</summary>
    public void SetShieldRest(Transform3D rest)
    {
        var degrees = rest.Basis.GetEuler();
        _shieldRest = new Pose(rest.Origin, new Vector3(Mathf.RadToDeg(degrees.X), Mathf.RadToDeg(degrees.Y), Mathf.RadToDeg(degrees.Z)));
    }

    public AttackSwing(Node3D? sword, Node3D? shield)
    {
        _sword = sword;
        _shield = shield;
        _swordRest = RestOf(sword);
        _shieldRest = RestOf(shield);
    }

    /// <summary>True while a swing poses the sockets (set by <see cref="Apply"/>); otherwise another pose may hold them.</summary>
    public bool Posing => _attacking;

    /// <summary>True on the active ticks of a swing that strikes with the shield, so a raised guard shouldn't hide the strike.</summary>
    public bool ShieldStriking { get; private set; }

    /// <summary>
    /// Poses both sockets for <paramref name="chain"/>'s current attack and tick (rest when not attacking); <paramref name="skillSide"/>
    /// is the side a sided skill was fired toward. True on the tick the attack ended and the sockets went back to rest, so another
    /// pose can take them again.
    /// </summary>
    public bool Apply(AttackChain chain, Direction skillSide = Direction.None)
    {
        var swing = SwingOf(chain, skillSide);
        if (swing is null || chain.Attack is not { } attack)
        {
            ShieldStriking = false;
            if (!_attacking) return false;
            _attacking = false;
            Set(_sword, _swordRest);
            Set(_shield, _shieldRest);
            return true;
        }
        _attacking = true;
        ShieldStriking = swing.ShieldStrike is not null && chain.Phase == AttackPhase.Active;
        var cuts = swing.SwordReturn is null ? null : chain.Skill?.Hits;
        Set(_sword, PoseAt(attack, chain.Tick, _swordRest, swing.SwordWindup, swing.SwordStrike, cuts, swing.SwordReturn));
        Set(_shield, PoseAt(attack, chain.Tick, _shieldRest, swing.ShieldWindup, swing.ShieldStrike, null, null));
        return false;
    }

    private static Swing? SwingOf(AttackChain chain, Direction skillSide)
    {
        if (chain.IsLauncher) return Uppercut;
        if (chain.Skill is { } skill) return SkillSwings.TryGetValue(skill.Id, out var swingFor) ? swingFor(skillSide) : null;
        if (chain.IsDownAttack) return GroundStab;
        if (chain.IsSlam) return Slam;
        if (chain.AirStep is { } air) return AirSwings[(air - 1) % AirSwings.Length];
        if (chain.Step is not { } step) return null;
        var swings = step.Button == AttackButton.Left ? LeftSwings : RightSwings;
        return swings[(step.Step - 1) % swings.Length];
    }

    /// <summary>
    /// The socket's pose on <paramref name="tick"/>. A skill whose <paramref name="hits"/> start on more than one active tick swings
    /// once per cut: from each later hit's start on, it sweeps back the other way and reaches that cut's pose (strike, return cut,
    /// strike, ...) on the hit's first live tick, then the last cut follows through.
    /// </summary>
    private static Pose PoseAt(AttackData a, int tick, Pose rest, Pose? windupPose, Pose? strikePose, IReadOnlyList<ResolvedSkillHit>? hits,
        Pose? returnPose)
    {
        var windup = windupPose ?? rest;
        var strike = strikePose ?? windup;
        var activeEnd = a.StartupTicks + a.ActiveTicks;
        // Wind-up over the first part of startup, then the sweep, landing on the strike pose on the first active tick.
        var windupTicks = (int)(a.StartupTicks * WindupShare);
        if (tick < windupTicks) return Pose.Lerp(rest, windup, EaseOut((tick + 1f) / windupTicks));
        if (tick <= a.StartupTicks) return Pose.Lerp(windup, strike, (tick - windupTicks + 1f) / (a.StartupTicks - windupTicks + 1f));

        // Cuts after the first: hit starts inside the active ticks after the first active tick, in order (no allocation).
        var cuts = 0;
        int lastStart = a.StartupTicks, nextStart = -1;
        for (var s = NextStart(hits, a.StartupTicks, activeEnd); s >= 0; s = NextStart(hits, s, activeEnd))
        {
            if (s > tick)
            {
                nextStart = s;
                break;
            }
            cuts++;
            lastStart = s;
        }
        var returnCut = returnPose ?? windup;
        Pose CutPose(int cut) => cut % 2 == 0 ? strike : returnCut;
        var reached = CutPose(cuts);
        var from = cuts == 0 ? windup : CutPose(cuts - 1);
        if (tick < activeEnd && nextStart >= 0)
            return Pose.Lerp(reached, CutPose(cuts + 1), (tick - lastStart) / (float)(nextStart - lastStart));
        var follow = Pose.Lerp(from, reached, 1f + FollowThrough);
        if (tick < activeEnd) return Pose.Lerp(reached, follow, (tick - lastStart) / (float)(activeEnd - lastStart));
        var t = a.RecoveryTicks > 0 ? (tick - activeEnd + 1f) / a.RecoveryTicks : 1f;
        return Pose.Lerp(follow, rest, EaseInOut(t));
    }

    /// <summary>The earliest hit start after <paramref name="after"/> and before <paramref name="end"/>, or -1.</summary>
    private static int NextStart(IReadOnlyList<ResolvedSkillHit>? hits, int after, int end)
    {
        var next = -1;
        if (hits is null) return next;
        for (var i = 0; i < hits.Count; i++)
        {
            var s = hits[i].Hit.Window.Start;
            if (s > after && s < end && (next < 0 || s < next)) next = s;
        }
        return next;
    }

    /// <summary>Share of startup spent winding up; the rest is the sweep into the strike.</summary>
    private const float WindupShare = 0.5f;

    /// <summary>How far past the strike pose the active ticks carry the swing, as a share of the sweep.</summary>
    private const float FollowThrough = 0.2f;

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
