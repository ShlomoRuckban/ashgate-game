namespace Ashgate.Combat.Targets;

/// <summary>Tunable numbers for a <see cref="TargetHealth"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record HealthTuning
{
    public int MaxHp { get; init; } = 500;

    /// <summary>Ticks of the target's clock it stays at 0 HP before refilling to <see cref="MaxHp"/>.</summary>
    public int RefillTicks { get; init; } = 90;

    public HealthTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new HealthTuning();
        var result = this;
        if (MaxHp < 1)
        {
            problems.Add($"{nameof(MaxHp)} {MaxHp} must be 1 or more; using {defaults.MaxHp}");
            result = result with { MaxHp = defaults.MaxHp };
        }
        if (RefillTicks < 1)
        {
            problems.Add($"{nameof(RefillTicks)} {RefillTicks} must be 1 or more; using {defaults.RefillTicks}");
            result = result with { RefillTicks = defaults.RefillTicks };
        }
        return result;
    }
}

/// <summary>
/// HP of a target that never dies (the training dummy): damage lowers it to
/// no less than 0, and at 0 it refills to full after
/// <see cref="HealthTuning.RefillTicks"/> steps of the target's own clock.
/// Hits while at 0 don't restart the refill.
/// </summary>
public sealed class TargetHealth
{
    public TargetHealth(HealthTuning tuning)
    {
        Tuning = tuning;
        Hp = tuning.MaxHp;
    }

    public HealthTuning Tuning { get; }

    public int Hp { get; private set; }

    public int MaxHp => Tuning.MaxHp;

    /// <summary>Steps left until a refill (0 unless <see cref="Hp"/> is 0).</summary>
    public int RefillTicksLeft { get; private set; }

    /// <summary>Lowers HP by <paramref name="damage"/> (never below 0); returns the HP actually lost.</summary>
    public int TakeDamage(int damage)
    {
        if (damage <= 0 || Hp == 0) return 0;
        var lost = Math.Min(damage, Hp);
        Hp -= lost;
        if (Hp == 0) RefillTicksLeft = Tuning.RefillTicks;
        return lost;
    }

    /// <summary>One tick of the target's clock. At 0 HP, the last refill step restores full HP.</summary>
    public void Step()
    {
        if (Hp > 0) return;
        if (--RefillTicksLeft > 0) return;
        Hp = Tuning.MaxHp;
        RefillTicksLeft = 0;
    }
}
