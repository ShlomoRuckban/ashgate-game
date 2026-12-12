namespace Ashgate.Combat.Enemies;

/// <summary>
/// Tunable numbers for an <see cref="EnemyBrain"/>: how often it re-picks its target, the windup tail that can't be
/// interrupted, how far it waits from its target without an attack slot, how long it may hold a slot without
/// starting an attack, and its attacks (tried in order). <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record EnemyBrainTuning
{
    /// <summary>The longest timer data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    /// <summary>The farthest waiting distance data may set, in metres.</summary>
    public const float MaxHoldDistance = 30f;

    /// <summary>Ticks of the enemy's clock between checks for the nearest living player.</summary>
    public int RetargetTicks { get; init; } = 30;

    /// <summary>The last this many ticks of every windup don't flinch (all of it when the windup is shorter).</summary>
    public int UninterruptibleTailTicks { get; init; } = 8;

    /// <summary>Metres from its target an enemy without an attack slot keeps.</summary>
    public float HoldDistance { get; init; } = 4f;

    /// <summary>Ticks of the enemy's clock it may hold a slot without starting a windup before it gives the slot back.</summary>
    public int SlotTimeoutTicks { get; init; } = 180;

    public IReadOnlyList<EnemyAttack> Attacks { get; init; } = [];

    /// <summary>
    /// A copy with bad values fixed, one problem line each: timers outside their range fall back to the default,
    /// a bad hold distance too, and every attack is sanitized (<see cref="EnemyAttack.Sanitized"/>); an unusable
    /// attack, or one whose id an earlier attack already has, is dropped. A windup the tail covers whole is reported.
    /// </summary>
    public EnemyBrainTuning Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var defaults = new EnemyBrainTuning();
        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }
        var retarget = Range(RetargetTicks, 1, MaxTicks, defaults.RetargetTicks, nameof(RetargetTicks));
        var tail = Range(UninterruptibleTailTicks, 0, MaxTicks, defaults.UninterruptibleTailTicks, nameof(UninterruptibleTailTicks));
        var timeout = Range(SlotTimeoutTicks, 1, MaxTicks, defaults.SlotTimeoutTicks, nameof(SlotTimeoutTicks));
        var hold = HoldDistance;
        if (!(hold >= 0f && hold <= MaxHoldDistance))
        {
            found.Add($"{nameof(HoldDistance)} {hold} must be 0 to {MaxHoldDistance}; using {defaults.HoldDistance}");
            hold = defaults.HoldDistance;
        }

        var attacks = new List<EnemyAttack>();
        var ids = new HashSet<string>();
        var source = Attacks ?? [];
        if (Attacks is null) found.Add($"{nameof(Attacks)} is missing; the enemy never attacks");
        foreach (var attack in source)
        {
            if (attack is null)
            {
                found.Add("an attack is missing; dropped");
                continue;
            }
            var clean = attack.Sanitized(out var attackProblems);
            found.AddRange(attackProblems);
            if (clean is null) continue;
            if (!ids.Add(clean.Id))
            {
                found.Add($"attack {clean.Id} appears twice; the later one is dropped");
                continue;
            }
            if (tail >= clean.WindupTicks)
                found.Add($"attack {clean.Id}: {nameof(UninterruptibleTailTicks)} {tail} covers its whole {clean.WindupTicks}-tick windup, so it can't be interrupted");
            attacks.Add(clean);
        }
        if (source.Count > 0 && attacks.Count == 0) found.Add("no attack is left; the enemy never attacks");

        problems = found;
        return this with
        {
            RetargetTicks = retarget,
            UninterruptibleTailTicks = tail,
            HoldDistance = hold,
            SlotTimeoutTicks = timeout,
            Attacks = attacks,
        };
    }
}
