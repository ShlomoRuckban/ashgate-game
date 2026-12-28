using Ashgate.BackendClient;
using Ashgate.Online.Chat;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Town;
using Ashgate.Online.Trading;

namespace Ashgate.Online.Tests.Town;

/// <summary>
/// The town's trade glue: <c>/trade</c> through chat, prompts and their withdrawal, the views both sides get, the end of a trade
/// and the states after a swap, all from the server's own leases, positions and tick.
/// </summary>
public class TownTradesTests
{
    private sealed class NoParties : IPartyLookup
    {
        public IReadOnlyCollection<long> MembersOf(long playerId) => [];
    }

    private sealed class Mutes(long muted) : IMuteLookup
    {
        public bool IsMuted(long playerId, long tick) => playerId == muted;
    }

    /// <summary>
    /// A town with players Hero0, Hero1, ... on peers 2, 3, ...; Hero<c>i</c> holds a sword (id 100i + 1) and 5 ore (id 100i + 2),
    /// or <paramref name="bags"/>' items when given, and all stand 1 m apart along x.
    /// </summary>
    private sealed class World : IDisposable
    {
        public World(int players = 2, TradeLimits? limits = null, Func<int, ItemState[]>? bags = null)
        {
            Presence = new TownPresence(new PresenceTuning(), new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), _ => { });
            for (var i = 0; i < players; i++)
            {
                var items = bags?.Invoke(i) ?? [new ItemState(100 * (i + 1) + 1, SaveWorld.Sword.Id, Rarity.Rare, 0, 1), new ItemState(100 * (i + 1) + 2, TownWorld.Ore.Id, Rarity.Uncommon, 0, 5)];
                var hero = Guid.NewGuid();
                Town.Store.Add(
                    new CharacterResponse(hero, $"Hero{i}", CharacterClass.Warrior, null, 7, 0, 0, DateTimeOffset.UnixEpoch, 3),
                    new SkillStateResponse(null, [new LearnedSkillState("warrior.rise", 1, [])], [], 3),
                    new ItemStateResponse([.. items.Select((item, slot) => new InventorySlotState(slot, item))], [], [], [], SaveWorld.Generator, 3));
                Heroes.Add(hero);
                var (token, _) = Town.Account($"acc{i}", hero);
                Tokens.Add(token);
                Town.Join(Peer(i), token, hero);
            }
            Town.Run();
            foreach (var joined in Town.Events.OfType<PlayerJoined>())
                Presence.Join(joined.Lease.PlayerId, joined.PeerId, joined.Result.CharacterName, Town.Tick);
            Assert.Equal(players, Town.Joins.Leases.Count(l => l.State == LeaseState.Online));
            for (var i = 0; i < players; i++) Place(i, i);
            Chat = new TownChat(Town.Joins, Presence, new NoParties(), log: Lines.Add);
            Trades = new TownTrades(Town.Joins, Presence, Town.Session, limits, Lines.Add);
            Trades.Register(Chat);
            Settle();
        }

        public TownWorld Town { get; } = new();

        public TownPresence Presence { get; }

        public TownChat Chat { get; }

        public TownTrades Trades { get; }

        public List<Guid> Heroes { get; } = [];

        public List<string> Tokens { get; } = [];

        public List<string> Lines { get; } = [];

        /// <summary>Every trade message sent so far, in order.</summary>
        public List<TownSend> Sent { get; } = [];

        public static int Peer(int index) => 2 + index;

        public TownLease Lease(int index) => Town.Joins.Leases.Single(l => l.CharacterId == Heroes[index]);

        public long PlayerOf(int index) => Lease(index).PlayerId;

        public void Place(int index, float x) =>
            Assert.True(Presence.Place(PlayerOf(index), new PresencePose(x, 0, 0, 0, PoseState.Idle, PoseFlags.None)));

        /// <summary>A chat line from <paramref name="peer"/>; returns the chat's sends, and the trade sends go to <see cref="Sent"/>.</summary>
        public IReadOnlyList<TownChatSend> SayFrom(int peer, string text)
        {
            var sends = Chat.Handle(peer, new ChatSendMessage(ChatChannel.Nearby, text), Town.Tick);
            Take();
            return sends;
        }

        public IReadOnlyList<TownChatSend> Say(int index, string text) => SayFrom(Peer(index), text);

