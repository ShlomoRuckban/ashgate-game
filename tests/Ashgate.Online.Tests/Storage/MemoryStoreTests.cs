using Ashgate.BackendClient;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Storage;

/// <summary>The in-memory store's item-write limits, held to what the backend's item endpoint accepts.</summary>
public class MemoryStoreTests
{
    private static ChestState Chest() => new([new ChestItemState("material.test_ore", Rarity.Common, 1)]);

    // The client's type says non-null, but the backend accepts null as "no generator".
    private static ItemStateRequest Items(int chests, RngState? rng, uint version) =>
        new([], [], [], [.. Enumerable.Range(0, chests).Select(_ => Chest())], rng!, version);

    [Fact]
    public async Task An_item_write_with_no_enhancement_generator_is_stored_as_none()
    {
        var store = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        store.AddNew(id, "Tester");

        var result = await store.SetItemsAsync(id, Items(0, null, 1));

        Assert.Equal(BackendFailure.None, result.Failure);
        Assert.Null(store.Stored(id)!.Value.Items.EnhancementRng);
    }

    [Fact]
    public async Task Chests_over_the_cap_are_refused_only_when_the_count_grows_past_what_is_stored()
    {
        var store = new MemoryCharacterStore { MaxPendingChests = 1 };
        var id = Guid.NewGuid();
        store.Add(new CharacterResponse(id, "Tester", CharacterClass.Warrior, null, 1, 0, 0, DateTimeOffset.UnixEpoch, 1),
            new SkillStateResponse(null, [], [], 1), new ItemStateResponse([], [], [], [Chest(), Chest(), Chest()], null, 1));

        var kept = await store.SetItemsAsync(id, Items(3, null, 1));
        var fewer = await store.SetItemsAsync(id, Items(2, null, 2));
        var stale = await store.SetItemsAsync(id, Items(3, null, 2));
        var grown = await store.SetItemsAsync(id, Items(3, null, 3));

        Assert.Equal(BackendFailure.None, kept.Failure);
        Assert.Equal(BackendFailure.None, fewer.Failure);
        Assert.Equal((BackendFailure.Conflict, 409), (stale.Failure, stale.Status));
        Assert.Equal((BackendFailure.Invalid, 400), (grown.Failure, grown.Status));
        Assert.Equal(2, store.Stored(id)!.Value.Items.PendingChests.Count);
    }
}
