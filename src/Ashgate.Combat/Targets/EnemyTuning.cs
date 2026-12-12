namespace Ashgate.Combat.Targets;

/// <summary>
/// Tunable numbers for an enemy: its HP, how long it spawns in, how long its
/// body stays after death, and the M3 target numbers (<see cref="Target"/>).
/// Unlike the training dummy, an enemy dies at 0 HP (<see cref="Health"/>).
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record EnemyTuning
{
    public int MaxHp { get; init; } = 300;

    /// <summary>Ticks of the enemy's clock it spends spawning in (attacks pass over it), then it stands. 0 = no spawn-in.</summary>
    public int SpawnInTicks { get; init; } = 45;

    /// <summary>Ticks of the enemy's clock from its death until its body is removed.</summary>
    public int DespawnTicks { get; init; } = 120;

    public TargetTuning Target { get; init; } = new();

    /// <summary>The enemy's health: <see cref="MaxHp"/>, dying at 0.</summary>
    public HealthTuning Health => new() { MaxHp = MaxHp, AtZero = HealthAtZero.Die };

    /// <summary>A state machine that starts spawning in for <see cref="SpawnInTicks"/>.</summary>
    public TargetStateMachine CreateStateMachine() => new(Target, SpawnInTicks);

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
        if (DespawnTicks < 1)
        {
            problems.Add($"{nameof(DespawnTicks)} {DespawnTicks} must be 1 or more; using {defaults.DespawnTicks}");
            result = result with { DespawnTicks = defaults.DespawnTicks };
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
