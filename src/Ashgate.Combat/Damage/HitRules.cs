namespace Ashgate.Combat.Damage;

/// <summary>What a hit does to a target it touches.</summary>
public enum HitOutcome
{
    /// <summary>The target takes the damage.</summary>
    Hit,

    /// <summary>The target is in a dodge's invulnerable window and takes nothing.</summary>
    Invulnerable,

    /// <summary>The target has the dev god mode on and takes nothing.</summary>
    GodMode,
}

/// <summary>The outcome rule the <see cref="HitResolver"/> applies to every claim.</summary>
public static class HitRules
{
    /// <summary>Invulnerability wins over god mode, so a dodge is credited as a dodge.</summary>
    public static HitOutcome Resolve(bool invulnerable, bool godMode) =>
        invulnerable ? HitOutcome.Invulnerable : godMode ? HitOutcome.GodMode : HitOutcome.Hit;
}

/// <summary>
/// One activation of a hitbox (one swing). The <see cref="HitResolver"/> keeps
/// one per activation and asks <see cref="Touch"/> for each claim. A target takes at most one hit per
/// activation; a target that avoided the hit (invulnerable, god mode) can
/// still be hit later in the same activation once it is vulnerable, as when
/// a dodge's invulnerable window ends inside the hitbox.
/// </summary>
public sealed class HitActivation
{
    // Per target, a bit per outcome already reported (1 << (int)HitOutcome).
    private readonly Dictionary<ulong, int> _seen = [];

    /// <summary>
    /// Returns the outcome to apply to <paramref name="targetId"/> this tick, or
    /// null when nothing new happens: already hit, or this kind of avoid was already reported.
    /// </summary>
    public HitOutcome? Touch(ulong targetId, bool invulnerable, bool godMode)
    {
        var outcome = HitRules.Resolve(invulnerable, godMode);
        _seen.TryGetValue(targetId, out var seen);
        var bit = 1 << (int)outcome;
        if ((seen & (1 << (int)HitOutcome.Hit)) != 0 || (seen & bit) != 0) return null;
        _seen[targetId] = seen | bit;
        return outcome;
    }

    /// <summary>Whether any target already took a landed hit from this activation.</summary>
    public bool AnyLanded => _seen.Values.Any(seen => (seen & (1 << (int)HitOutcome.Hit)) != 0);

    /// <summary>Starts a new activation: every target can be hit again.</summary>
    public void Reset() => _seen.Clear();
}
