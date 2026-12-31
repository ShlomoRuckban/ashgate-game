using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Players;

/// <summary>
/// One player's Wrath gauge. Locked (hidden, never fills) until the advanced class <see cref="Unlock"/>s it. Fills from
/// the HP the player's hits remove and the HP the player loses, at <see cref="WrathTuning"/>'s rates, and by one random roll
/// per enemy hit a perfect guard catches; stops at <see cref="Max"/>. A full gauge enables the branch's ultimate, which
/// empties it (<see cref="TryUse"/>) on its first active tick. Death and a run's start empty it (<see cref="Empty"/>).
/// </summary>
public sealed class WrathGauge
{
    /// <param name="tuning">Sanitized here; the fixes are in <see cref="Problems"/>.</param>
    public WrathGauge(WrathTuning tuning)
    {
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
    }

    public WrathTuning Tuning { get; }

    /// <summary>What sanitizing fixed in the tuning it was given.</summary>
    public IReadOnlyList<string> Problems { get; }

    public int Max => Tuning.Max;

    public int Current { get; private set; }

    public bool IsUnlocked { get; private set; }

    /// <summary>Unlocked and at <see cref="Max"/>: the ultimate can fire.</summary>
    public bool IsFull => IsUnlocked && Current >= Max;

    /// <summary>How full it is, 0 to 1.</summary>
    public float Fraction => Max > 0 ? (float)Current / Max : 0f;

    /// <summary>The most <see cref="FillScale"/> may be.</summary>
    public const double MaxFillScale = 10.0;

    /// <summary>
    /// What every fill is multiplied by (rounded to whole points): 1 in solo; online, the party-size multiplier. Set through <see cref="SetFillScale"/>.
    /// </summary>
    public double FillScale { get; private set; } = 1.0;

    /// <summary>Sets <see cref="FillScale"/>, kept to 0 to <see cref="MaxFillScale"/>; a value that isn't finite is 1.</summary>
    public void SetFillScale(double scale) => FillScale = double.IsFinite(scale) ? Math.Clamp(scale, 0.0, MaxFillScale) : 1.0;

    /// <summary>Unlocks the gauge (the advanced class), empty. A second call changes nothing.</summary>
    public void Unlock()
    {
        if (IsUnlocked) return;
        IsUnlocked = true;
        Current = 0;
    }

    /// <summary>
    /// Locks it again, empty. Only for the dev console's branch change and a level set below the advanced level; in the
    /// game the branch is final.
    /// </summary>
    public void Lock()
    {
        IsUnlocked = false;
        Current = 0;
    }

    /// <summary>
    /// A player's hit removed <paramref name="hpRemoved"/> HP from a target: pass the HP the target reports it lost, never the
    /// raw damage, so overkill and HP held at a boss's phase floor don't count. Hits that don't fill (the ultimate's, the free
    /// run's blasts) pass <paramref name="fills"/> false. Returns true when this hit made the gauge full.
    /// </summary>
    public bool OnHitDealt(int hpRemoved, bool fills = true)
    {
        if (!fills) return false;
        return Fill((long)Math.Max(0, hpRemoved) * Tuning.DealtPerHp);
    }

    /// <summary>
    /// A hit on the player ended in <paramref name="outcome"/>. A landed hit fills per HP lost (<paramref name="hp"/>,
    /// <c>PlayerLife.LastDamageTaken</c>). A perfect guard fills <paramref name="perfectGuardRoll"/> points (one roll per
    /// caught hit, made by the caller from <see cref="WrathTuning.PerfectGuardRoll(int, int)"/>). A block, a dodge or god mode
    /// fills nothing. A hit that <paramref name="killed"/> the player fills nothing and empties the gauge (death). Hits taken
    /// while the player's own ultimate runs (<paramref name="duringOwnUltimate"/>) fill nothing. Returns true when this hit
    /// made the gauge full.
    /// </summary>
    public bool OnHitTaken(HitOutcome outcome, int hp, bool killed, bool duringOwnUltimate, int perfectGuardRoll = 0)
    {
        if (killed)
        {
            Empty();
            return false;
        }
        if (duringOwnUltimate) return false;
        if (outcome == HitOutcome.PerfectGuard) return Fill(Math.Max(0, perfectGuardRoll));
        if (!outcome.Lands()) return false;
        return Fill((long)Math.Max(0, hp) * Tuning.TakenPerHp);
    }

    /// <summary>The ultimate's first active tick: empties a full gauge and returns true; refused (false) when not full.</summary>
    public bool TryUse()
    {
        if (!IsFull) return false;
        Current = 0;
        return true;
    }

    /// <summary>Death, the start of a run, or an ultimate the player cancelled in its startup: back to 0. It stays unlocked.</summary>
    public void Empty() => Current = 0;

    /// <summary>
    /// Back to <see cref="Max"/>: the authority undid the ultimate use that emptied it (a hit held for the player's lag landed
    /// before the use could have fired). Refused (false) while locked.
    /// </summary>
    public bool Refill()
    {
        if (!IsUnlocked) return false;
        Current = Max;
        return true;
    }

    /// <summary>
    /// Dev console only (<c>wrath full|empty</c>): sets the gauge to <paramref name="points"/>, clamped to 0 to
    /// <see cref="Max"/>. Refused (false) while locked.
    /// </summary>
    public bool DevSet(int points)
    {
        if (!IsUnlocked) return false;
        Current = Math.Clamp(points, 0, Max);
        return true;
    }

    private bool Fill(long points)
    {
        if (FillScale != 1.0) points = (long)Math.Round(points * FillScale, MidpointRounding.AwayFromZero);
        if (!IsUnlocked || points <= 0 || Current >= Max) return false;
        Current = (int)Math.Min(Max, Current + points);
        return Current >= Max;
    }
}
