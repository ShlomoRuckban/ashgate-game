using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Loot;

/// <summary>What one settled press did: its verdict and, on <see cref="PickupVerdict.Took"/>, the drop as it was and how many went into the bag.</summary>
public sealed record PickupOutcome(PickupPress Press, PickupVerdict Verdict, GroundDrop? From = null, int Taken = 0)
{
    /// <summary>The answer the presser is sent; it carries the own tick the client sent (<see cref="PickupPress.SentOwnTick"/>).</summary>
    public PickUpResultMessage ToMessage() =>
        new(Press.SentOwnTick, Verdict, Verdict == PickupVerdict.Took ? From!.Id : 0, Verdict == PickupVerdict.Took ? Taken : 0);
}

/// <summary>
/// Settles one view tick's presses on the server's floor (plan assumption 16) through <see cref="GroundLoot.Claim"/>, so the
/// M6.2a order decides: each press measured from the server's pose of the player at its own tick. Before the order, the
/// claim checks name the drops each press may take at all (<see cref="GroundClaim.CanTake"/>):
/// <list type="bullet">
/// <item>landed by the press's view tick (a drop whose <c>LandedTick</c> is later is refused for it);</item>
/// <item>not the presser's own thrown item (it stays in the thrower's reserved slot until someone else takes it);</item>
/// <item>another player's thrown item only whole, so the thrower's reserved slot is released in one piece;</item>
/// <item>no material whose kind the presser holds in a frozen stack (a merge would change a frozen item: #266); a thrown
/// item's reserved slot doesn't count, since nothing merges into it (<see cref="ServerPlayer.IsReservedForThrow"/>);</item>
/// <item>with no item id left, only a take needing none (whole, and not renamed on arrival; #266).</item>
/// </list>
/// A frozen player (leaving) takes nothing. A taken thrown item is handed to <see cref="ThrownItems.Taken"/>.
/// Cost: per press one pass over the floor's drops, plus the claim's own order and takes (estimate, unmeasured).
/// </summary>
public static class PickupSettle
{
    /// <summary>The verdict for a press <see cref="PickupClaims.Add"/> refused, or null when it is waiting.</summary>
    public static PickupVerdict? Refused(PressTaken taken) => taken switch
    {
        PressTaken.Added or PressTaken.Replaced => null,
        PressTaken.Duplicate => PickupVerdict.Duplicate,
        PressTaken.Late => PickupVerdict.Late,
        PressTaken.TooMany => PickupVerdict.TooMany,
        _ => throw new ArgumentOutOfRangeException(nameof(taken), taken, null),
    };

    /// <summary>
    /// The answers to send at once for <paramref name="press"/>, which <see cref="PickupClaims.Add"/> answered with
    /// <paramref name="answer"/>: the press itself when it was refused, or the press it pushed out
    /// (<see cref="PressAnswer.Dropped"/>) as <see cref="PickupVerdict.Duplicate"/>. Empty when nothing is answered yet.
    /// </summary>
    public static IReadOnlyList<PickupOutcome> AnswerNow(PickupPress press, PressAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(press);
        if (answer.Dropped is { } dropped) return [new PickupOutcome(dropped, PickupVerdict.Duplicate)];
        return Refused(answer.Taken) is { } verdict ? [new PickupOutcome(press, verdict)] : [];
    }

    /// <summary>The answers for presses voided by a leave or a drop.</summary>
    public static IReadOnlyList<PickupOutcome> Voided(IEnumerable<PickupPress> presses) => [.. presses.Select(p => new PickupOutcome(p, PickupVerdict.Voided))];

    private enum Why
    {
        None,
        NotLanded,
        OwnThrow,
        ThrownNeedsRoom,
        FrozenStack,
        NoItemIds,
    }

