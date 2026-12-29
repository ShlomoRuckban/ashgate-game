using Ashgate.Online.Chat;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The town's chat glue: lines routed by the server's own positions and tick to the connections of online players.</summary>
public class TownChatTests
{
    private sealed class Parties : IPartyLookup
    {
        public Dictionary<long, long[]> Members { get; } = [];

        public IReadOnlyCollection<long> MembersOf(long playerId) => Members.GetValueOrDefault(playerId) ?? [];
    }

    private sealed class World : IDisposable
    {
        public World(int players = 3)
        {
            Presence = new TownPresence(new PresenceTuning(), new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), _ => { });
            for (var i = 0; i < players; i++)
            {
                var hero = Town.Character($"Hero{i}");
                var (token, _) = Town.Account($"acc{i}", hero);
                Town.Join(Peer(i), token, hero);
            }
            Town.Run();
            foreach (var joined in Town.Events.OfType<PlayerJoined>())
                Presence.Join(joined.Lease.PlayerId, joined.PeerId, joined.Result.CharacterName, Town.Tick);
            Assert.Equal(players, Town.Joins.Leases.Count(l => l.State == LeaseState.Online));
            Chat = new TownChat(Town.Joins, Presence, PartyLookup);
        }

        public TownWorld Town { get; } = new();

        public TownPresence Presence { get; }

        public Parties PartyLookup { get; } = new();

        public TownChat Chat { get; }

        public static int Peer(int index) => 2 + index;

        public long PlayerOf(int index) => Town.Joins.LeaseOf(Peer(index))!.PlayerId;

        public void Place(int index, float x) =>
            Assert.True(Presence.Place(PlayerOf(index), new PresencePose(x, 0, 0, 0, PoseState.Idle, PoseFlags.None)));

        public IReadOnlyList<TownChatSend> Say(int index, string text, ChatChannel channel = ChatChannel.Nearby, long? tick = null) =>
            Chat.Handle(Peer(index), new ChatSendMessage(channel, text), tick ?? Town.Tick);

