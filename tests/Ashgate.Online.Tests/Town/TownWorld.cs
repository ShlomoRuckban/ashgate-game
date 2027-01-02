using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Town;
using GameRarity = Ashgate.Combat.Items.Rarity;
using Rarity = Ashgate.BackendClient.Rarity;

namespace Ashgate.Online.Tests.Town;

/// <summary>
/// A town's joins over the in-memory store and check (test data, not shipped data): the skill tree of <see cref="SaveWorld"/>,
/// a sword and an ore that enhances it, and accounts with characters made by <see cref="Account"/> and <see cref="Character"/>.
/// </summary>
public sealed class TownWorld : IDisposable
{
    public const long NextItemId = 5000;

    public static readonly ItemData Ore = new() { Id = "material.test_ore", Name = "Test Ore", Kind = ItemKind.Material, Rarity = GameRarity.Uncommon, MaxStack = 99 };

    /// <param name="idStart">Injected into the store's first next-id read (null: it answers); the world then doesn't wait for the start.</param>
    /// <param name="wrapCheck">Puts another check around the in-memory one (null: the town uses it as is).</param>
    /// <param name="idFloor">The live dungeon ranges' highest end the town's ids start at or above.</param>
    public TownWorld(SaveTuning? tuning = null, StoreInjection? idStart = null, Func<MemoryJoinCheck, IJoinCheck>? wrapCheck = null,
        JoinLimits? limits = null, long idFloor = 1)
    {
        var catalog = new ItemCatalog([SaveWorld.Sword, Ore], null,
            new EnhancementTuning { MaterialId = Ore.Id, ChancePercent = [.. Enumerable.Repeat(50, 10)] });
        Assert.Empty(catalog.Problems);
        ulong seed = 90;
        Session = new ItemSession(catalog, () => ++seed);
        // Another character's item puts the store's next id at NextItemId, above every test item.
        Store.Add(new CharacterResponse(Guid.NewGuid(), "Other", CharacterClass.Warrior, null, 1, 0, 0, DateTimeOffset.UnixEpoch, 1),
            new SkillStateResponse(null, [], [], 1),
            new ItemStateResponse([new InventorySlotState(0, new ItemState(NextItemId - 1, Ore.Id, Rarity.Uncommon, 0, 1))], [], [], [], null, 1));
        if (idStart is not null) Store.Inject(Guid.Empty, StoreCall.NextItemId, idStart);
        Reads = new GatedStore(Store);
        Check = new MemoryJoinCheck(Store);
        Joins = new TownJoins(Reads, wrapCheck?.Invoke(Check) ?? Check, Session, SaveWorld.Rules, tuning, Lines.Add, limits);
        Joins.IdFloor = idFloor;
        if (idStart is not null) return;
        Run();
        Assert.True(Joins.Ready, "setup: the item ids didn't start");
        Events.Clear();
    }

    public MemoryCharacterStore Store { get; } = new();

    /// <summary>The store as the town sees it, whose character reads can be held.</summary>
    public GatedStore Reads { get; }

    public MemoryJoinCheck Check { get; }

    public ItemSession Session { get; }

    public TownJoins Joins { get; }

    public List<string> Lines { get; } = [];

    /// <summary>Every event taken so far, in order.</summary>
    public List<TownEvent> Events { get; } = [];

    public long Tick { get; private set; } = 100;

    /// <summary>A session for a new account (role Player unless given), with its token.</summary>
    public (string Token, JoinedAccount Account) Account(string name, params Guid[] characters) => Account(name, AccountRole.Player, characters);

    public (string Token, JoinedAccount Account) Account(string name, AccountRole role, params Guid[] characters)
    {
        var account = new JoinedAccount(Guid.NewGuid(), name, role);
        var token = $"token_{name}_{Guid.NewGuid():N}";
        Check.Add(token, account, characters);
        return (token, account);
    }

/// <summary>A check that hands each call's token to <see cref="Tokens"/>, then answers as the inner one, or waits for <see cref="Release"/> while held.</summary>
    public sealed class TokenCheck(IJoinCheck inner) : IJoinCheck
    {
        private TaskCompletionSource? _gate;

        public List<CancellationToken> Tokens { get; } = [];

        public void Hold() => _gate ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release()
        {
            _gate?.SetResult();
            _gate = null;
        }

