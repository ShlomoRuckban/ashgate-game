using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Players;

/// <summary>
/// One player's Wrath gauge. Locked (hidden, never fills) until the advanced class <see cref="Unlock"/>s it. Fills from
/// the HP the player's hits remove and the HP the player loses, at <see cref="WrathTuning"/>'s rates, and a flat amount
/// per perfect guard; stops at <see cref="Max"/>. A full gauge enables the branch's ultimate, which empties it
/// (<see cref="TryUse"/>) on its first active tick. Death and a run's start empty it (<see cref="Empty"/>).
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

    /// <summary>Unlocks the gauge (the advanced class). It starts empty. Final for the character.</summary>
    public void Unlock() => IsUnlocked = true;

    /// <summary>
    /// A player's hit removed <paramref name="hpRemoved"/> HP from a target: pass what the target's health reports it
    /// lost (<c>TargetHealth.TakeDamage</c>), never the raw damage, so overkill and HP held at a boss's phase floor
    /// don't count. Hits of the ultimate fill nothing. Returns true when this hit made the gauge full.
    /// </summary>
    public bool OnHitDealt(int hpRemoved, bool byUltimate)
    {
        if (byUltimate) return false;
        return Fill((long)Math.Max(0, hpRemoved) * Tuning.DealtPerHp);
    }

    /// <summary>
    /// A hit on the player ended in <paramref name="outcome"/> and took <paramref name="hpLost"/> HP (what the player's
    /// life reports it lost). A landed hit fills per HP lost, a perfect guard fills the flat amount, and anything else
    /// (a block, a dodge, god mode) fills nothing. Returns true when this hit made the gauge full.
    /// </summary>
    public bool OnHitTaken(HitOutcome outcome, int hpLost)
    {
        if (outcome == HitOutcome.PerfectGuard) return Fill(Tuning.PerfectGuardFill);
        if (!outcome.Lands()) return false;
        return Fill((long)Math.Max(0, hpLost) * Tuning.TakenPerHp);
    }

    /// <summary>The ultimate's first active tick: empties a full gauge and returns true; refused (false) when not full.</summary>
    public bool TryUse()
    {
        if (!IsFull) return false;
        Current = 0;
        return true;
    }

    /// <summary>Death or the start of a run: back to 0. It stays unlocked.</summary>
    public void Empty() => Current = 0;

    private bool Fill(long points)
    {
        if (!IsUnlocked || points <= 0 || Current >= Max) return false;
        Current = (int)Math.Min(Max, Current + points);
        return Current >= Max;
    }
}