        public void Answer(int index, string from, bool accept)
        {
            Trades.Handle(Peer(index), new TradeAnswerMessage(from, accept), Town.Tick);
            Take();
        }

        public void ActFrom(int peer, TradeAction action, long itemId = 0, int? revision = null)
        {
            var playerId = Town.Joins.LeaseOf(peer)!.PlayerId;
            Trades.Handle(peer, new TradeActionMessage(action, itemId, revision ?? Trades.Rules.TradeOf(playerId)?.OfferRevision ?? 0), Town.Tick);
            Take();
        }

        public void Act(int index, TradeAction action, long itemId = 0) => ActFrom(Peer(index), action, itemId);

        /// <summary>Lets the rate limit's second pass, with the town, the saves and the trades updated each tick.</summary>
        public void Run(int ticks = TradeLimits.WindowTicks)
        {
            for (var i = 0; i < ticks; i++)
            {
                Town.Run();
                Trades.Update(Town.Tick);
                Take();
            }
        }

        public void Take() => Sent.AddRange(Trades.TakeSends());

        public void Settle() => Town.RunUntil(() => Heroes.All(h => !Town.Joins.Saves.IsHeld(h) || Town.Joins.Saves.IsSettled(h)));

        /// <summary>Hero0 asks Hero1 and Hero1 accepts: the trade is open.</summary>
        public Trade Open(int asker = 0, int answerer = 1)
        {
            Say(asker, $"/trade Hero{answerer}");
            Run();
            Answer(answerer, $"Hero{asker}", true);
            Run();
            return Trades.Rules.TradeOf(PlayerOf(asker)) ?? throw new InvalidOperationException("setup: the trade didn't open");
        }

        public IEnumerable<T> To<T>(int index) where T : IMessage => Sent.Where(s => s.PeerId == Peer(index)).Select(s => s.Message).OfType<T>();

        public string Bag(int index) =>
            string.Join(",", Lease(index).Player.Items.Inventory.Slots.OfType<Ashgate.Combat.Items.ItemInstance>().Select(i => $"{i.Id}:{i.DefinitionId}:{i.Count}"));

        public IReadOnlyList<long> StoredIds(int index) => [.. Town.Store.Stored(Heroes[index])!.Value.Items.Inventory.Select(s => s.Item.Id)];

