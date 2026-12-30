using Ashgate.Online.Sessions;

namespace Ashgate.Online.Tests.Sessions;

/// <summary>The travels' legs between the town and a dungeon: counted across travels, afresh once the player settled in a scene.</summary>
public class TravelLegsTests
{
    private const long Settle = 3600;

    [Fact]
    public void A_dungeon_that_drops_the_player_each_time_it_enters_stops_the_bounce_at_the_maximum_across_travels()
    {
        var legs = new TravelLegs(4);
        long tick = 100;
        var taken = 0;
        // Each bounce: a travel to the dungeon (the town routed it), the dungeon entered, its connection closed soon after, a new
        // travel to town (a new node each time), the town routes it back.
        for (var bounce = 0; bounce < 10; bounce++)
        {
            if (!legs.TryLeg(tick, Settle)) break;
            taken++;
            legs.Entered(tick += 60);
            tick += 300;
        }

        Assert.Equal(4, taken);
        Assert.False(legs.TryLeg(tick, Settle));
    }

    [Fact]
    public void A_chosen_trip_starts_the_count_afresh_and_a_bounce_after_it_still_stops_at_the_maximum()
    {
        var legs = new TravelLegs(4);
        long tick = 0;
        for (var i = 0; i < 4; i++)
        {
            Assert.True(legs.TryLeg(tick += 60, Settle));
            legs.Entered(tick += 60);
        }

        // The player starts a run (the town's handoff) well within the settle time: chosen, so the count starts afresh.
        legs.Reset();
        legs.Entered(tick += 60);
        for (var i = 0; i < 4; i++)
        {
            Assert.True(legs.TryLeg(tick += 60, Settle));
            legs.Entered(tick += 60);
        }
        Assert.False(legs.TryLeg(tick + 60, Settle));
    }

    [Fact]
    public void A_player_settled_in_a_scene_for_the_settle_time_counts_its_next_travel_afresh()
    {
        var legs = new TravelLegs(4);
        for (var i = 0; i < 4; i++)
        {
            Assert.True(legs.TryLeg(i * 100, Settle));
            legs.Entered(i * 100 + 50);
        }
        legs.Entered(1000);

        Assert.False(legs.TryLeg(1000 + Settle - 1, Settle));
        legs.Entered(2000);
        Assert.True(legs.TryLeg(2000 + Settle, Settle));
        Assert.Equal(1, legs.Taken);
    }

    [Fact]
    public void Legs_within_one_travel_never_count_afresh_and_leaving_the_world_does()
    {
        var legs = new TravelLegs(2);
        legs.Entered(0);
        Assert.True(legs.TryLeg(Settle * 2, Settle));
        // A leg turned within the travel (no scene entered since): still counted.
        Assert.True(legs.TryLeg(Settle * 5, Settle));
        Assert.False(legs.TryLeg(Settle * 9, Settle));

        legs.Reset();
        Assert.True(legs.TryLeg(Settle * 9, Settle));
    }
}
