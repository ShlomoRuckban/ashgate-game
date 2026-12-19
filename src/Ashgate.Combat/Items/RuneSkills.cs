using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Items;

/// <summary>
/// What each rune in a catalog does to its skill's hits, checked once against the class's sanitized skills (the load-time
/// rune check): every rune's skill id names a skill of <c>skills</c> that starts and is neither an ultimate nor the movement
/// skill (a rune for one still gives its stats but changes no hits) and its set id a set of the
/// set catalog, each Rare and Epic change is made safe for its skill (<see cref="SkillData.SanitizedRuneChange"/>) and a
/// Mythic variant is checked against it (<see cref="SkillData.SanitizedVariant"/>). Each problem is one line in
/// <see cref="Problems"/>; a refused change or variant is left out, so that rarity changes no hits.
/// </summary>
public sealed class RuneSkills
{
    // Rune item id, then rarity: the skill's data carrying the rune, or null when that rarity changes no hits.
    private readonly Dictionary<string, SkillData?[]> _runed = new(StringComparer.Ordinal);

    public RuneSkills(ItemCatalog catalog, RuneSetCatalog sets, IEnumerable<SkillData> skills)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(skills);
        var byId = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        foreach (var skill in skills)
            if (skill is not null) byId.TryAdd(skill.Id, skill);
        var found = new List<string>();
        foreach (var item in catalog.Items.Where(i => i.Rune is not null).OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            var rune = item.Rune!;
            if (!sets.TryGet(rune.SetId, out _)) found.Add($"{item.Id} rune set '{rune.SetId}' names no rune set, so it counts toward none");
            if (!byId.TryGetValue(rune.SkillId, out var skill))
            {
                found.Add($"{item.Id} rune skill '{rune.SkillId}' names no skill of the class, so it never counts");
                continue;
            }
            if (skill.IsPassive)
            {
                found.Add($"{item.Id} rune skill '{rune.SkillId}' is a passive, which a rune can't change; it changes nothing");
                continue;
            }
            // Ultimates sit outside the bosses' commit lock and the movement skill's run has its own checks: no rune changes them.
            if (skill.Role is SkillRole.Ultimate or SkillRole.Movement)
            {
                found.Add($"{item.Id} rune skill '{rune.SkillId}' is the {skill.Role.ToString().ToLowerInvariant()} skill, which a rune can't change; it changes no hits");
                continue;
            }

            var runed = new SkillData?[Rarities.Count];
            SkillModifier? rare = null, epic = null;
            var rareRaw = rune.ChangeAt(Rarity.Rare);
            if (rareRaw is not null) rare = skill.SanitizedRuneChange(rareRaw, $"{item.Id} rune {Rarity.Rare} change", found.Add);
            if (rune.ChangeAt(Rarity.Epic) is { } epicRaw)
                epic = ReferenceEquals(epicRaw, rareRaw) ? rare : skill.SanitizedRuneChange(epicRaw, $"{item.Id} rune {Rarity.Epic} change", found.Add);
            if (rare is not null) runed[(int)Rarity.Rare] = skill.WithRune(Tag(item.Id, Rarity.Rare), rare);
            if (epic is not null) runed[(int)Rarity.Epic] = skill.WithRune(Tag(item.Id, Rarity.Epic), epic);
            var mythic = rune.Variant is { } variant ? skill.SanitizedVariant(variant, Tag(item.Id, Rarity.Mythic), $"{item.Id} rune {Rarity.Mythic}", found.Add) : null;
            runed[(int)Rarity.Mythic] = mythic ?? (epic is not null ? skill.WithRune(Tag(item.Id, Rarity.Mythic), epic) : null);
            _runed[item.Id] = runed;
        }
        Problems = found;
    }

    public IReadOnlyList<string> Problems { get; }

    /// <summary>The attack-id tag of a rune at a rarity: <c>{item id}.{rarity}</c>, lower case.</summary>
    public static string Tag(string runeItemId, Rarity rarity) => $"{runeItemId}.{rarity.ToString().ToLowerInvariant()}";

    /// <summary>
    /// The data a use of the rune's skill resolves from while a rune <paramref name="runeItemId"/> of <paramref name="rarity"/>
    /// counts: the skill with its Rare or Epic change, or its Mythic variant. Null when that rarity changes no hits (Common,
    /// Uncommon, a refused change) or the rune is unknown.
    /// </summary>
    public SkillData? SkillAt(string runeItemId, Rarity rarity) =>
        runeItemId is not null && Enum.IsDefined(rarity) && _runed.TryGetValue(runeItemId, out var runed) ? runed[(int)rarity] : null;

    /// <summary>
    /// For <see cref="SkillTree.SetRunes"/>: by skill id, the data each counted rune of <paramref name="effects"/> makes its skill
    /// resolve from (<see cref="SkillAt"/>), read from <see cref="RuneBoardEffects.Runes"/> only, so the learned and level rules hold.
    /// </summary>
    public IReadOnlyDictionary<string, SkillData> For(RuneBoardEffects effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        var runes = new Dictionary<string, SkillData>(StringComparer.Ordinal);
        foreach (var (skillId, counted) in effects.Runes)
            if (SkillAt(counted.Item.DefinitionId, counted.Item.Rarity) is { } data && data.Id == skillId) runes[skillId] = data;
        return runes;
    }
}