        public async Task<JoinCheckResult> CheckAsync(string sessionToken, Guid characterId, CancellationToken ct)
        {
            Tokens.Add(ct);
            if (_gate is { } gate) await gate.Task.ConfigureAwait(false);
            return await inner.CheckAsync(sessionToken, characterId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Whether <paramref name="token"/>'s source was disposed (its wait handle can't be had any more).</summary>
    public static bool IsDisposed(CancellationToken token)
    {
        try
        {
            _ = token.WaitHandle;
            return false;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>Stores a character at <paramref name="level"/> holding a sword and 5 ore, as its record writes it back.</summary>
    public Guid Character(string name = "Tester", int level = 7, uint version = 3) => Character(Guid.NewGuid(), name, level, version);

    public Guid Character(Guid id, string name, int level = 7, uint version = 3)
    {
        Store.Add(
            new CharacterResponse(id, name, CharacterClass.Warrior, null, level, 0, 0, DateTimeOffset.UnixEpoch, version),
            new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 1, [])], [], version),
            new ItemStateResponse(
                [
                    new InventorySlotState(0, new ItemState(10, SaveWorld.Sword.Id, Rarity.Rare, 0, 1)),
                    new InventorySlotState(1, new ItemState(11, Ore.Id, Rarity.Uncommon, 0, 5)),
                ],
                [], [], [], SaveWorld.Generator, version));
        return id;
    }

    public void Join(int peer, string token, Guid character, string? address = null)
    {
        Joins.Join(peer, new JoinTownMessage(token, character), Tick, address);
        Events.AddRange(Joins.TakeEvents());
    }

    /// <summary>A check that holds the calls for <see cref="HeldToken"/> until <see cref="Release"/> and answers every other one as the inner one does.</summary>
    public sealed class OneTokenGate(IJoinCheck inner) : IJoinCheck
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? HeldToken { get; set; }

        public void Release() => _gate.TrySetResult();

        public async Task<JoinCheckResult> CheckAsync(string sessionToken, Guid characterId, CancellationToken ct)
        {
            if (sessionToken == HeldToken) await _gate.Task.ConfigureAwait(false);
            return await inner.CheckAsync(sessionToken, characterId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    public void Leave(int peer)
    {
        Joins.Leave(peer, Tick);
        Events.AddRange(Joins.TakeEvents());
    }

    /// <summary>One update per tick for <paramref name="ticks"/> ticks; the in-memory store answers at once, so a join finishes in one.</summary>
    public void Run(int ticks = 1)
    {
        for (var i = 0; i < ticks; i++)
        {
            Joins.Update(++Tick);
            Events.AddRange(Joins.TakeEvents());
        }
    }

    /// <summary>Updates at the same tick until <paramref name="done"/> (for calls finishing on another thread).</summary>
    public void RunUntil(Func<bool> done, int timeoutMs = TestWaits.DeadlineMs)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Joins.Update(Tick);
            Events.AddRange(Joins.TakeEvents());
            if (done()) return;
            Assert.True(watch.ElapsedMilliseconds < timeoutMs, "timed out waiting for the town");
            Thread.Sleep(1);
        }
    }

    public T Single<T>() where T : TownEvent => Assert.Single(Events.OfType<T>());

    public int ReadsOf(Guid id) => Store.Log.Count(e => e.Id == id && e.Call is StoreCall.GetCharacter or StoreCall.GetSkills or StoreCall.GetItems);

    public int Writes(Guid id) => Store.Log.Count(e => e.Id == id && e.Stored && e.Call is StoreCall.SetProgress or StoreCall.SetSkills or StoreCall.SetItems);

    public void Dispose() => Joins.Dispose();
}

/// <summary>A store whose character reads wait while held (<see cref="HoldReads"/>); everything else goes straight to the inner store.</summary>
public sealed class GatedStore(ICharacterStore inner) : ICharacterStore
{
    private TaskCompletionSource? _gate;

    public void HoldReads() => _gate ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseReads()
    {
        _gate?.SetResult();
        _gate = null;
    }

    public async Task<BackendResult<CharacterResponse>> GetCharacterAsync(Guid id, CancellationToken ct = default)
    {
        if (_gate is { } gate) await gate.Task.WaitAsync(ct).ConfigureAwait(false);
        return await inner.GetCharacterAsync(id, ct).ConfigureAwait(false);
    }

    public Task<BackendResult<SkillStateResponse>> GetSkillsAsync(Guid id, CancellationToken ct = default) => inner.GetSkillsAsync(id, ct);

    public Task<BackendResult<ItemStateResponse>> GetItemsAsync(Guid id, CancellationToken ct = default) => inner.GetItemsAsync(id, ct);

    public Task<BackendResult<CharacterResponse>> SetProgressAsync(Guid id, ProgressRequest progress, CancellationToken ct = default) =>
        inner.SetProgressAsync(id, progress, ct);

    public Task<BackendResult<SkillStateResponse>> SetSkillsAsync(Guid id, SkillStateRequest skills, CancellationToken ct = default) =>
        inner.SetSkillsAsync(id, skills, ct);

    public Task<BackendResult<ItemStateResponse>> SetItemsAsync(Guid id, ItemStateRequest items, CancellationToken ct = default) =>
        inner.SetItemsAsync(id, items, ct);

    public Task<BackendResult<NextItemIdResponse>> GetNextItemIdAsync(CancellationToken ct = default) => inner.GetNextItemIdAsync(ct);
}
