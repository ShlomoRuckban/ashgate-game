namespace Ashgate.Combat.Players;

/// <summary>
/// One player's MP. Starts full. <see cref="Tick"/> regenerates on the owner's gameplay tick at
/// <see cref="MpTuning.RegenPerSecond"/>, in whole integer steps so client and server count the same, and stops at
/// <see cref="Max"/>. A skill pays its whole cost when it starts or nothing (<see cref="TrySpend"/>).
/// </summary>
public sealed class MpPool
{
    // Regen accumulates in hundredths of a point per second: one point is this many units.
    private const int UnitsPerPoint = 100 * MpTuning.TicksPerSecond;

    private int _units;

    /// <param name="tuning">Sanitized here; the fixes are in <see cref="Problems"/>.</param>
    public MpPool(MpTuning tuning)
    {
        Tuning = tuning.Sanitized(out var problems);
        Problems = problems;
        Current = Max;
    }

    public MpTuning Tuning { get; }

    /// <summary>What sanitizing fixed in the tuning it was given.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The data's max MP plus <see cref="BonusMax"/>.</summary>
    public int Max => Tuning.MaxMp + BonusMax;

    /// <summary>Max MP added on top of the data's (learned passive skills).</summary>
    public int BonusMax { get; private set; }

    /// <summary>
    /// Sets <see cref="BonusMax"/> (0 to <see cref="MpTuning.MaxMaxMp"/>). MP rises by what the max rises and stays within the
    /// new max when it falls.
    /// </summary>
    public void SetBonusMax(int bonus)
    {
        bonus = Math.Clamp(bonus, 0, MpTuning.MaxMaxMp);
        var change = bonus - BonusMax;
        if (change == 0) return;
        BonusMax = bonus;
        Current = Math.Clamp(Current + Math.Max(0, change), 0, Max);
        if (Current >= Max) _units = 0;
    }

    public int Current { get; private set; }

    /// <summary>True when <paramref name="cost"/> can be paid now. A negative cost can't.</summary>
    public bool CanPay(int cost) => cost >= 0 && cost <= Current;

    /// <summary>Pays <paramref name="cost"/> and returns true, or pays nothing and returns false when MP is short.</summary>
    public bool TrySpend(int cost)
    {
        if (!CanPay(cost)) return false;
        Current -= cost;
        return true;
    }

    /// <summary>One gameplay tick of regen. At <see cref="Max"/> nothing is stored toward the next point.</summary>
    public void Tick()
    {
        if (Current >= Max)
        {
            _units = 0;
            return;
        }
        _units += Tuning.RegenHundredthsPerSecond;
        if (_units < UnitsPerPoint) return;
        Current = Math.Min(Max, Current + _units / UnitsPerPoint);
        _units = Current >= Max ? 0 : _units % UnitsPerPoint;
    }

    /// <summary>Sets MP to <paramref name="value"/>, clamped to 0 to <see cref="Max"/>, and drops the partial point (the dev console).</summary>
    public void Set(int value)
    {
        Current = Math.Clamp(value, 0, Max);
        _units = 0;
    }

    /// <summary>Back to <see cref="Max"/> (a revive, a boss room).</summary>
    public void Refill()
    {
        Current = Max;
        _units = 0;
    }
}
