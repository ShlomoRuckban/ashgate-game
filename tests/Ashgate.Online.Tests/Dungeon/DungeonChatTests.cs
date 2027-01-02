using Ashgate.BackendClient;
using Ashgate.Combat.Items;
using Ashgate.Online.Chat;
using Ashgate.Online.Dungeon;
using Ashgate.Online.Instances;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Instances;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Dungeon;

/// <summary>A dungeon's chat: every line goes to the run's roster players here, with the roster's mutes.</summary>
public class DungeonChatTests
{
    private sealed class World
    {
        private readonly List<DungeonEvent> _events = [];

        public World(int members, params int[] muted)
        {
            var seeder = new SaveWorld(Store);
            for (var i = 0; i < members; i++) Heroes.Add(seeder.Seed(level: 4 + i, itemId: 10 + i));
            ulong seed = 70;
            Players = new DungeonPlayers(Store, new ItemSession(new ItemCatalog([SaveWorld.Sword, SaveWorld.Ore]), () => ++seed), SaveWorld.Rules,
                new InstanceLimits(), secrets: new SeededSecrets());
            Chat = new DungeonChat(Players);
            Assert.True(Players.Linked(new RosterMessage(4, 9, [.. Heroes.Select((h, i) => new RosterMember(h, AccountRole.Player, muted.Contains(i)))])));
            Assert.True(Players.IdsGranted(new IdRange(1000, 100_000)));
            Until(() => Players.Ready);
            Tokens = Players.TakeLinkSends().OfType<InstanceReady>().Single().Tokens.ToDictionary(t => t.CharacterId, t => t.Token);
        }

        public MemoryCharacterStore Store { get; } = new();

        public DungeonPlayers Players { get; }

        public DungeonChat Chat { get; }

        public List<Guid> Heroes { get; } = [];

        public Dictionary<Guid, string> Tokens { get; }

        public long Tick { get; private set; } = 10;

        public static int Peer(int index) => 5 + index;

        public long Id(int index) => Players.PlayerOf(Peer(index))!.PlayerId;

        public void Join(int index)
        {
            Players.Join(Peer(index), new JoinDungeonMessage(Heroes[index], Tokens[Heroes[index]]), Tick);
            Until(() => _events.OfType<DungeonJoined>().Any(j => j.PeerId == Peer(index)));
        }

        public IReadOnlyList<TownChatSend> Say(int index, string text) => Chat.Handle(Peer(index), new ChatSendMessage(ChatChannel.Nearby, text), ++Tick);

