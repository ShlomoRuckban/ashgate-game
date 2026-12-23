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
    public void A_split_costs_its_parent_one_draw_however_much_the_split_is_used()
    {
        var used = new LootRng(5);
        var split = used.Split();
        for (var i = 0; i < 100; i++) split.NextUInt64();
        var unused = new LootRng(5);
        unused.Split();
        Assert.Equal(unused.State, used.State);
        var reference = new LootRng(5);
        var first = reference.NextUInt64();
        Assert.Equal(new LootRng(first).State, new LootRng(5).Split().State);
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
        Assert.True(LootRng.TryRestore(saved, out var loaded));
        var expected = Enumerable.Range(0, 20).Select(_ => rng.NextUInt64()).ToArray();
        Assert.Equal(expected, Enumerable.Range(0, 20).Select(_ => copy.NextUInt64()));
        Assert.Equal(expected, Enumerable.Range(0, 20).Select(_ => loaded.NextUInt64()));
    }

    [Fact]
    public void A_saved_state_with_fewer_than_two_words_set_is_refused_so_the_caller_reseeds()
    {
        Assert.False(LootRng.TryRestore(default, out var rng));
        Assert.Null(rng);
        Assert.False(LootRng.TryRestore(new LootRngState(0, 0, 0, 1), out _));
        Assert.False(LootRng.TryRestore(new LootRngState(5, 0, 0, 0), out _));
        Assert.True(LootRng.TryRestore(new LootRngState(0, 0, 1, 1), out var two));
        Assert.Equal(new LootRngState(0, 0, 1, 1), two.State);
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
    public void One_seed_and_player_give_a_separate_stream_for_each_use()
    {
        var streams = Enum.GetValues<LootStream>();
        var seeds = streams.Select(stream => LootRng.Derive(1, 1, stream)).ToArray();
        Assert.Equal(streams.Length, seeds.Distinct().Count());
        Assert.DoesNotContain(LootRng.Derive(1, 1), seeds);
        var firsts = seeds.Select(seed =>
        {
            var rng = new LootRng(seed);
            return Enumerable.Range(0, 8).Select(_ => rng.NextUInt64()).ToArray();
        }).ToArray();
        for (var a = 0; a < firsts.Length; a++)
            for (var b = a + 1; b < firsts.Length; b++)
                Assert.Empty(firsts[a].Intersect(firsts[b]));
        Assert.NotEqual(LootRng.Derive(1, 1, LootStream.Chest), LootRng.Derive(1, 1, LootStream.Enhancement));
        // The stream and the player stay apart too: player 2's chest seed is not player 1's under another stream.
        Assert.DoesNotContain(LootRng.Derive(1, 2, LootStream.Chest), seeds);
    }

    [Fact]
    public void Stream_seeds_are_pinned()
    {
        Assert.Equal(0x2583EA2F29C3EE56UL, LootRng.Derive(1, 1, LootStream.GroundLoot));
        Assert.Equal(0xF569C07D9AD5AE16UL, LootRng.Derive(1, 1, LootStream.Chest));
        Assert.Equal(0x3853ADEDEA889AD8UL, LootRng.Derive(1, 1, LootStream.Enhancement));
        Assert.Equal(0x693559DC25964CDFUL, LootRng.Derive(1, 1, LootStream.Session));
    }

    [Fact]
    public void Shared_ground_loot_uses_player_id_zero_and_differs_from_every_player()
    {
        var shared = LootRng.Derive(1, LootRng.SharedPlayerId, LootStream.GroundLoot);
        Assert.Equal(0xAC6BCB842FC7ADE0UL, shared);
        for (long player = 1; player <= 4; player++) Assert.NotEqual(shared, LootRng.Derive(1, player, LootStream.GroundLoot));
        Assert.NotEqual(shared, LootRng.Derive(1, LootRng.SharedPlayerId, LootStream.Session));
    }

    [Fact]
    public void Seed_1_with_player_2_differs_from_seed_2_with_player_1()
    {
        Assert.Equal(0xBCD9DBB49673066BUL, LootRng.Derive(1, 2));
        Assert.Equal(0xE06DD043328BD285UL, LootRng.Derive(2, 1));
    }
}
