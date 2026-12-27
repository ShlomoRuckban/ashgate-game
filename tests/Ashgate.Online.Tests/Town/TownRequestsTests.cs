using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The town's item and skill requests: answered against the lease's player, and a changed character saved at most once per interval.</summary>
public class TownRequestsTests
{
    private const int Interval = 30;

    private sealed class World : IDisposable
    {
        public World()
        {
            Town = new TownWorld(new SaveTuning { ChangeSaveIntervalTicks = Interval });
            Hero = Town.Character("Hero");
            var (token, _) = Town.Account("ann", Hero);
            Town.Join(2, token, Hero);
            Town.Run();
            Assert.Single(Town.Events.OfType<PlayerJoined>());
            Requests = new TownRequests(Town.Joins);
            _writesAtJoin = Writes();
        }

        private readonly int _writesAtJoin;

        private int Writes() => Town.Store.Log.Count(e => e.Id == Hero && e.Stored && e.Call == StoreCall.SetItems);

        public TownWorld Town { get; }

        public Guid Hero { get; }

        public TownRequests Requests { get; }

        private uint _sequence;

        public TownRequestAnswer? Send(PlayerRequest request, int peer = 2) => Requests.Handle(peer, new PlayerRequestMessage(++_sequence, request), Town.Tick);

        /// <summary>Runs the town and the requests together, one tick at a time, until the saves sent so far are stored.</summary>
        public void Run(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Town.Run();
                Requests.Update(Town.Tick);
            }
            Town.RunUntil(() => !Town.Joins.Saves.IsHeld(Hero) || Town.Joins.Saves.IsSettled(Hero));
        }

        /// <summary>Item saves stored since the join.</summary>
        public int ItemWrites => Writes() - _writesAtJoin;

        public void Dispose() => Town.Dispose();
    }

    [Fact]
    public void A_changing_request_answers_with_the_result_then_both_states_and_saves_at_once()
    {
        using var w = new World();
        var answer = w.Send(new SplitRequest(11, 2));

        Assert.NotNull(answer);
        Assert.Equal(RequestRefusal.None, answer.Result.Refusal);
        Assert.Equal(1u, answer.Result.Sequence);
        Assert.NotNull(answer.Items);
        Assert.NotNull(answer.Skills);
        Assert.Equal(answer.Result.Revision, answer.Items.Revision);
        Assert.Equal([3, 2], answer.Items.Bag.Where(b => b.Item.Id != 10).Select(b => b.Item.Count));
        w.Run();
        Assert.Equal(1, w.ItemWrites);
        Assert.Equal(0, w.Requests.Waiting);
    }

    [Fact]
    public void A_refused_request_answers_with_its_reason_and_no_state_and_saves_nothing()
    {
        using var w = new World();
        var answer = w.Send(new DropRequest(11, 1));

        Assert.NotNull(answer);
        Assert.Equal(RequestRefusal.DropInTown, answer.Result.Refusal);
        Assert.Null(answer.Items);
        Assert.Null(answer.Skills);
        w.Run(Interval + 1);
        Assert.Equal(0, w.ItemWrites);
    }

    [Fact]
    public void Changes_inside_the_interval_are_saved_once_when_it_ends()
    {
        using var w = new World();
        Assert.Equal(RequestRefusal.None, w.Send(new SplitRequest(11, 1))!.Result.Refusal);
        w.Run();
        Assert.Equal(1, w.ItemWrites);

        Assert.Equal(RequestRefusal.None, w.Send(new SplitRequest(11, 1))!.Result.Refusal);
        Assert.Equal(RequestRefusal.None, w.Send(new SplitRequest(11, 1))!.Result.Refusal);
        Assert.Equal(1, w.Requests.Waiting);
        w.Run(Interval - 3);
        Assert.Equal(1, w.ItemWrites);

        w.Run(3);
        Assert.Equal(2, w.ItemWrites);
        Assert.Equal(0, w.Requests.Waiting);
        w.Run(Interval * 2);
        Assert.Equal(2, w.ItemWrites);
    }

    [Fact]
    public void A_leave_drops_the_waiting_change_since_its_own_save_takes_it()
    {
        using var w = new World();
        w.Send(new SplitRequest(11, 1));
        w.Send(new SplitRequest(11, 1));
        Assert.Equal(1, w.Requests.Waiting);

        w.Town.Leave(2);
        w.Run();

        Assert.Equal(0, w.Requests.Waiting);
        Assert.Null(w.Send(new SplitRequest(11, 1)));
    }

    [Fact]
    public void A_connection_that_plays_no_character_gets_no_answer()
    {
        using var w = new World();
        Assert.Null(w.Send(new SplitRequest(11, 1), peer: 9));
    }
}
