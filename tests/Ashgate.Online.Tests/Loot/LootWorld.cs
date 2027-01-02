using System.Numerics;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Loot;
using Ashgate.Online.Requests;
using Ashgate.Online.Tests.Requests;

namespace Ashgate.Online.Tests.Loot;

/// <summary>
/// A dungeon floor for the pick-up and thrown-item tests (test data): three players in one item session, the floor (with the
/// session's arrival rule), its thrown items and a request handler. With <c>ids</c>, the session issues only that many ids.
/// </summary>
public sealed class LootWorld
{
    public const long A = 1;
    public const long B = 2;
    public const long C = 3;

    /// <summary>A player who is no one in this world, laying plain drops (kill drops in all but name).</summary>
    public const long Nobody = 99;

    /// <summary>A tick past every context tick a test uses.</summary>
    public const long Late = 1_000_000;

    public static readonly GroundBounds Room = RequestWorld.Room;

    private readonly Dictionary<long, ServerPlayer> _players = [];
    private long _tick = 1000;

    public LootWorld(int inventorySlots = 10, long? ids = null)
    {
        var catalog = new ItemCatalog([RequestWorld.Ore, RequestWorld.Gem, RequestWorld.Helm, RequestWorld.Cap],
            new ItemTuning { InventorySlots = inventorySlots, RuneBoardSlots = 3 },
            new EnhancementTuning { MaterialId = RequestWorld.Ore.Id, ChancePercent = [.. Enumerable.Repeat(50, 10)] });
        Assert.Empty(catalog.Problems);
        Session = new ItemSession(catalog, () => 7);
        Session.SetSeed(42);
        foreach (var id in new[] { A, B, C })
        {
            var tree = new SkillTree(RequestWorld.TreeData, RequestWorld.Skills);
            _players[id] = new ServerPlayer(Session.For(id), new LevelProgress(new LevelTuning()), tree, new Skillbar(tree), Session.EnhancementOf(id));
        }
        Session.Ids.StartInRange(100, ids ?? 1_000_000);
        Floor = new GroundLoot(catalog, Session.Ids);
        Thrown = new ThrownItems(Floor);
        Floor.Arriving = (player, item) => Session.Arriving(player, item);
    }

    public ItemSession Session { get; }

    public GroundLoot Floor { get; }

    public ThrownItems Thrown { get; }

    public RequestHandler Handler { get; } = new();

    public ServerPlayer this[long id] => _players[id];

    public ServerPlayer? Find(long id) => _players.GetValueOrDefault(id);

    public Inventory Bag(long id) => _players[id].Items.Inventory;

    public ItemInstance Give(long player, ItemData definition, int count = 1)
    {
        var item = Session.Ids.Issue(definition, definition.Rarity, count);
        Assert.True(Bag(player).TryAdd(item).Done);
        return item;
    }

    /// <summary>A plain drop at (x, z) that landed on <paramref name="landed"/>: an item nobody holds.</summary>
    public GroundDrop Lay(ItemData definition, float x, float z = 0, int count = 1, long landed = 0)
    {
        var item = Session.Ids.Issue(definition, definition.Rarity, count);
        Assert.Equal(ItemRefusal.None, Floor.LayThrown(Nobody, item, new Vector3(x, 0, z), Room, landed, out var drop));
        return drop!;
    }

    /// <summary>A dungeon request context one second after the last, with this world's thrown items unless <paramref name="thrown"/> is false.</summary>
    public RequestContext Context(bool thrown = true, bool savesBlocked = false, bool inTown = false, float x = 0) =>
        new(_tick += RequestLimits.WindowTicks)
        {
            InDungeon = !inTown, InTown = inTown, RunActive = !inTown, SavesBlocked = savesBlocked,
            Thrown = thrown ? Thrown : null, Drop = new DropSpot(Floor, new Vector3(x, 0, 0), Room),
        };

    public RequestResult Send(long player, PlayerRequest request, RequestContext? context = null) => Handler.Handle(_players[player], request, context ?? Context());

    /// <summary>Throws <paramref name="count"/> of <paramref name="item"/> (all of it by default) and returns the floor drop.</summary>
    public GroundDrop Throw(long player, ItemInstance item, int? count = null, float x = 0)
    {
        var result = Send(player, new DropRequest(item.Id, count ?? item.Count), Context(x: x));
        Assert.Equal(RequestRefusal.None, result.Refusal);
        return result.Dropped!;
    }

    /// <summary>A press; by default its ticks are past every drop a test lays or throws.</summary>
    public static PickupPress Press(long player, float x, long view = Late, long own = Late, float z = 0, long? sent = null) =>
        new(player, own, view, new Vector3(x, 0, z), sent ?? own);

    /// <summary>Settles one view tick's presses on this floor.</summary>
    public IReadOnlyList<PickupOutcome> Settle(long tick, params PickupPress[] presses) =>
        PickupSettle.Settle(Floor, new SettledClaims(tick, presses), Find, Session, Thrown);

    public static Func<long, WriteState> Writes(params (long Player, WriteState State)[] states) =>
        id => states.Where(s => s.Player == id).Select(s => (WriteState?)s.State).FirstOrDefault() ?? WriteState.Pending;
}
