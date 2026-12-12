using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Feedback;

/// <summary>
/// Which hit events get presentation. Feedback only reads resolved
/// <see cref="HitEvent"/>s (ADR 0004) and decides no outcome.
/// </summary>
public static class HitFeedbackRules
{
    /// <summary>A landed hit gets a spark and a damage number; an avoided one gets neither.</summary>
    public static bool ShowsImpact(in HitEvent hit) => hit.Outcome == HitOutcome.Hit;

    /// <summary>
    /// The shake strength for a hit as seen by <paramref name="localPlayerId"/>:
    /// only landed hits the local player caused shake its camera.
    /// </summary>
    public static float ShakeStrength(in HitEvent hit, ulong? localPlayerId, ShakeTuning tuning) =>
        ShowsImpact(hit) && localPlayerId == hit.AttackerId ? tuning.StrengthFor(hit.AttackId) : 0f;
}
