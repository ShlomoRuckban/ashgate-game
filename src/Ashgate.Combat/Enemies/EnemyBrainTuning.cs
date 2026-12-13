namespace Ashgate.Combat.Enemies;

/// <summary>
/// Tunable numbers for an <see cref="EnemyBrain"/>: how often and how readily it re-picks its target, the windup tail
/// that can't be interrupted, its slot class, how far it waits from its target without an attack slot, how far it
/// looks for a free slot on another player, how long it may hold a slot without starting an attack, the shortest
/// attack cycle, and its attacks (tried in order by the default tactics). <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record EnemyBrainTuning
{
    /// <summary>The longest timer data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    /// <summary>The farthest distance (waiting, retarget margin, slot switch) data may set, in metres.</summary>
    public const float MaxDistance = 30f;

    /// <summary>Ticks of the enemy's clock between checks for the nearest living player.</summary>
    public int RetargetTicks { get; init; } = 30;

    /// <summary>Metres closer another living player must be before it switches to them (never while holding a slot).</summary>
    public float RetargetMargin { get; init; } = 1f;

    /// <summary>The last this many ticks of every windup don't flinch (all of it when the windup is shorter).</summary>
    public int UninterruptibleTailTicks { get; init; } = 8;

    /// <summary>Which slots it attacks with (bosses: none).</summary>
    public SlotClass SlotClass { get; init; } = SlotClass.Melee;

    /// <summary>Metres from its target an enemy without an attack slot keeps.</summary>
    public float HoldDistance { get; init; } = 4f;

    /// <summary>While waiting for a slot, it switches to another living player within this many metres who has a free slot.</summary>
    public float SlotSwitchDistance { get; init; } = 6f;

    /// <summary>Ticks of the enemy's clock it may hold a slot without starting a windup before it gives the slot back.</summary>
    public int SlotTimeoutTicks { get; init; } = 180;

    /// <summary>
    /// The fewest ticks from one start of an attack to its next: windup plus the longer of the active span plus recovery and the
    /// cooldown (which runs from the first active tick). A shorter attack gets a longer cooldown, so two slot holders
    /// can't come close to flinch-locking a player.
    /// </summary>
    public int MinAttackCycleTicks { get; init; } = 45;

    public IReadOnlyList<EnemyAttack> Attacks { get; init; } = [];

    /// <summary>
    /// A copy with bad values fixed, one problem line each: timers outside their range fall back to the default, bad
    /// distances and an unknown slot class too, and every attack is sanitized (<see cref="EnemyAttack.Sanitized"/>); an
    /// unusable attack, or one whose id an earlier attack already has, is dropped. A windup the tail covers whole is
    /// reported, and an attack whose cycle is below <see cref="MinAttackCycleTicks"/> has its cooldown raised to reach it.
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
        float Metres(float value, float fallback, string name)
        {
            if (value >= 0f && value <= MaxDistance) return value;
            found.Add($"{name} {value} must be 0 to {MaxDistance}; using {fallback}");
            return fallback;
        }
        var retarget = Range(RetargetTicks, 1, MaxTicks, defaults.RetargetTicks, nameof(RetargetTicks));
        var tail = Range(UninterruptibleTailTicks, 0, MaxTicks, defaults.UninterruptibleTailTicks, nameof(UninterruptibleTailTicks));
        var timeout = Range(SlotTimeoutTicks, 1, MaxTicks, defaults.SlotTimeoutTicks, nameof(SlotTimeoutTicks));
        var minCycle = Range(MinAttackCycleTicks, 0, MaxTicks, defaults.MinAttackCycleTicks, nameof(MinAttackCycleTicks));
        var hold = Metres(HoldDistance, defaults.HoldDistance, nameof(HoldDistance));
        var margin = Metres(RetargetMargin, defaults.RetargetMargin, nameof(RetargetMargin));
        var switchDistance = Metres(SlotSwitchDistance, defaults.SlotSwitchDistance, nameof(SlotSwitchDistance));
        var slotClass = SlotClass;
        if (!Enum.IsDefined(slotClass))
        {
            found.Add($"{nameof(SlotClass)} {(int)slotClass} is unknown; using {defaults.SlotClass}");
            slotClass = defaults.SlotClass;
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
            var cycle = clean.WindupTicks + Math.Max(clean.ActiveSpanTicks + clean.RecoveryTicks, clean.CooldownTicks);
            if (cycle < minCycle)
            {
                var cooldown = minCycle - clean.WindupTicks;
                found.Add($"attack {clean.Id}: its cycle of {cycle} ticks is below {nameof(MinAttackCycleTicks)} {minCycle}; {nameof(EnemyAttack.CooldownTicks)} raised to {cooldown}");
                clean = clean with { CooldownTicks = cooldown };
            }
            attacks.Add(clean);
        }
        if (source.Count > 0 && attacks.Count == 0) found.Add("no attack is left; the enemy never attacks");

        problems = found;
        return this with
        {
            RetargetTicks = retarget,
            RetargetMargin = margin,
            UninterruptibleTailTicks = tail,
            SlotClass = slotClass,
            HoldDistance = hold,
            SlotSwitchDistance = switchDistance,
            SlotTimeoutTicks = timeout,
            MinAttackCycleTicks = minCycle,
            Attacks = attacks,
        };
    }
}
