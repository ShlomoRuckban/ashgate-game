using System.Text.RegularExpressions;
using Ashgate.BackendClient;

namespace Ashgate.Online.Storage;

/// <summary>
/// The backend's write limits for a character's skill and item state (ashgate-backend <c>SkillLimits</c> and <c>ItemLimits</c>,
/// on its <c>dev</c> at 7c18fe2), which a write past them is refused with 400. The game's records and the in-memory store read
/// them from here.
/// </summary>
public static partial class BackendLimits
{
    /// <summary>The level an advanced class needs (the backend's <c>CharacterLimits.AdvancedClassLevel</c>).</summary>
    public const int AdvancedClassLevel = 10;
    public const int MaxLevel = 20;
    public const int MaxSkills = 64;
    public const int SkillbarSlots = 9;
    public const int MaxRank = 10;
    public const int IdMaxLength = 64;
    public const int InventorySlots = 500;
    public const int RuneBoardSlots = 100;
    public const int MaxEquipmentSlots = 32;
    public const int MaxEquipmentSlotLength = 32;
    public const int MaxItemLevel = 20;
    public const int MaxCount = 9999;
    public const long MaxItemId = (1L << 53) - 1;
    public const int MaxChestRows = InventorySlots;

    [GeneratedRegex(@"^(?![rh]\d+(\.|$))[a-z0-9_]+(\.(?![rh]\d+(\.|$))[a-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SkillIdPattern();

    [GeneratedRegex(@"^(?![rh]\d+$)[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ModifierIdPattern();

    [GeneratedRegex(@"^[a-z0-9_]+(\.[a-z0-9_]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex DefinitionIdPattern();

    [GeneratedRegex("^[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EquipmentSlotPattern();

    public static bool IsSkillId(string? id) => id is { Length: > 0 and <= IdMaxLength } && SkillIdPattern().IsMatch(id);

    public static bool IsModifierId(string? id) => id is { Length: > 0 and <= IdMaxLength } && ModifierIdPattern().IsMatch(id);

    public static bool IsDefinitionId(string? id) => id is { Length: > 0 and <= IdMaxLength } && DefinitionIdPattern().IsMatch(id);

    public static bool IsEquipmentSlot(string? slot) => slot is { Length: > 0 and <= MaxEquipmentSlotLength } && EquipmentSlotPattern().IsMatch(slot);

    /// <summary>Why the backend would refuse this skill write with 400, or null. The level rule needs the stored level, so the store checks it.</summary>
    public static string? SkillErrors(SkillStateRequest s)
    {
        if (s.Skills is null || s.Skillbar is null) return "a list is missing";
        if (s.Skills.Count > MaxSkills) return $"at most {MaxSkills} learned skills";
        if (s.Skills.Any(k => k is null || k.Modifiers is null)) return "a skill entry is missing";
        if (s.Skills.Any(k => !IsSkillId(k.SkillId))) return "a skill id doesn't match the backend's pattern";
        if (s.Skills.Select(k => k.SkillId).Distinct(StringComparer.Ordinal).Count() != s.Skills.Count) return "a skill is listed twice";
        if (s.Skills.Any(k => k.Rank is < 1 or > MaxRank)) return $"rank must be 1 to {MaxRank}";
        if (s.Skills.Any(k => k.Modifiers.Count > Math.Clamp(k.Rank, 1, MaxRank) - 1)) return "more modifiers than the rank allows";
        if (s.Skills.Any(k => k.Modifiers.Any(m => !IsModifierId(m)))) return "a modifier id doesn't match the backend's pattern";
        if (s.Skills.Any(k => k.Modifiers.Distinct(StringComparer.Ordinal).Count() != k.Modifiers.Count)) return "a modifier is listed twice";
        if (s.Skillbar.Count > SkillbarSlots) return $"at most {SkillbarSlots} filled slots";
        if (s.Skillbar.Any(b => b is null)) return "a skillbar entry is missing";
        if (s.Skillbar.Any(b => b.Slot is < 1 or > SkillbarSlots)) return $"skillbar slots are 1 to {SkillbarSlots}";
        if (s.Skillbar.Select(b => b.Slot).Distinct().Count() != s.Skillbar.Count) return "a skillbar slot is listed twice";
        var learned = s.Skills.Select(k => k.SkillId).ToHashSet(StringComparer.Ordinal);
        if (s.Skillbar.Any(b => b.SkillId is null || !learned.Contains(b.SkillId))) return "a skillbar entry isn't a learned skill";
        if (s.Skillbar.Select(b => b.SkillId).Distinct(StringComparer.Ordinal).Count() != s.Skillbar.Count) return "a skill is in more than one slot";
        return null;
    }

    /// <summary>Why the backend would refuse this item write with 400, or null. The pending-chest cap needs the stored count, so the store checks it.</summary>
    public static string? ItemErrors(ItemStateRequest s)
    {
        if (s.Inventory is null || s.Equipment is null || s.RuneBoard is null || s.PendingChests is null) return "a list is missing";
        if (s.Inventory.Any(e => e?.Item is null) || s.Equipment.Any(e => e?.Item is null) || s.RuneBoard.Any(e => e?.Item is null))
            return "an entry is missing";
        if (s.Inventory.Count > InventorySlots || s.Inventory.Any(e => e.Slot is < 0 or >= InventorySlots) || s.Inventory.Select(e => e.Slot).Distinct().Count() != s.Inventory.Count)
            return $"inventory slots are 0 to {InventorySlots - 1}, each listed once";
        if (s.Equipment.Count > MaxEquipmentSlots) return $"at most {MaxEquipmentSlots} worn items";
        if (s.Equipment.Any(e => !IsEquipmentSlot(e.Slot)) || s.Equipment.Select(e => e.Slot).Distinct(StringComparer.Ordinal).Count() != s.Equipment.Count)
            return $"equipment slot ids are a-z, 0-9 and '_', at most {MaxEquipmentSlotLength} characters, each listed once";
        if (s.RuneBoard.Count > RuneBoardSlots || s.RuneBoard.Any(e => e.Slot is < 0 or >= RuneBoardSlots) || s.RuneBoard.Select(e => e.Slot).Distinct().Count() != s.RuneBoard.Count)
            return $"rune board slots are 0 to {RuneBoardSlots - 1}, each listed once";
        var items = s.Inventory.Select(e => e.Item).Concat(s.Equipment.Select(e => e.Item)).Concat(s.RuneBoard.Select(e => e.Item)).ToList();
        if (items.Any(i => i.Id is < 1 or > MaxItemId)) return $"item ids are 1 to {MaxItemId}";
        if (items.Select(i => i.Id).Distinct().Count() != items.Count) return "an item id is held twice";
        if (items.Any(i => !IsDefinitionId(i.DefinitionId))) return "an item's definition id doesn't match the backend's pattern";
        if (items.Any(i => i.Level is < 0 or > MaxItemLevel || i.Count is < 1 or > MaxCount)) return "an item's level or count is out of range";
        if (s.RuneBoard.Any(e => e.Item.Level != 0)) return "a rune has no enhancement level";
        if (s.Equipment.Any(e => e.Item.Count != 1) || s.RuneBoard.Any(e => e.Item.Count != 1)) return "worn gear and placed runes are single items: count 1";
        if (s.PendingChests.Any(c => c?.Contents is null || c.Contents.Count is 0 or > MaxChestRows
                || c.Contents.Any(r => r is null || !IsDefinitionId(r.DefinitionId) || r.Count is < 1 or > MaxCount)))
            return $"a chest holds 1 to {MaxChestRows} rows of a known id shape and count";
        if (s.EnhancementRng is { } rng && new[] { rng.S0, rng.S1, rng.S2, rng.S3 }.Count(w => w != 0) < 2)
            return "a generator state needs at least two non-zero words";
        return null;
    }
}
