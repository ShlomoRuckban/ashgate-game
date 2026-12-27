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
    /// Puts the sent level and EXP, branch, learned skills, skillbar and held points into a player's fresh holders, so the
    /// tree's points left and its Unlock and Rank up checks are the server's. Returns a line for each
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
        // The server's held points replace what this restore held, so the window offers only what the server allows.
        var inTree = tree.Data.Entries.Select(e => e.SkillId).ToHashSet(StringComparer.Ordinal);
        var held = new Dictionary<string, int>(StringComparer.Ordinal);
        long other = state.HeldOther;
        foreach (var h in state.Held)
        {
            if (inTree.Contains(h.SkillId)) held[h.SkillId] = h.Points;
            else
            {
                other += h.Points;
                lines.Add($"skill {h.SkillId}'s {h.Points} held points counted as held for no skill: the tree has no such skill");
            }
        }
        tree.ShowReserved(held, (int)Math.Min(int.MaxValue, other));
        if (tree.PointsSpent != state.PointsSpent)
            lines.Add($"points spent show as {tree.PointsSpent}, the server's {state.PointsSpent}");
        // Holders showing an earlier state start empty too: the restore above gives every learned skill a new stamp, which empties its slot.
        for (var slot = 1; slot <= state.Skillbar.Count && slot <= Skillbar.SlotCount; slot++)
        {
            if (state.Skillbar[slot - 1] is not { } id) continue;
            if (bar.Assign(slot, id) is var result and not SkillbarResult.Done) lines.Add($"skillbar slot {slot} ('{id}') not shown: {result}");
        }
        return lines;
    }

    /// <summary>
    /// What a request did to the stored rows kept as stored, from the server's skill state before it (<paramref name="before"/>)
    /// and after it: each skill whose held points were in <paramref name="before"/> and are gone (or fewer) now. A gone row whose
    /// skill isn't learned now was let go (its points went to <paramref name="request"/>'s rank, or are free again); one whose
    /// skill is learned now came back at its stored rank, unless <paramref name="request"/> unlocked or ranked up that very
    /// skill, which replaced the stored rank. The rank-up's cost comes out of the let-go rows' points first, in id order.
    /// </summary>
    public static IReadOnlyList<KeptRowChange> KeptRowChanges(SkillStateMessage before, SkillStateMessage after, PlayerRequest request)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(request);
        var heldAfter = after.Held.ToDictionary(h => h.SkillId, h => h.Points, StringComparer.Ordinal);
        var learnedAfter = after.Learned.ToDictionary(l => l.SkillId, l => l.Rank, StringComparer.Ordinal);
        var acted = request switch
        {
            UnlockRequest u => u.SkillId,
            RankUpRequest r => r.SkillId,
            _ => null,
        };
        var cost = Math.Max(0, after.PointsSpent - before.PointsSpent);
        var changes = new List<KeptRowChange>();
        foreach (var held in before.Held.OrderBy(h => h.SkillId, StringComparer.Ordinal))
        {
            var left = heldAfter.GetValueOrDefault(held.SkillId);
            if (left >= held.Points) continue;
            var gone = held.Points - left;
            if (learnedAfter.TryGetValue(held.SkillId, out var rank))
            {
                changes.Add(new KeptRowChange(held.SkillId, held.SkillId == acted ? KeptRowChangeKind.Replaced : KeptRowChangeKind.Restored, held.Points, 0, rank));
                continue;
            }
            var spent = Math.Min(gone, cost);
            cost -= spent;
            changes.Add(new KeptRowChange(held.SkillId, KeptRowChangeKind.LetGo, held.Points, gone - spent, 0));
        }
        return changes;
    }
}

public enum KeptRowChangeKind
{
    /// <summary>A prerequisite's rank (or a branch choice) took the row's held points: the stored row is gone for good.</summary>
    LetGo,

    /// <summary>The row is learned at its stored rank.</summary>
    Restored,

    /// <summary>The player unlocked or ranked up the skill itself, which replaced the stored rank.</summary>
    Replaced,
}

/// <summary>
/// One stored row a request changed: the points it held before, the points of those now free (a let-go row), and the rank
/// learned now (a restored or replaced row).
/// </summary>
public sealed record KeptRowChange(string SkillId, KeptRowChangeKind Kind, int HeldBefore, int Freed, int RankNow);
