using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;
using SkillbarRules = Ashgate.Combat.Skills.Skillbar;

namespace Ashgate.Online.Requests;

/// <summary>The state messages a client is sent of its own player, built from the server's <see cref="ServerPlayer"/>.</summary>
public static class PlayerStateMessages
{
    /// <summary>
    /// The player's items with the backend's player blanking (assumption 19): bag, worn gear and rune board, each item marked
    /// when it is a loaded one that doesn't fit the current data, and the pending chests as a count only, never their contents;
    /// nothing of the enhancement generator. Items kept aside past the data's slots (<c>Outside</c>) are sent as a count only.
    /// An unusable item the wire can't carry as stored (an empty or too long definition id, a count below 1, a level out of
    /// range) is sent as <see cref="WireSafe"/> makes it, so one such row can't stop the whole state from being sent.
    /// </summary>
    public static ItemStateMessage Items(ServerPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var items = player.Items;
        var bag = new List<SlotItem>();
        for (var i = 0; i < items.Inventory.Slots.Count; i++)
            if (items.Inventory.Slots[i] is { } item) bag.Add(new SlotItem(i, WireSafe(item), items.Inventory.IsUnusable(i)));
        var worn = new List<WornItem>();
        foreach (var slot in items.Equipment.SlotIds)
            if (items.Equipment.In(slot) is { } item) worn.Add(new WornItem(slot, WireSafe(item), items.Equipment.IsUnusable(slot)));
        var runes = new List<SlotItem>();
        for (var i = 0; i < items.RuneBoard.Slots.Count; i++)
            if (items.RuneBoard.Slots[i] is { } item) runes.Add(new SlotItem(i, WireSafe(item), items.RuneBoard.IsUnusable(i)));
        var keptAside = items.Inventory.Outside.Count + items.Equipment.Outside.Count + items.RuneBoard.Outside.Count;
        return new ItemStateMessage(player.Revision, bag, worn, runes, items.PendingChests.Chests.Count, Math.Min(keptAside, ushort.MaxValue));
    }

    /// <summary>The definition id sent for a stored item whose own id the wire can't carry (shown as an unknown item).</summary>
    public const string UnsendableDefinitionId = "?";

    /// <summary>
    /// <paramref name="item"/> as the wire can carry it: unchanged when it can, else with the definition id
    /// <see cref="UnsendableDefinitionId"/>, the count at least 1 and the level clamped into range (only stored items the data
    /// can't use are ever like this; the stored item itself is unchanged).
    /// </summary>
    public static ItemInstance WireSafe(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var idFits = item.DefinitionId is { Length: > 0 } id && System.Text.Encoding.UTF8.GetByteCount(id) <= ItemWire.MaxIdBytes;
        var fits = idFits && Enum.IsDefined(item.Rarity) && item.Level is >= 0 and <= EnhancementTuning.MaxMaxLevel && item.Count >= 1;
        if (fits) return item;
        return item with
        {
            DefinitionId = idFits ? item.DefinitionId : UnsendableDefinitionId,
            Rarity = Enum.IsDefined(item.Rarity) ? item.Rarity : Rarity.Common,
            Level = Math.Clamp(item.Level, 0, EnhancementTuning.MaxMaxLevel),
            Count = Math.Max(1, item.Count),
        };
    }

    /// <summary>
    /// The player's level, EXP and skill state: points spent, branch, learned skills (sorted by id), the skillbar, and the
    /// points kept rows hold: each skill the tree knows by id (sorted), the rest summed.
    /// </summary>
    public static SkillStateMessage Skills(ServerPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var tree = player.Tree;
        var learned = tree.Learned
            .OrderBy(l => l.SkillId, StringComparer.Ordinal)
            .Select(l => new LearnedSkillView(l.SkillId, l.Rank, l.Modifiers))
            .ToList();
        var bar = Enumerable.Range(1, SkillbarRules.SlotCount).Select(player.Bar.SkillAt).ToList();
        var inTree = tree.Data.Entries.Select(e => e.SkillId).ToHashSet(StringComparer.Ordinal);
        var held = tree.Reserved.Where(r => r.Value > 0 && inTree.Contains(r.Key))
            .OrderBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => new HeldPoints(r.Key, r.Value))
            .ToList();
        // ReservedPoints is capped, so the rest is what the cap leaves after the known skills' shares.
        var other = (int)Math.Max(0L, tree.ReservedPoints - held.Sum(h => (long)h.Points));
        return new SkillStateMessage(player.Revision, player.Level.Level, player.Level.Exp, tree.PointsSpent, tree.Branch, learned, bar, held, other);
    }
}
