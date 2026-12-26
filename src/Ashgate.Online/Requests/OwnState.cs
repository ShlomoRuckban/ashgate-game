using Ashgate.Combat.Items;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Requests;

/// <summary>
/// The client's side of <see cref="PlayerStateMessages"/>: the player's own state as the server sent it, put into the client's
/// session holders for display. Nothing here decides an outcome; the server's next state message replaces it.
/// </summary>
public static class OwnState
{
    /// <summary>
    /// The sent items as a stored record for the client's own item session: every bag, worn and rune board slot as sent. No
    /// chests (a client is sent only their count) and no enhancement generator (never sent).
    /// </summary>
    public static StoredItems ToStored(ItemStateMessage state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new StoredItems(
            [.. state.Bag.Select(s => new StoredSlot(s.Slot, s.Item))],
            [.. state.Equipment.Select(w => new StoredWorn(w.Slot, w.Item))],
            [.. state.Runes.Select(s => new StoredSlot(s.Slot, s.Item))],
            [],
            null);
    }

    /// <summary>The first id the client's item session can start at so that every sent item keeps its id (1 with no items).</summary>
    public static long NextIdAbove(ItemStateMessage state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var max = state.Bag.Select(s => s.Item.Id)
            .Concat(state.Equipment.Select(w => w.Item.Id))
            .Concat(state.Runes.Select(s => s.Item.Id))
            .DefaultIfEmpty(0)
            .Max();
        return Math.Clamp(max + 1, 1, ItemIdAuthority.MaxNext);
    }

    /// <summary>
    /// Puts the sent level and EXP, branch, learned skills and skillbar into a player's fresh holders. Returns a line for each
    /// part the client's data couldn't take (another data version would be refused at the handshake, so these are unexpected).
    /// </summary>
    public static IReadOnlyList<string> ApplySkills(SkillStateMessage state, LevelProgress level, SkillTree tree, Skillbar bar)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(bar);
        var lines = new List<string>();
        level.SetLevel(state.Level, state.Exp);
        if (level.Level != state.Level || level.Exp != state.Exp)
            lines.Add($"level {state.Level} with {state.Exp} EXP shows as level {level.Level} with {level.Exp} EXP on this client's level curve");
        var refused = tree.Restore(state.Branch, state.Learned.Select(l => new LearnedSkill(l.SkillId, l.Rank, l.Modifiers)), state.Level);
        foreach (var (skill, reason) in refused) lines.Add($"skill {skill.SkillId} rank {skill.Rank} not shown: {reason}");
        for (var slot = 1; slot <= state.Skillbar.Count && slot <= Skillbar.SlotCount; slot++)
        {
            if (state.Skillbar[slot - 1] is not { } id) continue;
            if (bar.Assign(slot, id) is var result and not SkillbarResult.Done) lines.Add($"skillbar slot {slot} ('{id}') not shown: {result}");
        }
        return lines;
    }
}
