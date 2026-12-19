using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Items;

/// <summary>One player's items for the session: the <see cref="Inventory"/> and the <see cref="Equipment"/> worn from it.</summary>
public sealed class PlayerItems
{
    internal PlayerItems(long playerId, ItemCatalog catalog, ItemIdAuthority ids)
    {
        PlayerId = playerId;
        Inventory = new Inventory(catalog, ids);
        Equipment = new Equipment(Inventory);
    }

    public long PlayerId { get; }

    public Inventory Inventory { get; }

    public Equipment Equipment { get; }
}

/// <summary>
/// Every player's items and the loot generators for one session (M6 keeps them in memory until the game quits; M8's
/// server owns them): one <see cref="PlayerItems"/> per player id, one <see cref="ItemIdAuthority"/> for all of them, the
/// session's ground loot generator (outside a run), each player's enhancement generator, and the running dungeon run's
/// ground loot generator. Every seed it draws itself comes from <c>drawSeed</c> (the game: the seeded global RNG), once:
/// the session seed on first use and each run's seed when the run starts. <see cref="SetSeed"/> replaces the session seed,
/// every player's enhancement seed and the next run's seed (that run only).
/// </summary>
public sealed class ItemSession
{
    private readonly Dictionary<long, PlayerItems> _players = [];
    private readonly Dictionary<long, LootRng> _enhancement = [];
    private readonly Func<ulong> _drawSeed;
    private ulong? _sessionSeed;
    private LootRng? _sessionLoot;

    /// <param name="drawSeed">A fresh seed each call (the game: the seeded global RNG).</param>
    public ItemSession(ItemCatalog catalog, Func<ulong> drawSeed)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(drawSeed);
        Catalog = catalog;
        _drawSeed = drawSeed;
    }

    public ItemCatalog Catalog { get; }

    /// <summary>The one id counter every player's inventory issues from.</summary>
    public ItemIdAuthority Ids { get; } = new();

    /// <summary>The players with a record so far.</summary>
    public IReadOnlyCollection<PlayerItems> Players => _players.Values;

    /// <summary>
    /// The items of <paramref name="playerId"/>, made empty on first use (level 1: the owner sets the level).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An id below 1: <see cref="LootRng.SharedPlayerId"/> (0) is the party's.</exception>
    public PlayerItems For(long playerId)
    {
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1; 0 is the shared ground loot's");
        if (_players.TryGetValue(playerId, out var found)) return found;
        return _players[playerId] = new PlayerItems(playerId, Catalog, Ids);
    }

    /// <summary>The session's seed: set by <see cref="SetSeed"/>, or drawn on first use.</summary>
    public ulong SessionSeed => _sessionSeed ??= _drawSeed();

    /// <summary>The session's seed if it is set or drawn already, else null; reading it never draws (for showing it).</summary>
    public ulong? SessionSeedIfSet => _sessionSeed;

    /// <summary>The ground loot generator outside a run (the test room), from <see cref="SessionSeed"/>.</summary>
    public LootRng SessionLoot => _sessionLoot ??= new LootRng(LootRng.Derive(SessionSeed, LootRng.SharedPlayerId, LootStream.Session));

    /// <summary>
    /// <paramref name="playerId"/>'s enhancement generator, one per player for the session, from <see cref="SessionSeed"/> and the id
    /// (<see cref="Enhancement.NewGenerator"/>).
    /// </summary>
    public LootRng EnhancementOf(long playerId)
    {
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1");
        if (_enhancement.TryGetValue(playerId, out var rng)) return rng;
        return _enhancement[playerId] = Enhancement.NewGenerator(SessionSeed, playerId);
    }

    /// <summary>The seed the next run starts with, once (null: that run draws one).</summary>
    public ulong? NextRunSeed { get; private set; }

    /// <summary>The running run's loot seed (null outside a run).</summary>
    public ulong? RunSeed { get; private set; }

    /// <summary>Whether <see cref="RunSeed"/> came from <see cref="SetSeed"/> rather than a draw.</summary>
    public bool RunSeedWasSet { get; private set; }

    /// <summary>The running run's ground loot generator (null outside a run).</summary>
    public LootRng? RunLoot { get; private set; }

    /// <summary>The generator ground drops roll from now: the run's during a run, the session's outside one.</summary>
    public LootRng GroundLoot => RunLoot ?? SessionLoot;

    /// <summary>
    /// The test hook and the dev console's <c>loot_seed</c>: <paramref name="seed"/> becomes the session seed (the session's
    /// ground loot starts over from it), every player's enhancement seed (each generator starts over from it and the
    /// player's id) and the next run's seed, used by that run only. A run already going keeps its own seed.
    /// </summary>
    public void SetSeed(ulong seed)
    {
        _sessionSeed = seed;
        _sessionLoot = null;
        _enhancement.Clear();
        NextRunSeed = seed;
    }

    /// <summary>
    /// A dungeon run starts: its seed is <see cref="NextRunSeed"/> (used up here) or a fresh draw, and its ground loot
    /// generator starts from it. Replaces a run still marked as going. Returns the seed.
    /// </summary>
    public ulong StartRun()
    {
        RunSeedWasSet = NextRunSeed is not null;
        var seed = NextRunSeed ?? _drawSeed();
        NextRunSeed = null;
        RunSeed = seed;
        RunLoot = new LootRng(LootRng.Derive(seed, LootRng.SharedPlayerId, LootStream.GroundLoot));
        return seed;
    }

    /// <summary>The run is over (its scene went): ground loot rolls from the session's generator again.</summary>
    public void EndRun()
    {
        RunSeed = null;
        RunSeedWasSet = false;
        RunLoot = null;
    }
}