        public void Dispose() => Town.Dispose();
    }

    private static bool IsSystemLine(TownChatSend send, string text) => send.Message is ChatLineMessage { Channel: ChatChannel.System } line && line.Text == text;

    [Fact]
    public void Trade_is_a_command_a_muted_player_cant_send()
    {
        using var w = new World();
        var chat = new TownChat(w.Town.Joins, w.Presence, new NoParties(), mutes: new Mutes(w.PlayerOf(0)));
        w.Trades.Register(chat);
        var rules = chat.Rules;
        Assert.True(rules.Commands.TryGet(TownTrades.CommandName, out var command));
        Assert.False(command.AllowWhenMuted);

        var result = rules.Send(new ChatSender(w.PlayerOf(0), "Hero0"), ChatChannel.Nearby, "/trade Hero1", new ChatContext(w.Town.Tick));

        Assert.Equal(ChatRefusal.Muted, result.Refusal);
        w.Take();
        Assert.Empty(w.Sent);
    }

    [Fact]
    public void A_request_prompts_the_target_and_tells_the_asker_it_was_sent()
    {
        using var w = new World();
        var chat = w.Say(0, "/trade hero1");

        Assert.Contains(chat, s => s.PeerId == World.Peer(0) && IsSystemLine(s, TownTrades.SentText("Hero1")));
        Assert.Equal([new TradeAskedMessage("Hero0", TradeLimits.DefaultRequestTimeoutTicks)], w.To<IMessage>(1));
        Assert.Empty(w.To<IMessage>(0));
    }

    [Fact]
    public void A_request_without_a_name_or_for_no_one_in_town_answers_in_chat_and_prompts_no_one()
    {
        using var w = new World();
        Assert.Contains(w.Say(0, "/trade"), s => IsSystemLine(s, TownTrades.UsageText));
        Assert.Contains(w.Say(0, "/trade Nobody"), s => IsSystemLine(s, TownTrades.NoSuchPlayerText("Nobody")));
        Assert.Empty(w.Sent);
    }

    [Fact]
    public void A_request_to_someone_else_withdraws_the_first_targets_prompt_before_the_new_prompt()
    {
        using var w = new World(players: 3);
        w.Say(0, "/trade Hero1");
        w.Run();
        w.Say(0, "/trade Hero2");

        Assert.Equal([new TradeAskedMessage("Hero0", TradeLimits.DefaultRequestTimeoutTicks), new TradeWithdrawnMessage("Hero0")], w.To<IMessage>(1));
        Assert.Equal([new TradeAskedMessage("Hero0", TradeLimits.DefaultRequestTimeoutTicks)], w.To<IMessage>(2));
        Assert.True(w.Sent.FindIndex(s => s.Message is TradeWithdrawnMessage) < w.Sent.FindLastIndex(s => s.Message is TradeAskedMessage));
    }

    [Fact]
    public void A_leaving_asker_withdraws_its_prompt()
    {
        using var w = new World();
        w.Say(0, "/trade Hero1");
        w.Trades.Leave(w.PlayerOf(0));
        w.Take();

        Assert.Equal([new TradeAskedMessage("Hero0", TradeLimits.DefaultRequestTimeoutTicks), new TradeWithdrawnMessage("Hero0")], w.To<IMessage>(1));
        Assert.Equal(0, w.Trades.Prompts);
    }

    [Fact]
    public void A_refused_accept_of_a_request_that_still_waits_prompts_again_with_the_time_left()
    {
        using var w = new World();
        var asked = w.Town.Tick;
        w.Say(0, "/trade Hero1");
        w.Run(60);
        w.Place(1, 7);
        w.Answer(1, "Hero0", true);

        Assert.Equal(TradeRefusal.OutOfRange, w.To<TradeRefusedMessage>(1).Single().Reason);
        var left = TradeLimits.DefaultRequestTimeoutTicks - (int)(w.Town.Tick - asked);
        Assert.True(left < TradeLimits.DefaultRequestTimeoutTicks);
        Assert.Equal(new TradeAskedMessage("Hero0", left), w.To<TradeAskedMessage>(1).Last());
        Assert.Equal(2, w.To<TradeAskedMessage>(1).Count());
        Assert.Empty(w.To<TradeWithdrawnMessage>(1));
    }

    [Fact]
    public void An_expired_request_withdraws_its_prompt()
    {
        using var w = new World(limits: new TradeLimits { RequestTimeoutTicks = 120 });
        w.Say(0, "/trade Hero1");
        Assert.Equal([new TradeAskedMessage("Hero0", 120)], w.To<TradeAskedMessage>(1));
        w.Run(120);
        Assert.Empty(w.To<TradeWithdrawnMessage>(1));
        w.Run(2);

        Assert.Equal([new TradeWithdrawnMessage("Hero0")], w.To<TradeWithdrawnMessage>(1));
        w.Answer(1, "Hero0", true);
        Assert.Equal(TradeRefusal.NoSuchRequest, w.To<TradeRefusedMessage>(1).Single().Reason);
    }

    [Fact]
    public void The_same_request_again_is_a_repeat_until_the_prompt_cooldown_then_prompts_again()
    {
        using var w = new World();
        w.Say(0, "/trade Hero1");
        w.Run(30);
        Assert.Contains(w.Say(0, "/trade Hero1"), s => IsSystemLine(s, TownTrades.RepeatText("Hero1")));
        Assert.Single(w.To<TradeAskedMessage>(1));

        w.Run(TradeLimits.DefaultPromptCooldownTicks);
        Assert.Contains(w.Say(0, "/trade Hero1"), s => IsSystemLine(s, TownTrades.SentText("Hero1")));

        Assert.Equal(2, w.To<TradeAskedMessage>(1).Count());
        Assert.Empty(w.To<TradeWithdrawnMessage>(1));
    }

    [Fact]
    public void A_decline_tells_the_asker_and_withdraws_nothing()
    {
        using var w = new World();
        w.Say(0, "/trade Hero1");
        w.Run();
        w.Answer(1, "Hero0", false);
        w.Run();

        Assert.Contains(w.To<ChatLineMessage>(0), l => l.Text == TownTrades.DeclinedText("Hero1"));
        Assert.Empty(w.To<TradeWithdrawnMessage>(1));
        Assert.Null(w.Trades.Rules.RequestFrom(w.PlayerOf(0)));
    }

    [Fact]
    public void Both_sides_get_the_view_after_each_change()
    {
        using var w = new World();
        w.Open();
        Assert.Single(w.To<TradeViewMessage>(0));
        Assert.Single(w.To<TradeViewMessage>(1));

        w.Act(0, TradeAction.Offer, 102);

        var mine = w.To<TradeViewMessage>(0).Last();
        var theirs = w.To<TradeViewMessage>(1).Last();
        Assert.Equal([102L], mine.Mine.Select(i => i.Id));
        Assert.Equal([102L], theirs.Theirs.Select(i => i.Id));
        Assert.Equal("Hero1", mine.PartnerName);
        Assert.Equal(mine.Revision, theirs.Revision);
        Assert.Equal(1, mine.OfferRevision);
    }

    [Fact]
    public void A_refused_action_answers_its_sender_only_and_sends_no_view()
    {
        using var w = new World();
        w.Open();
        var views = w.Sent.Count(s => s.Message is TradeViewMessage);

        w.Act(0, TradeAction.Offer, 201);

        Assert.Equal(new TradeRefusedMessage(TradeRefusal.ItemNotHeld, TradeAction.Offer), w.To<TradeRefusedMessage>(0).Single());
        Assert.Empty(w.To<TradeRefusedMessage>(1));
        Assert.Equal(views, w.Sent.Count(s => s.Message is TradeViewMessage));
    }

    [Fact]
    public void A_swap_ends_completed_then_sends_both_players_their_states_of_the_new_revision_and_saves_the_ids()
    {
        using var w = new World();
        w.Open();
        w.Act(0, TradeAction.Offer, 102);
        w.Act(1, TradeAction.Offer, 201);
        w.Run();
        w.Act(0, TradeAction.Lock);
        w.Act(1, TradeAction.Lock);
        w.Act(0, TradeAction.Confirm);
        w.Run();
        w.Act(1, TradeAction.Confirm);

        foreach (var i in new[] { 0, 1 })
        {
            var last = w.Sent.Where(s => s.PeerId == World.Peer(i)).Select(s => s.Message).TakeLast(3).ToList();
            Assert.Equal(new TradeEndedMessage(TradeEnd.Completed), last[0]);
            var items = Assert.IsType<ItemStateMessage>(last[1]);
            var skills = Assert.IsType<SkillStateMessage>(last[2]);
            Assert.Equal(w.Lease(i).Player.Revision, items.Revision);
            Assert.Equal(w.Lease(i).Player.Revision, skills.Revision);
            Assert.True(items.Revision > 0);
        }
        Assert.Equal("101:gear.test_sword:1,201:gear.test_sword:1", w.Bag(0));
        Assert.Equal("102:material.test_ore:5,202:material.test_ore:5", w.Bag(1));
        w.Settle();
        Assert.Equal([101L, 201L], w.StoredIds(0).Order());
        Assert.Equal([102L, 202L], w.StoredIds(1).Order());
    }

    [Fact]
    public void A_refused_confirm_with_both_bags_full_tells_each_side_in_its_own_words()
    {
        // Both 40-slot bags full, a 1-for-1: room after the swap, but the save needs a free slot first.
        using var w = new World(bags: i => [.. Enumerable.Range(0, 40).Select(k => new ItemState(1000 * (i + 1) + k, SaveWorld.Sword.Id, Rarity.Rare, 0, 1))]);
        w.Open();
        w.Act(0, TradeAction.Offer, 1000);
        w.Act(1, TradeAction.Offer, 2000);
        w.Run();
        w.Act(0, TradeAction.Lock);
        w.Act(1, TradeAction.Lock);
        w.Act(0, TradeAction.Confirm);
        w.Run();
        w.Act(1, TradeAction.Confirm);

        // Equal free slots: named for the confirming side, Hero1; Hero0 hears it as the partner's.
        Assert.Equal(new TradeRefusedMessage(TradeRefusal.OwnBagFull, TradeAction.Confirm), w.To<TradeRefusedMessage>(1).Single());
        Assert.Equal(new TradeRefusedMessage(TradeRefusal.PartnerBagFull, TradeAction.Confirm), w.To<TradeRefusedMessage>(0).Single());
        Assert.All(new[] { 0, 1 }, i => Assert.False(w.To<TradeViewMessage>(i).Last().MineLocked));
        Assert.DoesNotContain(w.Sent, s => s.Message is TradeEndedMessage);
    }

    [Fact]
    public void Walking_out_of_range_ends_the_trade_for_both_and_nothing_moves()
    {
        using var w = new World();
        w.Open();
        w.Act(0, TradeAction.Offer, 102);
        w.Act(1, TradeAction.Offer, 201);
        var before = (w.Bag(0), w.Bag(1));

        w.Place(1, 9.5f);
        w.Run(1);

        Assert.Equal([new TradeEndedMessage(TradeEnd.OutOfRange)], w.To<TradeEndedMessage>(0));
        Assert.Equal([new TradeEndedMessage(TradeEnd.OutOfRange)], w.To<TradeEndedMessage>(1));
        Assert.Equal(before, (w.Bag(0), w.Bag(1)));
        Assert.Empty(w.Lease(0).Player.FrozenItems);
        Assert.Empty(w.Lease(1).Player.FrozenItems);
    }

    [Fact]
    public void A_ready_check_opening_for_one_side_ends_its_trade_for_both_and_nothing_moves()
    {
        using var w = new World();
        var parties = new TownParties(w.Town.Joins, new Ashgate.Online.Parties.PartyRegistry(), log: w.Lines.Add);
        foreach (var lease in w.Town.Joins.Leases) parties.Joined(lease, resumed: false, w.Town.Tick);
        w.Open();
        w.Act(0, TradeAction.Offer, 102);
        w.Act(1, TradeAction.Offer, 201);
        w.Act(0, TradeAction.Lock);
        w.Act(1, TradeAction.Lock);
        w.Act(0, TradeAction.Confirm);
        var before = (w.Bag(0), w.Bag(1));

        // Hero0 walks into the archway alone: its start freezes it, and Hero1's confirm in the same tick is refused.
        parties.Archway(w.PlayerOf(0), inside: true, w.Town.Tick);
        w.Act(1, TradeAction.Confirm);
        w.Run(1);

        Assert.Equal([new TradeEndedMessage(TradeEnd.ReadyCheck)], w.To<TradeEndedMessage>(0));
        Assert.Equal([new TradeEndedMessage(TradeEnd.ReadyCheck)], w.To<TradeEndedMessage>(1));
        Assert.Null(w.Trades.Rules.TradeOf(w.PlayerOf(0)));
        Assert.Equal(before, (w.Bag(0), w.Bag(1)));
        Assert.Empty(w.Lease(0).Player.FrozenItems);
        Assert.Empty(w.Lease(1).Player.FrozenItems);
        Assert.Equal(Ashgate.Online.Requests.FreezeReason.DungeonStart, w.Lease(0).Player.PlayerFreeze);
    }

    [Fact]
    public void A_player_who_isnt_in_the_towns_presence_cant_be_asked()
    {
        using var w = new World();
        w.Presence.Leave(w.PlayerOf(1));

        w.Say(0, "/trade Hero1");

        Assert.Equal([new TradeRefusedMessage(TradeRefusal.NotInTown)], w.To<TradeRefusedMessage>(0));
        Assert.Empty(w.To<IMessage>(1));
    }

    [Fact]
    public void A_replacing_join_in_the_tick_of_the_partners_confirm_ends_the_trade_and_nothing_moves()
    {
        using var w = new World();
        w.Open(asker: 1, answerer: 0);
        w.Act(0, TradeAction.Offer, 102);
        w.Act(1, TradeAction.Offer, 201);
        w.Run();
        w.Act(0, TradeAction.Lock);
        w.Act(1, TradeAction.Lock);
        w.Act(0, TradeAction.Confirm);
        w.Run();
        var before = (w.Bag(0), w.Bag(1));
        var sentToOld = w.Sent.Count;

        // Hero0's account joins again on peer 9: the lease goes on with the new connection, and the town ends its trade in the
        // same step (as TownServer applies the join's event), before Hero1's confirm in that tick.
        w.Town.Join(9, w.Tokens[0], w.Heroes[0]);
        w.Town.Run();
        var resumed = w.Town.Events.OfType<PlayerJoined>().Last();
        Assert.True(resumed.Resumed);
        Assert.Equal(9, resumed.PeerId);
        w.Trades.Leave(resumed.Lease.PlayerId);
        w.Take();
        w.Act(1, TradeAction.Confirm);

        Assert.Equal([new TradeEndedMessage(TradeEnd.Disconnected)], w.To<TradeEndedMessage>(1));
        Assert.Equal(new TradeRefusedMessage(TradeRefusal.NotTrading, TradeAction.Confirm), w.To<TradeRefusedMessage>(1).Single());
        Assert.DoesNotContain(w.Sent.Skip(sentToOld), s => s.PeerId == 9 && s.Message is TradeEndedMessage);
        Assert.Equal(before, (w.Bag(0), w.Bag(1)));
        Assert.Empty(w.Lease(0).Player.FrozenItems);

        w.Run();
        var chat = w.SayFrom(9, "/trade Hero1");
        Assert.Contains(chat, s => s.PeerId == 9 && IsSystemLine(s, TownTrades.SentText("Hero1")));
        Assert.Equal(new TradeAskedMessage("Hero0", TradeLimits.DefaultRequestTimeoutTicks), w.To<TradeAskedMessage>(1).Last());
    }

    [Fact]
    public void With_the_store_failing_one_write_of_each_phase_once_both_phases_land_and_each_item_is_in_one_record()
    {
        using var w = new World();
        w.Open();
        w.Act(0, TradeAction.Offer, 102);
        w.Act(1, TradeAction.Offer, 201);
        w.Run();
        w.Act(0, TradeAction.Lock);
        w.Act(1, TradeAction.Lock);
        w.Act(0, TradeAction.Confirm);
        w.Run();
        foreach (var hero in w.Heroes) w.Town.Store.FailNewVersionsOnce(hero, StoreCall.SetItems, 2);
        var logged = w.Town.Store.Log.Count;

        w.Act(1, TradeAction.Confirm);
        Assert.Equal(TradeEnd.Completed, w.To<TradeEndedMessage>(0).Single().Reason);
        // The resends wait a growing delay in ticks.
        for (var i = 0; i < 3000 && !w.Heroes.All(h => w.Town.Joins.Saves.IsSettled(h) && !w.Town.Joins.Saves.InOpenTrade(h)); i++) w.Town.Run();
        Assert.All(w.Heroes, h => Assert.True(w.Town.Joins.Saves.IsSettled(h) && !w.Town.Joins.Saves.InOpenTrade(h)));

        foreach (var hero in w.Heroes)
        {
            var writes = w.Town.Store.Log.Skip(logged).Where(e => e.Id == hero && e.Call == StoreCall.SetItems).ToList();
            // Each phase: one failed try, then its resend stored.
            Assert.Equal([false, true, false, true], writes.Select(e => e.Stored));
            Assert.Equal(writes[0].SentVersion, writes[1].SentVersion);
            Assert.Equal(writes[2].SentVersion, writes[3].SentVersion);
        }
        Assert.Equal([101L, 201L], w.StoredIds(0).Order());
        Assert.Equal([102L, 202L], w.StoredIds(1).Order());
        Assert.Empty(w.StoredIds(0).Intersect(w.StoredIds(1)));
    }

    [Fact]
    public void A_trade_blocked_alert_tells_its_player_and_other_alerts_tell_no_one()
    {
        using var w = new World();
        w.Trades.Alert(new SaveAlert(w.Heroes[0], w.PlayerOf(0), SaveAlertKind.StillUnsettled, "slow"));
        w.Trades.Alert(new SaveAlert(w.Heroes[0], w.PlayerOf(0), SaveAlertKind.TradeBlocked, "blocked"));
        w.Take();

        var line = Assert.Single(w.Sent);
        Assert.Equal(World.Peer(0), line.PeerId);
        Assert.Equal(new ChatLineMessage(ChatChannel.System, "", TownTrades.TradeBlockedText), line.Message);
    }

    [Fact]
    public void Nothing_open_costs_an_idle_tick_nothing()
    {
        using var w = new World();
        w.Run(TradeLimits.WindowTicks + 1);
        Assert.True(w.Trades.Rules.Idle);
        Assert.Empty(w.Sent);
    }
}
