using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Players;

/// <summary>
/// One player's Wrath gauge. Locked (hidden, never fills) until the advanced class <see cref="Unlock"/>s it. Fills from
/// the HP the player's hits remove, the HP the player loses and the HP a perfect guard stops, at <see cref="WrathTuning"/>'s
/// rates; stops at <see cref="Max"/>. A full gauge enables the branch's ultimate, which empties it (<see cref="TryUse"/>)
/// on its first active tick. Death and a run's start empty it (<see cref="Empty"/>).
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

    // The guard press that last paid a perfect guard, so several hits stopped by one press pay once.
    private long _paidGuardPressTick = -1;

    /// <summary>Unlocks the gauge (the advanced class), empty. Final for the character; a second call changes nothing.</summary>
    public void Unlock()
    {
        if (IsUnlocked) return;
        IsUnlocked = true;
        Current = 0;
    }

    /// <summary>
    /// A player's hit removed <paramref name="hpRemoved"/> HP from a target: pass the HP the target reports it lost
    /// (<c>EnemyHitResult.HpRemoved</c>, <c>TargetHealth.TakeDamage</c>), never the raw damage, so overkill and HP held at
    /// a boss's phase floor don't count. Hits of the ultimate fill nothing. Returns true when this hit made the gauge full.
    /// </summary>
    public bool OnHitDealt(int hpRemoved, bool byUltimate)
    {
        if (byUltimate) return false;
        return Fill((long)Math.Max(0, hpRemoved) * Tuning.DealtPerHp);
    }

    /// <summary>
    /// A hit on the player ended in <paramref name="outcome"/>. <paramref name="hp"/> is the HP the player lost for a landed
    /// hit (<c>PlayerLife.LastDamageTaken</c>), or the hit's damage for a perfect guard. A landed hit fills per HP lost. A
    /// perfect guard fills per HP stopped, once per fresh guard press (<paramref name="guardPressTick"/>, the press's world
    /// tick; below 0 pays nothing). A block, a dodge or god mode fills nothing. A hit that <paramref name="killed"/> the
    /// player fills nothing and empties the gauge (death). Hits taken while the player's own ultimate runs
    /// (<paramref name="duringOwnUltimate"/>) fill nothing. Returns true when this hit made the gauge full.
    /// </summary>
    public bool OnHitTaken(HitOutcome outcome, int hp, long guardPressTick, bool killed, bool duringOwnUltimate)
    {
        if (killed)
        {
            Empty();
            return false;
        }
        if (duringOwnUltimate) return false;
        if (outcome == HitOutcome.PerfectGuard)
        {
            if (guardPressTick < 0 || guardPressTick == _paidGuardPressTick || !IsUnlocked) return false;
            _paidGuardPressTick = guardPressTick;
            return Fill((long)Math.Max(0, hp) * Tuning.PerfectGuardPerHp);
        }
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

    /// <summary>Death or the start of a run: back to 0. It stays unlocked.</summary>
    public void Empty()
    {
        Current = 0;
        _paidGuardPressTick = -1;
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
        if (!IsUnlocked || points <= 0 || Current >= Max) return false;
        Current = (int)Math.Min(Max, Current + points);
        return Current >= Max;
    }
}
