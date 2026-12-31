namespace Ashgate.Online.Hits;

/// <summary>One step's hit to resolve: a player's claim on an enemy, or an enemy's held hit on a player (exactly one is set).</summary>
public readonly record struct OrderedHit(ReadyClaim? Claim, ReadyHeldHit? Held)
{
    public long ViewTick => Claim?.ViewTick ?? Held!.ViewTick;
}

/// <summary>
/// The order a server step resolves claims and held hits in (plan M8.6e): by view tick (a claim's view tick, a held hit's impact),
/// so an earlier interrupt voids a later held hit (<see cref="HeldHits.Interrupted"/>) and a death voids later claims. On the same
/// view tick held hits go first: an interrupt must come strictly earlier to void a hit. A player's own claims and the held hits on
/// it are kept in its own-tick order, since its own clock decides between its own action and its own hit (hitstun refuses requests
/// from the hit's own tick on): a claim stamped at or after a held hit's own tick on its player goes after that hit.
/// </summary>
public static class HitOrder
{
    public static IReadOnlyList<OrderedHit> Of(IReadOnlyList<ReadyClaim> claims, IReadOnlyList<ReadyHeldHit> held)
    {
        var order = new List<OrderedHit>(claims.Count + held.Count);
        order.AddRange(held.Select(h => new OrderedHit(null, h)));
        order.AddRange(claims.Select(c => new OrderedHit(c, null)));
        // Stable: within a kind, the order each list came in (both are sorted already).
        var ranked = order.Select((o, i) => (o, i)).OrderBy(x => x.o.ViewTick).ThenBy(x => x.o.Held is null ? 1 : 0).ThenBy(x => x.i)
            .Select(x => x.o).ToList();

        // A claim before a held hit on its player, stamped at or after that hit's own tick, moves just after it.
        for (var i = 0; i < ranked.Count; i++)
        {
            if (ranked[i].Held is not { } h) continue;
            var moved = new List<OrderedHit>();
            for (var j = 0; j < i; j++)
            {
                if (ranked[j].Claim is not { } c || c.PlayerId != h.Hit.PlayerId || c.OwnTick < h.OwnTick) continue;
                moved.Add(ranked[j]);
                ranked.RemoveAt(j--);
                i--;
            }
            if (moved.Count == 0) continue;
            ranked.InsertRange(i + 1, moved);
            i += moved.Count;
        }
        return ranked;
    }
}
