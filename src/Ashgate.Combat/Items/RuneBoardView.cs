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

/// <summary>The rune board tab's rows, worked out from the board's own rules so the window and the requests can't disagree.</summary>
public static class RuneBoardView
{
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
