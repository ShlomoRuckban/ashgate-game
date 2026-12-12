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
    private readonly Dictionary<ulong, HitOutcome> _seen = [];

    /// <summary>
    /// Returns the outcome to apply to <paramref name="targetId"/> this tick, or
    /// null when nothing new happens: already hit, or avoided again the same way.
    /// </summary>
    public HitOutcome? Touch(ulong targetId, bool invulnerable, bool godMode)
    {
        var outcome = HitRules.Resolve(invulnerable, godMode);
        if (_seen.TryGetValue(targetId, out var previous) && (previous == HitOutcome.Hit || previous == outcome)) return null;
        _seen[targetId] = outcome;
        return outcome;
    }

    /// <summary>Starts a new activation: every target can be hit again.</summary>
    public void Reset() => _seen.Clear();
}
