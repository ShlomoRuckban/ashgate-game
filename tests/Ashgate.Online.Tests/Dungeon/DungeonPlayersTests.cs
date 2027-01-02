using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Instances;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Sessions;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Instances;
using Ashgate.Online.Tests.Storage;

namespace Ashgate.Online.Tests.Dungeon;

/// <summary>A dungeon process's players: the roster, the ready report, token joins, the way back (Leave run, the party's leave, idling after a clear) and the no-show.</summary>
public class DungeonPlayersTests
{
    private const int TokenExpiry = 300;
    private const int IdleReturn = 100;
    private const int Window = 200;

    private sealed class World
    {
        public World(int members = 1, uint version = 7, bool gateReads = false)
        {
            Reads = new Town.GatedStore(Store);
            var seeder = new SaveWorld(Store);
            for (var i = 0; i < members; i++) Heroes.Add(seeder.Seed(level: 4 + i, version: version, itemId: 10 + i));
            ulong seed = 70;
            Session = new ItemSession(new ItemCatalog([SaveWorld.Sword, SaveWorld.Ore]), () => ++seed);
            Players = new DungeonPlayers(gateReads ? Reads : Store, Session, SaveWorld.Rules, new InstanceLimits { TokenExpiryTicks = TokenExpiry }, secrets: new SeededSecrets(),
                log: Log.Add) { EndTimeoutTicks = 600, IdleReturnTicks = IdleReturn, ReconnectWindowTicks = Window };
        }

        public MemoryCharacterStore Store { get; } = new();

        /// <summary>The store with its reads gated, used when the world is made with <c>gateReads</c>.</summary>
        public Town.GatedStore Reads { get; }

        public ItemSession Session { get; }

        public DungeonPlayers Players { get; }

        public List<Guid> Heroes { get; } = [];

        public List<string> Log { get; } = [];

        public List<IMessage> Link { get; } = [];

        public List<DungeonEvent> Events { get; } = [];

        public long Tick { get; private set; } = 10;

        public RosterMessage Roster => new(4, 9, [.. Heroes.Select(h => new RosterMember(h, AccountRole.Player, false))]);

        public void Step(int ticks = 1)
        {
            for (var i = 0; i < ticks; i++)
            {
                Players.Update(++Tick);
                Take();
            }
        }

