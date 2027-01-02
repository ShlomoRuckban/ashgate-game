using Ashgate.Online.Instances;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Instances;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The town's dungeons: a settled start launches an instance, its ready report moves the leases, then the handoff; every way it fails.</summary>
public partial class TownDungeonsTests
{
    private const int Countdown = 10;
    private const int Settle = 120;
    private const int StartTimeout = 200;
    private const int Link = 7;

    private sealed class Launcher : IDungeonLauncher
    {
        public List<DungeonInstance> Started { get; } = [];

        public List<long> Stopped { get; } = [];

        public bool Refuse { get; set; }

        public bool Start(DungeonInstance instance, out string? error)
        {
            error = Refuse ? "refused by the test" : null;
            if (!Refuse) Started.Add(instance);
            return !Refuse;
        }

        public void Stop(long instanceId) => Stopped.Add(instanceId);

        public Dictionary<long, ProcessIdentity> Watched { get; } = [];

        /// <summary>Each started instance's process, as the glue would report it (its id times 1000).</summary>
        public ProcessIdentity? IdentityOf(long instanceId) => Started.Any(i => i.Id == instanceId) ? new ProcessIdentity((int)instanceId * 1000, 1_767_000_000_000) : null;

        public void Watch(long instanceId, ProcessIdentity process) => Watched[instanceId] = process;
    }

    private sealed class World : IDisposable
    {
        private int _observed;

        /// <param name="join">False: the heroes have accounts but haven't joined (a restarted town before its first join).</param>
        public World(int players = 1, InstanceLimits? limits = null, IdRangeFile? ranges = null, bool join = true)
        {
            for (var i = 0; i < players; i++)
            {
                Heroes.Add(Town.Character($"Hero{i}", level: 3 + i));
                var (token, account) = Town.Account($"acc{i}", Heroes[i]);
                Tokens.Add(token);
                Accounts.Add(account);
                if (join) Town.Join(Peer(i), token, Heroes[i]);
            }
            Town.Run();
            Registry = new PartyRegistry(new PartyLimits { ReadyCheckCooldownTicks = 1, StartCountdownTicks = Countdown, StartSettleTicks = Settle });
            Parties = new TownParties(Town.Joins, Registry, log: Log.Add);
            Dungeons = new TownDungeons(Town.Joins, Parties, Launcher, limits ?? new InstanceLimits { StartTimeoutTicks = StartTimeout }, StoreLink = new StoreLinkServer(Town.Store),
                "", Log.Add, new SeededSecrets(), Errors.Add, ranges);
            foreach (var joined in Town.Events.OfType<PlayerJoined>()) Parties.Joined(joined.Lease, joined.Resumed, Town.Tick);
            _observed = Town.Events.Count;
            Step();
        }

        public TownWorld Town { get; } = new();

        public List<Guid> Heroes { get; } = [];

        public List<string> Tokens { get; } = [];

        public List<JoinedAccount> Accounts { get; } = [];

        /// <summary>A second character on hero <paramref name="index"/>'s account, and a session of that account that may join it.</summary>
        public (Guid Character, string Token) Alt(int index)
        {
            var alt = Town.Character($"Alt{index}", level: 9);
            var token = $"token_alt{index}_{Guid.NewGuid():N}";
            Town.Check.Add(token, Accounts[index], [Heroes[index], alt]);
            return (alt, token);
        }

        /// <summary>Hero <paramref name="index"/> handed off and its connection gone to the dungeon: the dungeon holds the character, the town no lease.</summary>
        public Dictionary<Guid, string> InDungeon(int index = 0)
        {
            Launch();
            var tokens = Ready();
            StepUntil(() => Sends.Any(s => s.Message is DungeonHandoffMessage));
            Town.Leave(Peer(index));
            Observe();
            Assert.Null(Lease(index));
            LinkSends.Clear();
            return tokens;
        }

        public PartyRegistry Registry { get; }

        public TownParties Parties { get; }

        public TownDungeons Dungeons { get; }

        public StoreLinkServer StoreLink { get; }

        public Launcher Launcher { get; } = new();

        public List<string> Log { get; } = [];

        public List<string> Errors { get; } = [];

        public List<(int Link, IMessage Message)> LinkSends { get; } = [];

        public List<TownChatSend> Sends { get; } = [];

        public List<(int Peer, DisconnectReason Reason)> Kicks { get; } = [];

        public static int Peer(int index) => 2 + index;

        public long Id(int index) => Town.Joins.Leases.First(l => l.CharacterId == Heroes[index]).PlayerId;

        public TownLease? Lease(int index) => Town.Joins.Leases.FirstOrDefault(l => l.CharacterId == Heroes[index]);

        public DungeonInstance Instance => Assert.Single(Launcher.Started);

        /// <summary>One town tick as <c>TownServer</c> runs it: the joins (their events to the dungeons), the starts, the instances.</summary>
        public void Step(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Town.Run();
                Observe();
                Parties.Tick(Town.Tick);
                Dungeons.Update(Town.Tick);
                Take();
            }
        }

        public void StepUntil(Func<bool> done, int maxTicks = 400)
        {
            for (var i = 0; i < maxTicks && !done(); i++) Step();
            Assert.True(done(), "timed out stepping the town");
        }

        /// <summary>The town's join events to the dungeons, and each join to the parties after them, as <c>TownServer</c> hands them on.</summary>
        public void Observe()
        {
            for (; _observed < Town.Events.Count; _observed++)
            {
                var e = Town.Events[_observed];
                Dungeons.Observe(e);
                if (e is PlayerJoined joined) Parties.Joined(joined.Lease, joined.Resumed, Town.Tick);
            }
        }

        /// <summary>A new connection <paramref name="peer"/> of hero <paramref name="index"/>'s account joins the town; its join answer, or null if refused.</summary>
        public JoinResultMessage? JoinAgain(int index, int peer)
        {
            var from = Town.Events.Count;
            Town.Join(peer, Tokens[index], Heroes[index]);
            JoinResultMessage? Answer() => Town.Events.Skip(from).Select(e => e switch
            {
                PlayerJoined j when j.PeerId == peer => j.Result,
                JoinRefused r when r.PeerId == peer => r.Result,
                _ => null,
            }).LastOrDefault(r => r is not null);
            for (var i = 0; i < 10 && Answer() is null; i++) Step();
            Observe();
            Take();
            return Answer();
        }

        /// <summary>The party states sent to <paramref name="peer"/>, oldest first.</summary>
        public List<PartyStateMessage> StatesTo(int peer) => [.. Sends.Where(s => s.PeerId == peer).Select(s => s.Message).OfType<PartyStateMessage>()];

        /// <summary>The town's link pings, kept out of <see cref="LinkSends"/>; answered at once while <see cref="AnswerPings"/> (a dungeon that runs).</summary>
        public List<(int Link, Ping Ping)> Pings { get; } = [];

        public bool AnswerPings { get; set; } = true;

        public void Take()
        {
            foreach (var send in Dungeons.TakeLinkSends())
            {
                if (send.Message is not Ping ping)
                {
                    LinkSends.Add(send);
                    continue;
                }
                Pings.Add((send.Link, ping));
                if (!AnswerPings) continue;
                Assert.True(MessageCodec.TryEncode(new Pong(ping.Sequence, ping.SentTick, Town.Tick), out var pong, out _, ControlLink.Catalog));
                Dungeons.LinkPacket(send.Link, pong, Town.Tick);
            }
            Sends.AddRange(Dungeons.TakeSends());
            Sends.AddRange(Parties.TakeSends());
            Kicks.AddRange(Dungeons.TakeKicks());
        }

        /// <summary>Everyone in the archway and ready: the countdown, the saves, then the launch.</summary>
        public void Launch()
        {
            if (Heroes.Count > 1)
                for (var i = 1; i < Heroes.Count; i++)
                {
                    Parties.Handle(Peer(0), new PartyCommandMessage(1, PartyCommand.Invite, Id(i)), Town.Tick);
                    Parties.Handle(Peer(i), new PartyCommandMessage(1, PartyCommand.Accept, Id(0)), Town.Tick);
                }
            Parties.Archway(Id(0), true, Town.Tick);
            var start = Registry.StartIdOf(Id(0));
            for (var i = 0; i < Heroes.Count; i++) Parties.Handle(Peer(i), new PartyCommandMessage(1, PartyCommand.Ready, start), Town.Tick);
            Take();
            StepUntil(() => Launcher.Started.Count > 0 || Sends.Any(s => s.Message is PartyNoticeMessage { Event: PartyEventKind.StartCancelled }));
        }

        public void Packet(IMessage message)
        {
            Assert.True(MessageCodec.TryEncode(message, out var packet, out var refusal, ControlLink.Catalog), $"encode refused: {refusal}");
            Dungeons.LinkPacket(Link, packet, Town.Tick);
            Take();
        }

        /// <summary>The instance's process links and reports ready with one token per member; the tokens, by character.</summary>
        public Dictionary<Guid, string> Ready()
        {
            Dungeons.LinkConnected(Link);
            Packet(new LinkHello(Instance.Id, Instance.Secret));
            Assert.Contains(LinkSends, s => s.Message is RosterMessage);
            var tokens = Heroes.ToDictionary(h => h, h => new string((char)('a' + Heroes.IndexOf(h)), Secrets.TextLength));
            Packet(new InstanceReady([.. tokens.Select(t => new JoinTokenEntry(t.Key, t.Value))]));
            return tokens;
        }

