namespace Ashgate.Combat.Damage;

/// <summary>
/// What an attack does when it lands. The resolver owns these; a claim only
/// names the attack. <see cref="GuardBreak"/> attacks go through a guard (orange warning).
/// </summary>
public sealed record AttackSpec(string Id, int Damage, bool GuardBreak = false);

/// <summary>Who fights whom. Attacks never hit their own team (no friendly fire).</summary>
public enum Team
{
    Players,
    Enemies,
}

/// <summary>
/// The parts of a target's state that decide a hit's outcome. <see cref="Guard"/>
/// is the raised guard, or null when the target isn't guarding.
/// </summary>
public readonly record struct TargetSnapshot(bool Invulnerable, bool GodMode, Team Team, GuardSnapshot? Guard = null);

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
/// A resolved hit. Presentation reacts only to these. <see cref="Damage"/> is the
/// damage dealt (0 when avoided or blocked). <see cref="Away"/> is the ground
/// direction (X, Z) from the attacker to the target, unit length, from the
/// resolver's own positions (zero when it has none); a block pushes the target along it.
/// </summary>
public readonly record struct HitEvent(
    ulong AttackerId,
    ulong TargetId,
    string AttackId,
    int Damage,
    HitOutcome Outcome,
    long Tick,
    System.Numerics.Vector2 Away = default);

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
}

/// <summary>Something wrong with a claim, reported so the caller can log it.</summary>
public readonly record struct ClaimProblem(HitClaim Claim, ClaimProblemKind Kind, TargetSnapshot? ActualState);
