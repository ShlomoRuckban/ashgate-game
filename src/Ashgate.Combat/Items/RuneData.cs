using System.Diagnostics.CodeAnalysis;
using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Items;

/// <summary>
/// A rune's own fields, on its <see cref="ItemData.Rune"/> (design.md, Runes): the one skill it upgrades, its set, and per
/// rarity what it does to that skill: at every rarity the skill's damage, MP cost and cooldown percents (the three skill
/// fields of <see cref="ItemStats"/>), a higher rarity keeping every stat change of the rarities below; at Rare and Epic also
/// a change to its hits (<see cref="Changes"/>), and at Mythic a variant of the skill (<see cref="Variant"/>).
/// </summary>
public sealed record RuneData
{
    /// <summary>The skill this rune upgrades (a skill id, like <c>warrior.rising_slash</c>).</summary>
    public string SkillId { get; init; } = "";

    /// <summary>The <see cref="RuneSetData.Id"/> of the set this rune counts toward.</summary>
    public string SetId { get; init; } = "";

    /// <summary>
    /// What the rune does to its skill per rarity: entry i is <see cref="Rarity"/> i's, lowest first, with only the skill
    /// damage, MP cost cut and cooldown cut set. A missing or null entry keeps the rarity below's (Common: none).
    /// </summary>
    public IReadOnlyList<ItemStats?> Stats { get; init; } = [];

    /// <summary>
    /// The middle tiers' change to the skill (plan assumption 12: an extra hit, a higher launch, a pull-in, larger hitboxes):
    /// entry i is <see cref="Rarity"/> i's, and only Rare's and Epic's count. A missing or null Epic entry keeps Rare's.
    /// Checked against the skill by <see cref="RuneSkills"/>.
    /// </summary>
    public IReadOnlyList<SkillModifier?> Changes { get; init; } = [];

    /// <summary>
    /// The Mythic tier's variant of the skill (its own frames and hits, same id and role); a Mythic rune without one keeps Epic's
    /// change. Checked against the skill by <see cref="RuneSkills"/>.
    /// </summary>
    public SkillData? Variant { get; init; }

    /// <summary>What a rune of this rarity does to its skill; an unknown rarity reads as Common.</summary>
    public ItemStats StatsAt(Rarity rarity)
    {
        if (!Enum.IsDefined(rarity)) rarity = Rarity.Common;
        var stats = ItemStats.None;
        for (var r = 0; r <= (int)rarity && r < Stats.Count; r++)
            if (Stats[r] is { } row) stats = row;
        return stats;
    }

    /// <summary>The middle tiers' change a rune of this rarity makes (Epic's from Mythic up), or null below Rare and without one.</summary>
    public SkillModifier? ChangeAt(Rarity rarity)
    {
        if (!Enum.IsDefined(rarity) || rarity < Rarity.Rare) return null;
        SkillModifier? change = null;
        for (var r = (int)Rarity.Rare; r <= Math.Min((int)rarity, (int)Rarity.Epic) && r < Changes.Count; r++)
            if (Changes[r] is { } row) change = row;
        return change;
    }

    /// <summary>
    /// A clean copy in <paramref name="rune"/>, with one line per fix in <paramref name="add"/> (prefixed by
    /// <paramref name="itemId"/>): every rarity filled in, values other than the three skill percents dropped, and a value
    /// below the rarity below's raised to it. False for a bad skill or set id.
    /// </summary>
    internal bool TrySanitize(string itemId, Action<string> add, [NotNullWhen(true)] out RuneData? rune)
    {
        rune = null;
        if (!ItemData.IsValidId(SkillId))
        {
            add($"{itemId} rune {nameof(SkillId)} '{SkillId}' must be dot-separated lower case segments (letters, digits, _); refused");
            return false;
        }
        if (!ItemData.IsValidId(SetId))
        {
            add($"{itemId} rune {nameof(SetId)} '{SetId}' must be dot-separated lower case segments (letters, digits, _); refused");
            return false;
        }

        var stats = Stats ?? [];
        if (stats.Count > Rarities.Count) add($"{itemId} rune {nameof(Stats)} has {stats.Count} entries, one per rarity at most ({Rarities.Count}); the rest are dropped");
        var filled = new List<ItemStats?>(Rarities.Count);
        var below = ItemStats.None;
        foreach (var r in Rarities.All)
        {
            var row = (int)r < stats.Count ? stats[(int)r] : null;
            var clean = below;
            if (row is not null)
            {
                clean = row.Sanitized($"{itemId} rune {r} stats", add);
                if (clean.MaxMp != 0 || clean.WrathRollMinAdd != 0 || clean.WrathRollMaxAdd != 0)
                {
                    add($"{itemId} rune {r} stats: a rune changes only its skill's damage, MP cost and cooldown; max MP and the Wrath ends dropped");
                    clean = clean with { MaxMp = 0, WrathRollMinAdd = 0, WrathRollMaxAdd = 0 };
                }
                if (!clean.IsAtLeast(below))
                {
                    add($"{itemId} rune {r} stats are lower than {(Rarity)((int)r - 1)}'s (a higher rarity keeps the lower one's); raised to them");
                    clean = clean with
                    {
                        SkillDamagePercent = Math.Max(clean.SkillDamagePercent, below.SkillDamagePercent),
                        SkillMpCostCutPercent = Math.Max(clean.SkillMpCostCutPercent, below.SkillMpCostCutPercent),
                        SkillCooldownCutPercent = Math.Max(clean.SkillCooldownCutPercent, below.SkillCooldownCutPercent),
                    };
                }
            }
            filled.Add(clean);
            below = clean;
        }
        if (filled.All(s => s!.IsNone)) add($"{itemId} rune has no {nameof(Stats)} at any rarity, so it changes nothing");

        var changes = (Changes ?? []).ToList();
        if (changes.Count > Rarities.Count)
        {
            add($"{itemId} rune {nameof(Changes)} has {changes.Count} entries, one per rarity at most ({Rarities.Count}); the rest are dropped");
            changes = changes.Take(Rarities.Count).ToList();
        }
        for (var i = 0; i < changes.Count; i++)
            if (changes[i] is not null && (Rarity)i is not (Rarity.Rare or Rarity.Epic))
            {
                add($"{itemId} rune {(Rarity)i} change: only {Rarity.Rare} and {Rarity.Epic} runes change the skill's hits ({Rarity.Mythic} swaps in its {nameof(Variant)}); dropped");
                changes[i] = null;
            }
        rune = this with { Stats = filled, Changes = changes };
        return true;
    }
}

