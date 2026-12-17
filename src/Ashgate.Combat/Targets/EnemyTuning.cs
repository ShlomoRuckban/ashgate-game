namespace Ashgate.Combat.Targets;

/// <summary>
/// Tunable numbers for an enemy: its HP, how long it spawns in, how long its
/// body stays after death, how far the killing blow throws it, and the M3
/// target numbers (<see cref="Target"/>). Unlike the training dummy, an enemy
/// dies at 0 HP (<see cref="Health"/>). <see cref="Sanitized"/> replaces bad values;
/// the factories sanitize first, so an enemy built from them can always be killed.
/// </summary>
public sealed record EnemyTuning
{
    /// <summary>Most spawn-in or despawn ticks sanitizing allows (10 s at 60 ticks).</summary>
    public const int MaxTimerTicks = 600;

    /// <summary>Largest <see cref="DeathKnockbackMultiplier"/> sanitizing allows.</summary>
    public const float MaxDeathKnockbackMultiplier = 3f;

    public int MaxHp { get; init; } = 300;

    /// <summary>Ticks of the enemy's clock it spends spawning in (attacks pass over it), then it stands. 0 = no spawn-in.</summary>
    public int SpawnInTicks { get; init; } = 45;

    /// <summary>Ticks of the enemy's clock from its death until its body is removed.</summary>
    public int DespawnTicks { get; init; } = 120;

    /// <summary>Scales the killing blow's knockback distance and launch or pop rise (1 = as a normal hit, 0 = drops in place).</summary>
    public float DeathKnockbackMultiplier { get; init; } = 1f;

    public TargetTuning Target { get; init; } = new();

    /// <summary>EXP each player in the run gets when it dies during a run (design.md, Leveling). 0 = none.</summary>
    public int KillExp { get; init; }

    /// <summary>Most <see cref="KillExp"/> sanitizing allows.</summary>
    public const int MaxKillExp = 1_000_000;

    /// <summary>The enemy's health (sanitized): <see cref="MaxHp"/>, dying at 0. Sanitizes on every read: cache it.</summary>
    public HealthTuning Health => new() { MaxHp = Sanitized(out _).MaxHp, AtZero = HealthAtZero.Die };

    /// <summary>A state machine (sanitized tuning) that starts spawning in for <see cref="SpawnInTicks"/>.</summary>
    public TargetStateMachine CreateStateMachine()
    {
        var t = Sanitized(out _);
        return new TargetStateMachine(t.Target, t.SpawnInTicks);
    }

    public EnemyTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new EnemyTuning();
        var result = this;
        if (MaxHp < 1)
        {
            problems.Add($"{nameof(MaxHp)} {MaxHp} must be 1 or more; using {defaults.MaxHp}");
            result = result with { MaxHp = defaults.MaxHp };
        }
        if (SpawnInTicks < 0)
        {
            problems.Add($"{nameof(SpawnInTicks)} {SpawnInTicks} must be 0 or more; using {defaults.SpawnInTicks}");
            result = result with { SpawnInTicks = defaults.SpawnInTicks };
        }
        else if (SpawnInTicks > MaxTimerTicks)
        {
            problems.Add($"{nameof(SpawnInTicks)} {SpawnInTicks} is above {MaxTimerTicks}; using {MaxTimerTicks}");
            result = result with { SpawnInTicks = MaxTimerTicks };
        }
        if (DespawnTicks < 1)
        {
            problems.Add($"{nameof(DespawnTicks)} {DespawnTicks} must be 1 or more; using {defaults.DespawnTicks}");
            result = result with { DespawnTicks = defaults.DespawnTicks };
        }
        else if (DespawnTicks > MaxTimerTicks)
        {
            problems.Add($"{nameof(DespawnTicks)} {DespawnTicks} is above {MaxTimerTicks}; using {MaxTimerTicks}");
            result = result with { DespawnTicks = MaxTimerTicks };
        }
        if (!(DeathKnockbackMultiplier >= 0f) || DeathKnockbackMultiplier > MaxDeathKnockbackMultiplier)
        {
            problems.Add($"{nameof(DeathKnockbackMultiplier)} {DeathKnockbackMultiplier} must be 0 to {MaxDeathKnockbackMultiplier}; using {defaults.DeathKnockbackMultiplier}");
            result = result with { DeathKnockbackMultiplier = defaults.DeathKnockbackMultiplier };
        }
        if (KillExp < 0 || KillExp > MaxKillExp)
        {
            problems.Add($"{nameof(KillExp)} {KillExp} must be 0 to {MaxKillExp}; using {defaults.KillExp}");
            result = result with { KillExp = defaults.KillExp };
        }
        // Data loaders can leave a non-nullable record property null.
        if (Target is null)
        {
            problems.Add($"{nameof(Target)} is missing; using the defaults");
            return result with { Target = defaults.Target };
        }
        var target = Target.Sanitized(out var targetProblems);
        foreach (var p in targetProblems) problems.Add($"{nameof(Target)}.{p}");
        return result with { Target = target };
    }
}
