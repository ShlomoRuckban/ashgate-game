using System.Numerics;
using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Characters;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Trading;
using GameRarity = Ashgate.Combat.Items.Rarity;

namespace Ashgate.Online.Tests.Trading;

/// <summary>
/// A town server for the trade tests (test data, not shipped data): one item session with small bags, the saves over an
/// in-memory store (optionally one that stops answering after some writes, like a crashed server), two loaded players
/// standing 1 m apart in town, and the trade rules.
/// </summary>
public sealed class TradeWorld
{
    public const long StartId = 1000;
    public const int BagSlots = 6;

    public static readonly ItemData Sword = new() { Id = "gear.sword", Name = "Sword", Kind = ItemKind.Gear, Slot = "weapon", Stats = [new ItemStats { SkillDamagePercent = 2 }] };
    public static readonly ItemData Ore = new() { Id = "material.ore", Name = "Ore", Kind = ItemKind.Material, Rarity = GameRarity.Uncommon, MaxStack = 20 };
    public static readonly ItemData Rune = new()
    {
        Id = "rune.rise", Name = "Rise Rune", Kind = ItemKind.Rune,
        Rune = new RuneData { SkillId = "warrior.rise", SetId = "set.test", Stats = [new ItemStats { SkillCooldownCutPercent = 5 }] },
    };

    private long _tick = 1000;

    public TradeWorld(TradeLimits? limits = null, int bagSlots = BagSlots)
    {
        Memory = new MemoryCharacterStore();
        Crash = new CrashingStore(Memory);
        Store = Crash;
        var catalog = new ItemCatalog([Sword, Ore, Rune], new ItemTuning { InventorySlots = bagSlots, RuneBoardSlots = 3 },
            new EnhancementTuning { MaterialId = Ore.Id, ChancePercent = [.. Enumerable.Repeat(50, 10)] });
        Assert.Empty(catalog.Problems);
        var sets = new RuneSetCatalog([new RuneSetData { Id = "set.test", Name = "Test Set", Bonuses = [new ItemStats { MaxMp = 1 }, null, null, null] }]);
        ulong seed = 50;
        Session = new ItemSession(catalog, () => ++seed, sets);
        Session.StartIds(StartId);
        Saves = new CharacterSaves(Store, null, Lines.Add);
        Saves.Alerted += Alerts.Add;
        Rules = new TradeRules(Saves, Session, limits, Lines.Add);
    }

    public MemoryCharacterStore Memory { get; }

    public ICharacterStore Store { get; }

    /// <summary>The store the saves write through: unlimited until armed.</summary>
    public CrashingStore Crash { get; }

    public ItemSession Session { get; }

    public CharacterSaves Saves { get; }

    public TradeRules Rules { get; }

    public List<string> Lines { get; } = [];

    public List<SaveAlert> Alerts { get; } = [];

    public Dictionary<long, Vector3> Positions { get; } = [];

    public HashSet<long> InTown { get; } = [];

    public long Tick => _tick;

    /// <summary>Lets <paramref name="ticks"/> ticks pass without a call.</summary>
    public void Wait(int ticks) => _tick += ticks;

    /// <summary>Stores a character holding <paramref name="items"/> in bag slots 0, 1, ... and loads it as <paramref name="playerId"/>, in town.</summary>
    public Trader Add(long playerId, string name, params ItemState[] items) => Add(playerId, name, items.Select((item, i) => new InventorySlotState(i, item)).ToArray());

