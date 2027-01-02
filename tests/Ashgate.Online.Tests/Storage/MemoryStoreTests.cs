using Ashgate.BackendClient;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Storage;

/// <summary>The in-memory store's item-write limits, held to what the backend's item endpoint accepts, and its test holds.</summary>
public class MemoryStoreTests
{
    private static ChestState Chest() => new([new ChestItemState("material.test_ore", Rarity.Common, 1)]);

    // The client's type says non-null, but the backend accepts null as "no generator".
    private static ItemStateRequest Items(int chests, RngState? rng, uint version) =>
        new([], [], [], [.. Enumerable.Range(0, chests).Select(_ => Chest())], rng!, version);

    [Fact]
    public async Task Failing_new_versions_once_fails_each_new_version_once_and_lets_its_resend_land()
    {
        var store = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        store.AddNew(id, "Tester");
        var version = store.Stored(id)!.Value.Character.Version;
        store.FailNewVersionsOnce(id, StoreCall.SetItems, 2);

        var first = await store.SetItemsAsync(id, Items(0, null, version));
        var resent = await store.SetItemsAsync(id, Items(0, null, version));
        var second = await store.SetItemsAsync(id, Items(0, null, resent.Value!.Version));
        var secondResent = await store.SetItemsAsync(id, Items(0, null, resent.Value!.Version));
        var third = await store.SetItemsAsync(id, Items(0, null, secondResent.Value!.Version));

        Assert.Equal(BackendFailure.Unreachable, first.Failure);
        Assert.Equal(BackendFailure.None, resent.Failure);
        Assert.Equal(BackendFailure.Unreachable, second.Failure);
        Assert.Equal(BackendFailure.None, secondResent.Failure);
        Assert.Equal(BackendFailure.None, third.Failure);
        Assert.Equal([false, true, false, true, true], store.Log.Where(e => e.Call == StoreCall.SetItems).Select(e => e.Stored));
    }

    [Fact]
    public async Task Held_reads_wait_unlogged_until_released_and_then_answer_what_is_stored()
    {
        var store = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        store.AddNew(id, "Tester");
        store.HoldReads();

        var character = store.GetCharacterAsync(id);
        var items = store.GetItemsAsync(id);
        var write = await store.SetItemsAsync(id, Items(0, null, 1));

        Assert.False(character.IsCompleted);
        Assert.False(items.IsCompleted);
        Assert.Equal(2, store.HeldCount);
        Assert.Equal(BackendFailure.None, write.Failure);
        Assert.DoesNotContain(store.Log, e => e.Call == StoreCall.GetCharacter);

        store.ReleaseHeld();

        Assert.Equal(write.Value!.Version, (await character).Value!.Version);
        Assert.Equal(write.Value.Version, (await items).Value!.Version);
        Assert.Equal(0, store.HeldCount);
        Assert.True(store.GetSkillsAsync(id).IsCompleted);
    }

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
    private static ItemState Item(long id, string definition = "gear.test_sword", int level = 0, int count = 1) => new(id, definition, Rarity.Rare, level, count);

    public static TheoryData<string, SkillStateRequest> RefusedSkillWrites() => new()
    {
        { "a skillbar entry that isn't learned", new(null, [new("warrior.rise", 1, [])], [new(1, "warrior.cut")], 1) },
        { "a skill in two slots", new(null, [new("warrior.rise", 1, [])], [new(1, "warrior.rise"), new(2, "warrior.rise")], 1) },
        { "a modifier listed twice", new(null, [new("warrior.rise", 3, ["wide", "wide"])], [], 1) },
        { "a skill id with capitals", new(null, [new("Warrior.Rise", 1, [])], [], 1) },
        { "a skill id part shaped like a rank", new(null, [new("warrior.r2", 1, [])], [], 1) },
        { "a modifier id shaped like a rank", new(null, [new("warrior.rise", 2, ["h1"])], [], 1) },
        { "a skill id over 64 characters", new(null, [new("warrior." + new string('a', 60), 1, [])], [], 1) },
    };

    [Theory]
    [MemberData(nameof(RefusedSkillWrites))]
    public async Task A_skill_write_the_backend_refuses_is_refused_with_400_and_nothing_stored(string why, SkillStateRequest write)
    {
        var store = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        store.AddNew(id, "Tester");

        var result = await store.SetSkillsAsync(id, write);

        Assert.True((result.Failure, result.Status) == (BackendFailure.Invalid, 400), $"{why}: answered {result}");
        Assert.Equal(1u, store.Stored(id)!.Value.Character.Version);
    }

    public static TheoryData<string, ItemStateRequest> RefusedItemWrites() => new()
    {
        { "a definition id with capitals", new([new(0, Item(1, "Gear.Sword"))], [], [], [], null!, 1) },
        { "a definition id over 64 characters", new([new(0, Item(1, "gear." + new string('a', 60)))], [], [], [], null!, 1) },
        { "an equipment slot with capitals", new([], [new("Weapon", Item(1))], [], [], null!, 1) },
        { "an equipment slot with a dot", new([], [new("main.hand", Item(1))], [], [], null!, 1) },
        { "worn gear with a count of 2", new([], [new("weapon", Item(1, count: 2))], [], [], null!, 1) },
        { "a placed rune with a count of 2", new([], [], [new(0, Item(1, "rune.test", count: 2))], [], null!, 1) },
        { "a placed rune with a level", new([], [], [new(0, Item(1, "rune.test", level: 1))], [], null!, 1) },
        { "a chest row with a bad id", new([], [], [], [new([new ChestItemState("Bad Id", Rarity.Common, 1)])], null!, 1) },
    };

    [Theory]
    [MemberData(nameof(RefusedItemWrites))]
    public async Task An_item_write_the_backend_refuses_is_refused_with_400_and_nothing_stored(string why, ItemStateRequest write)
    {
        var store = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        store.AddNew(id, "Tester");

        var result = await store.SetItemsAsync(id, write);

        Assert.True((result.Failure, result.Status) == (BackendFailure.Invalid, 400), $"{why}: answered {result}");
        Assert.Equal(1u, store.Stored(id)!.Value.Character.Version);
    }

    [Fact]
    public async Task Writes_inside_the_backends_limits_are_stored()
    {
        var store = new MemoryCharacterStore();
        var id = Guid.NewGuid();
        store.AddNew(id, "Tester");

        var skills = await store.SetSkillsAsync(id, new(null, [new("warrior.rise", 3, ["wide", "fast"]), new("warrior.cut", 1, [])],
            [new(1, "warrior.rise"), new(9, "warrior.cut")], 1));
        var items = await store.SetItemsAsync(id, new([new(0, Item(1, "material.ore_2", count: 40))], [new("weapon", Item(2, level: 10))],
            [new(99, Item(3, "rune.storm_circle"))], [new([new ChestItemState("gear.test_sword", Rarity.Mythic, 1)])], null!, 2));

        Assert.Equal(BackendFailure.None, skills.Failure);
        Assert.Equal(BackendFailure.None, items.Failure);
        Assert.Equal(3u, store.Stored(id)!.Value.Character.Version);
    }
}
