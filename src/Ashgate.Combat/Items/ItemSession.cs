using Ashgate.Combat.Loot;

namespace Ashgate.Combat.Items;

/// <summary>
/// One player's items for the session: the <see cref="Inventory"/>, the <see cref="Equipment"/> worn from it, the
/// <see cref="RuneBoard"/> placed from it and the unopened reward chests (<see cref="PendingChests"/>).
/// </summary>
public sealed class PlayerItems
{
    internal PlayerItems(long playerId, ItemCatalog catalog, ItemIdAuthority ids, RuneSetCatalog sets)
    {
        PlayerId = playerId;
        Inventory = new Inventory(catalog, ids);
        Equipment = new Equipment(Inventory);
        RuneBoard = new RuneBoard(Inventory, sets);
        PendingChests = new PendingChests(playerId, ids);
    }

    public long PlayerId { get; }

    public Inventory Inventory { get; }

    public Equipment Equipment { get; }

    /// <summary>The runes placed from <see cref="Inventory"/> (level 1 until the owner sets it).</summary>
    public RuneBoard RuneBoard { get; }

    /// <summary>The player's unopened reward chests, owned by <see cref="PlayerId"/>; open them only into <see cref="Inventory"/>.</summary>
    public PendingChests PendingChests { get; }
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
    /// <param name="sets">The rune sets every player's board counts toward; null: none.</param>
    public ItemSession(ItemCatalog catalog, Func<ulong> drawSeed, RuneSetCatalog? sets = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(drawSeed);
        Catalog = catalog;
        _drawSeed = drawSeed;
        Sets = sets ?? new RuneSetCatalog([]);
    }

    public ItemCatalog Catalog { get; }

    /// <summary>The rune sets every player's <see cref="PlayerItems.RuneBoard"/> counts toward.</summary>
    public RuneSetCatalog Sets { get; }

    /// <summary>The one id counter every player's inventory issues from.</summary>
    public ItemIdAuthority Ids { get; } = new();

    /// <summary>The players with a record so far.</summary>
    public IReadOnlyCollection<PlayerItems> Players => _players.Values;

    /// <summary>
    /// The items of <paramref name="playerId"/>, made empty on first use (equipment and rune board at level 1: the owner sets the level).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An id below 1: <see cref="LootRng.SharedPlayerId"/> (0) is the party's.</exception>
    public PlayerItems For(long playerId)
    {
        if (playerId < 1) throw new ArgumentOutOfRangeException(nameof(playerId), playerId, "player ids start at 1; 0 is the shared ground loot's");
        if (_players.TryGetValue(playerId, out var found)) return found;
        return _players[playerId] = new PlayerItems(playerId, Catalog, Ids, Sets);
    }

    /// <summary>
    /// <paramref name="playerId"/>'s unopened reward chests (<see cref="PlayerItems.PendingChests"/>): one holder per player for the
    /// session, on the session's id authority, so a run's <see cref="RunChests.ClaimAll"/> can hand them over.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An id below 1.</exception>
    public PendingChests PendingChestsFor(long playerId) => For(playerId).PendingChests;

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
