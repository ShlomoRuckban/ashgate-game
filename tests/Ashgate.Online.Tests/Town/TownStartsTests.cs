using Ashgate.Online.Chat;
using Ashgate.Online.Parties;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The town's dungeon starts: the archway, the freeze, the countdown, the launch's saves and every cancel.</summary>
public class TownStartsTests
{
    private const int Countdown = 30;
    private const int Settle = 120;

    private sealed class World : IDisposable
    {
        public static readonly string[] Names = ["Ana", "Bo", "Cy"];

        public World(int players = 3, int cooldown = 1, int handOff = PartyLimits.DefaultStartHandOffTicks)
        {
            for (var i = 0; i < players; i++)
            {
                Heroes.Add(Town.Character(Names[i], level: 3 + i));
                var (token, _) = Town.Account($"acc{i}", Heroes[i]);
                Tokens.Add(token);
                Town.Join(Peer(i), token, Heroes[i]);
            }
            Town.Run();
            Registry = new PartyRegistry(new PartyLimits
            {
                ReadyCheckCooldownTicks = cooldown, StartCountdownTicks = Countdown, StartSettleTicks = Settle, StartHandOffTicks = handOff,
            });
            Parties = new TownParties(Town.Joins, Registry, log: Log.Add);
            Parties.Starts.Log = Log.Add;
            Requests = new TownRequests(Town.Joins);
            foreach (var joined in Town.Events.OfType<PlayerJoined>()) Parties.Joined(joined.Lease, joined.Resumed, Town.Tick);
            Town.Run(5);
            // Every new join hears its party, an empty one here.
            Assert.All(Parties.TakeSends(), s => Assert.Equal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []), s.Message));
        }

        public TownWorld Town { get; } = new();

        public List<Guid> Heroes { get; } = [];

        public List<string> Tokens { get; } = [];

        /// <summary>
        /// The player's account joins again on <paramref name="peer"/> with the same character: the lease goes on with the new
        /// connection, and the parties hear the join as <c>TownServer</c> passes it on. Returns what was sent.
        /// </summary>
        public List<TownChatSend> Rejoin(int index, int peer)
        {
            Town.Join(peer, Tokens[index], Heroes[index]);
            Town.Run();
            var joined = Town.Events.OfType<PlayerJoined>().Last();
            Assert.True(joined.Resumed);
            Assert.Equal(peer, joined.PeerId);
            Parties.Joined(joined.Lease, joined.Resumed, Town.Tick);
            return Take();
        }

        public PartyRegistry Registry { get; }

        public TownParties Parties { get; }

        public TownRequests Requests { get; }

        public List<string> Log { get; } = [];

        /// <summary>Everything sent so far, in order.</summary>
        public List<TownChatSend> Sent { get; } = [];

        public static int Peer(int index) => 2 + index;

        public long Id(int index) => Town.Joins.LeaseOf(Peer(index))!.PlayerId;

        public ServerPlayer Player(int index) => Town.Joins.LeaseOf(Peer(index))!.Player;

        public List<TownChatSend> Take()
        {
            var sends = Parties.TakeSends().ToList();
            Sent.AddRange(sends);
            return sends;
        }

        public List<TownChatSend> Archway(int index, bool inside)
        {
            Parties.Archway(Id(index), inside, Town.Tick);
            return Take();
        }

        public PartyRefusal Command(int index, PartyCommand command, long target)
        {
            Parties.Handle(Peer(index), new PartyCommandMessage(1, command, target), Town.Tick);
            return Take().Select(s => s.Message).OfType<PartyCommandResultMessage>().Single().Refusal;
        }

        /// <summary>One server tick: the joins and their saves, then the starts.</summary>
        public List<TownChatSend> Step(int ticks = 1)
        {
            var sends = new List<TownChatSend>();
            for (var i = 0; i < ticks; i++)
            {
                Town.Run();
                Parties.Tick(Town.Tick);
                sends.AddRange(Take());
            }
            return sends;
        }

        /// <summary>Ana invites the given players and they accept (straight through the registry).</summary>
        public void Form(params int[] invited)
        {
            foreach (var i in invited)
            {
                Assert.Equal(PartyRefusal.None, Command(0, PartyCommand.Invite, Id(i)));
                Assert.Equal(PartyRefusal.None, Command(i, PartyCommand.Accept, Id(0)));
            }
        }

        public long StartOf(int index) => Registry.StartIdOf(Id(index));

        public void AllReady(params int[] members)
        {
            var start = StartOf(members[0]);
            foreach (var i in members) Assert.Equal(PartyRefusal.None, Command(i, PartyCommand.Ready, start));
        }

        public RequestRefusal Split(int index)
        {
            var ore = Player(index).Items.Inventory.Slots.First(s => s?.DefinitionId == TownWorld.Ore.Id)!.Id;
            var answer = Requests.Handle(Peer(index), new PlayerRequestMessage(1, new SplitRequest(ore, 1)), Town.Tick);
            return answer!.Result.Refusal;
        }

        /// <summary>Changes every given character since its last save, so its launch save has something to write.</summary>
        public void Change(params int[] members)
        {
            foreach (var i in members) Player(i).AddExp(10);
        }

        public void Dispose() => Town.Dispose();
    }

    private static List<T> To<T>(IEnumerable<TownChatSend> sends, int index) => [.. sends.Where(s => s.PeerId == World.Peer(index)).Select(s => s.Message).OfType<T>()];

    private static List<PartyEventKind> Notices(IEnumerable<TownChatSend> sends, int index) => [.. To<PartyNoticeMessage>(sends, index).Select(n => n.Event)];

    [Fact]
    public void Walking_into_the_archway_opens_one_check_and_standing_in_it_after_a_not_now_opens_no_second()
    {
        using var w = new World(players: 2, cooldown: 600);
        w.Form(1);
        w.Take();

        var opened = w.Archway(0, inside: true);
        Assert.Equal([PartyEventKind.ReadyCheckOpened], Notices(opened, 0));
        Assert.Equal([PartyEventKind.ReadyCheckOpened], Notices(opened, 1));
        Assert.Equal(PartyRefusal.None, w.Command(1, PartyCommand.NotNow, w.StartOf(1)));

        // 15 s in the trigger, one report a tick: the 10 s cooldown ends meanwhile, and nothing opens.
        for (var t = 0; t < 900; t++)
        {
            w.Step();
            w.Archway(0, inside: true);
        }
        Assert.Single(w.Sent, s => s.PeerId == World.Peer(1) && s.Message is PartyNoticeMessage { Event: PartyEventKind.ReadyCheckOpened });
        Assert.Equal(2, w.Registry.Roster(w.Registry.PartyIdOf(w.Id(0))).Count);

        // Out and back in is a new entry.
        w.Archway(0, inside: false);
        Assert.Equal([PartyEventKind.ReadyCheckOpened], Notices(w.Archway(0, inside: true), 1));
    }

    [Fact]
    public void A_member_who_isnt_the_leader_is_told_why_and_opens_nothing()
    {
        using var w = new World(players: 2);
        w.Form(1);
        w.Take();

        var sends = w.Archway(1, inside: true);

        var line = Assert.Single(To<ChatLineMessage>(sends, 1));
        Assert.Equal((ChatChannel.System, PartyText.Refusal(PartyRefusal.NotLeader)), (line.Channel, line.Text));
        Assert.Empty(To<PartyNoticeMessage>(sends, 0));
        Assert.False(w.Registry.IsFrozen(w.Id(0)));
        // Standing there says nothing more.
        Assert.Empty(w.Archway(1, inside: true));
    }

    [Fact]
    public void The_check_freezes_every_member_whose_requests_are_refused_and_a_not_now_thaws_them()
    {
        using var w = new World(players: 2);
        w.Form(1);
        w.Archway(0, inside: true);

        Assert.All(new[] { 0, 1 }, i => Assert.Equal(FreezeReason.DungeonStart, w.Player(i).PlayerFreeze));
        Assert.Equal(RequestRefusal.PlayerFrozen, w.Split(1));

        Assert.Equal(PartyRefusal.None, w.Command(1, PartyCommand.NotNow, w.StartOf(1)));

        Assert.All(new[] { 0, 1 }, i => Assert.Equal(FreezeReason.None, w.Player(i).PlayerFreeze));
        Assert.Equal(RequestRefusal.None, w.Split(1));
        Assert.Equal(2, w.Registry.Roster(w.Registry.PartyIdOf(w.Id(0))).Count);
    }

    [Fact]
    public void Everyone_ready_counts_down_then_launches_saves_each_member_and_without_a_dungeon_cancels_and_thaws()
    {
        using var w = new World(players: 1);
        w.Archway(0, inside: true);
        var start = w.StartOf(0);
        w.Take();

        Assert.Equal(PartyRefusal.None, w.Command(0, PartyCommand.Ready, start));
        Assert.Equal(new PartyCountdownMessage(start, Countdown), Assert.Single(To<PartyCountdownMessage>(w.Sent, 0)));
        w.Change(0);
        var writesBefore = w.Town.Writes(w.Heroes[0]);

        w.Step(Countdown - 1);
        Assert.False(w.Parties.Starts.IsLaunching(start));
        Assert.Equal(RequestRefusal.PlayerFrozen, w.Split(0));
        w.Step();
        Assert.True(w.Parties.Starts.IsLaunching(start));
        // Once the launch began, "not now" changes nothing.
        Assert.Equal(PartyRefusal.StartLaunching, w.Command(0, PartyCommand.NotNow, start));

        var sends = w.Step(Settle - 1);

        var cancelled = Assert.Single(To<PartyNoticeMessage>(sends, 0), n => n.Event == PartyEventKind.StartCancelled);
        Assert.Equal((PartyReason.DungeonUnavailable, 0L, start), (cancelled.Reason, cancelled.Player, cancelled.StartId));
        Assert.Contains(w.Log, l => l.Contains("the launch was refused", StringComparison.Ordinal));
        Assert.True(w.Town.Joins.Saves.IsSettled(w.Heroes[0]));
        Assert.True(w.Town.Writes(w.Heroes[0]) > writesBefore);
        Assert.Equal(FreezeReason.None, w.Player(0).PlayerFreeze);
        Assert.Equal(0, w.Parties.Starts.Running);
    }

    [Fact]
    public void A_launch_handed_on_is_not_cancelled_and_the_members_stay_frozen()
    {
        using var w = new World(players: 2);
        w.Form(1);
        IReadOnlyList<long>? launched = null;
        var calls = 0;
        w.Parties.Starts.Launch = (_, _, roster) =>
        {
            launched = roster;
            calls++;
            return null;
        };
        w.Archway(0, inside: true);
        w.AllReady(0, 1);

        var sends = w.Step(Countdown + Settle * 2);

        Assert.Equal([w.Id(0), w.Id(1)], launched);
        Assert.Equal(1, calls);
        Assert.DoesNotContain(PartyEventKind.StartCancelled, Notices(sends, 0));
        Assert.All(new[] { 0, 1 }, i => Assert.Equal(FreezeReason.DungeonStart, w.Player(i).PlayerFreeze));
    }

    [Fact]
    public void A_launch_handed_on_but_never_handed_off_is_cancelled_at_its_deadline_and_its_taker_is_told_once()
    {
        const int HandOff = 50;
        using var w = new World(players: 2, handOff: HandOff);
        w.Form(1);
        var cancelled = new List<long>();
        var launches = 0;
        w.Parties.Starts.Launch = (_, _, _) =>
        {
            launches++;
            return null;
        };
        w.Parties.Starts.HandedOnCancelled = cancelled.Add;
        w.Archway(0, inside: true);
        var start = w.StartOf(0);
        w.AllReady(0, 1);
        for (var i = 0; i < Countdown + Settle && launches == 0; i++) w.Step();
        Assert.True(launches == 1, "setup: the start was never handed on");

        var before = w.Step(HandOff - 2);
        Assert.DoesNotContain(PartyEventKind.StartCancelled, Notices(before, 0));
        Assert.Empty(cancelled);
        Assert.Equal(FreezeReason.DungeonStart, w.Player(1).PlayerFreeze);

        var after = w.Step(4);
        var notice = Assert.Single(To<PartyNoticeMessage>(after, 1), n => n.Event == PartyEventKind.StartCancelled);
        Assert.Equal((PartyReason.DungeonUnavailable, start), (notice.Reason, notice.StartId));
        Assert.Equal([start], cancelled);
        Assert.All(new[] { 0, 1 }, i => Assert.Equal(FreezeReason.None, w.Player(i).PlayerFreeze));
        Assert.Contains(w.Log, l => l.Contains("the dungeon didn't take it in time", StringComparison.Ordinal));
        Assert.Equal(0, w.Parties.Starts.Running);
    }

    [Fact]
    public void Saves_not_settled_in_time_cancel_the_start_with_the_reason_and_thaw_everyone()
    {
        using var w = new World(players: 2);
        w.Form(1);
        w.Archway(0, inside: true);
        w.AllReady(0, 1);
        w.Change(0, 1);
        w.Town.Store.HoldWrites();

        var sends = w.Step(Countdown + Settle - 1);
        Assert.DoesNotContain(PartyEventKind.StartCancelled, Notices(sends, 0));
        sends = w.Step();

        var cancelled = Assert.Single(To<PartyNoticeMessage>(sends, 1), n => n.Event == PartyEventKind.StartCancelled);
        Assert.Equal(PartyReason.SavesNotSettled, cancelled.Reason);
        Assert.All(new[] { 0, 1 }, i => Assert.Equal(FreezeReason.None, w.Player(i).PlayerFreeze));
        Assert.Contains(w.Log, l => l.Contains("didn't settle in time", StringComparison.Ordinal));
        w.Town.Store.ReleaseHeld();
    }

    [Fact]
    public void A_member_whose_writes_stopped_cancels_the_start_at_once()
    {
        using var w = new World(players: 2);
        w.Form(1);
        w.Archway(0, inside: true);
        w.AllReady(0, 1);
        w.Change(0, 1);
        // Another writer: Bo's launch save meets a version the queue can't explain, and its writes stop.
        w.Town.Store.ForeignWrite(w.Heroes[1]);

        // Well before the settle limit.
        var sends = w.Step(Countdown + Settle / 2);

        Assert.NotNull(w.Town.Joins.Saves.StopReason(w.Heroes[1]));
        var cancelled = Assert.Single(To<PartyNoticeMessage>(sends, 0), n => n.Event == PartyEventKind.StartCancelled);
        Assert.Equal(PartyReason.SavesNotSettled, cancelled.Reason);
        Assert.Equal(FreezeReason.None, w.Player(0).PlayerFreeze);
    }

    public static TheoryData<string> Exits => new() { "leave", "disconnect", "remove" };

    [Theory]
    [MemberData(nameof(Exits))]
    public void A_leave_disconnect_or_removal_during_the_countdown_cancels_the_start_then_applies(string exit)
    {
        using var w = new World(players: 3);
        w.Form(1, 2);
        w.Archway(0, inside: true);
        w.AllReady(0, 1, 2);
        w.Step(Countdown / 2);
        var from = w.Sent.Count;

        switch (exit)
        {
            case "leave":
                Assert.Equal(PartyRefusal.None, w.Command(1, PartyCommand.Leave, 0));
                break;
            case "disconnect":
                w.Parties.Departed(w.Id(1), w.Town.Tick);
                w.Take();
                break;
            default:
                Assert.Equal(PartyRefusal.None, w.Command(0, PartyCommand.Remove, w.Id(1)));
                break;
        }

        var toAna = Notices(w.Sent.Skip(from), 0);
        Assert.Equal([PartyEventKind.StartCancelled, PartyEventKind.Left], toAna);
        Assert.Equal([w.Id(0), w.Id(2)], w.Registry.Roster(w.Registry.PartyIdOf(w.Id(0))));
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(FreezeReason.None, w.Player(i).PlayerFreeze));
        // The countdown that was running launches nothing.
        Assert.DoesNotContain(PartyEventKind.StartCancelled, Notices(w.Step(Countdown + Settle), 0));
        Assert.Equal(0, w.Parties.Starts.Running);
    }

    [Theory]
    [MemberData(nameof(Exits))]
    public void The_last_other_member_ending_a_party_during_the_countdown_still_tells_the_leader_the_start_was_cancelled(string exit)
    {
        using var w = new World(players: 2);
        w.Form(1);
        w.Archway(0, inside: true);
        w.AllReady(0, 1);
        w.Step(Countdown / 2);
        var from = w.Sent.Count;

        switch (exit)
        {
            case "leave":
                Assert.Equal(PartyRefusal.None, w.Command(1, PartyCommand.Leave, 0));
                break;
            case "disconnect":
                w.Parties.Departed(w.Id(1), w.Town.Tick);
                w.Take();
                break;
            default:
                Assert.Equal(PartyRefusal.None, w.Command(0, PartyCommand.Remove, w.Id(1)));
                break;
        }

        Assert.Equal([PartyEventKind.StartCancelled, PartyEventKind.Dissolved], Notices(w.Sent.Skip(from), 0));
        Assert.All(new[] { 0, 1 }, i => Assert.Equal(FreezeReason.None, w.Player(i).PlayerFreeze));
        Assert.Equal(0, w.Parties.Starts.Running);
    }

    [Fact]
    public void A_solo_player_starts_alone_and_a_player_in_the_archway_during_its_own_start_asks_for_nothing_more()
    {
        using var w = new World(players: 2);

        var sends = w.Archway(0, inside: true);
        Assert.Equal([PartyEventKind.ReadyCheckOpened], Notices(sends, 0));
        Assert.Empty(To<PartyNoticeMessage>(sends, 1));
        Assert.Equal(FreezeReason.None, w.Player(1).PlayerFreeze);

        w.Archway(0, inside: false);
        Assert.Empty(w.Archway(0, inside: true));
        Assert.Equal(1, w.Parties.Starts.Running);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_replacing_join_of_a_frozen_player_cancels_the_start_for_everyone_and_the_new_connection_is_told(bool party, bool countdown)
    {
        const int NewPeer = 9;
        using var w = new World(players: party ? 2 : 1);
        if (party) w.Form(1);
        int[] members = party ? [0, 1] : [0];
        var replaced = party ? 1 : 0;
        var ids = members.Select(w.Id).ToArray();
        var players = members.Select(w.Player).ToArray();
        w.Archway(0, inside: true);
        var start = w.StartOf(0);
        if (countdown) w.AllReady(members);
        w.Step();
        Assert.All(players, p => Assert.Equal(FreezeReason.DungeonStart, p.PlayerFreeze));

        var sends = w.Rejoin(replaced, NewPeer);

        Assert.All(players, p => Assert.Equal(FreezeReason.None, p.PlayerFreeze));
        Assert.Equal(0, w.Parties.Starts.Running);
        Assert.All(ids, id => Assert.False(w.Registry.IsFrozen(id)));
        var toNew = sends.Where(s => s.PeerId == NewPeer).Select(s => s.Message).ToList();
        var notice = Assert.Single(toNew.OfType<PartyNoticeMessage>());
        Assert.Equal((PartyEventKind.StartCancelled, PartyReason.Disconnected, ids[replaced], start),
            (notice.Event, notice.Reason, notice.Player, notice.StartId));
        var state = Assert.Single(toNew.OfType<PartyStateMessage>());
        Assert.Equal(PartyPhase.Open, state.Phase);
        if (party)
        {
            // The replaced member stays in the party, and the leader is told too.
            Assert.Equal(ids, state.Members.Select(m => m.Player));
            Assert.Contains(PartyEventKind.StartCancelled, Notices(sends, 0));
        }
        // Nothing is left of the start: walking out and back in opens a new check, which reaches the new connection.
        w.Step();
        w.Parties.Archway(ids[0], inside: false, w.Town.Tick);
        w.Parties.Archway(ids[0], inside: true, w.Town.Tick);
        var reopened = w.Take();
        Assert.NotEqual(start, w.Registry.StartIdOf(ids[0]));
        Assert.Contains(reopened, s => s.PeerId == NewPeer && s.Message is PartyNoticeMessage { Event: PartyEventKind.ReadyCheckOpened });
    }
}