        public void Dispose() => Town.Dispose();
    }

    private static List<PartyNoticeMessage> Cancels(World w) =>
        [.. w.Sends.Select(s => s.Message).OfType<PartyNoticeMessage>().Where(n => n.Event == PartyEventKind.StartCancelled)];

    [Fact]
    public void A_ready_instance_moves_each_lease_after_its_save_then_hands_each_connection_its_dungeon()
    {
        using var w = new World(players: 2);
        w.Launch();
        var instance = w.Instance;
        Assert.Equal(InstanceState.Starting, instance.State);
        Assert.Equal(w.Heroes.ToHashSet(), instance.Roster.Select(m => m.CharacterId).ToHashSet());
        Assert.All(new[] { 0, 1 }, i => Assert.Equal(LeaseState.Online, w.Lease(i)!.State));
        w.Lease(0)!.Player.AddExp(15);

        var tokens = w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage) || Cancels(w).Count > 0);

        var handoffs = w.Sends.Where(s => s.Message is DungeonHandoffMessage).ToList();
        Assert.Equal(2, handoffs.Count);
        foreach (var i in new[] { 0, 1 })
        {
            var h = Assert.Single(handoffs, s => s.PeerId == World.Peer(i));
            Assert.Equal(new DungeonHandoffMessage("", instance.Port, tokens[w.Heroes[i]]), h.Message);
            Assert.Equal(LeaseState.Moved, w.Lease(i)!.State);
            Assert.False(w.Town.Joins.Saves.IsHeld(w.Heroes[i]));
        }
        // The lease moved only after the save that carried the change was stored.
        Assert.Equal(w.Lease(0)!.Player.Level.Exp, w.Town.Store.Stored(w.Heroes[0])!.Value.Character.Xp);
        Assert.Equal(InstanceState.Running, instance.State);
        Assert.Equal(MemberPlace.Dungeon, w.Registry.PlaceOf(w.Id(0)));
        Assert.Empty(Cancels(w));
        Assert.Empty(w.Kicks);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_connection_still_in_town_when_the_dungeon_gives_its_character_back_is_closed_so_it_can_join_again()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        Assert.Equal(LeaseState.Moved, w.Lease(0)!.State);
        Assert.Empty(w.Kicks);

        w.Packet(new PlayerSaved(w.Heroes[0]));

        Assert.Equal((World.Peer(0), DisconnectReason.HandoffNotFollowed), Assert.Single(w.Kicks));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_connection_still_in_town_once_its_token_ran_out_is_closed_though_the_dungeon_still_holds_its_character()
    {
        const int expiry = 120;
        using var w = new World(limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, TokenExpiryTicks = expiry });
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));

        w.Step(expiry - 2);
        Assert.Empty(w.Kicks);
        w.Step(2);

        Assert.Equal((World.Peer(0), DisconnectReason.HandoffNotFollowed), Assert.Single(w.Kicks));
        Assert.NotNull(w.Dungeons.InstanceOf(w.Heroes[0]));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_start_cancelled_after_its_leases_moved_takes_every_member_out_of_the_party()
    {
        using var w = new World(players: 2);
        w.Launch();
        var ids = new[] { w.Id(0), w.Id(1) };
        Assert.All(ids, id => Assert.NotEqual(0, w.Registry.PartyIdOf(id)));
        w.Ready();
        w.Dungeons.LinkClosed(Link);
        w.Take();
        w.StepUntil(() => w.Kicks.Count == 2);

        // As TownServer does: each kicked connection closes, and the town's events reach the dungeons.
        foreach (var (peer, _) in w.Kicks) w.Town.Leave(peer);
        w.Observe();
        w.Take();

        Assert.All(w.Town.Events.OfType<PlayerDeparted>(), d => Assert.True(d.ToDungeon));
        Assert.All(ids, id => Assert.Equal(0, w.Registry.PartyIdOf(id)));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_whose_connection_left_before_the_cancel_is_taken_out_of_the_party_by_the_cancel()
    {
        using var w = new World(players: 2);
        w.Launch();
        var ids = new[] { w.Id(0), w.Id(1) };
        w.Town.Store.HoldWrites();
        w.Ready();
        // Both are moving (their release saves held); the first one's connection leaves for the dungeon early.
        w.Town.Leave(World.Peer(0));
        w.Observe();
        Assert.True(w.Town.Events.OfType<PlayerDeparted>().Single().ToDungeon);
        Assert.NotEqual(0, w.Registry.PartyIdOf(ids[0]));

        w.Dungeons.LinkClosed(Link);
        w.Take();
        w.Town.Store.ReleaseHeld();
        w.StepUntil(() => w.Kicks.Count == 1);
        foreach (var (peer, _) in w.Kicks) w.Town.Leave(peer);
        w.Observe();
        w.Take();
        w.Step();

        Assert.All(ids, id => Assert.Equal(0, w.Registry.PartyIdOf(id)));
        // The early leaver left the town's parties too, so nothing is kept for either.
        Assert.Equal(0, w.Parties.KeptPlayers);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_let_go_by_the_dungeon_stays_in_its_party_away_until_its_town_join_comes_back_under_the_same_id()
    {
        using var w = new World(players: 2);
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Count(s => s.Message is DungeonHandoffMessage) == 2);
        var ids = new[] { w.Id(0), w.Id(1) };
        var party = w.Registry.PartyIdOf(ids[0]);
        foreach (var i in new[] { 0, 1 }) w.Town.Leave(World.Peer(i));
        w.Observe();
        w.Take();

        // The leader is let go first; until its join arrives it is still away.
        w.Packet(new PlayerSaved(w.Heroes[0]));
        w.Step(3);
        Assert.Equal(1, w.Dungeons.Returning);
        Assert.Equal(MemberPlace.Dungeon, w.Registry.PlaceOf(ids[0]));
        Assert.Equal(party, w.Registry.PartyIdOf(ids[0]));

        Assert.Equal(ids[0], w.JoinAgain(0, 20)!.PlayerId);
        Assert.Equal(0, w.Dungeons.Returning);
        Assert.Equal(MemberPlace.Town, w.Registry.PlaceOf(ids[0]));
        var back = w.StatesTo(20).Last();
        Assert.Equal((party, ids[0]), (back.PartyId, back.Leader));
        Assert.Equal([(ids[0], MemberPlace.Town), (ids[1], MemberPlace.Dungeon)], back.Members.Select(m => (m.Player, m.Place)));
        Assert.Equal(PartyRefusal.MembersAway, w.Registry.OpenReadyCheck(ids[0], w.Town.Tick));

        // The other member is let go but hasn't joined yet: still kept out of a ready check.
        w.Packet(new PlayerSaved(w.Heroes[1]));
        w.Step(3);
        Assert.Equal(MemberPlace.Dungeon, w.Registry.PlaceOf(ids[1]));
        Assert.Equal(PartyRefusal.MembersAway, w.Registry.OpenReadyCheck(ids[0], w.Town.Tick));

        Assert.Equal(ids[1], w.JoinAgain(1, 21)!.PlayerId);
        Assert.All(w.StatesTo(20).Last().Members, m => Assert.Equal(MemberPlace.Town, m.Place));
        Assert.Equal([ids[0], ids[1]], w.StatesTo(21).Last().Members.Select(m => m.Player));
        Assert.Equal(PartyRefusal.None, w.Registry.OpenReadyCheck(ids[0], w.Town.Tick));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_whose_town_join_doesnt_come_within_the_window_leaves_its_party_and_later_joins_under_a_new_id_with_no_party()
    {
        const int expiry = 120;
        using var w = new World(players: 3, limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, TokenExpiryTicks = expiry });
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Count(s => s.Message is DungeonHandoffMessage) == 3);
        var ids = new[] { w.Id(0), w.Id(1), w.Id(2) };
        var party = w.Registry.PartyIdOf(ids[0]);
        for (var i = 0; i < 3; i++) w.Town.Leave(World.Peer(i));
        w.Observe();
        w.Take();
        var kept = w.Parties.KeptPlayers;

        w.Packet(new PlayerSaved(w.Heroes[2]));
        w.Step(expiry - 2);
        Assert.Equal(party, w.Registry.PartyIdOf(ids[2]));
        Assert.Equal(MemberPlace.Dungeon, w.Registry.PlaceOf(ids[2]));
        w.Step(2);

        Assert.Equal(0, w.Registry.PartyIdOf(ids[2]));
        Assert.Equal(MemberPlace.Town, w.Registry.PlaceOf(ids[2]));
        Assert.Equal([ids[0], ids[1]], w.Registry.Roster(party));
        Assert.Equal(kept - 1, w.Parties.KeptPlayers);
        Assert.Equal(0, w.Dungeons.Returning);

        var late = w.JoinAgain(2, 22)!;
        Assert.True(late.Joined);
        Assert.NotEqual(ids[2], late.PlayerId);
        Assert.Equal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []), Assert.Single(w.StatesTo(22)));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_town_join_that_arrives_within_the_window_keeps_the_party_even_when_its_read_ends_after_the_window()
    {
        const int expiry = 120;
        using var w = new World(players: 3, limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, TokenExpiryTicks = expiry });
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Count(s => s.Message is DungeonHandoffMessage) == 3);
        var ids = new[] { w.Id(0), w.Id(1), w.Id(2) };
        var party = w.Registry.PartyIdOf(ids[0]);
        for (var i = 0; i < 3; i++) w.Town.Leave(World.Peer(i));
        w.Observe();
        w.Take();

        w.Packet(new PlayerSaved(w.Heroes[2]));
        var released = w.Town.Tick;
        w.Step(expiry - 2);
        w.Town.Reads.HoldReads();
        w.Town.Join(22, w.Tokens[2], w.Heroes[2]);
        w.Step(7);
        Assert.Equal(released + expiry + 5, w.Town.Tick);
        Assert.True(w.Town.Joins.IsJoining(w.Heroes[2]), "setup: the join isn't pending past the window");
        Assert.Equal(party, w.Registry.PartyIdOf(ids[2]));
        Assert.Equal(1, w.Dungeons.Returning);

        w.Town.Reads.ReleaseReads();
        w.Town.RunUntil(() => w.Town.Events.OfType<PlayerJoined>().Any(j => j.PeerId == 22));
        w.Step();

        var joined = w.Town.Events.OfType<PlayerJoined>().Single(j => j.PeerId == 22);
        Assert.Equal(ids[2], joined.Lease.PlayerId);
        Assert.Equal(party, w.Registry.PartyIdOf(ids[2]));
        Assert.Equal(0, w.Dungeons.Returning);
        var back = w.StatesTo(22).Last();
        Assert.Equal(party, back.PartyId);
        Assert.Contains(back.Members, m => m.Player == ids[2] && m.Place == MemberPlace.Town);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_back_under_another_id_leaves_its_party_under_the_old_one_so_nobody_stays_away()
    {
        using var w = new World(players: 2);
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Count(s => s.Message is DungeonHandoffMessage) == 2);
        var ids = new[] { w.Id(0), w.Id(1) };
        foreach (var i in new[] { 0, 1 }) w.Town.Leave(World.Peer(i));
        w.Observe();
        w.Take();
        foreach (var i in new[] { 0, 1 }) w.Packet(new PlayerSaved(w.Heroes[i]));
        w.Step(3);
        Assert.Equal(ids[0], w.JoinAgain(0, 20)!.PlayerId);
        var kept = w.Parties.KeptPlayers;

        // The old id is refused (here: another lease holds the id the hook gives), so the join gets a new one.
        w.Town.Joins.ReturningPlayerId = _ => ids[0];
        var other = w.JoinAgain(1, 21)!;

        Assert.True(other.Joined);
        Assert.NotEqual(ids[1], other.PlayerId);
        Assert.Equal(0, w.Dungeons.Returning);
        Assert.Equal(0, w.Registry.PartyIdOf(ids[1]));
        Assert.NotEqual(MemberPlace.Dungeon, w.Registry.PlaceOf(ids[1]));
        Assert.NotEqual(PartyRefusal.MembersAway, w.Registry.OpenReadyCheck(ids[0], w.Town.Tick));
        Assert.Equal(kept, w.Parties.KeptPlayers);
        Assert.Equal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []), Assert.Single(w.StatesTo(21)));
        Assert.Contains(w.Log, l => l.Contains("the old one leaves its party", StringComparison.Ordinal));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_start_past_the_instance_limit_is_refused_with_its_own_reason_and_nobody_leaves_the_town()
    {
        using var w = new World(players: 2, limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, MaxInstances = 1 });
        // Two solo starts: the first takes the only instance.
        foreach (var i in new[] { 0, 1 })
        {
            w.Parties.Archway(w.Id(i), true, w.Town.Tick);
            w.Parties.Handle(World.Peer(i), new PartyCommandMessage(1, PartyCommand.Ready, w.Registry.StartIdOf(w.Id(i))), w.Town.Tick);
        }
        w.Take();
        w.StepUntil(() => Cancels(w).Count > 0);

        Assert.Single(w.Launcher.Started);
        var cancel = Assert.Single(Cancels(w));
        Assert.Equal(PartyReason.DungeonsFull, cancel.Reason);
        Assert.Contains(w.Sends, s => s.PeerId == World.Peer(1) && s.Message is PartyNoticeMessage { Event: PartyEventKind.StartCancelled, Reason: PartyReason.DungeonsFull });
        Assert.Equal("The dungeon start is cancelled: every dungeon is in use. Try again in a few minutes.", PartyText.StartCancelled(cancel.Reason, false, ""));
        Assert.Contains(w.Log, l => l.Contains("no instance (AtMaximum)", StringComparison.Ordinal));
        Assert.Equal(LeaseState.Online, w.Lease(1)!.State);
        Assert.Equal(FreezeReason.None, w.Lease(1)!.Player.PlayerFreeze);
        Assert.Null(w.Dungeons.InstanceOf(w.Heroes[1]));
        Assert.NotNull(w.Dungeons.InstanceOf(w.Heroes[0]));
    }

    [Fact]
    public void A_members_last_town_save_failing_cancels_the_start_stops_the_process_and_sends_the_moved_member_back()
    {
        using var w = new World(players: 2);
        w.Launch();
        var instance = w.Instance;
        var added = w.Lease(1)!.Player.Items.Inventory.TryAdd(w.Town.Session.Ids.Issue(TownWorld.Ore, Ashgate.Combat.Items.Rarity.Uncommon, 3));
        Assert.Equal(Ashgate.Combat.Items.ItemRefusal.None, added.Refusal);
        w.Town.Store.Inject(w.Heroes[1], StoreCall.SetItems, StoreInjection.Fail(Ashgate.BackendClient.BackendFailure.Invalid, 400));

        w.Ready();
        w.StepUntil(() => Cancels(w).Count > 0);
        w.StepUntil(() => w.Kicks.Count > 0);

        Assert.Equal(PartyReason.SavesNotSettled, Assert.Single(Cancels(w)).Reason);
        Assert.Equal(InstanceFailure.StartCancelled, instance.Failure);
        Assert.Contains(instance.Id, w.Launcher.Stopped);
        Assert.DoesNotContain(w.Sends, s => s.Message is DungeonHandoffMessage);
        Assert.Equal(LeaseState.Held, w.Lease(1)!.State);
        Assert.Contains(new PeerKicked(World.Peer(1), DisconnectReason.ProgressNotSaved), w.Town.Events);
        Assert.Equal((World.Peer(0), DisconnectReason.DungeonFailed), Assert.Single(w.Kicks));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void An_exited_process_whose_link_stays_open_is_counted_gone_once_the_drain_passed()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        var instance = w.Instance;

        w.Dungeons.ProcessExited(instance.Id, w.Town.Tick);
        w.Step(TownDungeons.DrainTicks - 1);
        Assert.False(instance.ProcessGone);
        w.Step(1);

        Assert.True(instance.ProcessGone);
        Assert.Empty(w.Dungeons.Manager.Live);
    }

    [Fact]
    public void The_towns_stop_tells_each_dungeon_and_is_done_only_once_its_process_is_gone()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        var instance = w.Instance;
        w.LinkSends.Clear();
        Assert.False(w.Dungeons.ShutdownDone(w.Town.Tick));

        w.Dungeons.BeginShutdown(w.Town.Tick);
        w.Take();

        Assert.Equal((Link, (IMessage)new ShuttingDown(ShutdownReason.TownStopping)), Assert.Single(w.LinkSends));
        w.Step(10);
        Assert.False(w.Dungeons.ShutdownDone(w.Town.Tick));
        w.Packet(new PlayerSaved(w.Heroes[0]));
        w.Packet(new ShuttingDown(ShutdownReason.TownStopping));
        w.Dungeons.ProcessExited(instance.Id, w.Town.Tick);
        Assert.False(w.Dungeons.ShutdownDone(w.Town.Tick));
        w.Dungeons.LinkClosed(Link);

        Assert.True(w.Dungeons.ShutdownDone(w.Town.Tick));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void The_towns_stop_gives_up_on_a_running_dungeon_that_never_exits_and_stops_its_process()
    {
        const int exit = 90;
        using var w = new World(limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, ExitTimeoutTicks = exit });
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        var instance = w.Instance;
        Assert.Equal(InstanceState.Running, instance.State);

        w.Dungeons.BeginShutdown(w.Town.Tick);
        w.Take();
        w.Step(exit + TownDungeons.DrainTicks - 2);
        Assert.DoesNotContain(instance.Id, w.Launcher.Stopped);
        Assert.False(w.Dungeons.ShutdownDone(w.Town.Tick));
        w.Step(2);

        Assert.True(w.Dungeons.ShutdownDone(w.Town.Tick));
        Assert.Contains(instance.Id, w.Launcher.Stopped);
        Assert.Contains(w.Log, l => l.Contains("didn't exit within the stop's wait", StringComparison.Ordinal));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void The_towns_stop_cancels_a_start_not_handed_off_and_gives_up_on_a_silent_dungeon_after_the_exit_timeout()
    {
        const int exit = 90;
        using var w = new World(limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, ExitTimeoutTicks = exit });
        w.Launch();
        var instance = w.Instance;

        w.Dungeons.BeginShutdown(w.Town.Tick);
        w.Take();

        Assert.Equal(PartyReason.DungeonUnavailable, Assert.Single(Cancels(w)).Reason);
        Assert.Contains(instance.Id, w.Launcher.Stopped);
        Assert.Equal(LeaseState.Online, w.Lease(0)!.State);
        var at = w.Town.Tick;
        w.Step(exit + TownDungeons.DrainTicks - 2);
        Assert.False(w.Dungeons.ShutdownDone(w.Town.Tick));
        w.Step(2);
        Assert.True(w.Town.Tick - at >= exit + TownDungeons.DrainTicks);
        Assert.True(w.Dungeons.ShutdownDone(w.Town.Tick));
    }

    [Fact]
    public void After_the_handoff_the_dungeons_report_gives_the_character_back_and_its_join_is_taken_again()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        w.Town.Leave(World.Peer(0));
        w.Observe();
        Assert.True(w.Town.Events.OfType<PlayerDeparted>().Last().ToDungeon);

        // A join meanwhile is routed back to the dungeon; it lets the character go before its token comes, so it is read in town.
        var from = w.Town.Events.Count;
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();
        Assert.Equal(new TokenRequest(w.Heroes[0]), Assert.Single(w.LinkSends, s => s.Message is TokenRequest).Message);
        Assert.DoesNotContain(w.Town.Events.Skip(from), e => e is JoinRefused or PlayerJoined or JoinRouted);

        w.Packet(new PlayerSaved(w.Heroes[0]));
        Assert.Null(w.Dungeons.InstanceOf(w.Heroes[0]));
        w.Step();
        Assert.Equal(9, w.Town.Events.OfType<PlayerJoined>().Last().PeerId);
        Assert.DoesNotContain(w.Town.Events, e => e is JoinRouted);
        Assert.Contains(w.Log, l => l.Contains("is the town's again (saved by the dungeon)", StringComparison.Ordinal));

        w.Packet(new ShuttingDown(ShutdownReason.RunOver));
        w.Dungeons.ProcessExited(w.Instance.Id, w.Town.Tick);
        Assert.False(w.Instance.ProcessGone);
        w.Dungeons.LinkClosed(Link);
        Assert.True(w.Instance.ProcessGone);
        Assert.Equal(InstanceState.Exited, w.Instance.State);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_process_that_cant_start_cancels_the_start_and_nobody_leaves_the_town()
    {
        using var w = new World();
        w.Launcher.Refuse = true;
        w.Launch();

        Assert.Equal(PartyReason.DungeonUnavailable, Assert.Single(Cancels(w)).Reason);
        Assert.Equal(LeaseState.Online, w.Lease(0)!.State);
        Assert.Equal(FreezeReason.None, w.Lease(0)!.Player.PlayerFreeze);
        Assert.Empty(w.Dungeons.Manager.Live);
        Assert.Null(w.Dungeons.InstanceOf(w.Heroes[0]));
    }

    [Fact]
    public void No_ready_report_in_time_fails_the_instance_stops_its_process_and_thaws_everyone_in_town()
    {
        using var w = new World();
        w.Launch();
        var instance = w.Instance;

        w.Step(StartTimeout + 2);

        Assert.Equal(PartyReason.DungeonUnavailable, Assert.Single(Cancels(w)).Reason);
        Assert.Equal(InstanceState.Failed, instance.State);
        Assert.Contains(instance.Id, w.Launcher.Stopped);
        Assert.Equal(LeaseState.Online, w.Lease(0)!.State);
        Assert.Equal(FreezeReason.None, w.Lease(0)!.Player.PlayerFreeze);
        Assert.Empty(w.Kicks);

        w.Dungeons.ProcessExited(instance.Id, w.Town.Tick);
        Assert.True(instance.ProcessGone);
        Assert.Empty(w.Dungeons.Manager.Live);
    }

    [Fact]
    public void A_link_lost_after_ready_sends_every_moved_member_back_to_enter_world()
    {
        using var w = new World(players: 2);
        w.Launch();
        w.Ready();
        // The link goes before the moves' saves come back.
        w.Dungeons.LinkClosed(Link);
        w.Take();
        w.StepUntil(() => w.Kicks.Count == 2);

        Assert.All(new[] { 0, 1 }, i => Assert.Contains((World.Peer(i), DisconnectReason.DungeonFailed), w.Kicks));
        Assert.DoesNotContain(w.Sends, s => s.Message is DungeonHandoffMessage);
        Assert.Equal(PartyReason.DungeonUnavailable, Cancels(w).First().Reason);
        Assert.Contains(w.Instance.Id, w.Launcher.Stopped);
    }

    [Fact]
    public void A_dungeon_that_exits_cleanly_before_the_handoff_cancels_the_start_when_its_process_is_gone()
    {
        using var w = new World(players: 2);
        w.Launch();
        var instance = w.Instance;
        // A change for each move's save, then the saves held: the moves are slower than the dungeon's token clock.
        foreach (var i in new[] { 0, 1 })
            w.Lease(i)!.Player.Items.Inventory.TryAdd(w.Town.Session.Ids.Issue(TownWorld.Ore, Ashgate.Combat.Items.Rarity.Uncommon, 1));
        w.Town.Store.HoldWrites();
        w.Ready();
        w.Step();
        Assert.All(new[] { 0, 1 }, i => Assert.Equal(LeaseState.Moving, w.Lease(i)!.State));
        Assert.Empty(Cancels(w));

        // The tokens ran out unused: the dungeon lets both go unloaded, shuts down and exits with nobody held.
        foreach (var hero in w.Heroes) w.Packet(new PlayerSaved(hero));
        w.Packet(new ShuttingDown(ShutdownReason.RunOver));
        w.Dungeons.ProcessExited(instance.Id, w.Town.Tick);
        w.Dungeons.LinkClosed(Link);
        w.Take();

        Assert.Equal(InstanceState.Exited, instance.State);
        // One notice per member, all for the server's cancel.
        Assert.Equal(2, Cancels(w).Count);
        Assert.All(Cancels(w), n => Assert.Equal(PartyReason.DungeonUnavailable, n.Reason));
        Assert.Equal(0, w.Registry.StartIdOf(w.Id(0)));
        Assert.Empty(w.Errors);
        w.Town.Store.ReleaseHeld();
    }

    [Fact]
    public void A_cancel_before_the_handoff_stops_the_process()
    {
        using var w = new World(players: 2);
        w.Launch();
        var instance = w.Instance;

        w.Parties.Handle(World.Peer(1), new PartyCommandMessage(2, PartyCommand.Leave, 0), w.Town.Tick);
        w.Take();

        Assert.NotEmpty(Cancels(w));
        Assert.Equal(InstanceState.Failed, instance.State);
        Assert.Equal(InstanceFailure.StartCancelled, instance.Failure);
        Assert.Contains(instance.Id, w.Launcher.Stopped);
    }

    [Fact]
    public void A_store_call_for_a_character_the_instance_doesnt_hold_is_refused_and_one_it_holds_is_answered()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        w.LinkSends.Clear();

        var stranger = Guid.NewGuid();
        w.Packet(new StoreCallMessage(1, 0, 1, StoreCall.GetCharacter, stranger, ""));
        w.Packet(new StoreCallMessage(2, 0, 1, StoreCall.GetCharacter, w.Heroes[0], ""));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!w.LinkSends.Any(s => s.Message is StoreAnswerMessage) && watch.ElapsedMilliseconds < TestWaits.DeadlineMs)
        {
            Thread.Sleep(1);
            w.Take();
        }
        Assert.Single(w.LinkSends, s => s.Message is StoreAnswerMessage);
        Assert.DoesNotContain(w.Town.Store.Log, e => e.Id == stranger);
        var answer = (StoreAnswerMessage)w.LinkSends.First(s => s.Message is StoreAnswerMessage).Message;
        Assert.Equal((2u, Ashgate.BackendClient.BackendFailure.None), (answer.RequestId, answer.Failure));
    }

    private const int LeaderBack = 20;

    /// <summary>
    /// A party of <paramref name="players"/> handed off; the dungeon let the leader (hero 0) go and it joined the town again on
    /// <see cref="LeaderBack"/>. The player ids by hero (the others have no lease in town).
    /// </summary>
    private static (World World, long[] Ids) LeaderBackInTown(int players)
    {
        var w = new World(players);
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Count(s => s.Message is DungeonHandoffMessage) == players);
        var ids = Enumerable.Range(0, players).Select(w.Id).ToArray();
        for (var i = 0; i < players; i++) w.Town.Leave(World.Peer(i));
        w.Observe();
        w.Take();
        w.Packet(new PlayerSaved(w.Heroes[0]));
        w.Step(3);
        Assert.Equal(ids[0], w.JoinAgain(0, LeaderBack)!.PlayerId);
        Assert.True(w.Registry.PartyIdOf(ids[0]) != 0, "setup: the leader isn't in its party");
        w.LinkSends.Clear();
        w.Sends.Clear();
        return (w, ids);
    }

    private static ChatLineMessage PartyLine(string sender, string text) => new(Online.Chat.ChatChannel.Party, sender, text);

    private static List<int> PeersGot(World w, string text) =>
        [.. w.Sends.Where(s => s.Message is ChatLineMessage { Channel: Online.Chat.ChatChannel.Party } l && l.Text == text).Select(s => s.PeerId).Order()];

    /// <summary>A player outside the run joins the town on <paramref name="peer"/> and the leader's party; its player id.</summary>
    private static long LateMember(World w, long leader, int peer)
    {
        var hero = w.Town.Character("Late", level: 2);
        var (token, _) = w.Town.Account("late", hero);
        w.Town.Join(peer, token, hero);
        w.StepUntil(() => w.Town.Joins.Leases.Any(l => l.CharacterId == hero && l.State == LeaseState.Online));
        var id = w.Town.Joins.Leases.First(l => l.CharacterId == hero).PlayerId;
        Assert.Equal(PartyRefusal.None, w.Registry.Invite(leader, id, w.Town.Tick));
        Assert.Equal(PartyRefusal.None, w.Registry.Accept(id, leader, w.Town.Tick));
        w.Step();
        w.Sends.Clear();
        return id;
    }

    [Fact]
    public void A_dungeon_players_party_line_reaches_the_roster_members_back_in_town_and_nobody_else()
    {
        var (w, ids) = LeaderBackInTown(players: 3);
        using var cleanup = w;
        LateMember(w, ids[0], 30);

        w.Packet(new PartyChatLine(w.Heroes[1], "Hero1", "from below"));

        // The leader is back in town; hero 2 is still in the dungeon (it routes its own players); the late member is on no roster.
        Assert.Equal([LeaderBack], PeersGot(w, "from below"));
        Assert.Equal(PartyLine("Hero1", "from below"), w.Sends.Single().Message);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_town_players_party_line_crosses_to_the_dungeon_only_from_a_roster_member_while_the_dungeon_holds_another_member()
    {
        var (w, ids) = LeaderBackInTown(players: 2);
        using var cleanup = w;
        var late = LateMember(w, ids[0], 30);
        var lateHero = w.Town.Joins.Leases.First(l => l.PlayerId == late).CharacterId;

        w.Dungeons.RelayPartyLine(ids[0], w.Heroes[0], PartyLine("Hero0", "from town"));
        w.Dungeons.RelayPartyLine(late, lateHero, PartyLine("Late", "from the late one"));
        w.Take();

        var line = Assert.Single(w.LinkSends);
        Assert.Equal((Link, (IMessage)new PartyChatLine(w.Heroes[0], "Hero0", "from town")), line);

        // Once the dungeon let its last other member go, nobody there is left to hear it.
        w.LinkSends.Clear();
        w.Packet(new PlayerSaved(w.Heroes[1]));
        w.Dungeons.RelayPartyLine(ids[0], w.Heroes[0], PartyLine("Hero0", "nobody below"));
        w.Take();
        Assert.DoesNotContain(w.LinkSends, s => s.Message is PartyChatLine);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_removed_in_town_is_reported_to_the_dungeon_once_and_before_any_later_line_and_its_lines_reach_nobody_in_town()
    {
        var (w, ids) = LeaderBackInTown(players: 3);
        using var cleanup = w;

        Assert.Equal(PartyRefusal.None, w.Registry.Remove(ids[0], ids[2], w.Town.Tick));
        w.Dungeons.RelayPartyLine(ids[0], w.Heroes[0], PartyLine("Hero0", "after the removal"));
        w.Take();
        w.Step(3);

        Assert.Equal(
            new IMessage[] { new PartyMemberLeft(w.Heroes[2]), new PartyChatLine(w.Heroes[0], "Hero0", "after the removal") },
            w.LinkSends.Where(s => s.Link == Link).Select(s => s.Message));

        w.Packet(new PartyChatLine(w.Heroes[2], "Hero2", "removed but talking"));
        w.Packet(new PartyChatLine(w.Heroes[1], "Hero1", "still in"));
        Assert.Empty(PeersGot(w, "removed but talking"));
        Assert.Equal([LeaderBack], PeersGot(w, "still in"));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_who_left_mid_run_and_was_invited_back_stays_out_of_the_runs_lines_both_ways()
    {
        var (w, ids) = LeaderBackInTown(players: 3);
        using var cleanup = w;
        w.Packet(new PlayerSaved(w.Heroes[2]));
        w.Step(3);
        Assert.Equal(ids[2], w.JoinAgain(2, 21)!.PlayerId);

        Assert.Equal(PartyRefusal.None, w.Registry.Leave(ids[2], w.Town.Tick));
        w.Step();
        Assert.Contains(w.LinkSends, s => s.Message is PartyMemberLeft m && m.CharacterId == w.Heroes[2]);
        Assert.Equal(PartyRefusal.None, w.Registry.Invite(ids[0], ids[2], w.Town.Tick));
        Assert.Equal(PartyRefusal.None, w.Registry.Accept(ids[2], ids[0], w.Town.Tick));
        Assert.Equal(w.Registry.PartyIdOf(ids[0]), w.Registry.PartyIdOf(ids[2]));
        w.Step();
        w.LinkSends.Clear();
        w.Sends.Clear();

        w.Packet(new PartyChatLine(w.Heroes[1], "Hero1", "from below"));
        w.Dungeons.RelayPartyLine(ids[2], w.Heroes[2], PartyLine("Hero2", "from the one back"));
        w.Take();

        // The dungeon keeps hero 2 out for the rest of the run, so the town does too: neither way, never just one.
        var heardBelow = w.LinkSends.Any(s => s.Message is PartyChatLine { Text: "from the one back" });
        var heardHere = PeersGot(w, "from below").Contains(21);
        Assert.Equal(heardBelow, heardHere);
        Assert.False(heardHere);
        Assert.Equal([LeaderBack], PeersGot(w, "from below"));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_roster_member_leaving_the_party_in_town_is_reported_on_the_next_update()
    {
        var (w, ids) = LeaderBackInTown(players: 3);
        using var cleanup = w;

        // The leader leaves in town: the lead passes, and the dungeon hears it on the next update.
        Assert.Equal(PartyRefusal.None, w.Registry.Leave(ids[0], w.Town.Tick));
        w.Step();

        Assert.Equal(new IMessage[] { new PartyMemberLeft(w.Heroes[0]) }, w.LinkSends.Select(s => s.Message));
        Assert.Empty(w.Errors);
    }

    private static string Fresh(char c) => new(c, Secrets.TextLength);

    [Fact]
    public void A_join_for_a_character_its_dungeon_holds_is_routed_back_there_with_a_fresh_token_and_never_read_in_town()
    {
        using var w = new World();
        w.InDungeon();
        var reads = w.Town.ReadsOf(w.Heroes[0]);
        var writes = w.Town.Writes(w.Heroes[0]);

        var from = w.Town.Events.Count;
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();
        Assert.Equal(new TokenRequest(w.Heroes[0]), Assert.Single(w.LinkSends).Message);
        w.Packet(new TokenIssued(w.Heroes[0], Fresh('q')));
        w.Step();

        var routed = w.Town.Single<JoinRouted>();
        Assert.Equal((9, w.Heroes[0]), (routed.PeerId, routed.CharacterId));
        Assert.Equal(new DungeonHandoffMessage("", w.Instance.Port, Fresh('q')), routed.Handoff);
        Assert.DoesNotContain(w.Town.Events.Skip(from), e => e is JoinRefused or PlayerJoined);
        Assert.Equal((reads, writes), (w.Town.ReadsOf(w.Heroes[0]), w.Town.Writes(w.Heroes[0])));
        Assert.Null(w.Lease(0));
        Assert.Equal(1, w.Town.Joins.RoutedPeers);

        // Another join on the routed connection is ignored; the connection leaves for the dungeon.
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();
        Assert.Single(w.LinkSends, s => s.Message is TokenRequest);
        w.Town.Leave(9);
        Assert.Equal(0, w.Town.Joins.RoutedPeers);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_routed_connection_still_in_town_once_its_token_ran_out_is_closed()
    {
        const int expiry = 120;
        using var w = new World(limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, TokenExpiryTicks = expiry });
        w.InDungeon();
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();
        w.Packet(new TokenIssued(w.Heroes[0], Fresh('q')));
        w.Step();
        Assert.Single(w.Town.Events.OfType<JoinRouted>());

        w.Step(expiry - 2);
        Assert.DoesNotContain(w.Town.Events, e => e is PeerKicked { PeerId: 9 });
        w.Step(2);

        Assert.Equal(DisconnectReason.HandoffNotFollowed, Assert.Single(w.Town.Events.OfType<PeerKicked>(), k => k.PeerId == 9).Reason);
    }

    [Fact]
    public void A_join_whose_old_connection_lost_the_handoff_ends_that_connection_and_is_routed()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        Assert.Equal(LeaseState.Moved, w.Lease(0)!.State);
        w.LinkSends.Clear();

        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();

        Assert.Equal(DisconnectReason.ReplacedByNewerJoin, Assert.Single(w.Town.Events.OfType<PeerKicked>(), k => k.PeerId == World.Peer(0)).Reason);
        Assert.True(w.Town.Events.OfType<PlayerDeparted>().Last().ToDungeon);
        Assert.Null(w.Lease(0));
        Assert.Equal(new TokenRequest(w.Heroes[0]), Assert.Single(w.LinkSends).Message);
        w.Packet(new TokenIssued(w.Heroes[0], Fresh('q')));
        w.Step();
        Assert.Equal(9, w.Town.Single<JoinRouted>().PeerId);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void Of_two_token_requests_for_one_character_only_the_last_answer_is_handed_on()
    {
        using var w = new World();
        w.InDungeon();
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();
        w.Town.Join(10, w.Tokens[0], w.Heroes[0]);
        w.Step();
        Assert.Equal(2, w.LinkSends.Count(s => s.Message is TokenRequest));
        Assert.Equal(JoinRefusal.Replaced, Assert.Single(w.Town.Events.OfType<JoinRefused>(), r => r.PeerId == 9).Result.Refusal);

        w.Packet(new TokenIssued(w.Heroes[0], Fresh('p')));
        w.Step();
        Assert.Empty(w.Town.Events.OfType<JoinRouted>());
        w.Packet(new TokenIssued(w.Heroes[0], Fresh('q')));
        w.Step();

        var routed = w.Town.Single<JoinRouted>();
        Assert.Equal((10, Fresh('q')), (routed.PeerId, routed.Handoff.Token));
    }

    [Fact]
    public void A_routed_join_with_no_token_in_time_is_refused_as_in_a_dungeon()
    {
        using var w = new World(limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, RouteWaitTicks = 30 });
        w.InDungeon();
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step(29);
        Assert.DoesNotContain(w.Town.Events, e => e is JoinRefused);
        w.Step(2);

        Assert.Equal(JoinRefusal.InDungeon, Assert.Single(w.Town.Events.OfType<JoinRefused>()).Result.Refusal);
        // Its late token goes to nobody.
        w.Packet(new TokenIssued(w.Heroes[0], Fresh('q')));
        w.Step();
        Assert.Empty(w.Town.Events.OfType<JoinRouted>());
        Assert.Contains(w.Log, l => l.Contains("no join waits for it", StringComparison.Ordinal));
    }

    [Fact]
    public void A_join_for_a_character_whose_start_isnt_handed_off_yet_is_refused_as_in_a_dungeon_and_asks_for_no_token()
    {
        using var w = new World(players: 2);
        w.Launch();
        // Hero 1's last save waits, so the run isn't handed off while hero 0's lease (nothing to write) already moved.
        w.Town.Store.HoldWrites();
        w.Lease(1)!.Player.AddExp(3);
        w.Ready();
        w.StepUntil(() => w.Lease(0)!.State == LeaseState.Moved);
        Assert.Equal(LeaseState.Moving, w.Lease(1)!.State);
        Assert.Equal(InstanceState.Ready, w.Instance.State);
        w.LinkSends.Clear();

        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step();

        Assert.Equal(JoinRefusal.InDungeon, Assert.Single(w.Town.Events.OfType<JoinRefused>(), r => r.PeerId == 9).Result.Refusal);
        Assert.DoesNotContain(w.LinkSends, s => s.Message is TokenRequest);
        w.Town.Store.ReleaseHeld();
    }

    [Fact]
    public void A_join_for_another_character_of_the_account_waits_until_the_dungeon_saved_and_let_the_first_go()
    {
        using var w = new World();
        w.InDungeon();
        var (alt, token) = w.Alt(0);

        var from = w.Town.Events.Count;
        w.Town.Join(9, token, alt);
        w.Step(3);

        Assert.Equal(new DropPlayer(w.Heroes[0], DropReason.SameAccountJoin), Assert.Single(w.LinkSends).Message);
        Assert.Equal(0, w.Town.ReadsOf(alt));
        Assert.DoesNotContain(w.Town.Events.Skip(from), e => e is JoinRefused or PlayerJoined);

        w.Packet(new PlayerSaved(w.Heroes[0]));
        w.Step();

        var joined = Assert.Single(w.Town.Events.Skip(from).OfType<PlayerJoined>());
        Assert.Equal(alt, joined.Lease.CharacterId);
        Assert.Same(joined.Lease, w.Town.Joins.OnlineLeaseOf(w.Accounts[0].AccountId));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_same_account_join_whose_dungeon_never_lets_go_is_refused_as_in_a_dungeon()
    {
        using var w = new World(limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, RouteWaitTicks = 30 });
        w.InDungeon();
        var (alt, token) = w.Alt(0);
        w.Town.Join(9, token, alt);
        w.Step(31);

        Assert.Equal(JoinRefusal.InDungeon, Assert.Single(w.Town.Events.OfType<JoinRefused>()).Result.Refusal);
        Assert.Equal(0, w.Town.ReadsOf(alt));
    }

    /// <summary>A party of <paramref name="players"/> handed off, every connection gone to the dungeon; the player ids by hero.</summary>
    private static (World World, long[] Ids) AllInDungeon(int players)
    {
        var w = new World(players);
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Count(s => s.Message is DungeonHandoffMessage) == players);
        var ids = Enumerable.Range(0, players).Select(w.Id).ToArray();
        for (var i = 0; i < players; i++) w.Town.Leave(World.Peer(i));
        w.Observe();
        w.Step();
        w.LinkSends.Clear();
        w.Sends.Clear();
        return (w, ids);
    }

    private static List<IMessage> LinkMessages(World w) => [.. w.LinkSends.Where(s => s.Link == Link).Select(s => s.Message)];

    [Fact]
    public void A_member_its_dungeon_dropped_is_marked_dropped_in_its_party_and_unmarked_when_it_is_back_with_the_lead_passing_on()
    {
        var (w, ids) = AllInDungeon(players: 3);
        using var cleanup = w;
        var party = w.Registry.PartyIdOf(ids[0]);
        Assert.Equal(ids[0], w.Registry.LeaderOf(party));

        w.Packet(new PlayerConnection(w.Heroes[0], false));
        Assert.True(w.Registry.Members(party).Single(m => m.Player == ids[0]).Dropped);
        Assert.Equal(ids[1], w.Registry.LeaderOf(party));
        Assert.Equal(party, w.Registry.PartyIdOf(ids[0]));
        Assert.Equal(MemberPlace.Dungeon, w.Registry.PlaceOf(ids[0]));

        w.Packet(new PlayerConnection(w.Heroes[0], true));
        Assert.False(w.Registry.Members(party).Single(m => m.Player == ids[0]).Dropped);
        Assert.Equal([ids[0], ids[1], ids[2]], w.Registry.Roster(party));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_whose_reconnect_window_ended_leaves_its_party_and_its_later_town_join_finds_no_party()
    {
        var (w, ids) = AllInDungeon(players: 3);
        using var cleanup = w;
        var party = w.Registry.PartyIdOf(ids[0]);
        var kept = w.Parties.KeptPlayers;

        w.Packet(new PlayerConnection(w.Heroes[2], false));
        w.Packet(new PlayerLeft(w.Heroes[2], LeaveReason.WindowEnded));

        Assert.Equal(0, w.Registry.PartyIdOf(ids[2]));
        Assert.Equal(MemberPlace.Town, w.Registry.PlaceOf(ids[2]));
        Assert.Equal([ids[0], ids[1]], w.Registry.Roster(party));
        Assert.Equal(kept - 1, w.Parties.KeptPlayers);

        // Its save's report then gives it back with no window to come back to the party in.
        w.Packet(new PlayerSaved(w.Heroes[2]));
        w.Step(3);
        Assert.Equal(0, w.Dungeons.Returning);
        Assert.True(w.JoinAgain(2, 22)!.Joined);
        Assert.Equal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []), Assert.Single(w.StatesTo(22)));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_leave_typed_in_the_dungeon_leaves_the_party_and_the_dungeon_gets_the_answer_then_the_players_drop()
    {
        var (w, ids) = AllInDungeon(players: 3);
        using var cleanup = w;

        w.Packet(new DungeonPartyCommand(w.Heroes[1], PartyCommand.Leave, ""));

        Assert.Equal([new DungeonSystemLine(w.Heroes[1], "You left the party."), new DropPlayer(w.Heroes[1], DropReason.PartyLeft)], LinkMessages(w));
        Assert.Equal(0, w.Registry.PartyIdOf(ids[1]));
        Assert.Equal(w.Registry.PartyIdOf(ids[0]), w.Registry.PartyIdOf(ids[2]));
        Assert.NotEqual(0, w.Registry.PartyIdOf(ids[0]));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_leave_that_ends_the_party_drops_only_the_one_who_left()
    {
        var (w, ids) = AllInDungeon(players: 2);
        using var cleanup = w;

        w.Packet(new DungeonPartyCommand(w.Heroes[0], PartyCommand.Leave, ""));

        Assert.Equal([new DungeonSystemLine(w.Heroes[0], "You left the party."), new DropPlayer(w.Heroes[0], DropReason.PartyLeft)], LinkMessages(w));
        Assert.Equal(0, w.Registry.PartyIdOf(ids[1]));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void The_leaders_removal_typed_in_the_dungeon_tells_and_drops_the_named_member_and_anyone_else_is_refused_with_the_reason()
    {
        var (w, ids) = AllInDungeon(players: 3);
        using var cleanup = w;

        w.Packet(new DungeonPartyCommand(w.Heroes[1], PartyCommand.Remove, "Hero2"));
        Assert.Equal([new DungeonSystemLine(w.Heroes[1], PartyText.Refusal(PartyRefusal.NotLeader))], LinkMessages(w));
        w.LinkSends.Clear();
        w.Packet(new DungeonPartyCommand(w.Heroes[0], PartyCommand.Remove, "Nobody"));
        Assert.Equal([new DungeonSystemLine(w.Heroes[0], PartyText.Refusal(PartyRefusal.TargetNotInParty))], LinkMessages(w));
        w.LinkSends.Clear();

        w.Packet(new DungeonPartyCommand(w.Heroes[0], PartyCommand.Remove, "hero2"));

        Assert.Equal([new DungeonSystemLine(w.Heroes[0], "Hero2 was removed from the party."), new DungeonSystemLine(w.Heroes[2], "You were removed from the party."),
            new DropPlayer(w.Heroes[2], DropReason.PartyLeft)], LinkMessages(w));
        Assert.Equal(0, w.Registry.PartyIdOf(ids[2]));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_solo_runs_leave_is_refused_as_not_in_a_party_and_drops_nobody()
    {
        var (w, _) = AllInDungeon(players: 1);
        using var cleanup = w;

        w.Packet(new DungeonPartyCommand(w.Heroes[0], PartyCommand.Leave, ""));

        Assert.Equal([new DungeonSystemLine(w.Heroes[0], PartyText.Refusal(PartyRefusal.NotInParty))], LinkMessages(w));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_member_removed_in_town_while_its_dungeon_holds_it_is_told_then_dropped_and_one_already_back_in_town_is_not()
    {
        var (w, ids) = LeaderBackInTown(players: 3);
        using var cleanup = w;
        w.Packet(new PlayerSaved(w.Heroes[2]));
        w.Step(3);
        Assert.Equal(ids[2], w.JoinAgain(2, 21)!.PlayerId);
        w.LinkSends.Clear();

        w.Parties.Handle(LeaderBack, new PartyCommandMessage(1, PartyCommand.Remove, ids[2]), w.Town.Tick);
        w.Take();
        Assert.DoesNotContain(w.LinkSends, s => s.Message is DropPlayer or DungeonSystemLine);

        w.Parties.Handle(LeaderBack, new PartyCommandMessage(2, PartyCommand.Remove, ids[1]), w.Town.Tick);
        w.Take();

        // Told why ahead of its goodbye.
        Assert.Equal([new DungeonSystemLine(w.Heroes[1], "You were removed from the party."), new DropPlayer(w.Heroes[1], DropReason.PartyLeft)],
            w.LinkSends.Select(s => s.Message).Where(m => m is DropPlayer or DungeonSystemLine));
        Assert.Empty(w.Errors);
    }

    private static string TempRangeFile() => Path.Combine(Path.GetTempPath(), $"ashgate_ranges_{Guid.NewGuid():N}.json");

    [Fact]
    public void The_instance_gets_its_range_right_after_its_roster_and_another_when_it_asks_and_the_town_never_issues_inside_either()
    {
        const int size = 50;
        var path = TempRangeFile();
        try
        {
            using var w = new World(players: 2, limits: new InstanceLimits { StartTimeoutTicks = StartTimeout, IdRangeSize = size }, ranges: new IdRangeFile(path));
            w.Launch();
            var townNext = w.Town.Session.Ids.Next;
            w.Ready();
            var sends = w.LinkSends.Select(s => s.Message).ToList();
            var roster = sends.FindIndex(m => m is RosterMessage);
            Assert.Equal(new IdRange(townNext, size), sends[roster + 1]);

            w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
            w.LinkSends.Clear();
            w.Packet(new IdRangeRequest(4));
            var refill = Assert.IsType<IdRange>(Assert.Single(w.LinkSends).Message);
            Assert.Equal(new IdRange(townNext + size, size), refill);

            var issued = Enumerable.Range(0, 20).Select(_ => w.Town.Session.Ids.Issue()).ToList();
            Assert.All(issued, id => Assert.True(id >= townNext + 2 * size));

            // The file holds both ranges and the held characters before they are handed out, and follows each release.
            var file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out var error), error);
            var entry = Assert.Single(file.Inherited);
            Assert.Equal((w.Instance.Id, w.Instance.Port), (entry.InstanceId, entry.Port));
            Assert.Equal(new[] { new IdSpan(townNext, size), new IdSpan(townNext + size, size) }, entry.Ranges);
            Assert.Equal(w.Heroes.ToHashSet(), entry.Held.ToHashSet());
            Assert.Equal(townNext + 2 * size, file.Above);

            w.Packet(new PlayerSaved(w.Heroes[0]));
            file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out _));
            Assert.Equal(new[] { w.Heroes[1] }, Assert.Single(file.Inherited).Held);

            w.Packet(new PlayerSaved(w.Heroes[1]));
            w.Packet(new ShuttingDown(ShutdownReason.RunOver));
            w.Dungeons.ProcessExited(w.Instance.Id, w.Town.Tick);
            w.Dungeons.LinkClosed(Link);
            Assert.True(w.Instance.ProcessGone);
            file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out _));
            Assert.Empty(file.Inherited);
            Assert.Empty(w.Dungeons.Ranges.Live);
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_range_that_cant_be_recorded_is_never_handed_out_so_the_dungeon_never_gets_ready()
    {
        // A directory where the file should be: every write fails.
        var path = TempRangeFile();
        Directory.CreateDirectory(path);
        try
        {
            using var w = new World(ranges: new IdRangeFile(path));
            w.Launch();
            w.Dungeons.LinkConnected(Link);
            w.Packet(new LinkHello(w.Instance.Id, w.Instance.Secret));

            Assert.Contains(w.LinkSends, s => s.Message is RosterMessage);
            Assert.DoesNotContain(w.LinkSends, s => s.Message is IdRange);
            Assert.Contains(w.Errors, e => e.Contains("no item id range handed out", StringComparison.Ordinal));
            Assert.Empty(w.Dungeons.Ranges.Live);
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Fact]
    public void A_range_ask_before_ready_or_from_a_failed_instance_gets_no_range()
    {
        using var w = new World();
        w.Launch();
        w.Dungeons.LinkConnected(Link);
        w.Packet(new LinkHello(w.Instance.Id, w.Instance.Secret));
        w.LinkSends.Clear();

        w.Packet(new IdRangeRequest(0));
        Assert.Empty(w.LinkSends);

        w.Dungeons.Manager.Fail(w.Instance.Id, InstanceFailure.NotAnswering);
        w.Packet(new IdRangeRequest(0));
        Assert.DoesNotContain(w.LinkSends, s => s.Message is IdRange);
    }

    [Fact]
    public void A_dungeon_asking_the_store_for_the_next_item_id_is_refused()
    {
        using var w = new World();
        w.Launch();
        w.Ready();
        w.StepUntil(() => w.Sends.Any(s => s.Message is DungeonHandoffMessage));
        var calls = w.Town.Store.Log.Count(e => e.Call == StoreCall.NextItemId);

        w.Packet(new StoreCallMessage(1, 0, 1, StoreCall.NextItemId, w.Heroes[0], ""));
        Thread.Sleep(20);
        w.Take();

        Assert.DoesNotContain(w.LinkSends, s => s.Message is StoreAnswerMessage);
        Assert.Equal(calls, w.Town.Store.Log.Count(e => e.Call == StoreCall.NextItemId));
    }

    private const string OldSecret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const long OldInstance = 5;
    private const int OldPort = 24652;
    private static readonly ProcessIdentity OldProcess = new(4242, 1_766_000_000_000);

    /// <summary>
    /// A town restarted while a dungeon of the town before held every hero: the range file names that instance, and this town adopted
    /// it before any join. The heroes have accounts but haven't joined. The caller deletes <paramref name="path"/>.
    /// </summary>
    private static World Restarted(string path, int players = 1, InstanceLimits? limits = null)
    {
        var w = new World(players, limits, new IdRangeFile(path), join: false);
        var entry = new LiveInstanceRanges(OldInstance, 77, OldPort, [new IdSpan(900_000, 100)], [.. w.Heroes])
        {
            SecretHash = Secrets.Hash(OldSecret),
            Process = OldProcess,
            Accounts = [.. w.Heroes.Select((h, i) => new HeldAccount(h, w.Accounts[i].AccountId))],
        };
        Assert.True(new IdRangeFile(path).TryPut(entry, out _));
        Assert.True(w.Dungeons.Ranges.TryLoad(out var error), error);
        Assert.Equal(1, w.Dungeons.AdoptInherited(w.Town.Tick));
        return w;
    }

    private static DungeonInstance Adopted(World w) => Assert.Single(w.Dungeons.Manager.Live, i => i.Adopted);

    private static void Relink(World w, params Guid[] held)
    {
        w.Dungeons.LinkConnected(Link);
        w.Packet(new LinkRelink(OldInstance, OldSecret, held));
    }

    [Fact]
    public void A_restarted_town_holds_its_adopted_dungeons_characters_and_routes_a_join_to_it_once_it_relinked_never_reading_it()
    {
        var path = TempRangeFile();
        try
        {
            using var w = Restarted(path);
            var hero = w.Heroes[0];
            var adopted = Adopted(w);
            Assert.Equal((OldInstance, OldPort), (adopted.Id, adopted.Port));
            Assert.Same(adopted, w.Dungeons.InstanceOf(hero));
            Assert.Equal(OldProcess, w.Launcher.Watched[OldInstance]);
            Assert.Empty(w.Dungeons.Ranges.Inherited);

            // The join comes before the dungeon relinked: it waits, and nothing is read.
            w.Town.Join(9, w.Tokens[0], hero);
            w.Step(3);
            Assert.DoesNotContain(w.LinkSends, s => s.Message is TokenRequest);
            Assert.DoesNotContain(w.Town.Events, e => e is JoinRefused or PlayerJoined);

            Relink(w, hero);
            Assert.True(adopted.Linked);
            Assert.Equal([new LinkRelinked(OldInstance), new TokenRequest(hero)], w.LinkSends.Select(s => s.Message));
            w.Packet(new TokenIssued(hero, Fresh('r')));
            w.Step();

            var routed = w.Town.Single<JoinRouted>();
            Assert.Equal((9, hero), (routed.PeerId, routed.CharacterId));
            Assert.Equal(new DungeonHandoffMessage("", OldPort, Fresh('r')), routed.Handoff);
            Assert.Equal(0, w.Town.ReadsOf(hero));
            Assert.Null(w.Lease(0));

            // Linked again, a later join is routed at once, and the dungeon's ranges come from this town's counter.
            w.LinkSends.Clear();
            w.Town.Leave(9);
            w.Town.Join(10, w.Tokens[0], hero);
            w.Step();
            Assert.Equal(new TokenRequest(hero), Assert.Single(w.LinkSends).Message);
            w.LinkSends.Clear();
            w.Packet(new IdRangeRequest(3));
            var range = Assert.IsType<IdRange>(Assert.Single(w.LinkSends).Message);
            Assert.Equal([new IdSpan(900_000, 100), new IdSpan(range.First, range.Count)], w.Dungeons.Ranges.Find(OldInstance)!.Ranges);
            Assert.Equal(0, w.Town.ReadsOf(hero));
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Two_joins_waiting_for_a_relink_ask_for_one_token_and_its_answer_and_later_ones_route_the_join()
    {
        var path = TempRangeFile();
        try
        {
            using var w = Restarted(path);
            var hero = w.Heroes[0];
            w.Town.Join(9, w.Tokens[0], hero);
            w.Step();
            w.Town.Join(10, w.Tokens[0], hero);
            w.Step();

            Relink(w, hero);
            Assert.Single(w.LinkSends, s => s.Message is TokenRequest);
            w.Packet(new TokenIssued(hero, Fresh('r')));
            w.Step();
            Assert.Equal((10, hero), (w.Town.Single<JoinRouted>().PeerId, w.Town.Single<JoinRouted>().CharacterId));

            w.Town.Leave(10);
            w.Town.Join(11, w.Tokens[0], hero);
            w.Step();
            w.Packet(new TokenIssued(hero, Fresh('s')));
            w.Step();
            Assert.Contains(w.Town.Events, e => e is JoinRouted { PeerId: 11 });
            Assert.Equal(0, w.Town.ReadsOf(hero));
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_join_for_a_character_the_relink_says_was_let_go_meanwhile_is_read_in_town()
    {
        var path = TempRangeFile();
        try
        {
            using var w = Restarted(path, players: 2);
            w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
            w.Step();

            Relink(w, w.Heroes[1]);
            Assert.Null(w.Dungeons.InstanceOf(w.Heroes[0]));
            Assert.DoesNotContain(w.LinkSends, s => s.Message is TokenRequest);
            w.StepUntil(() => w.Lease(0) is { State: LeaseState.Online });
            var file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out _));
            Assert.Equal(new[] { w.Heroes[1] }, Assert.Single(file.Inherited).Held);
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void An_adopted_dungeon_that_never_relinks_is_stopped_and_its_characters_are_the_towns_once_its_process_is_gone()
    {
        var path = TempRangeFile();
        try
        {
            var limits = new InstanceLimits { StartTimeoutTicks = StartTimeout, RelinkTicks = 20, ExitTimeoutTicks = 30 };
            using var w = Restarted(path, limits: limits);
            var hero = w.Heroes[0];
            w.Step(limits.AdoptedRelinkWaitTicks - 2);
            Assert.Empty(w.Launcher.Stopped);
            Assert.NotNull(w.Dungeons.InstanceOf(hero));
            w.Step(2);
            Assert.Equal(new[] { OldInstance }, w.Launcher.Stopped);
            Assert.Equal(InstanceFailure.NotRelinked, Adopted(w).Failure);
            Assert.Same(Adopted(w), w.Dungeons.InstanceOf(hero));

            w.Dungeons.ProcessExited(OldInstance, w.Town.Tick);
            Assert.Null(w.Dungeons.InstanceOf(hero));
            Assert.Empty(w.Dungeons.Manager.Live);
            var file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out _));
            Assert.Empty(file.Inherited);

            Assert.Equal(JoinRefusal.None, w.JoinAgain(0, 9)!.Refusal);
            Assert.True(w.Town.ReadsOf(hero) > 0);
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void An_adopted_dungeon_is_never_told_its_roster_left_the_party_and_its_party_commands_are_answered_from_here()
    {
        var path = TempRangeFile();
        try
        {
            using var w = Restarted(path, players: 2);
            Relink(w, [.. w.Heroes]);
            w.Step(5);
            Assert.DoesNotContain(w.LinkSends, s => s.Message is PartyMemberLeft or PartyChatLine);

            w.LinkSends.Clear();
            w.Packet(new DungeonPartyCommand(w.Heroes[0], PartyCommand.Leave, ""));
            Assert.Equal(new DungeonSystemLine(w.Heroes[0], "You are not in a party."), Assert.Single(w.LinkSends).Message);
            w.Packet(new PartyChatLine(w.Heroes[0], "Hero0", "still here"));
            Assert.DoesNotContain(w.Sends, s => s.Message is ChatLineMessage);
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_join_for_another_character_of_an_adopted_characters_account_asks_that_dungeon_to_let_the_first_go()
    {
        var path = TempRangeFile();
        try
        {
            using var w = Restarted(path);
            var (alt, token) = w.Alt(0);
            Relink(w, w.Heroes[0]);
            w.LinkSends.Clear();

            w.Town.Join(9, token, alt);
            w.Step();
            Assert.Equal(new DropPlayer(w.Heroes[0], DropReason.SameAccountJoin), Assert.Single(w.LinkSends).Message);
            Assert.Equal(0, w.Town.ReadsOf(alt));

            w.Packet(new PlayerSaved(w.Heroes[0]));
            w.StepUntil(() => w.Town.Joins.Leases.Any(l => l.CharacterId == alt && l.State == LeaseState.Online));
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_stopping_town_neither_waits_for_nor_stops_an_adopted_dungeon_that_never_relinked_and_keeps_its_entry()
    {
        var path = TempRangeFile();
        try
        {
            using var w = Restarted(path);
            w.Dungeons.BeginShutdown(w.Town.Tick);
            Assert.True(w.Dungeons.ShutdownDone(w.Town.Tick));
            w.Step(StartTimeout);
            Assert.Empty(w.Launcher.Stopped);
            var file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out _));
            Assert.Equal(OldInstance, Assert.Single(file.Inherited).InstanceId);
            Assert.Empty(w.Errors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_range_file_records_what_a_restarted_town_needs_to_adopt_a_started_instance()
    {
        var path = TempRangeFile();
        try
        {
            using var w = new World(players: 2, ranges: new IdRangeFile(path));
            w.InDungeon();
            var file = new IdRangeFile(path);
            Assert.True(file.TryLoad(out _));
            var entry = Assert.Single(file.Inherited);
            Assert.Equal(Secrets.Hash(w.Instance.Secret), entry.SecretHash);
            Assert.DoesNotContain(w.Instance.Secret, File.ReadAllText(path));
            Assert.Equal(w.Launcher.IdentityOf(w.Instance.Id), entry.Process);
            Assert.Equal(w.Heroes.Select((h, i) => new HeldAccount(h, w.Accounts[i].AccountId)).OrderBy(a => a.Character), entry.Accounts);

            // A later town adopts it under the same id, with the same accounts, and watches the same process.
            using var later = new World(players: 0, ranges: new IdRangeFile(path), join: false);
            Assert.True(later.Dungeons.Ranges.TryLoad(out _));
            Assert.Equal(1, later.Dungeons.AdoptInherited(later.Town.Tick));
            var adopted = Assert.Single(later.Dungeons.Manager.Live);
            Assert.Equal((w.Instance.Id, w.Instance.Port), (adopted.Id, adopted.Port));
            Assert.Equal(w.Heroes.ToHashSet(), adopted.Held.ToHashSet());
            Assert.Equal(entry.Process, later.Launcher.Watched[adopted.Id]);
            Assert.Equal(entry.Accounts, later.Dungeons.Ranges.Find(adopted.Id)!.Accounts);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static InstanceLimits Silence(int ping, int silence) => new() { StartTimeoutTicks = StartTimeout, LinkPingTicks = ping, LinkSilenceTicks = silence };

    private static bool NoticeTo(World w, int peer) => w.Sends.Any(s => s.PeerId == peer && s.Message is ChatLineMessage { Channel: Ashgate.Online.Chat.ChatChannel.System } line
        && line.Text == TownDungeons.FailedNotice);

    [Fact]
    public void A_running_dungeon_is_pinged_every_interval_and_one_that_answers_stays_up_past_the_silence_limit()
    {
        using var w = new World(limits: Silence(ping: 20, silence: 50));
        w.InDungeon();
        w.Pings.Clear();

        w.Step(200);

        Assert.InRange(w.Pings.Count, 9, 11);
        Assert.All(w.Pings, p => Assert.Equal(Link, p.Link));
        Assert.Equal(w.Pings.Select(p => p.Ping.Sequence).Distinct().Count(), w.Pings.Count);
        Assert.Equal(InstanceState.Running, w.Instance.State);
        Assert.Empty(w.Launcher.Stopped);
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_dungeon_that_stops_answering_fails_is_stopped_and_its_characters_stay_held_until_its_process_is_gone()
    {
        using var w = new World(players: 2, limits: Silence(ping: 20, silence: 50));
        w.InDungeon();
        w.Town.Leave(World.Peer(1));
        w.Observe();
        w.AnswerPings = false;
        var instance = w.Instance;
        var heardAt = w.Town.Tick;

        w.StepUntil(() => instance.State == InstanceState.Failed, 100);

        // Last heard on the tick before (its pong), so the limit runs out 49 to 50 ticks after.
        Assert.InRange(w.Town.Tick - heardAt, 48, 51);
        Assert.Equal(InstanceFailure.NotAnswering, instance.Failure);
        Assert.Equal([instance.Id], w.Launcher.Stopped);
        Assert.Contains(w.Log, l => l.Contains("sent nothing on its link for", StringComparison.Ordinal) && l.Contains("it isn't answering", StringComparison.Ordinal));
        // Killed but not confirmed gone: both characters stay the dungeon's.
        w.Step(30);
        Assert.All(w.Heroes, h => Assert.Same(instance, w.Dungeons.InstanceOf(h)));

        w.Dungeons.ProcessExited(instance.Id, w.Town.Tick);
        w.Step(TownDungeons.DrainTicks);
        Assert.True(instance.ProcessGone);
        Assert.All(w.Heroes, h => Assert.Null(w.Dungeons.InstanceOf(h)));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_starting_dungeon_is_neither_pinged_nor_failed_for_silence()
    {
        using var w = new World(limits: Silence(ping: 20, silence: 50));
        w.Launch();
        w.Dungeons.LinkConnected(Link);
        w.Packet(new LinkHello(w.Instance.Id, w.Instance.Secret));
        w.Pings.Clear();

        w.Step(StartTimeout - 10);

        Assert.Empty(w.Pings);
        Assert.Equal(InstanceState.Starting, w.Instance.State);
    }

    [Fact]
    public void A_stopped_process_not_confirmed_gone_is_stopped_again_with_an_error_line()
    {
        using var w = new World(limits: Silence(ping: 20, silence: 50));
        w.InDungeon();
        w.AnswerPings = false;
        w.StepUntil(() => w.Instance.State == InstanceState.Failed, 100);
        Assert.Single(w.Launcher.Stopped);

        w.Step(TownDungeons.StopRetryTicks - 1);
        Assert.Single(w.Launcher.Stopped);
        w.Step(1);

        Assert.Equal(2, w.Launcher.Stopped.Count);
        Assert.Contains(w.Errors, e => e.Contains("isn't confirmed gone", StringComparison.Ordinal));
        w.Dungeons.ProcessExited(w.Instance.Id, w.Town.Tick);
        w.Step(TownDungeons.DrainTicks + TownDungeons.StopRetryTicks);
        Assert.Equal(2, w.Launcher.Stopped.Count);
    }

    [Fact]
    public void A_stopped_process_that_exited_is_not_stopped_again_while_its_link_drains()
    {
        using var w = new World(limits: Silence(ping: 20, silence: 50));
        w.InDungeon();
        w.AnswerPings = false;
        w.StepUntil(() => w.Instance.State == InstanceState.Failed, 100);
        Assert.Single(w.Launcher.Stopped);

        w.Step(TownDungeons.StopRetryTicks - TownDungeons.DrainTicks / 2);
        w.Dungeons.ProcessExited(w.Instance.Id, w.Town.Tick);
        w.Step(TownDungeons.DrainTicks);

        Assert.Single(w.Launcher.Stopped);
        Assert.DoesNotContain(w.Errors, e => e.Contains("isn't confirmed gone", StringComparison.Ordinal));
        Assert.True(w.Instance.ProcessGone);
    }

    [Fact]
    public void A_join_for_a_character_of_a_failed_dungeon_waits_for_its_process_to_be_gone_then_reads_it_in_town_with_the_notice()
    {
        using var w = new World(limits: Silence(ping: 20, silence: 50));
        w.InDungeon();
        w.AnswerPings = false;
        w.StepUntil(() => w.Instance.State == InstanceState.Failed, 100);
        var reads = w.Town.ReadsOf(w.Heroes[0]);
        var from = w.Town.Events.Count;

        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step(20);
        Assert.DoesNotContain(w.Town.Events.Skip(from), e => e is JoinRefused or PlayerJoined or JoinRouted);
        Assert.DoesNotContain(w.LinkSends, s => s.Message is TokenRequest);
        Assert.Equal(reads, w.Town.ReadsOf(w.Heroes[0]));

        w.Dungeons.ProcessExited(w.Instance.Id, w.Town.Tick);
        w.StepUntil(() => w.Town.Events.Skip(from).Any(e => e is PlayerJoined { PeerId: 9 }));

        Assert.True(w.Town.ReadsOf(w.Heroes[0]) > reads);
        Assert.True(NoticeTo(w, 9));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_dungeon_process_gone_mid_run_gives_its_party_back_and_each_members_next_join_hears_the_notice_once()
    {
        using var w = new World(players: 2);
        w.InDungeon();
        w.Town.Leave(World.Peer(1));
        w.Observe();
        var instance = w.Instance;

        w.Dungeons.ProcessExited(instance.Id, w.Town.Tick);
        w.Step(TownDungeons.DrainTicks);
        Assert.Equal((InstanceState.Failed, InstanceFailure.ProcessGone), (instance.State, instance.Failure));

        foreach (var (index, peer) in new[] { (0, 9), (1, 10) })
        {
            Assert.True(w.JoinAgain(index, peer) is { Joined: true });
            Assert.Single(w.Sends, s => s.PeerId == peer && s.Message is ChatLineMessage line && line.Text == TownDungeons.FailedNotice);
        }
        // Once heard, the next join is a plain one.
        w.Town.Leave(9);
        w.StepUntil(() => w.Lease(0) is null);
        Assert.True(w.JoinAgain(0, 11) is { Joined: true });
        Assert.False(NoticeTo(w, 11));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_character_its_dungeon_saved_and_let_go_gets_no_notice()
    {
        using var w = new World();
        w.InDungeon();
        w.Packet(new PlayerSaved(w.Heroes[0]));

        Assert.True(w.JoinAgain(0, 9) is { Joined: true });

        Assert.False(NoticeTo(w, 9));
    }

    [Fact]
    public void A_join_for_a_character_of_a_dungeon_shutting_down_waits_for_its_save_instead_of_being_refused()
    {
        using var w = new World();
        w.InDungeon();
        w.Packet(new ShuttingDown(ShutdownReason.RunOver));
        var from = w.Town.Events.Count;

        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Step(10);
        Assert.DoesNotContain(w.Town.Events.Skip(from), e => e is JoinRefused or PlayerJoined);
        w.Packet(new PlayerSaved(w.Heroes[0]));
        w.StepUntil(() => w.Town.Events.Skip(from).Any(e => e is PlayerJoined { PeerId: 9 }));

        Assert.False(NoticeTo(w, 9));
        Assert.Empty(w.Errors);
    }

    [Fact]
    public void A_failed_dungeons_store_write_still_running_is_read_before_its_character_and_the_next_town_save_is_no_conflict()
    {
        using var w = new World(limits: Silence(ping: 20, silence: 50));
        w.InDungeon();
        var hero = w.Heroes[0];
        var version = w.Town.Store.Stored(hero)!.Value.Character.Version;
        w.Town.Store.HoldWrites();
        var body = System.Text.Json.JsonSerializer.Serialize(new Ashgate.BackendClient.ProgressRequest(3, 7, 0, version),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        w.Packet(new StoreCallMessage(1, 0, 1, StoreCall.SetProgress, hero, body));
        w.AnswerPings = false;
        w.StepUntil(() => w.Instance.State == InstanceState.Failed, 100);
        w.Dungeons.ProcessExited(w.Instance.Id, w.Town.Tick);
        w.Step(TownDungeons.DrainTicks);
        Assert.True(w.Instance.ProcessGone);
        var from = w.Town.Events.Count;

        w.Town.Join(9, w.Tokens[0], hero);
        w.Step(20);
        Assert.DoesNotContain(w.Town.Events.Skip(from), e => e is JoinRefused or PlayerJoined);

        Assert.Equal(1, w.StoreLink.InFlight(hero));
        w.Town.Store.ReleaseHeld();
        // The write ends on a store thread: wait for it without ticking the town, so the join's route wait can't run out first.
        Assert.True(SpinWait.SpinUntil(() => w.StoreLink.InFlight(hero) == 0, TestWaits.DeadlineMs), "the held write never ended");
        w.StepUntil(() => w.Town.Events.Skip(from).Any(e => e is PlayerJoined { PeerId: 9 }), 20);

        var log = w.Town.Store.Log.Where(e => e.Id == hero).ToList();
        var written = log.FindIndex(e => e is { Call: StoreCall.SetProgress, Stored: true });
        Assert.True(written >= 0, "the dungeon's write never landed");
        Assert.Contains(log.Skip(written + 1), e => e.Call == StoreCall.GetCharacter);
        Assert.Equal(7L, w.Lease(0)!.Player.Level.Exp);
        w.Lease(0)!.Player.AddExp(1);
        w.Town.Leave(9);
        w.StepUntil(() => w.Lease(0) is null);
        Assert.DoesNotContain(w.Town.Store.Log.Where(e => e.Id == hero), e => e.Outcome == Ashgate.BackendClient.BackendFailure.Conflict);
        Assert.Equal(8L, w.Town.Store.Stored(hero)!.Value.Character.Xp);
    }
}
