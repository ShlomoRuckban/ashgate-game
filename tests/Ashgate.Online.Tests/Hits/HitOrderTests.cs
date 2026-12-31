using System.Numerics;
using Ashgate.Combat.Damage;
using Ashgate.Online.Hits;

namespace Ashgate.Online.Tests.Hits;

public class HitOrderTests
{
    private static readonly EnemyRef Grunt = new(0, 1);

    private static ReadyClaim Claim(long player, long view, long own) =>
        new(player, 1, 990, 0, "l1", Grunt, own, view, TargetPosture.Upright, TargetPosture.Upright, default);

    private static ReadyHeldHit Held(long id, long player, long impact, long own) =>
        new(id, new EnemyHitOnPlayer(player, Grunt, "grunt.swing", impact, impact - 20, Vector2.Zero), own, false, false);

    private static string Names(IReadOnlyList<OrderedHit> order) =>
        string.Join(" ", order.Select(o => o.Claim is { } c ? $"c{c.PlayerId}@{c.ViewTick}" : $"h{o.Held!.Id}@{o.Held.ViewTick}"));

    [Fact]
    public void Claims_and_held_hits_go_by_view_tick_with_held_hits_first_on_the_same_tick()
    {
        var order = HitOrder.Of([Claim(2, 100, 106), Claim(2, 104, 110)], [Held(1, 1, 102, 108), Held(2, 1, 100, 106)]);
        Assert.Equal("h2@100 c2@100 h1@102 c2@104", Names(order));
    }

    [Fact]
    public void A_claim_stamped_at_or_after_a_held_hits_own_tick_on_its_player_goes_after_that_hit()
    {
        // The player's own claim has an earlier view tick but a later own tick than the hit on it: its own clock decides.
        var order = HitOrder.Of([Claim(1, 99, 110), Claim(1, 98, 104), Claim(2, 99, 110)], [Held(1, 1, 100, 108)]);
        Assert.Equal("c1@98 c2@99 h1@100 c1@99", Names(order));
    }

    [Fact]
    public void Empty_lists_give_an_empty_order()
    {
        Assert.Empty(HitOrder.Of([], []));
        Assert.Equal(100, Assert.Single(HitOrder.Of([], [Held(1, 1, 100, 100)])).ViewTick);
    }
}