        public void Dispose() => Town.Dispose();
    }

    private static int[] PeersOf(IReadOnlyList<TownChatSend> sends) => [.. sends.Select(s => s.PeerId).Order()];

    [Fact]
    public void A_nearby_line_reaches_a_player_at_10_m_and_not_one_at_40_m_by_the_servers_positions()
    {
        using var w = new World();
        w.Place(1, 10);
        w.Place(2, 40);

        var sends = w.Say(0, "hello");

        Assert.Equal([World.Peer(0), World.Peer(1)], PeersOf(sends));
        Assert.All(sends, s => Assert.Equal(new ChatLineMessage(ChatChannel.Nearby, "Hero0", "hello"), s.Message));
    }

    [Fact]
    public void The_town_reads_its_nearby_range_from_the_limits()
    {
        using var w = new World();
        var chat = new TownChat(w.Town.Joins, w.Presence, w.PartyLookup, new ChatLimits { NearbyRange = 45 });
        w.Place(2, 40);
        Assert.Contains(World.Peer(2), PeersOf(chat.Handle(World.Peer(0), new ChatSendMessage(ChatChannel.Nearby, "hi"), w.Town.Tick)));
    }

    [Fact]
    public void The_chat_setup_carries_the_towns_message_length_and_the_wire_keeps_it_in_range()
    {
        using var w = new World();
        Assert.Equal(new ChatSetupMessage(ChatLimits.DefaultMaxMessageChars), w.Chat.Setup);
        var chat = new TownChat(w.Town.Joins, w.Presence, w.PartyLookup, new ChatLimits { MaxMessageChars = 120 });
        Assert.True(MessageCodec.TryEncode(chat.Setup, out var packet, out var refusal), $"{refusal}");
        Assert.Equal(new ChatSetupMessage(120), MessageCodec.Decode(packet).Message);

        Assert.False(MessageCodec.TryEncode(new ChatSetupMessage(0), out _, out var r0));
        Assert.Equal(RefusalReason.OutOfRange, r0);
        Assert.False(MessageCodec.TryEncode(new ChatSetupMessage(ChatLimits.MaxMaxMessageChars + 1), out _, out var r1));
        Assert.Equal(RefusalReason.OutOfRange, r1);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(new byte[] { (byte)MessageKind.ChatSetup, 0, 0 }).Refusal);
        Assert.Equal(RefusalReason.OutOfRange, MessageCodec.Decode(new byte[] { (byte)MessageKind.ChatSetup, 0xFF, 0xFF }).Refusal);
    }

    [Fact]
    public void A_refused_line_answers_only_the_sender_with_its_reason()
    {
        using var w = new World();
        var sends = w.Say(0, "   ");
        var only = Assert.Single(sends);
        Assert.Equal(World.Peer(0), only.PeerId);
        Assert.Equal(new ChatRefusedMessage(ChatRefusal.Empty), only.Message);
    }

    [Fact]
    public void An_unknown_command_answers_the_sender_with_a_system_line()
    {
        using var w = new World();
        var only = Assert.Single(w.Say(0, "/dance now"));
        Assert.Equal(World.Peer(0), only.PeerId);
        Assert.Equal(new ChatLineMessage(ChatChannel.System, "", ChatRules.UnknownCommandText("dance")), only.Message);
    }

    [Fact]
    public void A_connection_that_plays_no_online_character_sends_nothing()
    {
        using var w = new World();
        Assert.Empty(w.Chat.Handle(99, new ChatSendMessage(ChatChannel.Nearby, "hi"), w.Town.Tick));
        w.Town.Leave(World.Peer(1));
        Assert.Empty(w.Say(1, "hi"));
        Assert.DoesNotContain(World.Peer(1), PeersOf(w.Say(0, "still here")));
    }

    [Fact]
    public void A_sixth_line_inside_the_window_is_rate_limited_and_the_window_moves_with_the_servers_tick()
    {
        using var w = new World();
        for (var i = 0; i < ChatLimits.DefaultMaxPerWindow; i++) Assert.NotEmpty(w.Say(0, $"line {i}", tick: 1000 + i));
        Assert.Equal(new ChatRefusedMessage(ChatRefusal.RateLimited), Assert.Single(w.Say(0, "one more", tick: 1010)).Message);
        Assert.Equal(new ChatRefusedMessage(ChatRefusal.RateLimited), Assert.Single(w.Say(0, "and more", tick: 1000 + ChatLimits.DefaultRateWindowTicks - 1)).Message);
        Assert.IsType<ChatLineMessage>(w.Say(0, "later", tick: 1000 + ChatLimits.DefaultRateWindowTicks).First(s => s.PeerId == World.Peer(0)).Message);
    }

    [Fact]
    public void A_player_who_leaves_takes_its_chat_state_with_it()
    {
        using var w = new World();
        w.Say(0, "hi");
        Assert.Equal(1, w.Chat.Senders);
        w.Chat.Leave(w.PlayerOf(0));
        Assert.Equal(0, w.Chat.Senders);
    }

    [Fact]
    public void A_party_line_reaches_the_members_here_wherever_they_stand_and_nobody_else()
    {
        using var w = new World();
        Assert.Equal(new ChatRefusedMessage(ChatRefusal.NotInParty), Assert.Single(w.Say(0, "anyone?", ChatChannel.Party)).Message);

        long[] party = [w.PlayerOf(0), w.PlayerOf(2), 777];
        foreach (var id in party) w.PartyLookup.Members[id] = party;
        w.Place(1, 1);
        w.Place(2, 200);

        var sends = w.Say(0, "party time", ChatChannel.Party);

        Assert.Equal([World.Peer(0), World.Peer(2)], PeersOf(sends));
        Assert.All(sends, s => Assert.Equal(ChatChannel.Party, ((ChatLineMessage)s.Message).Channel));
    }

    [Fact]
    public void Only_a_routed_party_line_goes_to_the_dungeons_relay_with_its_senders_ids()
    {
        using var w = new World();
        var relayed = new List<(long Player, Guid Character, ChatLineMessage Line)>();
        w.Chat.PartyLineSent = (player, character, line) => relayed.Add((player, character, line));
        w.Chat.Register("noop", c => [ChatRules.SystemLine(c.SenderId, "done")]);
        w.Say(0, "not in a party yet", ChatChannel.Party);
        long[] party = [w.PlayerOf(0), w.PlayerOf(1)];
        foreach (var id in party) w.PartyLookup.Members[id] = party;

        w.Say(0, "nearby only");
        w.Say(0, "/noop", ChatChannel.Party);
        w.Say(0, "for the party", ChatChannel.Party);

        var lease = w.Town.Joins.LeaseOf(World.Peer(0))!;
        Assert.Equal([(lease.PlayerId, lease.CharacterId, new ChatLineMessage(ChatChannel.Party, "Hero0", "for the party"))], relayed);
    }
}
