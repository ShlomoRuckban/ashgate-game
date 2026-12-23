using System.Text.RegularExpressions;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Items;

/// <summary>
/// Item rules shared by every item: the equipment slots, the inventory and rune board sizes and the caps on what items add (design.md, Gear and loot). The
/// caps are per source and per kind of skill percent (damage, MP cost cut, cooldown cut): gear up to
/// <see cref="GearPercentCap"/>, runes and set bonuses together up to <see cref="RunePercentCap"/>; gear's and the set
/// bonuses' summed max MP as shares of the base pool; and the Wrath roll's summed ends as shares of <see cref="WrathTuning.Max"/>. The defaults are the shipped values (<c>config/item_tuning.tres</c>), estimates, unmeasured; <see cref="Sanitized"/>
/// replaces bad values.
/// </summary>
public sealed partial record ItemTuning
{
    /// <summary>Highest <see cref="GearMaxMpCapPercent"/>.</summary>
    public const int MaxMpCapPercent = 1000;

    /// <summary>Highest <see cref="InventorySlots"/>.</summary>
    public const int MaxInventorySlots = 500;

    /// <summary>Highest <see cref="RuneBoardSlots"/>.</summary>
    public const int MaxRuneBoardSlots = 100;

    /// <summary>Most <see cref="EquipmentSlots"/> (the backend stores at most 32 worn items).</summary>
    public const int MaxEquipmentSlots = 32;

    /// <summary>Longest equipment slot id (the backend's limit).</summary>
    public const int MaxEquipmentSlotLength = 32;

    /// <summary>
    /// Highest <see cref="MaxPendingChests"/>: the backend's default <c>Items:MaxPendingChests</c>, which the game's cap must
    /// never pass, or a save with more chests would be refused.
    /// </summary>
    public const int MaxPendingChestsLimit = 200;

    public static readonly IReadOnlyList<string> DefaultEquipmentSlots = ["weapon", "off_hand", "head", "body", "hands", "feet"];

    /// <summary>
    /// Equipment slot ids, one item each: lower case letters, digits and underscores, at most
    /// <see cref="MaxEquipmentSlotLength"/> characters, unique; at most <see cref="MaxEquipmentSlots"/> of them.
    /// </summary>
    public IReadOnlyList<string> EquipmentSlots { get; init; } = DefaultEquipmentSlots;

    /// <summary>Most unopened reward chests one player holds; a chest past it isn't given (<see cref="ItemRefusal.ChestCap"/>).</summary>
    public int MaxPendingChests { get; init; } = MaxPendingChestsLimit;

    /// <summary>Slots in each player's inventory, one item or stack each (equipped gear takes none).</summary>
    public int InventorySlots { get; init; } = 40;

    /// <summary>Most every equipped item together adds to each kind of skill percent.</summary>
    public int GearPercentCap { get; init; } = 20;

    /// <summary>Most runes and set bonuses together add to each kind of skill percent, on top of gear's.</summary>
    public int RunePercentCap { get; init; } = 15;

    /// <summary>Most every equipped item together adds to max MP, in percent of the base pool (<see cref="MpTuning.MaxMp"/>).</summary>
    public int GearMaxMpCapPercent { get; init; } = 40;

    /// <summary>Most the reached set bonuses together add to max MP, in percent of the base pool, on top of gear's.</summary>
    public int SetMaxMpCapPercent { get; init; } = 5;

    /// <summary>Slots on each player's rune board, one rune each (placed runes take no inventory slot).</summary>
    public int RuneBoardSlots { get; init; } = 9;

    /// <summary>Highest low end of the perfect-guard Wrath roll, from every source together, in percent of the gauge.</summary>
    public int WrathRollLowCapPercent { get; init; } = 10;

    /// <summary>Highest high end of the perfect-guard Wrath roll, from every source together, in percent of the gauge.</summary>
    public int WrathRollHighCapPercent { get; init; } = 18;