        private void Until(Func<bool> done)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Players.Update(Tick);
                _events.AddRange(Players.TakeEvents());
                Assert.True(watch.ElapsedMilliseconds < TestWaits.DeadlineMs, "timed out waiting for the dungeon");
                Thread.Sleep(1);
            }
        }
    }

    private static List<int> PeersOf(IEnumerable<TownChatSend> sends, string text) =>
        [.. sends.Where(s => s.Message is ChatLineMessage l && l.Text == text).Select(s => s.PeerId).Order()];

    [Fact]
    public void A_line_is_a_party_line_to_every_roster_player_joined_here_the_sender_included()
    {
        var w = new World(members: 3);
        w.Join(0);
        w.Join(1);

        var sends = w.Say(0, "hello");

        // The third roster member never joined: nobody to send to.
        Assert.Equal([World.Peer(0), World.Peer(1)], PeersOf(sends, "hello"));
        Assert.All(sends, s => Assert.Equal(new ChatLineMessage(ChatChannel.Party, "Tester", "hello"), s.Message));
    }

    [Fact]
    public void A_player_who_is_leaving_neither_sends_nor_gets_lines_and_its_chat_state_goes()
    {
        var w = new World(members: 2);
        w.Join(0);
        w.Join(1);
        w.Say(1, "first");
        Assert.Equal(1, w.Chat.Senders);
        var leaving = w.Id(1);

        Assert.True(w.Players.SendBack(leaving));
        w.Chat.Leave(leaving);

        Assert.Equal([World.Peer(0)], PeersOf(w.Say(0, "after"), "after"));
        Assert.Empty(w.Say(1, "from the leaver"));
        Assert.Equal(1, w.Chat.Senders);
    }

    [Fact]
    public void A_member_muted_on_the_roster_is_refused_until_the_town_lifts_it_and_the_rest_are_not()
    {
        var w = new World(2, muted: 1);
        w.Join(0);
        w.Join(1);

        Assert.Equal(new ChatRefusedMessage(ChatRefusal.Muted), Assert.Single(w.Say(1, "muted")).Message);
        Assert.Equal(2, PeersOf(w.Say(0, "free"), "free").Count);

        w.Chat.MuteChanged(w.Heroes[1], false);
        Assert.Equal(2, PeersOf(w.Say(1, "unmuted"), "unmuted").Count);
        w.Chat.MuteChanged(w.Heroes[0], true);
        Assert.Equal(new ChatRefusedMessage(ChatRefusal.Muted), Assert.Single(w.Say(0, "now muted")).Message);
        // A character not on the roster changes nothing.
        w.Chat.MuteChanged(Guid.NewGuid(), true);
        Assert.Equal(2, PeersOf(w.Say(1, "still free"), "still free").Count);
    }

    [Fact]
    public void A_town_only_command_is_answered_to_the_sender_alone_and_a_connection_with_no_player_gets_nothing()
    {
        var w = new World(members: 2);
        w.Join(0);
        w.Join(1);

        foreach (var command in new[] { "/invite Tester", "/accept", "/trade Tester" })
        {
            var sends = w.Say(0, command);
            var line = Assert.IsType<ChatLineMessage>(Assert.Single(sends, s => s.PeerId == World.Peer(0)).Message);
            Assert.Equal((ChatChannel.System, DungeonChat.TownOnlyText), (line.Channel, line.Text));
            Assert.DoesNotContain(sends, s => s.PeerId == World.Peer(1));
        }
        Assert.Empty(w.Chat.Handle(99, new ChatSendMessage(ChatChannel.Party, "nobody"), w.Tick));
    }

    [Fact]
    public void Only_a_routed_party_line_goes_to_the_town_with_its_senders_character()
    {
        var w = new World(2, muted: 1);
        w.Join(0);
        w.Join(1);

        w.Say(0, "/invite Tester");
        w.Say(1, "muted");
        w.Say(0, "  for everyone  ");
        w.Players.SendBack(w.Id(0));
        w.Say(0, "from the leaver");

        Assert.Equal([new PartyChatLine(w.Heroes[0], "Tester", "for everyone")], w.Chat.TakeLinkSends());
        Assert.Empty(w.Chat.TakeLinkSends());
    }

    [Fact]
    public void A_line_from_a_roster_member_in_town_reaches_the_roster_players_here_and_any_other_line_reaches_nobody()
    {
        var w = new World(members: 3);
        w.Join(0);
        w.Join(1);

        var sends = w.Chat.FromTown(new PartyChatLine(w.Heroes[2], "Tester", "from town"));

        Assert.Equal([World.Peer(0), World.Peer(1)], PeersOf(sends, "from town"));
        Assert.All(sends, s => Assert.Equal(new ChatLineMessage(ChatChannel.Party, "Tester", "from town"), s.Message));
        // A sender on no roster (invited in town after the start), and one that plays here, reach nobody.
        Assert.Empty(w.Chat.FromTown(new PartyChatLine(Guid.NewGuid(), "Late", "stranger")));
        Assert.Empty(w.Chat.FromTown(new PartyChatLine(w.Heroes[0], "Tester", "from here")));
    }

    [Fact]
    public void A_roster_member_the_town_reports_out_of_the_party_neither_gets_nor_sends_party_lines()
    {
        var w = new World(members: 3);
        w.Join(0);
        w.Join(1);

        w.Chat.LeftParty(w.Heroes[1]);
        // A character not on the roster changes nothing.
        w.Chat.LeftParty(Guid.NewGuid());

        Assert.Equal([World.Peer(0)], PeersOf(w.Say(0, "still a party"), "still a party"));
        Assert.Equal([World.Peer(0)], PeersOf(w.Chat.FromTown(new PartyChatLine(w.Heroes[2], "Tester", "from town")), "from town"));
        Assert.Equal(new ChatRefusedMessage(ChatRefusal.NotInParty), Assert.Single(w.Say(1, "out")).Message);
        Assert.Equal([new PartyChatLine(w.Heroes[0], "Tester", "still a party")], w.Chat.TakeLinkSends());
        // Commands still answer the one left out.
        Assert.Equal(DungeonChat.TownOnlyText, Assert.IsType<ChatLineMessage>(Assert.Single(w.Say(1, "/trade Tester")).Message).Text);

        w.Chat.LeftParty(w.Heroes[2]);
        Assert.Empty(w.Chat.FromTown(new PartyChatLine(w.Heroes[2], "Tester", "gone too")));
    }

    [Fact]
    public void Leave_and_remove_go_to_the_town_with_the_senders_character_and_answer_nothing_here_yet()
    {
        var w = new World(members: 2, muted: 1);
        w.Join(0);
        w.Join(1);

        Assert.Empty(w.Say(0, "/leave"));
        // Muted, a player can still leave its party or remove a member.
        Assert.Empty(w.Say(1, "/remove Tester"));

        Assert.Equal(new IMessage[] { new DungeonPartyCommand(w.Heroes[0], PartyCommand.Leave, ""), new DungeonPartyCommand(w.Heroes[1], PartyCommand.Remove, "Tester") },
            w.Chat.TakeLinkSends());
    }

    [Fact]
    public void A_removal_naming_nobody_or_a_name_longer_than_any_is_answered_here_and_never_reaches_the_town()
    {
        var w = new World(members: 1);
        w.Join(0);

        var usage = Assert.IsType<ChatLineMessage>(Assert.Single(w.Say(0, "/remove")).Message);
        var tooLong = Assert.IsType<ChatLineMessage>(Assert.Single(w.Say(0, "/remove " + new string('n', PartyWire.MaxNameBytes + 1))).Message);

        Assert.Equal((ChatChannel.System, PartyText.RemoveUsage), (usage.Channel, usage.Text));
        Assert.Equal((ChatChannel.System, PartyText.Refusal(PartyRefusal.TargetNotInParty)), (tooLong.Channel, tooLong.Text));
        Assert.Empty(w.Chat.TakeLinkSends());
    }

    [Fact]
    public void The_towns_system_line_reaches_its_player_here_also_while_it_is_leaving_and_nobody_else()
    {
        var w = new World(members: 3);
        w.Join(0);
        w.Join(1);
        var line = new ChatLineMessage(ChatChannel.System, "", "You left the party.");

        Assert.Equal([new TownChatSend(World.Peer(0), line)], w.Chat.FromTown(new DungeonSystemLine(w.Heroes[0], line.Text)));
        Assert.True(w.Players.SendBack(w.Id(0)));
        Assert.Equal([new TownChatSend(World.Peer(0), line)], w.Chat.FromTown(new DungeonSystemLine(w.Heroes[0], line.Text)));
        // A roster member not here, and a stranger, get nothing.
        Assert.Empty(w.Chat.FromTown(new DungeonSystemLine(w.Heroes[2], line.Text)));
        Assert.Empty(w.Chat.FromTown(new DungeonSystemLine(Guid.NewGuid(), line.Text)));
    }
}
