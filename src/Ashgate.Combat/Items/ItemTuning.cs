using System.Text.RegularExpressions;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Items;

/// <summary>
/// Item rules shared by every item: the equipment slots and the caps on what items add (design.md, Gear and loot). The
/// caps are per source and per kind of skill percent (damage, MP cost cut, cooldown cut): gear up to
/// <see cref="GearPercentCap"/>, runes and set bonuses together up to <see cref="RunePercentCap"/>; and the Wrath roll's
/// summed ends as shares of <see cref="WrathTuning.Max"/>. The defaults are estimates, unmeasured; <see cref="Sanitized"/>
/// replaces bad values.
/// </summary>
public sealed partial record ItemTuning
{
    public static readonly IReadOnlyList<string> DefaultEquipmentSlots = ["weapon", "off_hand", "head", "body", "hands", "feet"];

    /// <summary>Equipment slot ids, one item each: lower case letters, digits and underscores, unique.</summary>
    public IReadOnlyList<string> EquipmentSlots { get; init; } = DefaultEquipmentSlots;

    /// <summary>Most every equipped item together adds to each kind of skill percent.</summary>
    public int GearPercentCap { get; init; } = 20;

    /// <summary>Most runes and set bonuses together add to each kind of skill percent, on top of gear's.</summary>
    public int RunePercentCap { get; init; } = 15;

    /// <summary>Highest low end of the perfect-guard Wrath roll, from every source together, in percent of the gauge.</summary>
    public int WrathRollLowCapPercent { get; init; } = 20;

    /// <summary>Highest high end of the perfect-guard Wrath roll, from every source together, in percent of the gauge.</summary>
    public int WrathRollHighCapPercent { get; init; } = 25;

    [GeneratedRegex("^[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SlotPattern();

    public bool HasSlot(string? slot) => slot is not null && EquipmentSlots.Contains(slot);

    /// <summary>
    /// The item stats a use and the player take from <paramref name="gear"/> (every equipped item's sum) and
    /// <paramref name="runes"/> (runes and set bonuses together): each kind of skill percent capped per source, then the two
    /// added, so they apply once. Max MP and the Wrath ends add up uncapped here (the Wrath roll caps them,
    /// <see cref="PerfectGuardRoll"/>).
    /// </summary>
    public ItemStats Capped(ItemStats gear, ItemStats runes)
    {
        ArgumentNullException.ThrowIfNull(gear);
        ArgumentNullException.ThrowIfNull(runes);
        static ItemStats Cap(ItemStats stats, int cap) => stats with
        {
            SkillDamagePercent = Math.Min(stats.SkillDamagePercent, cap),
            SkillMpCostCutPercent = Math.Min(stats.SkillMpCostCutPercent, cap),
            SkillCooldownCutPercent = Math.Min(stats.SkillCooldownCutPercent, cap),
        };
        return Cap(gear, GearPercentCap).Plus(Cap(runes, RunePercentCap));
    }

    /// <summary>
    /// The perfect-guard roll's range with the passives' and the items' changes to each end (<see cref="WrathTuning.PerfectGuardRoll(int, int)"/>),
    /// then the low end at most <see cref="WrathRollLowCapPercent"/> of the gauge and the high end at most
    /// <see cref="WrathRollHighCapPercent"/>, never under the low end.
    /// </summary>
    public (int Min, int Max) PerfectGuardRoll(WrathTuning wrath, PassiveEffects passives, ItemStats items)
    {
        ArgumentNullException.ThrowIfNull(wrath);
        ArgumentNullException.ThrowIfNull(passives);
        ArgumentNullException.ThrowIfNull(items);
        var (low, high) = wrath.PerfectGuardRoll(passives.WrathRollMinAdd + items.WrathRollMinAdd, passives.WrathRollMaxAdd + items.WrathRollMaxAdd);
        var lowCap = (int)((long)wrath.Max * WrathRollLowCapPercent / 100);
        var highCap = (int)((long)wrath.Max * WrathRollHighCapPercent / 100);
        low = Math.Min(low, lowCap);
        return (low, Math.Max(low, Math.Min(high, highCap)));
    }

    /// <summary>A copy where every invalid value is back at its default, with one line per fix.</summary>
    public ItemTuning Sanitized(out List<string> problems)
    {
        var d = new ItemTuning();
        var found = new List<string>();

        int Range(int value, int min, int max, int fallback, string name)
        {
            if (value >= min && value <= max) return value;
            found.Add($"{name} {value} must be {min} to {max}; using {fallback}");
            return fallback;
        }

        var slots = new List<string>();
        foreach (var slot in EquipmentSlots ?? [])
        {
            if (slot is null || !SlotPattern().IsMatch(slot)) found.Add($"{nameof(EquipmentSlots)} '{slot}' must be lower case letters, digits and _; dropped");
            else if (slots.Contains(slot)) found.Add($"{nameof(EquipmentSlots)} lists '{slot}' twice; dropped");
            else slots.Add(slot);
        }
        if (slots.Count == 0)
        {
            found.Add($"{nameof(EquipmentSlots)} has no valid slot; using the defaults");
            slots = [.. d.EquipmentSlots];
        }

        var lowCap = Range(WrathRollLowCapPercent, 0, 100, d.WrathRollLowCapPercent, nameof(WrathRollLowCapPercent));
        var result = new ItemTuning
        {
            EquipmentSlots = slots,
            GearPercentCap = Range(GearPercentCap, 0, ItemStats.MaxPercent, d.GearPercentCap, nameof(GearPercentCap)),
            RunePercentCap = Range(RunePercentCap, 0, ItemStats.MaxPercent, d.RunePercentCap, nameof(RunePercentCap)),
            WrathRollLowCapPercent = lowCap,
            WrathRollHighCapPercent = Range(WrathRollHighCapPercent, lowCap, 100, Math.Max(lowCap, d.WrathRollHighCapPercent), nameof(WrathRollHighCapPercent)),
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}
