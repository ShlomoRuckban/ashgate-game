using Ashgate.Online.Protocol;
using SkillbarRules = Ashgate.Combat.Skills.Skillbar;

namespace Ashgate.Online.Requests;

/// <summary>The state messages a client is sent of its own player, built from the server's <see cref="ServerPlayer"/>.</summary>
public static class PlayerStateMessages
{
    /// <summary>
    /// The player's items with the backend's player blanking (assumption 19): bag, worn gear and rune board, each item marked
    /// when it is a loaded one that doesn't fit the current data, and the pending chests as a count only, never their contents;
    /// nothing of the enhancement generator. Items kept aside past the data's slots (<c>Outside</c>) aren't sent (M8.10b).
    /// </summary>
    public static ItemStateMessage Items(ServerPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var items = player.Items;
        var bag = new List<SlotItem>();
        for (var i = 0; i < items.Inventory.Slots.Count; i++)
            if (items.Inventory.Slots[i] is { } item) bag.Add(new SlotItem(i, item, items.Inventory.IsUnusable(i)));
        var worn = new List<WornItem>();
        foreach (var slot in items.Equipment.SlotIds)
            if (items.Equipment.In(slot) is { } item) worn.Add(new WornItem(slot, item, items.Equipment.IsUnusable(slot)));
        var runes = new List<SlotItem>();
        for (var i = 0; i < items.RuneBoard.Slots.Count; i++)
            if (items.RuneBoard.Slots[i] is { } item) runes.Add(new SlotItem(i, item, items.RuneBoard.IsUnusable(i)));
        return new ItemStateMessage(player.Revision, bag, worn, runes, items.PendingChests.Chests.Count);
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
