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

    /// <summary>
    /// The tuning's max MP plus <see cref="MaxBonus"/> (level), <see cref="PassiveMax"/> (passives) and <see cref="ItemMax"/>
    /// (equipped items), the bonuses together at most <see cref="MaxMaxBonus"/>.
    /// </summary>
    public int Max => Tuning.MaxMp + (int)Math.Min((long)MaxBonus + PassiveMax + ItemMax, MaxMaxBonus);

    /// <summary>Max MP added on top of the tuning's (the player's level).</summary>
    public int MaxBonus { get; private set; }

    /// <summary>
    /// Sets the max MP added to the tuning's (negative counts as 0). MP moves by the same amount as the max, kept to 0 to the
    /// new max; at the new max the partial point is dropped.
    /// </summary>
    public void SetMaxBonus(int bonus)
    {
        bonus = Math.Clamp(bonus, 0, MaxMaxBonus);
        if (bonus == MaxBonus) return;
        var before = Max;
        MaxBonus = bonus;
        Current = Math.Clamp(Current + Max - before, 0, Max);
        if (Current >= Max) _units = 0;
    }

    /// <summary>Max MP added on top of the tuning's by learned passive skills, beside the level's <see cref="MaxBonus"/>.</summary>
    public int PassiveMax { get; private set; }

    /// <summary>
    /// Sets <see cref="PassiveMax"/> (0 to <see cref="MaxMaxBonus"/>). MP rises by what the max rises and stays within the new
    /// max when it falls (a skill reset).
    /// </summary>
    public void SetPassiveMax(int bonus)
    {
        bonus = Math.Clamp(bonus, 0, MaxMaxBonus);
        if (bonus == PassiveMax) return;
        var before = Max;
        PassiveMax = bonus;
        Current = Math.Clamp(Current + Math.Max(0, Max - before), 0, Max);
        if (Current >= Max) _units = 0;
    }

    /// <summary>Max MP added on top of the tuning's by equipped items, beside <see cref="MaxBonus"/> and <see cref="PassiveMax"/>.</summary>
    public int ItemMax { get; private set; }

    /// <summary>
    /// Sets <see cref="ItemMax"/> (0 to <see cref="MaxMaxBonus"/>) from the equipped items' total, once per equipment change.
    /// MP never rises with it and only stays within the new max when it falls, so equipping and unequipping never create MP.
    /// </summary>
    public void SetItemMax(int bonus)
    {
        bonus = Math.Clamp(bonus, 0, MaxMaxBonus);
        if (bonus == ItemMax) return;
        ItemMax = bonus;
        Current = Math.Min(Current, Max);
        if (Current >= Max) _units = 0;
    }

    /// <summary>Largest <see cref="MaxBonus"/>, <see cref="PassiveMax"/>, <see cref="ItemMax"/> and their sum; keeps the sums far from overflow.</summary>
    public const int MaxMaxBonus = 1_000_000;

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

    /// <summary>
    /// Gives back <paramref name="points"/> MP (the authority undid a paid use), up to <see cref="Max"/>, keeping the partial point
    /// toward the next unless it reaches max. Zero or less gives nothing.
    /// </summary>
    public void GiveBack(int points)
    {
        if (points <= 0) return;
        Current = (int)Math.Min((long)Current + points, Max);
        if (Current >= Max) _units = 0;
    }

    /// <summary>Back to <see cref="Max"/> (a revive, a boss room).</summary>
    public void Refill()
    {
        Current = Max;
        _units = 0;
    }
}
