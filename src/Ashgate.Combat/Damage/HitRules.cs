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

    /// <summary>The target's guard stopped it from the front: no damage, the target is pushed back.</summary>
    Blocked,

    /// <summary>Blocked within a few ticks of a fresh guard press: no damage, and the attacker is staggered.</summary>
    PerfectGuard,

    /// <summary>A guard-breaking (orange) attack went through a raised guard from the front: the target takes the damage.</summary>
    GuardBroken,
}

public static class HitOutcomes
{
    /// <summary>The target takes the damage (<see cref="HitOutcome.Hit"/> or <see cref="HitOutcome.GuardBroken"/>).</summary>
    public static bool Lands(this HitOutcome outcome) => outcome is HitOutcome.Hit or HitOutcome.GuardBroken;

    /// <summary>The swing is used up for that target: it landed or a guard stopped it. Avoids (dodge, god mode) don't use it up.</summary>
    public static bool UsesUpSwing(this HitOutcome outcome) =>
        outcome is HitOutcome.Hit or HitOutcome.GuardBroken or HitOutcome.Blocked or HitOutcome.PerfectGuard;
}

/// <summary>The outcome rule the <see cref="HitResolver"/> applies to every claim.</summary>
public static class HitRules
{
    /// <summary>Invulnerability wins over god mode, so a dodge is credited as a dodge.</summary>
    public static HitOutcome Resolve(bool invulnerable, bool godMode) =>
        invulnerable ? HitOutcome.Invulnerable : godMode ? HitOutcome.GodMode : HitOutcome.Hit;

    /// <summary>
    /// The full rule: invulnerable, then a guard from the front (blocked or a
    /// perfect guard, credited like a dodge, so before god mode), then god mode,
    /// then a hit. A guard-breaking attack isn't blocked by the Guard (Q): from the front of a
    /// raised guard it is <see cref="HitOutcome.GuardBroken"/>, also when the
    /// guard would have been perfect. <paramref name="guardFacesAttacker"/> says
    /// whether the attacker is inside the guard's frontal arc;
    /// <paramref name="perfect"/> whether the first touch is inside the perfect-guard window.
    /// A guard that <paramref name="holdsGuardBreak"/> (a skill's guard window) blocks a guard-breaking attack but never
    /// perfect-guards it, so a skill can't turn an orange attack into a stagger.
    /// </summary>
    public static HitOutcome Resolve(bool invulnerable, bool godMode, bool guarding, bool guardFacesAttacker, bool perfect, bool guardBreak,
        bool holdsGuardBreak = false)
    {
        if (invulnerable) return HitOutcome.Invulnerable;
        var guarded = guarding && guardFacesAttacker;
        if (guarded && !guardBreak) return perfect ? HitOutcome.PerfectGuard : HitOutcome.Blocked;
        if (guarded && holdsGuardBreak) return HitOutcome.Blocked;
        if (godMode) return HitOutcome.GodMode;
        return guarded ? HitOutcome.GuardBroken : HitOutcome.Hit;
    }
}

/// <summary>
/// One activation of a hitbox (one swing). The <see cref="HitResolver"/> keeps
/// one per activation and asks <see cref="Touch(ulong, HitOutcome)"/> for each claim. A target takes at most one
/// outcome that uses up the swing (<see cref="HitOutcomes.UsesUpSwing"/>: a hit,
/// a block, a perfect guard or a guard break) per activation; a target that
/// avoided the hit (invulnerable, god mode) can still be hit later in the same
/// activation once it is vulnerable, as when a dodge's invulnerable window ends inside the hitbox.
/// </summary>
public sealed class HitActivation
{
    // Per target, a bit per outcome already reported (1 << (int)HitOutcome).
    private readonly Dictionary<ulong, int> _seen = [];

    // Per target, the world tick this swing first touched it (whatever the outcome).
    private readonly Dictionary<ulong, long> _firstTouch = [];

    private const int UsedUpMask =
        1 << (int)HitOutcome.Hit | 1 << (int)HitOutcome.GuardBroken | 1 << (int)HitOutcome.Blocked | 1 << (int)HitOutcome.PerfectGuard;

    private const int LandedMask = 1 << (int)HitOutcome.Hit | 1 << (int)HitOutcome.GuardBroken;

    /// <summary>
    /// Returns the outcome to apply to <paramref name="targetId"/> this tick, or
    /// null when nothing new happens: already hit, or this kind of avoid was already reported.
    /// </summary>
    public HitOutcome? Touch(ulong targetId, bool invulnerable, bool godMode) =>
        Touch(targetId, HitRules.Resolve(invulnerable, godMode));

    /// <summary>
    /// Returns <paramref name="outcome"/> when it is new for <paramref name="targetId"/> in this
    /// activation, or null: the swing is already used up for it, or this kind of avoid was already reported.
    /// </summary>
    public HitOutcome? Touch(ulong targetId, HitOutcome outcome)
    {
        _seen.TryGetValue(targetId, out var seen);
        var bit = 1 << (int)outcome;
        if ((seen & UsedUpMask) != 0 || (seen & bit) != 0) return null;
        _seen[targetId] = seen | bit;
        return outcome;
    }

    /// <summary>
    /// The world tick this activation first touched <paramref name="targetId"/>:
    /// <paramref name="tick"/> on the first call for that target, the stored tick after.
    /// </summary>
    public long FirstTouch(ulong targetId, long tick)
    {
        if (_firstTouch.TryGetValue(targetId, out var first)) return first;
        _firstTouch[targetId] = tick;
        return tick;
    }

    /// <summary>Whether any target already took a landed hit (a hit or a guard break) from this activation.</summary>
    public bool AnyLanded => _seen.Values.Any(seen => (seen & LandedMask) != 0);

    /// <summary>Starts a new activation: every target can be hit again.</summary>
    public void Reset()
    {
        _seen.Clear();
        _firstTouch.Clear();
    }
}
