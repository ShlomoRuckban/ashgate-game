using Ashgate.Combat.Damage;

namespace Ashgate.Hits;

/// <summary>
/// Something hitboxes can hit, through a <see cref="Hurtbox"/>. Its state feeds
/// the <see cref="HitResolver"/>; it only changes through resolved hits (<see cref="ApplyHit"/>).
/// </summary>
public interface IHittable
{
    /// <summary>In a dodge's invulnerable window right now.</summary>
    bool IsInvulnerable { get; }

    /// <summary>The dev console's god mode.</summary>
    bool GodMode { get; }

    /// <summary>Attacks of the same team never hit it.</summary>
    Team Team { get; }

    /// <summary>The state the resolver decides hits by.</summary>
    TargetSnapshot HitState => new(IsInvulnerable, GodMode, Team);

    /// <summary>Applies a resolved hit (taken or avoided).</summary>
    void ApplyHit(HitEvent hit);

    /// <summary>
    /// The HP the latest <see cref="ApplyHit"/> took off, when that can be less than the event's damage (a boss's phase
    /// floor, the training dummy's HP left); null: the event's damage is what it lost.
    /// </summary>
    int? LastHitHpLost => null;

    /// <summary>
    /// The latest <see cref="ApplyHit"/> landed while the target had no HP to lose (the emptied, refilling dummy). Valid
    /// only right after that <see cref="ApplyHit"/>: the pipeline stamps it on the event (<c>HitEvent.TargetHadNoHp</c>)
    /// before <c>HitResolved</c>, and feedback reads the event. A boss held at a phase floor still has HP: false.
    /// </summary>
    bool LastHitFoundNoHp => false;
}
