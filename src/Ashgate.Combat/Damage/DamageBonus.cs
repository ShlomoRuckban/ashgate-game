namespace Ashgate.Combat.Damage;

/// <summary>
/// The attacker's damage effects (passive skills now, running buffs later) on an attack's numbers, and the target's
/// damage resistances on a landed hit (ADR 0004: the authority applies both from its own records).
/// </summary>
public static class DamageBonus
{
    /// <summary><paramref name="value"/> raised by <paramref name="percent"/>, rounded to the nearest point (halves up), never below 0.</summary>
    public static int Apply(int value, int percent)
    {
        if (percent == 0) return value;
        return (int)Math.Clamp(Math.Floor(value * (100m + percent) / 100m + 0.5m), 0m, int.MaxValue);
    }

    /// <summary>
    /// <paramref name="spec"/> with its damage, and its poise and break damage where it sets them, raised by
    /// <paramref name="percent"/>; the same instance when the percent is 0.
    /// </summary>
    public static AttackSpec Apply(AttackSpec spec, int percent)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (percent == 0) return spec;
        return spec with
        {
            Damage = Apply(spec.Damage, percent),
            PoiseDamage = spec.PoiseDamage is { } poise ? Apply(poise, percent) : null,
            BreakDamage = spec.BreakDamage is { } breakDamage ? Apply(breakDamage, percent) : null,
        };
    }

    /// <summary>The hundredths of a point a lasting resistance may carry from one hit to the next: 0 to <c>CarryScale - 1</c>.</summary>
    public const int CarryScale = 100;

    /// <summary>
    /// <paramref name="damage"/> less a lasting resistance of <paramref name="resistancePercent"/> (kept to 0 to 100), with the
    /// hundredths of a point left over by earlier hits (<paramref name="carry"/>, kept to 0 to 99): the hit deals
    /// floor((damage × kept% + carry) / 100) and <paramref name="carryAfter"/> is the remainder, so a small resistance adds up
    /// over many hits instead of rounding away. At least 1 when the hit had damage and the resistance is under 100 (the carry
    /// then starts again from 0); 0 at 100, with the carry unchanged.
    /// </summary>
    public static int Resisted(int damage, int resistancePercent, int carry, out int carryAfter)
    {
        var kept = 100 - Math.Clamp(resistancePercent, 0, 100);
        carry = Math.Clamp(carry, 0, CarryScale - 1);
        if (damage <= 0)
        {
            carryAfter = carry;
            return Math.Max(0, damage);
        }
        var total = (long)damage * kept + carry;
        var dealt = (int)(total / CarryScale);
        carryAfter = (int)(total - (long)dealt * CarryScale);
        if (dealt > 0 || kept == 0) return dealt;
        carryAfter = 0;
        return 1;
    }

    /// <summary>
    /// <paramref name="damage"/> after every resistance in <paramref name="resistancePercents"/> (each kept to 0 to 100), which
    /// multiply: 30% and 30% leave 49%. Rounded to the nearest point, halves away from zero; at least 1 when the hit had damage
    /// and something is left, 0 when a resistance is 100.
    /// </summary>
    public static int Resisted(int damage, params int[] resistancePercents)
    {
        if (damage <= 0) return Math.Max(0, damage);
        // Decimal keeps the shares exact, so a half (5 at 30% = 3.5) rounds the same on every machine.
        var left = (decimal)damage;
        foreach (var percent in resistancePercents) left = left * (100 - Math.Clamp(percent, 0, 100)) / 100m;
        if (left <= 0) return 0;
        return Math.Max(1, (int)Math.Round(left, MidpointRounding.AwayFromZero));
    }
}
