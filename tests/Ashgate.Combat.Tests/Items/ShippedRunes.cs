using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Tests.Skills;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// The shipped runes' versions of the skills for the data checks (M6 plan, rules for every task: "each rarity's version of each
/// runed skill, with the set bonuses at their caps"). A rarity whose rune changes no hits uses the skill's own data.
/// </summary>
internal static class ShippedRunes
{
    /// <summary>Gear's and the runes' and sets' caps per kind of skill percent added up: the most any skill use gets from items.</summary>
    public static int TotalPercentCap()
    {
        var tuning = ShippedItems.Tuning().Sanitized(out _);
        return tuning.GearPercentCap + tuning.RunePercentCap;
    }

    /// <summary>Every skill use at the items' caps: damage, MP cost cut and cooldown cut each at <see cref="TotalPercentCap"/>.</summary>
    public static IReadOnlyList<SkillEffect> CapEffects()
    {
        var cap = TotalPercentCap();
        return [new ItemSkillEffect(cap, cap, cap)];
    }

    /// <summary>The most max MP items may add: gear's cap and the sets' cap, as shares of the base pool.</summary>
    public static int CapMaxMp()
    {
        var tuning = ShippedItems.Tuning().Sanitized(out _);
        var pool = ShippedSkills.Mp().MaxMp;
        return pool * tuning.GearMaxMpCapPercent / 100 + pool * tuning.SetMaxMpCapPercent / 100;
    }

    /// <summary>The skill ids with a shipped rune.</summary>
    public static IReadOnlySet<string> RunedSkillIds() => ShippedItems.Runes().Select(r => r.Rune!.SkillId).ToHashSet();

    /// <summary>
    /// <paramref name="set"/> with each runed skill's data at <paramref name="rarity"/> (its own where that rarity changes no hits);
    /// the runes are <paramref name="runeItems"/> (default the shipped ones) as <paramref name="runes"/> resolved them.
    /// </summary>
    public static List<SkillData> AtRarity(IReadOnlyList<SkillData> set, Rarity rarity, RuneSkills? runes = null, IEnumerable<ItemData>? runeItems = null)
    {
        runes ??= ShippedItems.RuneSkills();
        var bySkill = (runeItems ?? ShippedItems.Runes()).Where(r => r.Rune is not null).ToDictionary(r => r.Rune!.SkillId, r => r.Id);
        return set.Select(s => bySkill.TryGetValue(s.Id, out var runeId) && runes.SkillAt(runeId, rarity) is { } data ? data : s).ToList();
    }

    /// <summary>The shipped item data with <paramref name="change"/> applied to each rune item (others unchanged), and its rune versions.</summary>
    public static (ItemCatalog Catalog, RuneSkills Runes, List<ItemData> RuneItems) WithRunes(Func<ItemData, ItemData?> change, RuneSetCatalog? sets = null)
    {
        var raw = ShippedItems.LoadRaw().Select(i => i.Kind == ItemKind.Rune ? change(i) : i).OfType<ItemData>().ToList();
        var catalog = new ItemCatalog(raw, ShippedItems.Tuning(), ShippedItems.Enhancement());
        var runes = new RuneSkills(catalog, sets ?? ShippedItems.Sets(), ShippedSkills.Load(out _));
        return (catalog, runes, catalog.Items.Where(i => i.Kind == ItemKind.Rune).OrderBy(i => i.Id, StringComparer.Ordinal).ToList());
    }

    /// <summary>For each runed skill, the rune version whose use with the most hit-stop has the most (the highest rarity on a tie).</summary>
    public static Dictionary<string, SkillData> SoloFreezeVersions(IReadOnlyList<SkillData> skills, RuneSkills? runes = null, IEnumerable<ItemData>? runeItems = null)
    {
        runes ??= ShippedItems.RuneSkills();
        var chosen = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        foreach (var rune in runeItems ?? ShippedItems.Runes())
        {
            var own = skills.Single(s => s.Id == rune.Rune!.SkillId);
            chosen[own.Id] = Rarities.All.Select(r => runes.SkillAt(rune.Id, r) ?? own)
                .Select((data, i) => (data, i, stop: data.AllVariants().Max(v => v.TotalHitStopTicks)))
                .OrderByDescending(x => x.stop).ThenByDescending(x => x.i).First().data;
        }
        return chosen;
    }

    /// <summary>Each rune version of each runed skill that changes hits (Rare, Epic, Mythic), with its rarity.</summary>
    public static IEnumerable<(Rarity Rarity, SkillData Skill)> HitVersions(RuneSkills? runes = null, IEnumerable<ItemData>? runeItems = null)
    {
        runes ??= ShippedItems.RuneSkills();
        foreach (var rune in runeItems ?? ShippedItems.Runes())
            foreach (var rarity in Rarities.All)
                if (runes.SkillAt(rune.Id, rarity) is { } data) yield return (rarity, data);
    }
}