    /// <summary>
    /// Settles <paramref name="claims"/> on <paramref name="floor"/>. <paramref name="players"/> finds a presser's server
    /// state (null: gone, voided); <paramref name="session"/> is the floor's item session (whose ids and holders the floor uses).
    /// </summary>
    /// <returns>One outcome per press, in the presses' order.</returns>
    public static IReadOnlyList<PickupOutcome> Settle(GroundLoot floor, SettledClaims claims, Func<long, ServerPlayer?> players, ItemSession session,
        ThrownItems? thrown = null)
    {
        ArgumentNullException.ThrowIfNull(floor);
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(session);
        if (thrown is not null && !ReferenceEquals(thrown.Floor, floor)) throw new ArgumentException("the thrown items belong to another floor", nameof(thrown));

        var outcomes = new Dictionary<PickupPress, PickupOutcome>(ReferenceEqualityComparer.Instance);
        var reasons = new Dictionary<long, List<Why>>();
        var groundClaims = new List<GroundClaim>();
        var thrownOnFloor = new HashSet<long>();
        foreach (var press in claims.Presses)
        {
            if (players(press.PlayerId) is not { } player)
            {
                outcomes[press] = new PickupOutcome(press, PickupVerdict.Voided);
                continue;
            }
            if (player.PlayerFreeze != FreezeReason.None)
            {
                outcomes[press] = new PickupOutcome(press, PickupVerdict.PlayerFrozen);
                continue;
            }
            var inRange = floor.Drops.Where(d => floor.InRange(press.Pose, d)).ToList();
            if (inRange.Count == 0)
            {
                outcomes[press] = new PickupOutcome(press, PickupVerdict.OutOfRange);
                continue;
            }
            if (inRange.All(d => d.LandedTick > press.ViewTick))
            {
                outcomes[press] = new PickupOutcome(press, PickupVerdict.NotLanded);
                continue;
            }
            var frozenKinds = player.Items.Inventory.Slots
                .Where(s => s is not null && player.ItemFreeze(s.Id) != FreezeReason.None && !player.IsReservedForThrow(s.Id))
                .Select(s => s!.DefinitionId).ToHashSet(StringComparer.Ordinal);
            Why Check(GroundDrop drop) => Reason(floor, session, thrown, player, press, frozenKinds, drop);
            reasons[press.PlayerId] = [.. inRange.Select(Check)];
            groundClaims.Add(new GroundClaim(press.PlayerId, player.Items.Inventory, press.Pose) { CanTake = d => Check(d) == Why.None });
            foreach (var drop in inRange)
                if (thrown?.IsOnFloor(drop.Id) == true) thrownOnFloor.Add(drop.Id);
        }

        foreach (var result in floor.Claim(claims.Tick, groundClaims))
        {
            var press = claims.Presses.First(p => p.PlayerId == result.PlayerId && !outcomes.ContainsKey(p));
            if (result.Result == ClaimResult.Took)
            {
                if (thrownOnFloor.Contains(result.From!.Id)) thrown!.Taken(result.From.Id, result.PlayerId);
                outcomes[press] = new PickupOutcome(press, PickupVerdict.Took, result.From, result.Taken);
                continue;
            }
            var why = reasons[result.PlayerId];
            var verdict = result.Result == ClaimResult.Full || why.Contains(Why.ThrownNeedsRoom) ? PickupVerdict.InventoryFull
                : why.Contains(Why.NoItemIds) ? PickupVerdict.NoItemIds
                : PickupVerdict.Nothing;
            outcomes[press] = new PickupOutcome(press, verdict);
        }
        return [.. claims.Presses.Select(p => outcomes[p])];
    }

    private static Why Reason(GroundLoot floor, ItemSession session, ThrownItems? thrown, ServerPlayer player, PickupPress press,
        HashSet<string> frozenKinds, GroundDrop drop)
    {
        if (drop.LandedTick > press.ViewTick) return Why.NotLanded;
        var item = drop.Item;
        var bag = player.Items.Inventory;
        var reserved = thrown?.Of(drop.Id) is { Stage: ThrowStage.OnFloor } t ? t : null;
        if (reserved is not null && reserved.ThrowerId == player.PlayerId) return Why.OwnThrow;
        if (frozenKinds.Contains(item.DefinitionId) && floor.Catalog.TryGet(item.DefinitionId, out var definition) && definition.Kind == ItemKind.Material)
            return Why.FrozenStack;
        var whole = reserved is not null || floor.Ids.IsExhausted ? bag.RoomFor(item) >= item.Count : true;
        if (reserved is not null && !whole) return Why.ThrownNeedsRoom;
        if (floor.Ids.IsExhausted && (!whole || session.HolderOtherThan(player.PlayerId, item.Id, reserved?.ThrowerId) is not null)) return Why.NoItemIds;
        return Why.None;
    }
}
