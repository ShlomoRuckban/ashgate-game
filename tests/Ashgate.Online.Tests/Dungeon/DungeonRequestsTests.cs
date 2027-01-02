using AccountRole = Ashgate.BackendClient.AccountRole;
using Ashgate.Combat.Items;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Instances;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Tests.Dungeon;

/// <summary>A dungeon's requests: nothing that makes or drops an item, the stay counted as a run, debounced saves, and trades refused.</summary>
public class DungeonRequestsTests
{
    private const int Interval = 300;

    private sealed class World
    {
        public const long RangeFirst = 1000;

        public World(long rangeSize = 100_000)
        {
            Hero = new SaveWorld(Store).Seed(level: 5, itemId: 10);
            ulong seed = 70;
            Session = new ItemSession(new ItemCatalog([SaveWorld.Sword, SaveWorld.Ore]), () => ++seed);
            Players = new DungeonPlayers(Store, Session, SaveWorld.Rules, new InstanceLimits(), new SaveTuning { ChangeSaveIntervalTicks = Interval },
                secrets: new SeededSecrets());
            Requests = new DungeonRequests(Players);
            Assert.True(Players.Linked(new RosterMessage(4, 9, [new RosterMember(Hero, AccountRole.Player, false)])));
            Assert.True(Players.IdsGranted(new IdRange(RangeFirst, rangeSize)));
            var link = new List<IMessage>();
            StepUntil(() => Players.Ready, link);
            var token = Assert.Single(link.OfType<InstanceReady>()).Tokens.Single().Token;
            var events = new List<DungeonEvent>();
            Players.Join(5, new JoinDungeonMessage(Hero, token), Tick);
            StepUntil(() => (events = [.. events, .. Players.TakeEvents()]).OfType<DungeonJoined>().Any(), link);
            Player = Players.PlayerOf(5)!;
            var ore = Session.Ids.Issue(SaveWorld.Ore, Rarity.Uncommon, 4);
            Assert.Equal(ItemRefusal.None, Player.Player.Items.Inventory.TryAdd(ore).Refusal);
            Ore = ore.Id;
        }

        public MemoryCharacterStore Store { get; } = new();

        public ItemSession Session { get; }

        public DungeonPlayers Players { get; }

        public DungeonRequests Requests { get; }

        public Guid Hero { get; }

        public DungeonPlayer Player { get; }

        public long Ore { get; }

        public long Tick { get; private set; } = 10;

        private uint _sequence;

        public DungeonRequestAnswer? Send(PlayerRequest request, int peer = 5)
        {
            Tick += 30;
            return Requests.Handle(peer, new PlayerRequestMessage(++_sequence, request), Tick);
        }

        public int Writes => Store.Log.Count(e => e.Id == Hero && e.Call == StoreCall.SetItems);

        public void Step(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                Players.Update(++Tick);
                Requests.Update(Tick);
                Players.TakeEvents();
                Players.TakeLinkSends();
            }
        }

