using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Feedback;

public enum GuardFlash { None, Block, Perfect }

/// <summary>
/// Which hit events get presentation. Feedback only reads resolved
/// <see cref="HitEvent"/>s (ADR 0004) and decides no outcome.
/// </summary>
public static class HitFeedbackRules
{
    /// <summary>A landed hit (a guard break too) gets a spark; an avoided or guarded one gets nothing.</summary>
    public static bool ShowsImpact(in HitEvent hit) => hit.Outcome.Lands();

    /// <summary>A guarded hit gets a flash at the shield instead: brighter for a perfect guard, never a number or shake.</summary>
    public static GuardFlash GuardFlashFor(in HitEvent hit) => hit.Outcome switch
    {
        HitOutcome.Blocked => GuardFlash.Block,
        HitOutcome.PerfectGuard => GuardFlash.Perfect,
        _ => GuardFlash.None,
    };

    /// <summary>
    /// A landed hit gets a damage number, except on the local player (its numbers
    /// must not look like damage dealt) and on a target that had no HP to lose
    /// (<paramref name="targetWasEmpty"/>: the emptied, refilling dummy); its spark, shake and
    /// combo count stay. A 0 on a target that still has HP (a boss held at a phase floor) shows.
    /// </summary>
    public static bool ShowsNumber(in HitEvent hit, ulong? localPlayerId, bool targetWasEmpty = false) =>
        ShowsImpact(hit) && !targetWasEmpty && localPlayerId != hit.TargetId;

    /// <summary>
    /// The shake strength for a hit as seen by <paramref name="localPlayerId"/>:
    /// only landed hits the local player caused shake its camera.
    /// </summary>
    public static float ShakeStrength(in HitEvent hit, ulong? localPlayerId, ShakeTuning tuning) =>
        ShowsImpact(hit) && localPlayerId == hit.AttackerId ? tuning.StrengthFor(hit.AttackId) : 0f;
}
