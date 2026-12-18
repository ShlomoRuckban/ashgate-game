using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Tests.Loot;

/// <summary>The seeded loot generator and its seed mixing (design.md, Architecture: the server decides loot).</summary>
public class LootRngTests
{
    [Fact]
    public void The_mixing_step_is_splitmix64()
    {
        // SplitMix64's published first output from state 0.
        Assert.Equal(0xE220A8397B1DCDAFUL, LootRng.Mix(0));
    }

    [Fact]
    public void One_seed_gives_a_pinned_sequence_every_time()
    {
        ulong[] pinned = [0xB3F2AF6D0FC710C5, 0x853B559647364CEA, 0x92F89756082A4514, 0x642E1C7BC266A3A7, 0xB27A48E29A233673];
        for (var run = 0; run < 2; run++)
        {
            var rng = new LootRng(1);
            Assert.Equal(pinned, pinned.Select(_ => rng.NextUInt64()));
        }
    }

    [Fact]
    public void A_copied_state_continues_identically_and_the_copy_does_not_move_the_original()
    {
        var rng = new LootRng(42);
        for (var i = 0; i < 10; i++) rng.NextUInt64();
        var saved = rng.State;
        var copy = rng.Copy();
        var loaded = new LootRng(saved);
        var expected = Enumerable.Range(0, 20).Select(_ => rng.NextUInt64()).ToArray();
        Assert.Equal(expected, Enumerable.Range(0, 20).Select(_ => copy.NextUInt64()));
        Assert.Equal(expected, Enumerable.Range(0, 20).Select(_ => loaded.NextUInt64()));
    }

    [Fact]
    public void An_all_zero_saved_state_starts_from_seed_zero()
    {
        var rng = new LootRng(default(LootRngState));
        Assert.Equal(new LootRng(0).State, rng.State);
        Assert.NotEqual(0UL, rng.NextUInt64());
    }

    [Theory]
    [InlineData(3, 5)]
    [InlineData(-2, 2)]
    [InlineData(7, 7)]
    [InlineData(0, 1)]
    public void Ranges_are_inclusive_and_never_leave_their_bounds(int min, int max)
    {
        var rng = new LootRng(7);
        var seen = new HashSet<int>();
        for (var i = 0; i < 20_000; i++)
        {
            var value = rng.Next(min, max);
            Assert.InRange(value, min, max);
            seen.Add(value);
        }
        Assert.Equal(Enumerable.Range(min, max - min + 1), seen.Order());
    }

    [Fact]
    public void The_widest_range_stays_in_bounds_and_reaches_both_halves()
    {
        var rng = new LootRng(9);
        bool low = false, high = false;
        for (var i = 0; i < 1000; i++)
        {
            var value = rng.Next(int.MinValue, int.MaxValue);
            low |= value < 0;
            high |= value >= 0;
        }
        Assert.True(low && high);
    }

    [Fact]
    public void A_range_has_no_modulo_bias()
    {
        // With 3 * 2^62 values a plain modulo would land in the lowest third half the time instead of a third.
        var rng = new LootRng(11);
        const ulong count = 3UL << 62;
        const int draws = 30_000;
        var low = 0;
        for (var i = 0; i < draws; i++)
        {
            var value = rng.NextBelow(count);
            Assert.True(value < count);
            if (value < 1UL << 62) low++;
        }
        Assert.InRange(low / (double)draws, 1 / 3.0 - 0.02, 1 / 3.0 + 0.02);
        Assert.Throws<ArgumentOutOfRangeException>(() => rng.NextBelow(0));
    }

    [Fact]
    public void Weighted_picks_follow_their_shares_and_skip_weights_of_zero_or_less()
    {
        var rng = new LootRng(3);
        int[] weights = [1, 0, 3, -5, 4];
        var counts = new int[weights.Length];
        const int draws = 100_000;
        for (var i = 0; i < draws; i++) counts[rng.PickWeighted(weights)]++;
        Assert.Equal(0, counts[1]);
        Assert.Equal(0, counts[3]);
        Assert.InRange(counts[0] / (double)draws, 0.125 - 0.01, 0.125 + 0.01);
        Assert.InRange(counts[2] / (double)draws, 0.375 - 0.01, 0.375 + 0.01);
        Assert.InRange(counts[4] / (double)draws, 0.5 - 0.01, 0.5 + 0.01);
        Assert.Equal(-1, rng.PickWeighted([0, -1]));
        Assert.Equal(-1, rng.PickWeighted([]));
    }

    [Fact]
    public void Run_seed_1_and_player_1_give_a_pinned_seed_and_first_value()
    {
        var seed = LootRng.Derive(1, 1);
        Assert.Equal(0x86D6FD953217AE03UL, seed);
        Assert.Equal(0xB797DE902293AD79UL, new LootRng(seed).NextUInt64());
    }

    [Fact]
    public void Two_players_under_one_seed_get_different_streams()
    {
        var one = new LootRng(LootRng.Derive(1, 1));
        var two = new LootRng(LootRng.Derive(1, 2));
        var a = Enumerable.Range(0, 8).Select(_ => one.NextUInt64()).ToArray();
        var b = Enumerable.Range(0, 8).Select(_ => two.NextUInt64()).ToArray();
        Assert.Empty(a.Intersect(b));
    }

    [Fact]
    public void Seed_1_with_player_2_differs_from_seed_2_with_player_1()
    {
        Assert.Equal(0xBCD9DBB49673066BUL, LootRng.Derive(1, 2));
        Assert.Equal(0xE06DD043328BD285UL, LootRng.Derive(2, 1));
    }
}
