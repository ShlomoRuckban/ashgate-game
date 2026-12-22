namespace Ashgate.Combat.Items;

/// <summary>What a board slot shows: empty, a rune that counts, a rune that doesn't (and why), or an item the catalog doesn't know as a rune.</summary>
public enum RuneSlotShown
{
    Empty,
    Counts,
    LevelTooLow,
    SkillNotLearned,

    /// <summary>The slot holds an item with no rune data in the catalog (<see cref="RuneBoard.SlotStatus"/> says Empty for it).</summary>
    UnknownRune,
}

/// <summary>One board slot: its rune (null when empty), that rune's data (null when unknown), what it shows and why removing it would be refused.</summary>
public sealed record RuneBoardSlotRow(int Slot, ItemInstance? Item, RuneData? Rune, RuneSlotShown Shown, ItemRefusal Remove);

/// <summary>One rune in the inventory: its inventory slot, the item, its rune data and why placing it would be refused.</summary>
public sealed record RuneInventoryRow(int InventorySlot, ItemInstance Item, RuneData Rune, ItemRefusal Place);

/// <summary>Everything the rune board tab shows: each board slot, the inventory's runes in slot order, and the set preview.</summary>
public sealed record RuneBoardShown(IReadOnlyList<RuneBoardSlotRow> Slots, IReadOnlyList<RuneInventoryRow> InventoryRunes, IReadOnlyList<RuneSetPreview> Sets);

/// <summary>
/// A counted rune's skill with the skill percents its uses take after the caps (<see cref="ItemTotals.For"/>), and for each
/// percent whether the rune and set cap cut it (sets + rune above <see cref="ItemTuning.RunePercentCap"/>; a gear cap cut is not marked).
/// </summary>
public sealed record RuneSkillTotal(string SkillId, ItemStats Capped, bool DamageCapped, bool MpCostCapped, bool CooldownCapped)
{
    public bool AnyCapped => DamageCapped || MpCostCapped || CooldownCapped;

    /// <summary>The parts a totals line shows, in order: each kind that isn't 0, and each capped kind even at 0 (a cap of 0 is legal data).</summary>
    public IReadOnlyList<RuneTotalPart> Parts
    {
        get
        {
            var parts = new List<RuneTotalPart>(3);
            void Add(SkillPercentKind kind, int percent, bool capped)
            {
                if (percent != 0 || capped) parts.Add(new RuneTotalPart(kind, percent, capped));
            }
            Add(SkillPercentKind.Damage, Capped.SkillDamagePercent, DamageCapped);
            Add(SkillPercentKind.MpCostCut, Capped.SkillMpCostCutPercent, MpCostCapped);
            Add(SkillPercentKind.CooldownCut, Capped.SkillCooldownCutPercent, CooldownCapped);
            return parts;
        }
    }
}

/// <summary>The three skill percents items change.</summary>
public enum SkillPercentKind
{
    Damage,
    MpCostCut,
    CooldownCut,
}

/// <summary>One part of a runed skill's totals line: its kind, its capped percent, and whether the rune and set cap cut it.</summary>
public sealed record RuneTotalPart(SkillPercentKind Kind, int Percent, bool Capped);

/// <summary>The rune board tab's rows, worked out from the board's own rules so the window and the requests can't disagree.</summary>
public static class RuneBoardView
{
    /// <summary>
    /// One line per counted rune, in board slot order: its skill's capped percents from <paramref name="totals"/>, and which of
    /// them the rune and set cap of <paramref name="tuning"/> cut.
    /// </summary>
    public static IReadOnlyList<RuneSkillTotal> SkillTotals(RuneBoardShown shown, RuneBoardEffects effects, ItemTuning tuning, ItemTotals totals)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentNullException.ThrowIfNull(tuning);
        ArgumentNullException.ThrowIfNull(totals);
        var cap = tuning.RunePercentCap;
        var lines = new List<RuneSkillTotal>();
        foreach (var row in shown.Slots)
        {
            if (row.Shown != RuneSlotShown.Counts || row.Rune is not { } rune || !effects.Runes.TryGetValue(rune.SkillId, out var counted)) continue;
            var runeAndSets = effects.Sets.Plus(counted.Stats);
            var all = totals.For(rune.SkillId);
            var capped = ItemStats.None with
            {
                SkillDamagePercent = all.SkillDamagePercent,
                SkillMpCostCutPercent = all.SkillMpCostCutPercent,
                SkillCooldownCutPercent = all.SkillCooldownCutPercent,
            };
            lines.Add(new RuneSkillTotal(rune.SkillId, capped,
                runeAndSets.SkillDamagePercent > cap, runeAndSets.SkillMpCostCutPercent > cap, runeAndSets.SkillCooldownCutPercent > cap));
        }
        return lines;
    }

    public static RuneBoardShown Build(RuneBoard board, Func<string, bool> isLearned, bool runActive)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(isLearned);
        var catalog = board.Inventory.Catalog;
        var slots = new List<RuneBoardSlotRow>(board.Slots.Count);
        for (var i = 0; i < board.Slots.Count; i++)
        {
            var item = board.Slots[i];
            var rune = item is not null && catalog.TryGet(item.DefinitionId, out var definition) ? definition.Rune : null;
            var shown = item is null ? RuneSlotShown.Empty : board.SlotStatus(i, isLearned) switch
            {
                RuneSlotStatus.Counts => RuneSlotShown.Counts,
                RuneSlotStatus.LevelTooLow => RuneSlotShown.LevelTooLow,
                RuneSlotStatus.SkillNotLearned => RuneSlotShown.SkillNotLearned,
                _ => RuneSlotShown.UnknownRune,
            };
            slots.Add(new RuneBoardSlotRow(i, item, rune, shown, board.CanRemove(i, runActive)));
        }
        var runes = new List<RuneInventoryRow>();
        for (var i = 0; i < board.Inventory.Slots.Count; i++)
        {
            if (board.Inventory.Slots[i] is not { } item || !catalog.TryGet(item.DefinitionId, out var definition)) continue;
            if (definition.Kind != ItemKind.Rune || definition.Rune is not { } rune) continue;
            runes.Add(new RuneInventoryRow(i, item, rune, board.CanPlace(i, runActive)));
        }
        return new RuneBoardShown(slots, runes, board.Preview(isLearned));
    }
}