    [GeneratedRegex("^[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SlotPattern();

    public bool HasSlot(string? slot) => slot is not null && EquipmentSlots.Contains(slot);

    /// <summary>
    /// What the player and each skill use take from <paramref name="gear"/> (every equipped item's sum),
    /// <paramref name="sets"/> (every reached set bonus) and <paramref name="runes"/> (each counted rune's stats, by its skill
    /// id). Each kind of skill percent is capped per source: gear at <see cref="GearPercentCap"/>, and for each skill its
    /// rune and the set bonuses together at <see cref="RunePercentCap"/>; the sources then add, so each kind applies once per
    /// use. Max MP: gear's capped at <see cref="GearMaxMpCapPercent"/> and the sets' at <see cref="SetMaxMpCapPercent"/> of
    /// <paramref name="baseMaxMp"/> (runes add none). The Wrath ends add up uncapped here (<see cref="PerfectGuardRoll"/> caps them).
    /// </summary>
    public ItemTotals Capped(ItemStats gear, ItemStats sets, IReadOnlyDictionary<string, ItemStats>? runes, int baseMaxMp)
    {
        ArgumentNullException.ThrowIfNull(gear);
        ArgumentNullException.ThrowIfNull(sets);
        int MpCap(int percent) => (int)Math.Clamp((long)Math.Max(0, baseMaxMp) * Math.Clamp(percent, 0, MaxMpCapPercent) / 100, 0, int.MaxValue);
        static ItemStats Cap(ItemStats stats, int cap) => stats with
        {
            SkillDamagePercent = Math.Min(stats.SkillDamagePercent, cap),
            SkillMpCostCutPercent = Math.Min(stats.SkillMpCostCutPercent, cap),
            SkillCooldownCutPercent = Math.Min(stats.SkillCooldownCutPercent, cap),
        };
        var cappedGear = Cap(gear with { MaxMp = Math.Min(gear.MaxMp, MpCap(GearMaxMpCapPercent)) }, GearPercentCap);
        var total = cappedGear.Plus(Cap(sets with { MaxMp = Math.Min(sets.MaxMp, MpCap(SetMaxMpCapPercent)) }, RunePercentCap));
        var perSkill = new Dictionary<string, ItemStats>(StringComparer.Ordinal);
        foreach (var (skillId, rune) in runes ?? new Dictionary<string, ItemStats>())
        {
            if (skillId is null || rune is null) continue;
            var skillOnly = ItemStats.None with
            {
                SkillDamagePercent = rune.SkillDamagePercent,
                SkillMpCostCutPercent = rune.SkillMpCostCutPercent,
                SkillCooldownCutPercent = rune.SkillCooldownCutPercent,
            };
            var withRune = cappedGear.Plus(Cap(sets.Plus(skillOnly), RunePercentCap));
            perSkill[skillId] = total with
            {
                SkillDamagePercent = withRune.SkillDamagePercent,
                SkillMpCostCutPercent = withRune.SkillMpCostCutPercent,
                SkillCooldownCutPercent = withRune.SkillCooldownCutPercent,
            };
        }
        return new ItemTotals(total, perSkill);
    }

    /// <summary><see cref="Capped(ItemStats, ItemStats, IReadOnlyDictionary{string, ItemStats}?, int)"/> with the rune board's sets and runes.</summary>
    public ItemTotals Capped(ItemStats gear, RuneBoardEffects board, int baseMaxMp)
    {
        ArgumentNullException.ThrowIfNull(board);
        return Capped(gear, board.Sets, board.RuneStats, baseMaxMp);
    }

    /// <summary>
    /// The perfect-guard roll's range with the passives' and the items' changes to each end: the summed low end kept to 0 to
    /// <see cref="WrathRollLowCapPercent"/> of the gauge first, then the summed high end kept between that low end and
    /// <see cref="WrathRollHighCapPercent"/> of the gauge. An unsanitized tuning with the low cap above the high cap uses the
    /// high cap for both.
    /// </summary>
    public (int Min, int Max) PerfectGuardRoll(WrathTuning wrath, PassiveEffects passives, ItemStats items)
    {
        var (lowSum, highSum, lowCap, highCap) = WrathRollSums(wrath, passives, items);
        var low = (int)Math.Clamp(lowSum, 0, lowCap);
        var high = (int)Math.Clamp(highSum, low, highCap);
        return (low, high);
    }

    /// <summary>
    /// Whether <see cref="PerfectGuardRoll"/> cut each end down to its cap: the summed low end above
    /// <see cref="WrathRollLowCapPercent"/> of the gauge, the summed high end above <see cref="WrathRollHighCapPercent"/>.
    /// </summary>
    public (bool Low, bool High) PerfectGuardRollCapped(WrathTuning wrath, PassiveEffects passives, ItemStats items)
    {
        var (lowSum, highSum, lowCap, highCap) = WrathRollSums(wrath, passives, items);
        return (lowSum > lowCap, highSum > highCap);
    }

    private (long Low, long High, int LowCap, int HighCap) WrathRollSums(WrathTuning wrath, PassiveEffects passives, ItemStats items)
    {
        ArgumentNullException.ThrowIfNull(wrath);
        ArgumentNullException.ThrowIfNull(passives);
        ArgumentNullException.ThrowIfNull(items);
        var highPercent = Math.Clamp(WrathRollHighCapPercent, 0, 100);
        var lowPercent = Math.Clamp(WrathRollLowCapPercent, 0, highPercent);
        var gauge = Math.Max(0, wrath.Max);
        var lowCap = (int)((long)gauge * lowPercent / 100);
        var highCap = (int)((long)gauge * highPercent / 100);
        return ((long)wrath.PerfectGuardRollMin + passives.WrathRollMinAdd + items.WrathRollMinAdd,
            (long)wrath.PerfectGuardRollMax + passives.WrathRollMaxAdd + items.WrathRollMaxAdd, lowCap, highCap);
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
            else if (slot.Length > MaxEquipmentSlotLength) found.Add($"{nameof(EquipmentSlots)} '{slot}' is longer than {MaxEquipmentSlotLength} characters; dropped");
            else if (slots.Contains(slot)) found.Add($"{nameof(EquipmentSlots)} lists '{slot}' twice; dropped");
            else slots.Add(slot);
        }
        if (slots.Count > MaxEquipmentSlots)
        {
            found.Add($"{nameof(EquipmentSlots)} has {slots.Count} slots, at most {MaxEquipmentSlots}; the rest are dropped");
            slots.RemoveRange(MaxEquipmentSlots, slots.Count - MaxEquipmentSlots);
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
            InventorySlots = Range(InventorySlots, 1, MaxInventorySlots, d.InventorySlots, nameof(InventorySlots)),
            GearPercentCap = Range(GearPercentCap, 0, ItemStats.MaxPercent, d.GearPercentCap, nameof(GearPercentCap)),
            RunePercentCap = Range(RunePercentCap, 0, ItemStats.MaxPercent, d.RunePercentCap, nameof(RunePercentCap)),
            GearMaxMpCapPercent = Range(GearMaxMpCapPercent, 0, MaxMpCapPercent, d.GearMaxMpCapPercent, nameof(GearMaxMpCapPercent)),
            SetMaxMpCapPercent = Range(SetMaxMpCapPercent, 0, MaxMpCapPercent, d.SetMaxMpCapPercent, nameof(SetMaxMpCapPercent)),
            RuneBoardSlots = Range(RuneBoardSlots, 1, MaxRuneBoardSlots, d.RuneBoardSlots, nameof(RuneBoardSlots)),
            WrathRollLowCapPercent = lowCap,
            WrathRollHighCapPercent = Range(WrathRollHighCapPercent, lowCap, 100, Math.Max(lowCap, d.WrathRollHighCapPercent), nameof(WrathRollHighCapPercent)),
            MaxPendingChests = Range(MaxPendingChests, 1, MaxPendingChestsLimit, d.MaxPendingChests, nameof(MaxPendingChests)),
        };
        problems = found;
        return found.Count == 0 ? this : result;
    }
}