    public Trader Add(long playerId, string name, InventorySlotState[] inventory, RuneBoardSlotState[]? board = null)
    {
        var id = Guid.NewGuid();
        Memory.Add(
            new CharacterResponse(id, name, CharacterClass.Warrior, null, 5, 0, 0, DateTimeOffset.UnixEpoch, 7),
            new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 1, [])], [], 7),
            new ItemStateResponse(inventory, [], board ?? [], [], SaveWorld.Generator, 7));
        var read = Store.ReadAllAsync(id).GetAwaiter().GetResult();
        Assert.True(read.IsOk, $"setup: read failed: {read.Message}");
        Assert.True(Saves.TryLoad(read.Reads!, SaveWorld.Rules, Session, playerId, out var record, out var problem), $"setup: load refused: {problem}");
        var player = new ServerPlayer(record.Items, record.Progress, record.Tree, record.Skillbar, Session.EnhancementOf(playerId));
        InTown.Add(playerId);
        Positions[playerId] = new Vector3(playerId, 0, 0);
        return new Trader(player, id, name);
    }

    public static ItemState Item(long id, ItemData definition, int count = 1, int level = 0) =>
        new(id, definition.Id, ItemStateMapping.ToBackend(definition.Kind == ItemKind.Material ? definition.Rarity : GameRarity.Rare), level, count);

    /// <summary>A context one second after the last, so the rate limit never refuses a test's calls.</summary>
    public TradeContext Context() => new(_tick += TradeLimits.WindowTicks) { InTown = InTown, Positions = Positions };

    /// <summary>Runs the saves until every held character settled (the load writes, if any), or fails.</summary>
    public void Settle()
    {
        for (var i = 0; i < 200 && !Saves.Held.All(Saves.IsSettled); i++) Run();
        Assert.True(Saves.Held.All(Saves.IsSettled), "setup: the saves didn't settle");
    }

    /// <summary>Updates until every held character settled, for held writes answered on another thread once released.</summary>
    public void RunUntilSettled(int timeoutMs = TestWaits.DeadlineMs)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!Saves.Held.All(Saves.IsSettled))
        {
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, "timed out waiting for the saves");
            Run();
            Thread.Sleep(1);
        }
    }

    /// <summary>Opens a trade between <paramref name="a"/> (asking) and <paramref name="b"/>, once the last prompt's cooldown passed.</summary>
    public Trade Open(Trader a, Trader b)
    {
        Wait(Rules.Limits.PromptCooldownTicks);
        Assert.Equal(TradeRefusal.None, Rules.Request(a, b, Context()).Refusal);
        var accepted = Rules.Accept(b, a.PlayerId, Context());
        Assert.Equal(TradeRefusal.None, accepted.Refusal);
        return accepted.Trade!;
    }

    public void Offer(Trader side, long itemId) => Assert.Equal(TradeRefusal.None, Rules.Offer(side.PlayerId, itemId, Context()).Refusal);

    public void LockBoth(Trader a, Trader b)
    {
        Assert.Equal(TradeRefusal.None, Lock(a).Refusal);
        Assert.Equal(TradeRefusal.None, Lock(b).Refusal);
    }

    /// <summary>Locks and confirms both sides; returns the second confirm's result.</summary>
    public TradeResult Complete(Trader a, Trader b)
    {
        LockBoth(a, b);
        Assert.Equal(TradeRefusal.None, Confirm(a).Refusal);
        return Confirm(b);
    }

    /// <summary>A lock at the offer revision the side sees now.</summary>
    public TradeResult Lock(Trader side) => Rules.Lock(side.PlayerId, Rules.TradeOf(side.PlayerId)?.OfferRevision ?? 0, Context());

    /// <summary>A confirm at the offer revision the side sees now.</summary>
    public TradeResult Confirm(Trader side) => Rules.Confirm(side.PlayerId, Rules.TradeOf(side.PlayerId)?.OfferRevision ?? 0, Context());

    /// <summary>One save update per tick for <paramref name="ticks"/> ticks.</summary>
    public void Run(int ticks = 1)
    {
        for (var i = 0; i < ticks; i++) Saves.Update(++_tick);
    }

    /// <summary>Every item in the bag, in slot order (empty slots left out).</summary>
    public static IReadOnlyList<ItemInstance> Bag(Trader side) => [.. side.Player.Items.Inventory.Slots.OfType<ItemInstance>()];

    /// <summary>The ids of every item in the character's stored record (bag, worn, board).</summary>
    public IReadOnlyList<long> StoredIds(Trader side)
    {
        var items = Memory.Stored(side.CharacterId)!.Value.Items;
        return [.. items.Inventory.Select(s => s.Item.Id).Concat(items.Equipment.Select(s => s.Item.Id)).Concat(items.RuneBoard.Select(s => s.Item.Id))];
    }

    /// <summary>The bag, worn items and board as one string per player, to compare before and after.</summary>
    public static string State(Trader side)
    {
        var items = side.Player.Items;
        return string.Join(";", items.Inventory.Slots.Select(s => s?.ToString() ?? "-"))
            + "|" + string.Join(";", items.Equipment.SlotIds.Select(s => items.Equipment.In(s)?.ToString() ?? "-"))
            + "|" + string.Join(";", items.RuneBoard.Slots.Select(s => s?.ToString() ?? "-"));
    }
}

/// <summary>
/// A store whose writes, once <see cref="Arm"/>ed with <c>k</c>, stop answering after the next <c>k</c> (a server that
/// crashed there: nothing later is stored); reads still answer.
/// </summary>
public sealed class CrashingStore(MemoryCharacterStore inner) : ICharacterStore
{
    private int? _left;

    public void Arm(int writes) => _left = writes;

    public Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default) => inner.GetCharacterAsync(id, ct);

    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) => inner.GetSkillsAsync(id, ct);

    public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) => inner.GetItemsAsync(id, ct);

    public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default) =>
        Write(() => inner.SetProgressAsync(id, progress, ct));

    public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default) =>
        Write(() => inner.SetSkillsAsync(id, skills, ct));

    public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default) =>
        Write(() => inner.SetItemsAsync(id, items, ct));

    public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default) => inner.GetNextItemIdAsync(ct);

    private Task<T> Write<T>(Func<Task<T>> call)
    {
        if (_left is null) return call();
        if (_left <= 0) return new TaskCompletionSource<T>().Task;
        _left--;
        return call();
    }
}
