namespace Ashgate.Combat.Skills;

/// <summary>
/// Limits skill data sanitizing keeps every skill inside (estimates, unmeasured). <see cref="SkillData.Sanitized"/>
/// takes them and the sanitized skill keeps them, so <see cref="SkillData.Resolve"/> applies them again after
/// ranks and picks scale the hits.
/// </summary>
public sealed record SkillLimits
{
    /// <summary>Largest hitbox size on any axis, metres (full extent).</summary>
    public float MaxHitboxSize { get; init; } = 8f;

    /// <summary>Farthest a hitbox's edge may be from the body's centre on any axis, metres (offset plus half the size).</summary>
    public float MaxHitboxReach { get; init; } = 6f;

    /// <summary>Most milestone ranks one skill may have; each adds a pick, so this bounds the rank and pick sets.</summary>
    public int MaxMilestones { get; init; } = 3;

    /// <summary>Most hits a skill may have at any rank and set of picks.</summary>
    public int MaxHits { get; init; } = 16;

    /// <summary>
    /// The Guard (Q)'s perfect-guard ticks (<see cref="Movement.GuardTuning.PerfectGuardTicks"/>): a skill's reachable perfect-guard
    /// window must be shorter, since a skill's perfect guard is harder to time than the Guard's. Comes from the guard data, not
    /// from the limits file.
    /// </summary>
    public int GuardPerfectGuardTicks { get; init; } = new Movement.GuardTuning().PerfectGuardTicks;

    /// <summary>
    /// The Guard (Q)'s fresh-press ticks (<see cref="Movement.GuardTuning.FreshPressTicks"/>): Q gives a perfect guard only after
    /// being released this long, so a skill with a perfect-guard window needs a cooldown at least this long. From the guard data.
    /// </summary>
    public int GuardFreshPressTicks { get; init; } = new Movement.GuardTuning().FreshPressTicks;

    public const float MaxHitboxSizeCap = 50f;

    public const int MaxMilestonesCap = 4;

    public const int MaxHitsCap = 64;

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public SkillLimits Sanitized(out List<string> problems)
    {
        var d = new SkillLimits();
        var found = new List<string>();

        float Size(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value > 0 && value <= MaxHitboxSizeCap) return value;
            found.Add($"{name} {value} must be above 0 and at most {MaxHitboxSizeCap}; using {fallback}");
            return fallback;
        }

        int Count(int value, int max, int fallback, string name)
        {
            if (value >= 1 && value <= max) return value;
            found.Add($"{name} {value} must be 1 to {max}; using {fallback}");
            return fallback;
        }

        var size = Size(MaxHitboxSize, d.MaxHitboxSize, nameof(MaxHitboxSize));
        var reach = Size(MaxHitboxReach, d.MaxHitboxReach, nameof(MaxHitboxReach));
        if (size > 2 * reach)
        {
            found.Add($"{nameof(MaxHitboxSize)} {size} is more than twice {nameof(MaxHitboxReach)} {reach}; using {d.MaxHitboxSize} and {d.MaxHitboxReach}");
            size = d.MaxHitboxSize;
            reach = d.MaxHitboxReach;
        }

        var result = new SkillLimits
        {
            MaxHitboxSize = size,
            MaxHitboxReach = reach,
            MaxMilestones = Count(MaxMilestones, MaxMilestonesCap, d.MaxMilestones, nameof(MaxMilestones)),
            MaxHits = Count(MaxHits, MaxHitsCap, d.MaxHits, nameof(MaxHits)),
            GuardPerfectGuardTicks = GuardPerfectGuardTicks >= 0 ? GuardPerfectGuardTicks : 0,
            GuardFreshPressTicks = GuardFreshPressTicks >= 0 ? GuardFreshPressTicks : 0,
        };
        if (GuardPerfectGuardTicks < 0) found.Add($"{nameof(GuardPerfectGuardTicks)} {GuardPerfectGuardTicks} must be 0 or more; using 0");
        if (GuardFreshPressTicks < 0) found.Add($"{nameof(GuardFreshPressTicks)} {GuardFreshPressTicks} must be 0 or more; using 0");
        problems = found;
        return found.Count == 0 ? this : result;
    }
}
