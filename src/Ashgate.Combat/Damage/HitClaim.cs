namespace Ashgate.Combat.Damage;

/// <summary>
/// What an attack does when it lands. The resolver owns these; a claim only
/// names the attack. <see cref="GuardBreak"/> attacks go through a guard (orange warning).
/// <see cref="Kind"/> says how the target reacts (a launcher launches it).
/// </summary>
public sealed record AttackSpec(string Id, int Damage, bool GuardBreak = false, AttackKind Kind = AttackKind.Basic);

/// <summary>How a target reacts to an attack that lands.</summary>
public enum AttackKind
{
    /// <summary>Flinches a target on the ground; pops an airborne one a little higher (decaying per airtime).</summary>
    Basic,

    /// <summary>Launches the target to its full launch height.</summary>
    Launcher,
}

/// <summary>How a target lies, as far as hits care. Attacks pass over a target that is down or getting up.</summary>
public enum TargetPosture
{
    Upright,
    Downed,
    GettingUp,
}

/// <summary>Who fights whom. Attacks never hit their own team (no friendly fire).</summary>
public enum Team
{
    Players,
    Enemies,
}

/// <summary>The parts of a target's state that decide a hit's outcome.</summary>
public readonly record struct TargetSnapshot(bool Invulnerable, bool GodMode, Team Team, TargetPosture Posture = TargetPosture.Upright);

/// <summary>
/// A client's report that a hitbox touched a target: the attacker, the target,
/// the attack and its activation (one swing), the world tick of the overlap,
/// and the target's state as the client saw it. A claim decides nothing; the
/// <see cref="HitResolver"/> does.
/// </summary>
public readonly record struct HitClaim(
    ulong AttackerId,
    ulong TargetId,
    string AttackId,
    long ActivationId,
    long Tick,
    TargetSnapshot SeenState);

/// <summary>
/// A resolved hit. Presentation reacts only to these. <see cref="Damage"/> is the damage dealt (0 when avoided);
/// <see cref="Kind"/> is the attack's kind from its spec.
/// </summary>
public readonly record struct HitEvent(
    ulong AttackerId,
    ulong TargetId,
    string AttackId,
    int Damage,
    HitOutcome Outcome,
    long Tick,
    AttackKind Kind = AttackKind.Basic);

public enum ClaimProblemKind
{
    /// <summary>The claim names an activation the authority never opened, or one already ended. Dropped.</summary>
    UnknownActivation,

    /// <summary>The claim's attack id differs from the attack its activation was opened with. Dropped.</summary>
    AttackMismatch,

    /// <summary>The attacker claims to hit itself. Dropped.</summary>
    SelfHit,

    /// <summary>The target no longer exists in the resolver's simulation. Dropped.</summary>
    UnknownTarget,

    /// <summary>The claim's copy of the target's state differs from the resolver's. Resolved with the resolver's state.</summary>
    StateMismatch,

    /// <summary>The target is on the attacker's team. Dropped; expected (an enemy's swing over another enemy), not an error.</summary>
    SameTeam,

    /// <summary>The target is down or getting up, and the attack passes over it. Dropped without using the target up; expected, not an error.</summary>
    PassedOver,
}

/// <summary>Something wrong with a claim, reported so the caller can log it.</summary>
public readonly record struct ClaimProblem(HitClaim Claim, ClaimProblemKind Kind, TargetSnapshot? ActualState);
