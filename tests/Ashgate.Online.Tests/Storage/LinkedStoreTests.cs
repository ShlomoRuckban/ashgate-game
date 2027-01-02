using Ashgate.BackendClient;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;

namespace Ashgate.Online.Tests.Storage;

/// <summary>A dungeon's store calls made on the town's store over the control link: parts, answers, the link going down.</summary>
public class LinkedStoreTests
{
    private const int Link = 3;

    /// <summary>The task's result once it completed (its continuation may run on another thread), failing after the tests' deadline.</summary>
    private static T Done<T>(Task<T> task)
    {
        Assert.True(task.Wait(TestWaits.DeadlineMs), "the store call didn't complete");
        return task.Result;
    }

    /// <summary>Both ends of the link, the town's memory store behind it; each message is encoded and decoded as on the wire.</summary>
    private sealed class Pair : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread? _pump;

        public Pair(bool pumpInBackground = false, int partBytes = StoreLinkParts.MaxPartBytes)
        {
            Server = new StoreLinkServer(Town, partBytes);
            Dungeon = new LinkCharacterStore(partBytes);
            Dungeon.SetUp(true);
            if (!pumpInBackground) return;
            _pump = new Thread(() =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    Pump();
                    Thread.Sleep(1);
                }
            }) { IsBackground = true };
            _pump.Start();
        }

        public MemoryCharacterStore Town { get; } = new();

        public StoreLinkServer Server { get; }

        public LinkCharacterStore Dungeon { get; }

        public int CallParts { get; private set; }

        public int AnswerParts { get; private set; }

        public void Pump()
        {
            foreach (var m in Dungeon.TakeOutgoing())
            {
                CallParts++;
                Server.Receive(Link, (StoreCallMessage)Wire(m));
            }
            foreach (var (link, m) in Server.TakeAnswers())
            {
                Assert.Equal(Link, link);
                AnswerParts++;
                Dungeon.Receive((StoreAnswerMessage)Wire(m));
            }
        }

        public T Await<T>(Task<T> task)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (_pump is null) Pump();
                Assert.True(watch.ElapsedMilliseconds < TestWaits.DeadlineMs, "timed out waiting for the store link");
                Thread.Sleep(1);
            }
            return task.Result;
        }

        public void Dispose()
        {
            _stop.Cancel();
            _pump?.Join();
        }

        private static IMessage Wire(IMessage m)
        {
            Assert.True(MessageCodec.TryEncode(m, out var packet, out var refusal, ControlLink.Catalog), $"encode refused: {refusal}");
            return MessageCodec.Decode(packet, ControlLink.Catalog).Message!;
        }
    }

    [Fact]
    public void Reads_and_writes_through_the_link_are_the_town_stores_own_answers_in_its_log()
    {
        using var pair = new Pair();
        var world = new SaveWorld(pair.Town);
        var id = world.Seed(level: 4);

        var character = pair.Await(pair.Dungeon.GetCharacterAsync(id));
        Assert.True(character.IsOk);
        Assert.Equal(pair.Town.Stored(id)!.Value.Character, character.Value);
        var items = pair.Await(pair.Dungeon.GetItemsAsync(id));
        Assert.Equal(pair.Town.Stored(id)!.Value.Items.Inventory, items.Value!.Inventory);
        Assert.Equal(SaveWorld.Generator, items.Value.EnhancementRng);

        var written = pair.Await(pair.Dungeon.SetProgressAsync(id, new ProgressRequest(5, 10, 55, character.Value!.Version)));
        Assert.True(written.IsOk);
        Assert.Equal(5, pair.Town.Stored(id)!.Value.Character.Level);
        Assert.Equal([StoreCall.GetCharacter, StoreCall.GetItems, StoreCall.SetProgress], pair.Town.Log.Where(e => e.Id == id).Select(e => e.Call));

        var next = pair.Await(pair.Dungeon.GetNextItemIdAsync());
        Assert.True(next.IsOk);
        Assert.Equal(pair.Await(pair.Town.GetNextItemIdAsync()).Value, next.Value);
        Assert.Equal(0, pair.Dungeon.InFlight);
        Assert.Equal(0, pair.Server.Open);
    }

    [Fact]
    public void A_refused_write_comes_back_with_the_stores_failure_and_status()
    {
        using var pair = new Pair();
        var id = new SaveWorld(pair.Town).Seed(version: 7);

        var stale = pair.Await(pair.Dungeon.SetProgressAsync(id, new ProgressRequest(5, 0, 0, 3)));

        Assert.Equal(BackendFailure.Conflict, stale.Failure);
        Assert.Equal(409, stale.Status);
        Assert.Equal(7u, pair.Town.Stored(id)!.Value.Character.Version);
    }

    [Fact]
    public void A_body_larger_than_one_packet_goes_in_parts_and_lands_whole()
    {
        using var pair = new Pair(partBytes: 2000);
        var world = new SaveWorld(pair.Town);
        var id = world.Seed();
        var stored = pair.Town.Stored(id)!.Value.Items;
        var bag = Enumerable.Range(0, 400).Select(i => new InventorySlotState(i, new ItemState(100 + i, SaveWorld.Ore.Id, Rarity.Uncommon, 0, 1))).ToList();

        var written = pair.Await(pair.Dungeon.SetItemsAsync(id, new ItemStateRequest(bag, [], [], [], SaveWorld.Generator, stored.Version)));

        Assert.True(written.IsOk, written.Message);
        Assert.True(pair.CallParts > 1, $"the write went in {pair.CallParts} part(s)");
        Assert.True(pair.AnswerParts > 1, $"the answer came in {pair.AnswerParts} part(s)");
        Assert.Equal(bag, pair.Town.Stored(id)!.Value.Items.Inventory);
    }

    [Fact]
    public void Parts_never_split_a_character_and_stay_within_one_packet()
    {
        var body = string.Concat(Enumerable.Repeat("a✓😀", 40_000));
        var parts = StoreLinkParts.Split(body)!;
        Assert.True(parts.Count > 1);
        Assert.Equal(body, string.Concat(parts));
        Assert.All(parts, p => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(p), 1, StoreLinkParts.MaxPartBytes));
        Assert.All(parts, p => Assert.False(char.IsHighSurrogate(p[^1])));
        Assert.Equal([""], StoreLinkParts.Split(""));
        Assert.Null(StoreLinkParts.Split(new string('x', StoreLinkParts.MaxPartBytes * StoreLinkParts.MaxParts + 1)));
    }

    [Fact]
    public void Calls_out_when_the_link_goes_down_and_calls_while_it_is_down_answer_unreachable()
    {
        using var pair = new Pair();
        var id = new SaveWorld(pair.Town).Seed();
        var waiting = pair.Dungeon.GetCharacterAsync(id);
        Assert.Equal(1, pair.Dungeon.InFlight);

        pair.Dungeon.SetUp(false);

        Assert.Equal(BackendFailure.Unreachable, Done(waiting).Failure);
        var later = pair.Dungeon.SetProgressAsync(id, new ProgressRequest(9, 0, 0, 1));
        Assert.True(later.IsCompleted);
        Assert.Equal(BackendFailure.Unreachable, Done(later).Failure);
        Assert.Empty(pair.Dungeon.TakeOutgoing());
        Assert.Equal(5, pair.Town.Stored(id)!.Value.Character.Level);
    }

    [Fact]
    public void An_answer_no_call_waits_for_or_out_of_order_is_refused()
    {
        using var pair = new Pair();
        Assert.False(pair.Dungeon.Receive(new StoreAnswerMessage(99, 0, 1, BackendFailure.None, 200, "{}")));
        var call = pair.Dungeon.GetNextItemIdAsync();
        var id = ((StoreCallMessage)Assert.Single(pair.Dungeon.TakeOutgoing())).RequestId;
        Assert.False(pair.Dungeon.Receive(new StoreAnswerMessage(id, 1, 2, BackendFailure.None, 200, "{}")));
        Assert.False(call.IsCompleted);
        Assert.True(pair.Dungeon.Receive(new StoreAnswerMessage(id, 0, 1, BackendFailure.None, 200, "{\"nextId\":77}")));
        Assert.Equal(77, Done(call).Value!.NextId);
    }

    [Fact]
    public void An_unreadable_answer_fails_the_call_instead_of_throwing()
    {
        using var pair = new Pair();
        var call = pair.Dungeon.GetNextItemIdAsync();
        var id = ((StoreCallMessage)Assert.Single(pair.Dungeon.TakeOutgoing())).RequestId;
        Assert.True(pair.Dungeon.Receive(new StoreAnswerMessage(id, 0, 1, BackendFailure.None, 200, "{not json")));
        Assert.Equal(BackendFailure.Unreachable, Done(call).Failure);
    }

    [Fact]
    public void The_town_answers_more_calls_at_once_than_it_takes_as_unreachable_and_drops_a_closed_links_answers()
    {
        var town = new MemoryCharacterStore();
        town.HoldWrites();
        var server = new StoreLinkServer(town);
        var id = new SaveWorld(town).Seed();
        var body = System.Text.Json.JsonSerializer.Serialize(new ProgressRequest(6, 0, 0, 7), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        for (uint i = 1; i <= StoreLinkServer.MaxCallsPerLink + 1; i++) server.Receive(Link, new StoreCallMessage(i, 0, 1, StoreCall.SetProgress, id, body));

        var over = Assert.Single(server.TakeAnswers());
        Assert.Equal((uint)StoreLinkServer.MaxCallsPerLink + 1, ((StoreAnswerMessage)over.Answer).RequestId);
        Assert.Equal(BackendFailure.Unreachable, ((StoreAnswerMessage)over.Answer).Failure);
        Assert.Equal(StoreLinkServer.MaxCallsPerLink, server.Open);

        server.Closed(Link);
        town.ReleaseHeld();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (town.Log.Count(e => e.Call == StoreCall.SetProgress) < StoreLinkServer.MaxCallsPerLink && watch.ElapsedMilliseconds < TestWaits.DeadlineMs) Thread.Sleep(1);
        Thread.Sleep(20);
        Assert.Empty(server.TakeAnswers());
        Assert.Equal(0, server.Open);
    }

    [Fact]
    public void Saves_over_the_link_load_and_save_a_character_as_they_do_on_the_store()
    {
        using var pair = new Pair();
        var seeder = new SaveWorld(pair.Town);
        var id = seeder.Seed(level: 3);
        var world = new SaveWorld(pair.Dungeon);
        // The link is pumped on the thread that runs the saves, as the dungeon's main thread does.
        void Until(Func<bool> done)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                pair.Pump();
                world.Saves.Update(world.Tick);
                Assert.True(watch.ElapsedMilliseconds < TestWaits.DeadlineMs, "timed out waiting for the saves over the link");
                Thread.Sleep(1);
            }
        }

        var read = pair.Dungeon.ReadAllAsync(id);
        Until(() => read.IsCompleted);
        Assert.True(world.Saves.TryLoad(Done(read).Reads!, SaveWorld.Rules, world.Session, 1, out var record, out var problem), problem);
        record.Progress.AddExp(5);
        Assert.True(world.Saves.Save(id));
        Until(() => world.Saves.IsSettled(id));
        Assert.True(world.Saves.Release(id));
        Until(() => world.Releases.Count == 1);

        Assert.True(world.Releases[0].Saved);
        Assert.Equal(record.Progress.Exp, pair.Town.Stored(id)!.Value.Character.Xp);
        Assert.Empty(world.Alerts);
    }
}
