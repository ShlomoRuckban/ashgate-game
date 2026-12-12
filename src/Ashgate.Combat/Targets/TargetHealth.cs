namespace Ashgate.Combat.Targets;

/// <summary>What a <see cref="TargetHealth"/> does when its HP reaches 0.</summary>
public enum HealthAtZero
{
    /// <summary>Refills to full after <see cref="HealthTuning.RefillTicks"/> (the training dummy).</summary>
    Refill,

    /// <summary>Dies and stays dead (enemies).</summary>
    Die,
}

/// <summary>Tunable numbers for a <see cref="TargetHealth"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record HealthTuning
{
    public int MaxHp { get; init; } = 500;

    /// <summary>Ticks of the target's clock it stays at 0 HP before refilling to <see cref="MaxHp"/>. Unused when <see cref="AtZero"/> is <see cref="HealthAtZero.Die"/>.</summary>
    public int RefillTicks { get; init; } = 90;

    public HealthAtZero AtZero { get; init; } = HealthAtZero.Refill;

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
        if (!Enum.IsDefined(AtZero))
        {
            problems.Add($"{nameof(AtZero)} {(int)AtZero} is not a known mode; using {defaults.AtZero}");
            result = result with { AtZero = defaults.AtZero };
        }
        return result;
    }
}

/// <summary>
/// HP of a target: damage lowers it to no less than 0. What happens at 0 is
/// <see cref="HealthTuning.AtZero"/>. Refill (the training dummy): it refills
/// to full after <see cref="HealthTuning.RefillTicks"/> steps of the target's
/// own clock, and hits while at 0 don't restart the refill. Die (enemies): it
/// dies once, on the world tick of the damage that took it to 0, and stays dead.
/// </summary>
public sealed class TargetHealth
{
    /// <param name="tuning">Should be sanitized; a max HP below 1 is raised to 1 here, so a target that dies can always be killed.</param>
    public TargetHealth(HealthTuning tuning)
    {
        Tuning = tuning.MaxHp >= 1 ? tuning : tuning with { MaxHp = 1 };
        Hp = Tuning.MaxHp;
    }

    public HealthTuning Tuning { get; }

    public int Hp { get; private set; }

    public int MaxHp => Tuning.MaxHp;

    private int _minHp;

    /// <summary>
    /// The HP damage can't take it below (a boss's next phase threshold); 0 by default. Set to 0 to <see cref="MaxHp"/>;
    /// raising it doesn't heal: HP already below stays.
    /// </summary>
    public int MinHp
    {
        get => _minHp;
        set => _minHp = Math.Clamp(value, 0, MaxHp);
    }

    /// <summary>Steps left until a refill (0 unless <see cref="Hp"/> is 0 in the refill mode).</summary>
    public int RefillTicksLeft { get; private set; }

    /// <summary>Whether it died (only in the <see cref="HealthAtZero.Die"/> mode). Final.</summary>
    public bool IsDead => DiedAtTick is not null;

    /// <summary>The world tick it died on, or null while alive.</summary>
    public long? DiedAtTick { get; private set; }

    /// <summary>
    /// Lowers HP by <paramref name="damage"/> (never below <see cref="MinHp"/>); returns the HP actually lost.
    /// <paramref name="worldTick"/> is the hit's world tick, recorded as <see cref="DiedAtTick"/>
    /// when this damage kills it.
    /// </summary>
    public int TakeDamage(int damage, long worldTick)
    {
        if (damage <= 0 || Hp <= _minHp) return 0;
        var lost = Math.Min(damage, Hp - _minHp);
        Hp -= lost;
        if (Hp > 0) return lost;
        if (Tuning.AtZero == HealthAtZero.Die) DiedAtTick = worldTick;
        else RefillTicksLeft = Tuning.RefillTicks;
        return lost;
    }

    /// <summary>One tick of the target's clock. At 0 HP in the refill mode, the last refill step restores full HP.</summary>
    public void Step()
    {
        if (Hp > 0 || IsDead) return;
        if (--RefillTicksLeft > 0) return;
        Hp = Tuning.MaxHp;
        RefillTicksLeft = 0;
    }
}