        public void StepUntil(Func<bool> done)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Players.Update(Tick);
                Take();
                Assert.True(watch.ElapsedMilliseconds < TestWaits.DeadlineMs, "timed out waiting for the dungeon");
                Thread.Sleep(1);
            }
        }

        public void Take()
        {
            Link.AddRange(Players.TakeLinkSends());
            Events.AddRange(Players.TakeEvents());
        }

        /// <summary>Linked and ready: the tokens issued, by character.</summary>
        public Dictionary<Guid, string> Ready()
        {
            Assert.True(Players.Linked(Roster));
            Assert.True(Players.IdsGranted(new IdRange(RangeFirst, RangeSize)));
            StepUntil(() => Players.Ready);
            return Assert.Single(Link.OfType<InstanceReady>()).Tokens.ToDictionary(t => t.CharacterId, t => t.Token);
        }

        public DungeonJoined Join(int peer, Guid hero, string token)
        {
            Players.Join(peer, new JoinDungeonMessage(hero, token), Tick);
            StepUntil(() => Events.OfType<DungeonJoined>().Any(j => j.PeerId == peer) || Events.OfType<DungeonJoinRefused>().Any(r => r.PeerId == peer));
            return Assert.Single(Events.OfType<DungeonJoined>(), j => j.PeerId == peer);
        }
    }

    private const long RangeFirst = 5000;
    private const long RangeSize = 100_000;

    [Fact]
    public void Ready_comes_only_once_the_town_handed_a_range_with_one_token_per_member_and_the_ids_start_in_it()
    {
        var w = new World(members: 2);
        Assert.True(w.Players.Linked(w.Roster));
        Assert.False(w.Players.Linked(w.Roster));
        w.Step(30);
        Assert.False(w.Players.Ready);
        Assert.Empty(w.Link.OfType<InstanceReady>());

        Assert.True(w.Players.IdsGranted(new IdRange(RangeFirst, RangeSize)));
        w.Step();

        Assert.True(w.Players.Ready);
        var ready = Assert.Single(w.Link.OfType<InstanceReady>());
        Assert.Equal(w.Heroes.ToHashSet(), ready.Tokens.Select(t => t.CharacterId).ToHashSet());
        Assert.Equal(2, ready.Tokens.Select(t => t.Token).Distinct().Count());
        Assert.Equal(RangeFirst, w.Session.Ids.Next);
        Assert.True(w.Session.Ids.Ranged);
        // Its ids never come from the store.
        Assert.DoesNotContain(w.Store.Log, e => e.Call == StoreCall.NextItemId);
    }

    [Fact]
    public void A_dungeon_asks_for_its_next_range_once_the_refill_share_is_left_before_its_ids_run_out()
    {
        var w = new World();
        Assert.True(w.Players.Linked(w.Roster));
        Assert.True(w.Players.IdsGranted(new IdRange(RangeFirst, 20)));
        w.Step();
        Assert.True(w.Players.Ready);

        // The default share is 10%: the ask comes with 2 of 20 left, not before.
        for (var i = 0; i < 17; i++) w.Session.Ids.Issue();
        w.Step(5);
        Assert.Empty(w.Link.OfType<IdRangeRequest>());
        w.Session.Ids.Issue();
        w.Step();
        Assert.Equal(new IdRangeRequest(2), Assert.Single(w.Link.OfType<IdRangeRequest>()));
        Assert.True(w.Players.RefillAsked);
        w.Step(5);
        Assert.Single(w.Link.OfType<IdRangeRequest>());

        Assert.True(w.Players.IdsGranted(new IdRange(RangeFirst + 1000, 20)));
        Assert.False(w.Players.RefillAsked);
        Assert.Equal(22, w.Session.Ids.Remaining);
        Assert.Equal(RangeFirst + 18, w.Session.Ids.Issue());
        Assert.Equal(RangeFirst + 19, w.Session.Ids.Issue());
        Assert.Equal(RangeFirst + 1000, w.Session.Ids.Issue());
    }

    [Fact]
    public void An_unanswered_ask_is_sent_again_after_the_retry_wait()
    {
        var w = new World();
        Assert.True(w.Players.Linked(w.Roster));
        Assert.True(w.Players.IdsGranted(new IdRange(RangeFirst, 1)));
        w.Step();
        Assert.Single(w.Link.OfType<IdRangeRequest>());

        w.Step(new SaveTuning().IdStartRetryTicks - 1);
        Assert.Single(w.Link.OfType<IdRangeRequest>());
        w.Step();
        Assert.Equal(2, w.Link.OfType<IdRangeRequest>().Count());
    }

    [Fact]
    public void A_range_out_of_bounds_or_overlapping_one_held_is_refused_and_changes_nothing()
    {
        var w = new World();
        Assert.False(w.Players.IdsGranted(new IdRange(ItemIdAuthority.MaxItemId, 2)));
        Assert.False(w.Session.Ids.Started);
        Assert.True(w.Players.IdsGranted(new IdRange(RangeFirst, 10)));
        Assert.False(w.Players.IdsGranted(new IdRange(RangeFirst + 5, 10)));
        Assert.Equal(10, w.Session.Ids.Remaining);
    }

    [Fact]
    public void A_range_starting_below_the_end_of_one_held_before_is_refused_even_once_that_one_is_used_up()
    {
        var w = new World();
        Assert.True(w.Players.IdsGranted(new IdRange(1000, 1000)));
        for (var i = 0; i < 500; i++) w.Session.Ids.Issue();
        Assert.True(w.Players.IdsGranted(new IdRange(2000, 10)));
        // Neither overlaps what is still unissued, but both lie below the end of a range held before (ids 1000 to 1499 are issued).
        Assert.False(w.Players.IdsGranted(new IdRange(1000, 100)));
        Assert.False(w.Players.IdsGranted(new IdRange(1500, 10)));
        Assert.Equal(510, w.Session.Ids.Remaining);
        Assert.True(w.Players.IdsGranted(new IdRange(2010, 10)));
    }

    [Fact]
    public void Held_lists_the_roster_characters_not_let_go_yet_for_a_relink()
    {
        var w = new World(members: 2);
        Assert.Empty(w.Players.Held);
        var tokens = w.Ready();
        Assert.Equal(w.Heroes.ToHashSet(), w.Players.Held.ToHashSet());
        var joined = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        Assert.True(w.Players.SendBack(joined.Player.PlayerId));
        w.StepUntil(() => w.Link.OfType<PlayerSaved>().Any());
        Assert.Equal(new[] { w.Heroes[1] }, w.Players.Held);
    }

    [Fact]
    public void A_join_with_its_token_loads_the_stored_character_once_and_sends_its_state()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];

        var joined = w.Join(5, hero, tokens[hero]);

        Assert.True(joined.Result.Joined);
        Assert.Equal(hero, joined.Result.CharacterId);
        Assert.Equal(4, joined.Skills.Level);
        Assert.Equal([SaveWorld.Sword.Id], joined.Items.Bag.Select(b => b.Item.DefinitionId));
        Assert.Same(joined.Player, w.Players.PlayerOf(5));
        Assert.True(w.Players.Saves.IsHeld(hero));
    }

    [Theory]
    [InlineData("wrong token")]
    [InlineData("other character")]
    [InlineData("used twice")]
    public void A_join_without_the_characters_open_token_is_refused_and_reads_nothing(string how)
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        if (how == "used twice") w.Join(5, hero, tokens[hero]);
        var reads = w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter);
        var token = how switch
        {
            "wrong token" => new string('z', Secrets.TextLength),
            "other character" => tokens[w.Heroes[1]],
            _ => tokens[hero],
        };

        w.Players.Join(6, new JoinDungeonMessage(hero, token), w.Tick);
        w.Take();

        Assert.Equal(JoinRefusal.BadToken, Assert.Single(w.Events.OfType<DungeonJoinRefused>()).Refusal);
        Assert.Equal(reads, w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter));
    }

    [Fact]
    public void A_join_with_its_token_after_the_token_ran_out_is_refused_bad_token_and_reads_nothing()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var reads = w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter);

        // On the expiry tick, before the update that would let the character go.
        w.Players.Join(6, new JoinDungeonMessage(hero, tokens[hero]), w.Tick + TokenExpiry);
        w.Take();

        var refused = Assert.Single(w.Events.OfType<DungeonJoinRefused>());
        Assert.Equal((6, JoinRefusal.BadToken), (refused.PeerId, refused.Refusal));
        Assert.Contains(nameof(JoinCheck.Expired), refused.Detail, StringComparison.Ordinal);
        Assert.Empty(w.Events.OfType<DungeonJoined>());
        Assert.Equal(reads, w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter));
    }

    [Fact]
    public void Sent_back_a_player_is_frozen_saved_reported_then_told_and_the_dungeon_ends_after_the_last()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var joined = w.Join(5, hero, tokens[hero]);
        joined.Player.Player.AddExp(40);
        w.Link.Clear();

        Assert.True(w.Players.SendBack(joined.Player.PlayerId));
        Assert.Null(joined.Player.Player.AddExp(1));
        Assert.False(w.Players.SendBack(joined.Player.PlayerId));
        w.Take();
        Assert.Empty(w.Link.OfType<PlayerSaved>());
        Assert.Empty(w.Events.OfType<DungeonKick>());

        w.StepUntil(() => w.Players.Done);

        Assert.Equal([new PlayerSaved(hero), new ShuttingDown(ShutdownReason.RunOver)], w.Link);
        Assert.Equal(new DungeonKick(5, DisconnectReason.ReturnedToTown), Assert.Single(w.Events.OfType<DungeonKick>()));
        Assert.Equal(joined.Player.Player.Level.Exp, w.Store.Stored(hero)!.Value.Character.Xp);
        Assert.False(w.Players.Saves.IsHeld(hero));
        AssertOffTheRoster(w, hero, tokens[hero]);
    }

    // Once reported saved, the character is off the roster: its token can never bring it back into this dungeon.
    private static void AssertOffTheRoster(World w, Guid hero, string token)
    {
        w.Events.Clear();
        w.Players.Join(9, new JoinDungeonMessage(hero, token), w.Tick);
        w.Take();
        var refused = Assert.Single(w.Events.OfType<DungeonJoinRefused>());
        Assert.Equal((9, JoinRefusal.BadToken), (refused.PeerId, refused.Refusal));
        Assert.Contains(nameof(JoinCheck.NotOnRoster), refused.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dropped_connection_keeps_its_player_for_the_reconnect_window_then_it_leaves_as_a_leave_run_saved_with_no_goodbye()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var joined = w.Join(5, hero, tokens[hero]);
        joined.Player.Player.AddExp(10);
        w.Link.Clear();

        w.Players.Leave(5, w.Tick);
        w.Take();
        Assert.Equal([new PlayerConnection(hero, false)], w.Link);
        Assert.True(joined.Player.Dropped);
        Assert.False(joined.Player.Leaving);
        Assert.Null(w.Players.PlayerOf(5));
        Assert.Contains(w.Log, l => l.Contains($"player {joined.Player.PlayerId} dropped; held for {Window} more ticks", StringComparison.Ordinal));

        w.Step(Window - 1);
        Assert.True(joined.Player.Dropped);
        Assert.Empty(w.Events.OfType<DungeonPlayerLeft>());
        w.Step();
        Assert.False(joined.Player.Dropped);
        Assert.True(joined.Player.Leaving);
        Assert.Equal(new PlayerLeft(hero, LeaveReason.WindowEnded), w.Link[1]);

        w.StepUntil(() => w.Players.Done);
        // Alone in the run, its window was the last: the run fails too.
        Assert.Equal([new PlayerConnection(hero, false), new PlayerLeft(hero, LeaveReason.WindowEnded), new RunEnded(RunOutcome.Failed), new PlayerSaved(hero),
            new ShuttingDown(ShutdownReason.RunOver)], w.Link);
        Assert.Empty(w.Events.OfType<DungeonKick>());
        Assert.Single(w.Events.OfType<DungeonPlayerLeft>());
        Assert.Equal(joined.Player.Player.Level.Exp, w.Store.Stored(hero)!.Value.Character.Xp);
    }

    [Fact]
    public void A_dropped_roster_player_stays_loaded_with_its_record_and_server_player_for_its_whole_window()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var joined = w.Join(5, hero, tokens[hero]);
        w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);

        w.Players.Leave(5, w.Tick);
        for (var i = 0; i < Window - 1; i++)
        {
            w.Step();
            var held = Assert.Single(w.Players.Players, p => p.CharacterId == hero);
            Assert.Same(joined.Player.Record, held.Record);
            Assert.Same(joined.Player.Player, held.Player);
            Assert.True(held.Dropped);
        }
        w.Step();
        Assert.True(joined.Player.Leaving);
    }

    [Fact]
    public void A_fresh_join_within_the_window_takes_the_dropped_player_back_unread_and_a_second_drop_gets_only_what_is_left()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var first = w.Join(5, hero, tokens[hero]);
        var reads = w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter);
        w.Players.Leave(5, w.Tick);
        w.Step(50);
        Assert.Equal(Window - 50, w.Players.WindowLeft(first.Player, w.Tick));
        w.Link.Clear();

        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var again = w.Join(6, hero, Assert.Single(w.Link.OfType<TokenIssued>()).Token!);

        Assert.True(again.Resumed);
        Assert.Same(first.Player, again.Player);
        Assert.False(first.Player.Dropped);
        Assert.Equal(reads, w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter));
        Assert.Contains(new PlayerConnection(hero, true), w.Link);
        // The dropped connection is gone already, so nobody is told it was replaced.
        Assert.Empty(w.Events.OfType<DungeonKick>());
        Assert.Equal(Window - 50, w.Players.WindowLeft(first.Player, w.Tick));

        // Connected, the window doesn't run.
        w.Step(500);
        Assert.Equal(Window - 50, w.Players.WindowLeft(first.Player, w.Tick));
        w.Players.Leave(6, w.Tick);
        Assert.Contains(w.Log, l => l.Contains($"held for {Window - 50} more ticks", StringComparison.Ordinal));
        w.Step(Window - 51);
        Assert.True(first.Player.Dropped);
        w.Step();
        Assert.True(first.Player.Leaving);
        Assert.Contains(new PlayerLeft(hero, LeaveReason.WindowEnded), w.Link);
    }

    [Fact]
    public void A_player_starts_living_and_the_life_set_for_it_comes_back_with_a_reconnect_and_a_relogin_takeover()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var first = w.Join(5, hero, tokens[hero]);
        Assert.Equal(DungeonLife.Living, first.Player.Life);

        Assert.True(w.Players.SetLife(hero, new DungeonLife(StartLife.Dead, 2)));
        w.Players.Leave(5, w.Tick);
        w.Step(10);
        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var back = w.Join(6, hero, w.Link.OfType<TokenIssued>().Last().Token!);
        Assert.True(back.Resumed);
        Assert.Equal(new DungeonLife(StartLife.Dead, 2), back.Player.Life);

        // A takeover from a connection still up keeps it as well.
        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var takeover = w.Join(7, hero, w.Link.OfType<TokenIssued>().Last().Token!);
        Assert.True(takeover.Resumed);
        Assert.Equal(new DungeonLife(StartLife.Dead, 2), takeover.Player.Life);
    }

    [Fact]
    public void A_life_is_refused_for_a_character_not_in_the_dungeon_a_leaving_player_or_a_count_a_start_pose_cant_carry()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var joined = w.Join(5, hero, tokens[hero]);

        Assert.False(w.Players.SetLife(Guid.NewGuid(), new DungeonLife(StartLife.Dead, 1)));
        Assert.False(w.Players.SetLife(hero, new DungeonLife(StartLife.Dead, -1)));
        Assert.False(w.Players.SetLife(hero, new DungeonLife(StartLife.Dead, StartPoseMessage.MaxRevives + 1)));
        Assert.False(w.Players.SetLife(hero, new DungeonLife(StartLife.Out, 1)));
        Assert.Equal(DungeonLife.Living, joined.Player.Life);
        Assert.True(w.Players.SetLife(hero, new DungeonLife(StartLife.Living, StartPoseMessage.MaxRevives)));
        Assert.True(w.Players.SendBack(joined.Player.PlayerId));
        Assert.False(w.Players.SetLife(hero, new DungeonLife(StartLife.Dead, 0)));
        Assert.Equal(new DungeonLife(StartLife.Living, StartPoseMessage.MaxRevives), joined.Player.Life);
    }

    [Fact]
    public void The_run_fails_once_every_connected_roster_player_is_out_and_a_dropped_living_one_doesnt_hold_it()
    {
        var w = new World(members: 3);
        var tokens = w.Ready();
        w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);
        w.Join(7, w.Heroes[2], tokens[w.Heroes[2]]);
        w.Link.Clear();

        // One out and one dead with a revive left: the run goes on.
        Assert.True(w.Players.SetLife(w.Heroes[0], new DungeonLife(StartLife.Out, 0)));
        Assert.True(w.Players.SetLife(w.Heroes[1], new DungeonLife(StartLife.Dead, 1)));
        w.Step();
        Assert.Null(w.Players.Outcome);

        // The living one drops: it doesn't count. The dead one goes out: every connected one is out.
        w.Players.Leave(7, w.Tick);
        w.Step();
        Assert.Null(w.Players.Outcome);
        Assert.True(w.Players.SetLife(w.Heroes[1], new DungeonLife(StartLife.Out, 0)));
        w.Step();
        Assert.Equal(RunOutcome.Failed, w.Players.Outcome);
        Assert.Equal(new RunEnded(RunOutcome.Failed), Assert.Single(w.Link.OfType<RunEnded>()));
        Assert.Contains(w.Log, l => l.Contains("every connected roster player is out", StringComparison.Ordinal));
        w.Step();
        Assert.Single(w.Link.OfType<RunEnded>());
    }

    [Fact]
    public void A_connected_player_still_living_or_dead_with_a_revive_keeps_the_run_going()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);
        Assert.True(w.Players.SetLife(w.Heroes[0], new DungeonLife(StartLife.Out, 0)));
        w.Step(5);
        Assert.Null(w.Players.Outcome);
        Assert.True(w.Players.SetLife(w.Heroes[1], new DungeonLife(StartLife.Dead, 0)));
        w.Step(5);
        Assert.Null(w.Players.Outcome);
        Assert.Empty(w.Link.OfType<RunEnded>());
    }

    [Fact]
    public void While_no_roster_player_is_connected_the_run_is_paused_and_it_fails_when_the_last_window_ends()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var a = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        var b = w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);
        w.Link.Clear();

        w.Players.Leave(5, w.Tick);
        Assert.False(w.Players.Paused);
        w.Step(20);
        w.Players.Leave(6, w.Tick);
        Assert.True(w.Players.Paused);
        w.Step();
        Assert.Contains(w.Log, l => l.Contains("the run is paused", StringComparison.Ordinal));

        // The first window ends; the other player could still come back, so the run waits.
        w.Step(Window - 20);
        Assert.True(a.Player.Leaving);
        Assert.True(w.Players.Paused);
        Assert.Null(w.Players.Outcome);
        Assert.Empty(w.Link.OfType<RunEnded>());

        w.Step(20);
        Assert.True(b.Player.Leaving);
        Assert.False(w.Players.Paused);
        Assert.Equal(RunOutcome.Failed, w.Players.Outcome);
        Assert.Equal(new RunEnded(RunOutcome.Failed), Assert.Single(w.Link.OfType<RunEnded>()));
        Assert.Contains(w.Log, l => l.Contains("the run fails", StringComparison.Ordinal));
        w.StepUntil(() => w.Players.Done);
        Assert.Equal(w.Heroes.ToHashSet(), w.Link.OfType<PlayerSaved>().Select(s => s.CharacterId).ToHashSet());
    }

    [Fact]
    public void A_reconnect_ends_the_pause_and_a_window_that_ends_while_someone_is_connected_fails_nothing()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var a = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);
        w.Players.Leave(5, w.Tick);
        w.Players.Leave(6, w.Tick);
        Assert.True(w.Players.Paused);
        w.Step();

        Assert.True(w.Players.TokenRequested(w.Heroes[1], w.Tick));
        w.Take();
        w.Join(7, w.Heroes[1], w.Link.OfType<TokenIssued>().Last().Token!);
        Assert.False(w.Players.Paused);
        w.Step(Window);

        Assert.True(a.Player.Leaving);
        Assert.Null(w.Players.Outcome);
        Assert.Empty(w.Link.OfType<RunEnded>());
        Assert.Contains(w.Log, l => l.Contains("the run is no longer paused", StringComparison.Ordinal));
    }

    [Fact]
    public void A_dropped_player_is_never_returned_for_idling_and_the_towns_drop_or_the_close_lets_it_go_with_no_goodbye()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var a = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        var b = w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);
        w.Players.RunEnded(w.Tick, RunOutcome.Cleared);
        w.Players.Leave(5, w.Tick);
        w.Players.Leave(6, w.Tick);
        w.Step(IdleReturn + 5);
        Assert.True(a.Player.Dropped);
        Assert.True(b.Player.Dropped);

        Assert.True(w.Players.Drop(w.Heroes[0], DropReason.PartyLeft));
        Assert.True(a.Player.Leaving);
        w.Players.Close("the town is stopping");
        Assert.True(b.Player.Leaving);
        w.StepUntil(() => w.Players.Done);
        Assert.Empty(w.Events.OfType<DungeonKick>());
        Assert.Empty(w.Link.OfType<PlayerLeft>());
    }

    [Fact]
    public void A_member_who_never_joins_is_let_go_unloaded_when_its_token_runs_out()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Link.Clear();

        w.Step(TokenExpiry - 2);
        Assert.Empty(w.Link);
        w.Step(3);

        Assert.Equal([new PlayerSaved(w.Heroes[1])], w.Link);
        Assert.DoesNotContain(w.Store.Log, e => e.Id == w.Heroes[1] && e.Call == StoreCall.GetCharacter);
        Assert.False(w.Players.Done);
        AssertOffTheRoster(w, w.Heroes[1], tokens[w.Heroes[1]]);
    }

    [Fact]
    public void A_player_whose_save_fails_is_never_reported_saved_but_the_dungeon_still_ends()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var joined = w.Join(5, hero, tokens[hero]);
        var ore = w.Session.Ids.Issue(SaveWorld.Ore, Ashgate.Combat.Items.Rarity.Uncommon, 2);
        Assert.Equal(ItemRefusal.None, joined.Player.Player.Items.Inventory.TryAdd(ore).Refusal);
        w.Store.Inject(hero, StoreCall.SetItems, StoreInjection.Fail(BackendFailure.Invalid, 400));
        w.Link.Clear();

        w.Players.SendBack(joined.Player.PlayerId);
        w.StepUntil(() => w.Players.Done);

        Assert.DoesNotContain(w.Link, m => m is PlayerSaved);
        Assert.Equal(new DungeonKick(5, DisconnectReason.ProgressNotSaved), Assert.Single(w.Events.OfType<DungeonKick>()));
        Assert.Equal(new ShuttingDown(ShutdownReason.RunOver), w.Link.Last());
    }

    [Fact]
    public void Closing_saves_everyone_in_lets_the_others_go_and_refuses_new_joins()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var joined = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Link.Clear();

        w.Players.Close("the town is stopping");
        w.Players.Join(6, new JoinDungeonMessage(w.Heroes[1], tokens[w.Heroes[1]]), w.Tick);
        w.StepUntil(() => w.Players.Done);

        Assert.Equal(JoinRefusal.ServerStopping, Assert.Single(w.Events.OfType<DungeonJoinRefused>()).Refusal);
        Assert.Equal(new[] { w.Heroes[0], w.Heroes[1] }.ToHashSet(), w.Link.OfType<PlayerSaved>().Select(s => s.CharacterId).ToHashSet());
        // The town is stopping, so joining it again at once would fail: the goodbye says the server is shutting down (#336).
        Assert.Equal(new DungeonKick(5, DisconnectReason.ServerShutdown), Assert.Single(w.Events.OfType<DungeonKick>()));
        Assert.True(joined.Player.Leaving);
    }

    [Fact]
    public void The_runs_end_timeout_closes_the_dungeon_and_sends_everyone_back_to_town()
    {
        var w = new World();
        var tokens = w.Ready();
        w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Players.RunEnded(w.Tick, RunOutcome.Failed);

        w.Step(598);
        Assert.False(w.Players.Players.First().Leaving);
        w.Step(3);
        Assert.True(w.Players.Players.Count == 0 || w.Players.Players.First().Leaving);
        Assert.Contains(w.Log, l => l.Contains("the run's end timeout ran out", StringComparison.Ordinal));
        w.StepUntil(() => w.Players.Done);
        Assert.Equal(new DungeonKick(5, DisconnectReason.ReturnedToTown), Assert.Single(w.Events.OfType<DungeonKick>()));
    }

    [Fact]
    public void A_join_whose_read_fails_is_refused_back_to_town_and_the_character_is_let_go_unloaded()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        w.Store.Inject(hero, StoreCall.GetCharacter, StoreInjection.Fail(BackendFailure.Unreachable));
        w.Link.Clear();

        w.Players.Join(5, new JoinDungeonMessage(hero, tokens[hero]), w.Tick);
        w.StepUntil(() => w.Events.OfType<DungeonJoinRefused>().Any());

        // Not a reason the client retries: the token is used, so a retry could only be refused BadToken (#336).
        var refused = Assert.Single(w.Events.OfType<DungeonJoinRefused>());
        Assert.Equal((5, JoinRefusal.BackToTown), (refused.PeerId, refused.Refusal));
        Assert.False(JoinRetry.IsTransient(JoinEnd.JoinRefused, DisconnectReason.Unknown, refused.Refusal));
        Assert.Equal([new PlayerSaved(hero)], w.Link.OfType<PlayerSaved>());
        Assert.Empty(w.Players.Players);
        AssertOffTheRoster(w, hero, tokens[hero]);
    }

    [Fact]
    public void A_fresh_token_lets_a_new_connection_take_over_a_player_in_the_dungeon_with_no_read_and_ends_the_old_one()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var first = w.Join(5, hero, tokens[hero]);
        first.Player.Player.AddExp(9);
        var reads = w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter);
        w.Link.Clear();

        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var fresh = Assert.Single(w.Link.OfType<TokenIssued>());
        Assert.Equal(hero, fresh.CharacterId);
        Assert.NotEqual(tokens[hero], fresh.Token);

        var again = w.Join(6, hero, fresh.Token!);

        Assert.True(again.Resumed);
        Assert.Same(first.Player, again.Player);
        Assert.Equal(first.Player.Player.Level.Exp, again.Skills.Exp);
        Assert.Equal(reads, w.Store.Log.Count(e => e.Call == StoreCall.GetCharacter));
        Assert.Equal(new DungeonKick(5, DisconnectReason.ReplacedByNewerJoin), Assert.Single(w.Events.OfType<DungeonKick>()));
        Assert.Same(first.Player, w.Players.PlayerOf(6));
        Assert.Null(w.Players.PlayerOf(5));
        // The old connection's close afterwards changes nothing: the player stays with the new one.
        w.Players.Leave(5, w.Tick);
        Assert.False(first.Player.Leaving);
        Assert.Empty(w.Link.OfType<PlayerSaved>());
    }

    [Fact]
    public void An_older_token_stops_working_once_a_fresh_one_is_issued_and_a_newer_join_drops_an_older_read()
    {
        var w = new World(gateReads: true);
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        w.Reads.HoldReads();
        w.Players.Join(5, new JoinDungeonMessage(hero, tokens[hero]), w.Tick);
        w.Take();
        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var fresh = w.Link.OfType<TokenIssued>().Last().Token!;

        w.Players.Join(6, new JoinDungeonMessage(hero, fresh), w.Tick);
        w.Take();
        Assert.Equal((5, JoinRefusal.Replaced), Assert.Single(w.Events.OfType<DungeonJoinRefused>()) is var r ? (r.PeerId, r.Refusal) : default);
        w.Reads.ReleaseReads();
        w.StepUntil(() => w.Events.OfType<DungeonJoined>().Any(j => j.PeerId == 6));
        var joined = Assert.Single(w.Events.OfType<DungeonJoined>());
        Assert.False(joined.Resumed);
        Assert.Null(w.Players.PlayerOf(5));

        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var newest = w.Link.OfType<TokenIssued>().Last().Token!;
        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Players.Join(7, new JoinDungeonMessage(hero, newest), w.Tick);
        w.Take();
        Assert.Equal(JoinRefusal.BadToken, w.Events.OfType<DungeonJoinRefused>().Last(e => e.PeerId == 7).Refusal);
    }

    [Fact]
    public void No_fresh_token_is_issued_for_a_leaving_player_or_a_character_let_go()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var joined = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Store.HoldWrites();
        Assert.True(w.Players.SendBack(joined.Player.PlayerId));
        Assert.False(w.Players.TokenRequested(w.Heroes[0], w.Tick));
        Assert.True(w.Players.Drop(w.Heroes[1], DropReason.SameAccountJoin));
        w.Take();
        Assert.False(w.Players.TokenRequested(w.Heroes[1], w.Tick));
        w.Take();
        Assert.Empty(w.Link.OfType<TokenIssued>());
    }

    [Theory]
    [InlineData(DropReason.SameAccountJoin, DisconnectReason.ReplacedByNewerJoin)]
    [InlineData(DropReason.Kicked, DisconnectReason.Kicked)]
    public void The_towns_drop_saves_and_lets_the_player_go_then_tells_its_connection_why(DropReason reason, DisconnectReason goodbye)
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var joined = w.Join(5, hero, tokens[hero]);
        joined.Player.Player.AddExp(11);
        w.Link.Clear();

        Assert.True(w.Players.Drop(hero, reason));
        Assert.False(w.Players.Drop(hero, reason));
        w.Take();
        Assert.True(joined.Player.Leaving);
        Assert.Empty(w.Events.OfType<DungeonKick>());

        w.StepUntil(() => w.Link.OfType<PlayerSaved>().Any());
        Assert.Equal(joined.Player.Player.Level.Exp, w.Store.Stored(hero)!.Value.Character.Xp);
        Assert.Equal(new DungeonKick(5, goodbye), Assert.Single(w.Events.OfType<DungeonKick>()));
        AssertOffTheRoster(w, hero, tokens[hero]);
    }

    [Fact]
    public void The_towns_drop_of_a_roster_character_that_never_joined_lets_it_go_unloaded_and_reads_nothing()
    {
        var w = new World();
        w.Ready();
        var hero = w.Heroes[0];
        w.Link.Clear();

        Assert.True(w.Players.Drop(hero, DropReason.SameAccountJoin));
        w.Take();

        Assert.Equal([new PlayerSaved(hero)], w.Link.OfType<PlayerSaved>());
        Assert.DoesNotContain(w.Store.Log, e => e.Id == hero && e.Call == StoreCall.GetCharacter);
        Assert.False(w.Players.Drop(hero, DropReason.SameAccountJoin));
    }

    [Theory]
    [InlineData(DropReason.Kicked)]
    [InlineData(DropReason.SameAccountJoin)]
    public void The_towns_drop_of_a_character_still_loading_ends_that_join_and_never_sends_it_back_to_town(DropReason reason)
    {
        var w = new World(gateReads: true);
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        w.Reads.HoldReads();
        w.Players.Join(5, new JoinDungeonMessage(hero, tokens[hero]), w.Tick);
        w.Take();
        w.Link.Clear();

        Assert.True(w.Players.Drop(hero, reason));
        w.Take();
        w.Reads.ReleaseReads();
        w.Step(5);

        // A kick says goodbye as a kick; a same-account drop refuses as replaced. Neither is BackToTown, which the client follows into the town.
        if (reason == DropReason.Kicked)
        {
            Assert.Equal(new DungeonKick(5, DisconnectReason.Kicked), Assert.Single(w.Events.OfType<DungeonKick>()));
            Assert.Empty(w.Events.OfType<DungeonJoinRefused>());
        }
        else Assert.Equal((5, JoinRefusal.Replaced), Assert.Single(w.Events.OfType<DungeonJoinRefused>()) is var r ? (r.PeerId, r.Refusal) : default);
        Assert.Empty(w.Events.OfType<DungeonJoined>());
        Assert.Equal([new PlayerSaved(hero)], w.Link.OfType<PlayerSaved>());
        Assert.Empty(w.Players.Players);
    }

    [Fact]
    public void A_join_with_more_stored_items_than_ids_left_is_refused_back_to_town_and_the_character_is_let_go_unloaded()
    {
        var w = new World();
        Assert.True(w.Players.Linked(w.Roster));
        Assert.True(w.Players.IdsGranted(new IdRange(RangeFirst, 1)));
        w.StepUntil(() => w.Players.Ready);
        var tokens = Assert.Single(w.Link.OfType<InstanceReady>()).Tokens.ToDictionary(t => t.CharacterId, t => t.Token);
        var hero = w.Heroes[0];
        w.Session.Ids.Issue();
        w.Link.Clear();

        w.Players.Join(5, new JoinDungeonMessage(hero, tokens[hero]), w.Tick);
        w.StepUntil(() => w.Events.OfType<DungeonJoinRefused>().Any() || w.Events.OfType<DungeonJoined>().Any());

        var refused = Assert.Single(w.Events.OfType<DungeonJoinRefused>());
        Assert.Equal((5, JoinRefusal.BackToTown), (refused.PeerId, refused.Refusal));
        Assert.Equal([new PlayerSaved(hero)], w.Link.OfType<PlayerSaved>());
        Assert.Empty(w.Players.Players);
    }

    [Theory]
    [InlineData(0, true, 0, false)]
    [InlineData(5, true, 0, false)]
    [InlineData(5, false, 1, false)]
    [InlineData(5, false, 0, true)]
    [InlineData(60, true, 2, true)]
    public void A_done_dungeon_exits_once_the_link_and_every_game_connection_closed_or_the_flush_time_passed(long since, bool linkOpen, int connections, bool due) =>
        Assert.Equal(due, DungeonExit.Due(since, linkOpen, connections, 60));

    [Fact]
    public void Leave_run_sends_only_that_player_back_saved_reported_then_told_returned_to_town()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var leaver = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        var stayer = w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);
        leaver.Player.Player.AddExp(25);
        w.Link.Clear();

        Assert.True(w.Players.LeaveRun(5, w.Tick));
        Assert.False(w.Players.LeaveRun(5, w.Tick));
        Assert.True(leaver.Player.Leaving);
        w.StepUntil(() => w.Events.OfType<DungeonKick>().Any());

        Assert.Equal([new PlayerSaved(w.Heroes[0])], w.Link);
        Assert.Equal(new DungeonKick(5, DisconnectReason.ReturnedToTown), Assert.Single(w.Events.OfType<DungeonKick>()));
        Assert.Equal(leaver.Player.Player.Level.Exp, w.Store.Stored(w.Heroes[0])!.Value.Character.Xp);
        // The party carries on: the other player stays in the run, and the dungeon with it.
        Assert.False(stayer.Player.Leaving);
        Assert.Same(stayer.Player, Assert.Single(w.Players.Players));
        Assert.False(w.Players.Done);
    }

    [Fact]
    public void Leave_run_from_a_connection_with_no_player_here_does_nothing()
    {
        var w = new World();
        var tokens = w.Ready();
        w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);

        Assert.False(w.Players.LeaveRun(9, w.Tick));

        Assert.False(w.Players.Players.Single().Leaving);
    }

    [Fact]
    public void The_towns_drop_for_a_party_leave_sends_the_player_back_and_an_unknown_drop_reason_changes_nothing()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var dropped = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        var other = w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);

        Assert.False(w.Players.Drop(w.Heroes[1], (DropReason)99));
        Assert.False(w.Players.Drop(Guid.NewGuid(), DropReason.PartyLeft));
        Assert.True(w.Players.Drop(w.Heroes[0], DropReason.PartyLeft));
        Assert.False(w.Players.Drop(w.Heroes[0], DropReason.PartyLeft));
        w.StepUntil(() => w.Events.OfType<DungeonKick>().Any());

        Assert.Equal(new DungeonKick(5, DisconnectReason.ReturnedToTown), Assert.Single(w.Events.OfType<DungeonKick>()));
        Assert.True(dropped.Player.Leaving);
        Assert.False(other.Player.Leaving);
    }

    [Fact]
    public void A_party_leave_before_the_join_lets_the_character_go_at_once_and_its_join_is_refused_back_to_town_unread()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        w.Link.Clear();

        Assert.True(w.Players.Drop(w.Heroes[1], DropReason.PartyLeft));
        Assert.False(w.Players.Drop(w.Heroes[1], DropReason.PartyLeft));
        w.Take();
        Assert.Equal([new PlayerSaved(w.Heroes[1])], w.Link);

        w.Players.Join(6, new JoinDungeonMessage(w.Heroes[1], tokens[w.Heroes[1]]), w.Tick);
        w.Step(3);

        var refused = Assert.Single(w.Events.OfType<DungeonJoinRefused>());
        Assert.Equal((6, JoinRefusal.BackToTown), (refused.PeerId, refused.Refusal));
        Assert.DoesNotContain(w.Store.Log, e => e.Id == w.Heroes[1] && e.Call == StoreCall.GetCharacter);
        Assert.DoesNotContain(w.Players.Players, p => p.CharacterId == w.Heroes[1]);
        Assert.Equal([new PlayerSaved(w.Heroes[1])], w.Link);
        Assert.False(w.Players.Done);
    }

    [Fact]
    public void A_party_leave_while_the_join_is_read_refuses_it_back_to_town_once_read_and_lets_the_character_go_unloaded()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        w.Link.Clear();
        w.Players.Join(5, new JoinDungeonMessage(hero, tokens[hero]), w.Tick);

        Assert.True(w.Players.Drop(hero, DropReason.PartyLeft));
        Assert.False(w.Players.Drop(hero, DropReason.PartyLeft));
        w.Take();
        // Held until its read is back: the dungeon reads only characters it holds.
        Assert.Empty(w.Link);
        w.StepUntil(() => w.Players.Done);

        var refused = Assert.Single(w.Events.OfType<DungeonJoinRefused>());
        Assert.Equal((5, JoinRefusal.BackToTown), (refused.PeerId, refused.Refusal));
        Assert.Empty(w.Events.OfType<DungeonJoined>());
        Assert.Empty(w.Players.Players);
        Assert.False(w.Players.Saves.IsHeld(hero));
        Assert.Equal([new PlayerSaved(hero), new ShuttingDown(ShutdownReason.RunOver)], w.Link);
    }

    [Fact]
    public void After_a_clear_a_player_with_no_input_for_the_idle_time_is_returned_to_town_counted_from_the_clear_or_its_last_input()
    {
        var w = new World(members: 2);
        var tokens = w.Ready();
        var idle = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);
        var busy = w.Join(6, w.Heroes[1], tokens[w.Heroes[1]]);

        // Before the clear nobody is returned for idling, however long.
        w.Step(IdleReturn * 2);
        Assert.False(idle.Player.Leaving);

        w.Players.RunEnded(w.Tick, RunOutcome.Cleared);
        w.Step(IdleReturn / 2);
        w.Players.Input(6, w.Tick);
        w.Step(IdleReturn / 2 - 1);
        Assert.False(idle.Player.Leaving);
        w.Step();
        Assert.True(idle.Player.Leaving);
        Assert.False(busy.Player.Leaving);
        Assert.Contains(w.Log, l => l.Contains($"player {idle.Player.PlayerId} had no input for {IdleReturn} ticks after the clear", StringComparison.Ordinal));

        w.Step(IdleReturn / 2 - 1);
        Assert.False(busy.Player.Leaving);
        w.Step();
        Assert.True(busy.Player.Leaving);
        w.StepUntil(() => w.Players.Done);
        Assert.Equal([new DungeonKick(5, DisconnectReason.ReturnedToTown), new DungeonKick(6, DisconnectReason.ReturnedToTown)], w.Events.OfType<DungeonKick>());
    }

    [Fact]
    public void A_relogin_takeover_after_a_clear_counts_as_input_so_the_idle_time_starts_again_from_it()
    {
        var w = new World();
        var tokens = w.Ready();
        var hero = w.Heroes[0];
        var first = w.Join(5, hero, tokens[hero]);
        w.Players.RunEnded(w.Tick, RunOutcome.Cleared);
        w.Step(IdleReturn - 2);
        Assert.True(w.Players.TokenRequested(hero, w.Tick));
        w.Take();
        var fresh = Assert.Single(w.Link.OfType<TokenIssued>());

        var again = w.Join(6, hero, fresh.Token!);
        Assert.True(again.Resumed);

        w.Step(IdleReturn - 1);
        Assert.False(first.Player.Leaving);
        w.Step();
        Assert.True(first.Player.Leaving);
    }

    [Fact]
    public void After_a_failed_run_nobody_is_returned_for_idling()
    {
        var w = new World();
        var tokens = w.Ready();
        var player = w.Join(5, w.Heroes[0], tokens[w.Heroes[0]]);

        w.Players.RunEnded(w.Tick, RunOutcome.Failed);
        w.Step(IdleReturn * 3);

        Assert.False(player.Player.Leaving);
    }
}
