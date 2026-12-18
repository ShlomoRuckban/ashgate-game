namespace Ashgate.Combat.Skills;

/// <summary>
/// The timed buff an ultimate gives its user on its first active tick (design.md, Combat: resources; the Warrior's change
/// numbers only). Counted on the user's gameplay clock; death and a run's start end it early.
/// </summary>
public sealed record UltimateBuff
{
    public const int MaxPercent = 100;

    /// <summary>Below 100 so a buff never makes its user immune to hits.</summary>
    public const int MaxResistancePercent = 75;

    /// <summary>Ten minutes.</summary>
    public const int MaxDurationTicks = 36_000;

    /// <summary>
    /// Percent added to the damage of every skill started and every basic attack opened while it runs (added to the passives'
    /// percent, so both round once).
    /// </summary>
    public int DamagePercent { get; init; }

    /// <summary>Percent taken off every landed hit on the user while it runs; it multiplies with the other resistances.</summary>
    public int DamageResistancePercent { get; init; }

    /// <summary>How long it runs, in the user's gameplay ticks.</summary>
    public int DurationTicks { get; init; } = 480;
}