        public void StepUntil(Func<bool> done, List<IMessage>? link = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Players.Update(Tick);
                Requests.Update(Tick);
                link?.AddRange(Players.TakeLinkSends());
                Assert.True(watch.ElapsedMilliseconds < TestWaits.DeadlineMs, "timed out waiting for the dungeon");
                Thread.Sleep(1);
            }
        }
    }

    [Fact]
    public void A_split_takes_its_new_id_from_the_dungeons_range_and_a_drop_is_refused()
    {
        var w = new World();

        var split = w.Send(new SplitRequest(w.Ore, 2))!;
        var revision = w.Player.Player.Revision;
        var drop = w.Send(new DropRequest(w.Ore, 1))!;

        Assert.Equal(RequestRefusal.None, split.Result.Refusal);
        var made = Assert.Single(split.Items!.Bag, b => b.Item.Id != w.Ore && b.Item.DefinitionId == SaveWorld.Ore.Id).Item;
        Assert.Equal(World.RangeFirst + 1, made.Id);
        Assert.Equal(RequestRefusal.DropInDungeon, drop.Result.Refusal);
        Assert.Null(drop.Items);
        Assert.Equal(revision, w.Player.Player.Revision);
    }

    [Fact]
    public void With_too_few_ids_left_a_chest_opening_and_then_a_split_are_refused_with_their_reason_and_change_nothing()
    {
        // The world's ore takes one of the range's 2 ids: one left, enough for a split, one short of a two-item chest.
        var w = new World(rangeSize: 2);
        var ore = new Ashgate.Combat.Loot.LootDrop(SaveWorld.Ore.Id, Rarity.Uncommon, 1);
        Assert.Equal(ItemRefusal.None, w.Player.Player.Items.PendingChests.TryAdd(new Ashgate.Combat.Loot.RewardChest([ore, ore])));
        var revision = w.Player.Player.Revision;

        var chest = w.Send(new OpenChestRequest(0))!;
        var oldest = w.Send(new OpenChestRequest(null))!;
        Assert.Equal(RequestRefusal.NoItemIds, chest.Result.Refusal);
        Assert.Equal(RequestRefusal.NoItemIds, oldest.Result.Refusal);
        Assert.Equal(revision, w.Player.Player.Revision);
        Assert.Single(w.Player.Player.Items.PendingChests.Chests);

        Assert.Equal(RequestRefusal.None, w.Send(new SplitRequest(w.Ore, 2))!.Result.Refusal);
        Assert.True(w.Session.Ids.IsExhausted);
        revision = w.Player.Player.Revision;
        var split = w.Send(new SplitRequest(w.Ore, 1))!;
        Assert.Equal(RequestRefusal.NoItemIds, split.Result.Refusal);
        Assert.Null(split.Items);
        Assert.Equal(revision, w.Player.Player.Revision);
    }

    [Fact]
    public void The_whole_stay_counts_as_a_run_so_an_enhancement_is_refused()
    {
        var w = new World();
        Assert.Equal(RequestRefusal.RunActive, w.Send(new EnhanceRequest(10))!.Result.Refusal);
        Assert.Equal(RequestRefusal.RunActive, w.Send(new ResetTreeRequest())!.Result.Refusal);
    }

    [Fact]
    public void A_change_is_answered_with_the_new_state_and_saved_at_once_then_at_most_once_per_interval()
    {
        var w = new World();
        var writes = w.Writes;

        var equip = w.Send(new EquipRequest(10))!;
        Assert.True(equip.Result.Refusal == RequestRefusal.None, equip.Result.Refusal.ToString());
        Assert.NotNull(equip.Items);
        Assert.NotNull(equip.Skills);
        w.StepUntil(() => w.Writes > writes);
        writes = w.Writes;

        Assert.Equal(RequestRefusal.None, w.Send(new UnequipRequest(10))!.Result.Refusal);
        Assert.Equal(1, w.Requests.Waiting);
        w.Step(Interval / 2);
        Assert.Equal(writes, w.Writes);
        w.Step(Interval);
        w.StepUntil(() => w.Writes > writes);
        Assert.Equal(0, w.Requests.Waiting);
    }

    [Fact]
    public void Nothing_is_answered_for_a_connection_that_plays_no_one_or_a_player_who_is_leaving()
    {
        var w = new World();
        Assert.Null(w.Send(new EquipRequest(10), peer: 6));
        Assert.True(w.Players.SendBack(w.Player.PlayerId));
        Assert.Null(w.Send(new EquipRequest(10)));
    }

    [Fact]
    public void Every_trade_message_from_a_player_is_refused_as_not_in_town_and_others_are_ignored()
    {
        var w = new World();
        Assert.Equal(new TradeRefusedMessage(TradeRefusal.NotInTown), w.Requests.Trade(5, new TradeRequestMessage("Bob")));
        Assert.Equal(new TradeRefusedMessage(TradeRefusal.NotInTown), w.Requests.Trade(5, new TradeAnswerMessage("Bob", true)));
        foreach (var action in new[] { TradeAction.Offer, TradeAction.Withdraw, TradeAction.Lock, TradeAction.Confirm, TradeAction.Cancel })
            Assert.Equal(new TradeRefusedMessage(TradeRefusal.NotInTown, action), w.Requests.Trade(5, new TradeActionMessage(action, 10)));
        Assert.Null(w.Requests.Trade(6, new TradeRequestMessage("Bob")));
        Assert.Null(w.Requests.Trade(5, new Ping(1, 2)));
    }
}