/// <summary>
/// One rune set (design.md, Runes: set bonuses at 3, 4, 5 and 6 pieces): entry i of <see cref="Bonuses"/> applies once the
/// board counts <see cref="Pieces"/>[i] runes of the set, and every reached bonus adds up. Bonuses come from the item stat set
/// and join gear's under <see cref="ItemTuning"/>'s caps.
/// </summary>
public sealed record RuneSetData
{
    /// <summary>The rune counts that reach each bonus, lowest first.</summary>
    public static readonly IReadOnlyList<int> Pieces = [3, 4, 5, 6];

    /// <summary>Dot-separated lower case segments, like item ids; unique.</summary>
    public string Id { get; init; } = "set";

    /// <summary>Placeholder name shown to the player; the id when empty.</summary>
    public string Name { get; init; } = "";

    /// <summary>The bonus at each of <see cref="Pieces"/>, in order; a missing or null entry gives nothing.</summary>
    public IReadOnlyList<ItemStats?> Bonuses { get; init; } = [];

    /// <summary>The bonus reached at <see cref="Pieces"/>[<paramref name="index"/>] (none when the data has no entry).</summary>
    public ItemStats BonusAt(int index) => index >= 0 && index < Bonuses.Count && Bonuses[index] is { } bonus ? bonus : ItemStats.None;

    /// <summary>Every reached bonus added up, for <paramref name="count"/> counted runes of the set.</summary>
    public ItemStats BonusFor(int count)
    {
        var sum = ItemStats.None;
        for (var i = 0; i < Pieces.Count; i++)
            if (count >= Pieces[i]) sum = sum.Plus(BonusAt(i));
        return sum;
    }

    /// <summary>
    /// A clean copy in <paramref name="set"/> (each bonus inside the item stat ranges, one entry per piece count), with one line
    /// per fix in <paramref name="problems"/>. False, and no set, for a bad id.
    /// </summary>
    public bool TrySanitize([NotNullWhen(true)] out RuneSetData? set, out List<string> problems)
    {
        var found = new List<string>();
        problems = found;
        set = null;
        if (!ItemData.IsValidId(Id))
        {
            found.Add($"rune set id '{Id}' must be dot-separated lower case segments (letters, digits, _); refused");
            return false;
        }
        var name = Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Id;
            found.Add($"{Id} {nameof(Name)} is empty; using '{name}'");
        }
        var bonuses = Bonuses ?? [];
        if (bonuses.Count != Pieces.Count)
            found.Add($"{Id} has {bonuses.Count} {nameof(Bonuses)}, one per piece count ({string.Join(", ", Pieces)}); {(bonuses.Count > Pieces.Count ? "the rest are dropped" : "the missing ones give nothing")}");
        var clean = new List<ItemStats?>(Pieces.Count);
        for (var i = 0; i < Pieces.Count; i++)
            clean.Add(i < bonuses.Count && bonuses[i] is { } bonus ? bonus.Sanitized($"{Id} {Pieces[i]}-piece bonus", found.Add) : ItemStats.None);
        set = this with { Name = name, Bonuses = clean };
        return true;
    }
}

/// <summary>Every rune set by id, each sanitized (<see cref="RuneSetData.TrySanitize"/>); a refused set, and the second of two with one id, is left out with a line.</summary>
public sealed class RuneSetCatalog
{
    private readonly Dictionary<string, RuneSetData> _sets = new(StringComparer.Ordinal);

    public RuneSetCatalog(IEnumerable<RuneSetData> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        var found = new List<string>();
        foreach (var raw in sets)
        {
            if (raw is null)
            {
                found.Add("a rune set is missing; skipped");
                continue;
            }
            if (!raw.TrySanitize(out var set, out var problems))
            {
                found.AddRange(problems);
                continue;
            }
            if (_sets.ContainsKey(set.Id))
            {
                found.Add($"rune set {set.Id} is listed twice; the second one is refused");
                continue;
            }
            found.AddRange(problems);
            _sets.Add(set.Id, set);
        }
        Problems = found;
    }

    public IReadOnlyList<string> Problems { get; }

    public IReadOnlyCollection<RuneSetData> Sets => _sets.Values;

    public bool TryGet(string? id, [NotNullWhen(true)] out RuneSetData? set)
    {
        set = null;
        return id is not null && _sets.TryGetValue(id, out set);
    }
}
