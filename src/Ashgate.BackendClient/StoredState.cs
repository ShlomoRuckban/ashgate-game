namespace Ashgate.BackendClient;

/// <summary>
/// Whether a stored state holds what a write sent, or another stored state, by content only (never the version): slots in
/// any order, chests and their rows in order, skills and their modifiers in any order. The client checks write answers
/// with it; a save queue settles a lost answer by comparing a fresh read with what it sent.
/// </summary>
public static class StoredState
{
    /// <summary>The stored level, XP and currency are the ones sent.</summary>
    public static bool Holds(CharacterResponse stored, ProgressRequest sent) =>
        stored.Level == sent.Level && stored.Xp == sent.Xp && stored.Currency == sent.Currency;

    /// <summary>Both hold the same level, XP and currency.</summary>
    public static bool Holds(CharacterResponse stored, CharacterResponse other) =>
        stored.Level == other.Level && stored.Xp == other.Xp && stored.Currency == other.Currency;

    /// <summary>The stored branch, skills and skillbar are the ones sent.</summary>
    public static bool Holds(SkillStateResponse stored, SkillStateRequest sent) =>
        SameSkills(stored.AdvancedClass, stored.Skills, stored.Skillbar, sent.AdvancedClass, sent.Skills, sent.Skillbar);

    /// <summary>Both hold the same branch, skills and skillbar.</summary>
    public static bool Holds(SkillStateResponse stored, SkillStateResponse other) =>
        SameSkills(stored.AdvancedClass, stored.Skills, stored.Skillbar, other.AdvancedClass, other.Skills, other.Skillbar);

    /// <summary>The stored items, chests and generator are the ones sent.</summary>
    public static bool Holds(ItemStateResponse stored, ItemStateRequest sent) =>
        SameItems(stored.Inventory, stored.Equipment, stored.RuneBoard, stored.PendingChests, stored.EnhancementRng,
            sent.Inventory, sent.Equipment, sent.RuneBoard, sent.PendingChests, sent.EnhancementRng);

    /// <summary>Both hold the same items, chests and generator.</summary>
    public static bool Holds(ItemStateResponse stored, ItemStateResponse other) =>
        SameItems(stored.Inventory, stored.Equipment, stored.RuneBoard, stored.PendingChests, stored.EnhancementRng,
            other.Inventory, other.Equipment, other.RuneBoard, other.PendingChests, other.EnhancementRng);

    private static bool SameItems(
        IReadOnlyList<InventorySlotState> inventory, IReadOnlyList<EquipmentSlotState> equipment, IReadOnlyList<RuneBoardSlotState> board,
        IReadOnlyList<ChestState> chests, RngState? rng,
        IReadOnlyList<InventorySlotState> otherInventory, IReadOnlyList<EquipmentSlotState> otherEquipment, IReadOnlyList<RuneBoardSlotState> otherBoard,
        IReadOnlyList<ChestState> otherChests, RngState? otherRng) =>
        Equals(rng, otherRng)
        && inventory.OrderBy(s => s.Slot).SequenceEqual(otherInventory.OrderBy(s => s.Slot))
        && equipment.OrderBy(s => s.Slot, StringComparer.Ordinal).SequenceEqual(otherEquipment.OrderBy(s => s.Slot, StringComparer.Ordinal))
        && board.OrderBy(s => s.Slot).SequenceEqual(otherBoard.OrderBy(s => s.Slot))
        && chests.Count == otherChests.Count
        && chests.Zip(otherChests).All(p => p.First.Contents.SequenceEqual(p.Second.Contents));

    private static bool SameSkills(
        AdvancedBranch? branch, IReadOnlyList<LearnedSkillState> skills, IReadOnlyList<SkillbarSlot> bar,
        AdvancedBranch? otherBranch, IReadOnlyList<LearnedSkillState> otherSkills, IReadOnlyList<SkillbarSlot> otherBar) =>
        branch == otherBranch
        && Sorted(skills).SequenceEqual(Sorted(otherSkills), SkillComparer.Instance)
        && SortedSlots(bar).SequenceEqual(SortedSlots(otherBar));

    private static IEnumerable<LearnedSkillState> Sorted(IEnumerable<LearnedSkillState> skills) =>
        skills.OrderBy(s => s.SkillId, StringComparer.Ordinal).ThenBy(s => s.Rank);

    private static IEnumerable<SkillbarSlot> SortedSlots(IEnumerable<SkillbarSlot> slots) =>
        slots.OrderBy(s => s.Slot).ThenBy(s => s.SkillId, StringComparer.Ordinal);

    // Same id and rank, and the same modifiers in any order; compared field by field, never through joined strings.
    private sealed class SkillComparer : IEqualityComparer<LearnedSkillState>
    {
        public static readonly SkillComparer Instance = new();

        public bool Equals(LearnedSkillState? a, LearnedSkillState? b) =>
            a is not null && b is not null && string.Equals(a.SkillId, b.SkillId, StringComparison.Ordinal) && a.Rank == b.Rank
            && a.Modifiers.Order(StringComparer.Ordinal).SequenceEqual(b.Modifiers.Order(StringComparer.Ordinal), StringComparer.Ordinal);

        public int GetHashCode(LearnedSkillState s) => s.Rank;
    }
}
