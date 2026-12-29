using Ashgate.Combat.Players;
using Ashgate.Online.Chat;
using Ashgate.Online.Parties;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The town's party glue: commands from chat and the prompt, and what goes to whom.</summary>
public class TownPartiesTests
{
    private sealed class Mutes : IMuteLookup
    {
        public HashSet<long> Muted { get; } = [];

        public bool IsMuted(long playerId, long tick) => Muted.Contains(playerId);
    }

    private sealed class World : IDisposable
    {
        public static readonly string[] Names = ["Ana", "Bo", "Cy", "Di", "Eve"];

        public World(int players = 4, PartyLimits? limits = null, PlayerLifeTuning? life = null)
        {
            Presence = new TownPresence(new PresenceTuning(), new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), _ => { });
            for (var i = 0; i < players; i++)
            {
                var hero = Town.Character(Names[i], level: 2 + i);
                var (token, _) = Town.Account($"acc{i}", hero);
                Town.Join(Peer(i), token, hero);
            }
            Town.Run();
            Registry = new PartyRegistry(limits);
            Chat = new TownChat(Town.Joins, Presence, Registry, mutes: MuteList, log: Log.Add);
            Parties = new TownParties(Town.Joins, Registry, life, LogLine, MuteList);
            Parties.RegisterCommands(Chat);
            foreach (var joined in Town.Events.OfType<PlayerJoined>())
            {
                Presence.Join(joined.Lease.PlayerId, joined.PeerId, joined.Result.CharacterName, Town.Tick);
                Parties.Joined(joined.Lease, joined.Resumed, Town.Tick);
            }
            // Every new join hears its party, an empty one here.
            var joinSends = Parties.TakeSends();
            Assert.Equal(players, joinSends.Count);
            Assert.All(joinSends, s => Assert.Equal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []), s.Message));
        }

        public TownWorld Town { get; } = new();

        public TownPresence Presence { get; }

        public PartyRegistry Registry { get; }

        public Mutes MuteList { get; } = new();

        public TownChat Chat { get; }

        public TownParties Parties { get; }

        public List<string> Log { get; } = [];

        /// <summary>A log line containing this throws, standing in for a bug inside a party command.</summary>
        public string? ThrowOnLog { get; set; }

        private void LogLine(string line)
        {
            Log.Add(line);
            if (ThrowOnLog is { } text && line.Contains(text, StringComparison.Ordinal)) throw new InvalidOperationException("broken");
        }

        public static int Peer(int index) => 2 + index;

        public long Id(int index) => Town.Joins.LeaseOf(Peer(index))!.PlayerId;

        /// <summary>A chat line from player <paramref name="index"/>: the chat's answers, then the party's messages.</summary>
        public List<TownChatSend> Say(int index, string text, ChatChannel channel = ChatChannel.Nearby)
        {
            var sends = Chat.Handle(Peer(index), new ChatSendMessage(channel, text), Town.Tick).ToList();
            sends.AddRange(Parties.TakeSends());
            return sends;
        }

        public List<TownChatSend> Command(int index, PartyCommand command, long target, uint sequence = 1)
        {
            Parties.Handle(Peer(index), new PartyCommandMessage(sequence, command, target), Town.Tick);
            return [.. Parties.TakeSends()];
        }

        /// <summary>Ana invites Bo (and Cy) by name and they accept through the prompt.</summary>
        public void Form(params int[] invited)
        {
            foreach (var i in invited)
            {
                Say(0, $"/invite {Names[i]}");
                Assert.Equal(PartyRefusal.None, Result(Command(i, PartyCommand.Accept, Id(0))));
            }
        }

        public void Dispose() => Town.Dispose();
    }

    private static List<T> To<T>(IEnumerable<TownChatSend> sends, int index) => [.. sends.Where(s => s.PeerId == World.Peer(index)).Select(s => s.Message).OfType<T>()];

    private static PartyRefusal Result(IEnumerable<TownChatSend> sends) => sends.Select(s => s.Message).OfType<PartyCommandResultMessage>().Single().Refusal;

    private static string SystemText(IEnumerable<TownChatSend> sends, int index) =>
        Assert.Single(To<ChatLineMessage>(sends, index), l => l.Channel == ChatChannel.System).Text;

    [Fact]
    public void An_invite_by_name_reaches_the_invited_player_and_an_accept_sends_both_the_party_of_two()
    {
        using var w = new World();

        var invite = w.Say(0, "/invite bo");

        Assert.Equal(new PartyInviteMessage(w.Id(0), "Ana", w.Town.Tick + w.Registry.Limits.InviteExpiryTicks), Assert.Single(To<PartyInviteMessage>(invite, 1)));
        Assert.Equal(PartyEventKind.InviteDelivered, Assert.Single(To<PartyNoticeMessage>(invite, 0)).Event);
        Assert.Empty(To<ChatLineMessage>(invite, 0));

        var accept = w.Command(1, PartyCommand.Accept, w.Id(0), sequence: 7);

        Assert.Equal(new PartyCommandResultMessage(7, PartyCommand.Accept, PartyRefusal.None), Assert.Single(To<PartyCommandResultMessage>(accept, 1)));
        foreach (var i in new[] { 0, 1 })
        {
            var state = Assert.Single(To<PartyStateMessage>(accept, i));
            Assert.Equal(w.Id(0), state.Leader);
            Assert.Equal(["Ana", "Bo"], state.Members.Select(m => m.Name));
            Assert.Contains(To<PartyNoticeMessage>(accept, i), n => n.Event == PartyEventKind.Joined && n.Player == w.Id(1) && n.OtherName == "Ana");
        }
        Assert.DoesNotContain(accept, s => s.PeerId is not (2 or 3));
    }

    [Fact]
    public void The_state_carries_each_members_level_and_full_hp_from_the_life_tuning_level_and_passives()
    {
        using var w = new World(life: new PlayerLifeTuning { MaxHp = 300 });
        w.Say(0, "/invite Bo");
        var state = Assert.Single(To<PartyStateMessage>(w.Command(1, PartyCommand.Accept, w.Id(0)), 0));

        foreach (var (m, i) in state.Members.Select((m, i) => (m, i)))
        {
            var player = w.Town.Joins.LeaseOf(World.Peer(i))!.Player;
            Assert.Equal(2 + i, m.Level);
            Assert.Equal(300 + player.Level.MaxHpBonus + player.Tree.Passives.MaxHp, m.MaxHp);
            Assert.Equal(m.MaxHp, m.Hp);
        }
        Assert.True(state.Members[1].MaxHp > state.Members[0].MaxHp, "a higher level has more HP");
    }

    [Fact]
    public void A_party_of_three_hears_a_party_line_and_a_fourth_player_does_not()
    {
        using var w = new World();
        w.Form(1, 2);

        var line = w.Say(0, "party time", ChatChannel.Party);

        Assert.Equal([World.Peer(0), World.Peer(1), World.Peer(2)], line.Select(s => s.PeerId).Order());
        Assert.All(line, s => Assert.Equal(new ChatLineMessage(ChatChannel.Party, "Ana", "party time"), s.Message));
    }

    [Fact]
    public void A_name_nobody_in_town_has_and_a_bare_invite_are_answered_in_chat()
    {
        using var w = new World();
        Assert.Equal(PartyText.NotInTown("Zed"), SystemText(w.Say(0, "/invite Zed"), 0));
        Assert.Equal(PartyText.InviteUsage, SystemText(w.Say(0, "/invite"), 0));
        Assert.Equal(PartyText.Refusal(PartyRefusal.Self), SystemText(w.Say(0, "/invite ana"), 0));
        Assert.Equal(0, w.Registry.PendingInviteCount);
    }

    [Fact]
    public void A_muted_player_can_leave_remove_accept_and_decline_but_not_invite()
    {
        using var w = new World();
        w.Form(1, 2);
        w.MuteList.Muted.Add(w.Id(0));

        Assert.Equal(new ChatRefusedMessage(ChatRefusal.Muted), Assert.Single(w.Say(0, "/invite Di")).Message);
        Assert.DoesNotContain(w.Say(0, "/remove Cy"), s => s.Message is ChatRefusedMessage);
        Assert.Equal([w.Id(0), w.Id(1)], w.Registry.MembersOf(w.Id(0)));

        var leave = w.Say(0, "/leave");

        Assert.DoesNotContain(leave, s => s.Message is ChatRefusedMessage);
        Assert.Empty(w.Registry.MembersOf(w.Id(0)));
        Assert.Equal(new PartyStateMessage(0, 0, PartyPhase.Open, 0, []), Assert.Single(To<PartyStateMessage>(leave, 0)));

        w.Say(3, "/invite Ana");
        var decline = w.Say(0, "/decline");
        Assert.DoesNotContain(decline, s => s.Message is ChatRefusedMessage);
        Assert.Contains(To<PartyNoticeMessage>(decline, 3), n => n.Event == PartyEventKind.InviteDeclined);

        w.MuteList.Muted.Add(w.Id(2));
        w.Say(1, "/invite Cy");
        var accept = w.Say(2, "/accept bo");
        Assert.DoesNotContain(accept, s => s.Message is ChatRefusedMessage);
        Assert.Equal([w.Id(1), w.Id(2)], w.Registry.MembersOf(w.Id(2)));
    }

    [Fact]
    public void A_bare_accept_needs_exactly_one_waiting_invite()
    {
        using var w = new World();
        Assert.Equal(PartyText.NoInviteToAnswer, SystemText(w.Say(3, "/accept"), 3));
        w.Say(0, "/invite Di");
        w.Say(1, "/invite Di");
        Assert.Equal(PartyText.NameWhich("accept"), SystemText(w.Say(3, "/accept"), 3));
        Assert.Equal(PartyText.Refusal(PartyRefusal.NoInvite), SystemText(w.Say(3, "/accept Cy"), 3));

        w.Say(3, "/decline Bo");
        w.Say(3, "/accept");

        Assert.Equal([w.Id(0), w.Id(3)], w.Registry.MembersOf(w.Id(3)));
    }

    [Fact]
    public void The_leader_leaving_passes_the_lead_and_every_member_is_told()
    {
        using var w = new World();
        w.Form(1, 2);

        var leave = w.Say(0, "/leave");

        foreach (var i in new[] { 1, 2 })
        {
            var state = Assert.Single(To<PartyStateMessage>(leave, i));
            Assert.Equal(w.Id(1), state.Leader);
            Assert.Equal(["Bo", "Cy"], state.Members.Select(m => m.Name));
            Assert.Contains(To<PartyNoticeMessage>(leave, i), n => n is { Event: PartyEventKind.LeaderChanged, PlayerName: "Bo" });
            Assert.Contains(To<PartyNoticeMessage>(leave, i), n => n is { Event: PartyEventKind.Left, PlayerName: "Ana", Reason: PartyReason.Left });
        }
        Assert.Contains(To<PartyNoticeMessage>(leave, 0), n => n.Event == PartyEventKind.Left);
    }

    [Fact]
    public void A_declined_and_an_expired_invite_leave_the_party_as_it_was()
    {
        using var w = new World(limits: new PartyLimits { InviteExpiryTicks = 120 });
        w.Form(1);
        var before = w.Registry.Members(w.Registry.PartyIdOf(w.Id(0)));

        w.Say(0, "/invite Cy");
        var decline = w.Command(2, PartyCommand.Decline, w.Id(0));
        Assert.Contains(To<PartyNoticeMessage>(decline, 0), n => n is { Event: PartyEventKind.InviteDeclined, PlayerName: "Cy" });
        Assert.Empty(To<PartyStateMessage>(decline, 0));

        w.Say(1, "/invite Di");
        w.Town.Run(120);
        w.Parties.Update(w.Town.Tick);
        var expired = w.Parties.TakeSends();
        Assert.Contains(To<PartyNoticeMessage>(expired, 1), n => n is { Event: PartyEventKind.InviteExpired, PlayerName: "Di" });
        Assert.Contains(To<PartyNoticeMessage>(expired, 3), n => n is { Event: PartyEventKind.InviteExpired, OtherName: "Bo" });
        Assert.Empty(expired.Select(s => s.Message).OfType<PartyStateMessage>());

        Assert.Equal(before, w.Registry.Members(w.Registry.PartyIdOf(w.Id(0))));
        Assert.Equal(PartyRefusal.NoInvite, Result(w.Command(3, PartyCommand.Accept, w.Id(1))));
    }

    [Fact]
    public void A_member_who_leaves_the_town_leaves_the_party_and_the_rest_are_told()
    {
        using var w = new World();
        w.Form(1, 2);

        w.Parties.Departed(w.Id(2), w.Town.Tick);
        var sends = w.Parties.TakeSends();

        Assert.Equal(["Ana", "Bo"], Assert.Single(To<PartyStateMessage>(sends, 0)).Members.Select(m => m.Name));
        Assert.Contains(To<PartyNoticeMessage>(sends, 1), n => n is { Event: PartyEventKind.Left, PlayerName: "Cy", Reason: PartyReason.Disconnected });
        Assert.Equal(3, w.Parties.KeptPlayers);
    }

    [Fact]
    public void A_newer_connection_for_a_member_gets_the_party_and_waiting_invites_again()
    {
        using var w = new World();
        w.Form(1);
        w.Say(3, "/invite Cy");

        w.Parties.Joined(w.Town.Joins.LeaseOf(World.Peer(1))!, resumed: true, w.Town.Tick);
        w.Parties.Joined(w.Town.Joins.LeaseOf(World.Peer(2))!, resumed: true, w.Town.Tick);
        var sends = w.Parties.TakeSends();

        Assert.Equal(["Ana", "Bo"], Assert.Single(To<PartyStateMessage>(sends, 1)).Members.Select(m => m.Name));
        Assert.Equal("Di", Assert.Single(To<PartyInviteMessage>(sends, 2)).InviterName);
    }

    [Fact]
    public void A_prompt_invite_to_a_player_not_in_town_is_refused_as_away()
    {
        using var w = new World();
        Assert.Equal(PartyRefusal.TargetAway, Result(w.Command(0, PartyCommand.Invite, 999)));
        Assert.Equal(0, w.Registry.PendingInviteCount);
    }

    [Fact]
    public void A_command_handler_that_throws_is_answered_and_logged_and_the_server_goes_on()
    {
        using var w = new World();
        w.Chat.Register("boom", _ => throw new InvalidOperationException("broken"));

        var sends = w.Say(0, "/boom");

        Assert.Equal(PartyText.CommandFailed, SystemText(sends, 0));
        Assert.Contains(w.Log, l => l.Contains("/boom", StringComparison.Ordinal) && l.Contains("broken", StringComparison.Ordinal));
        Assert.Equal(PartyText.NotInTown("Zed"), SystemText(w.Say(0, "/invite Zed"), 0));
    }

    [Fact]
    public void A_muted_player_cannot_invite_from_the_prompt_but_can_answer_one()
    {
        using var w = new World();
        w.MuteList.Muted.Add(w.Id(0));

        var invite = w.Command(0, PartyCommand.Invite, w.Id(1), sequence: 5);

        Assert.Equal(new PartyCommandResultMessage(5, PartyCommand.Invite, PartyRefusal.Muted), Assert.Single(invite).Message);
        Assert.Equal("You are muted.", PartyText.Refusal(PartyRefusal.Muted));
        w.Say(1, "/invite Ana");
        Assert.Equal(PartyRefusal.None, Result(w.Command(0, PartyCommand.Accept, w.Id(1))));
        Assert.Equal(w.Registry.PartyIdOf(w.Id(1)), w.Registry.PartyIdOf(w.Id(0)));
    }

    [Fact]
    public void A_prompt_command_that_throws_is_answered_as_failed_and_logged_and_the_server_goes_on()
    {
        using var w = new World();
        // Ana's name is no longer kept, so the invite's notice logs it, and that log line throws.
        w.Parties.Departed(w.Id(0), w.Town.Tick);
        w.ThrowOnLog = "no name kept";

        var sends = w.Command(0, PartyCommand.Invite, w.Id(1), sequence: 9);

        Assert.Equal(new PartyCommandResultMessage(9, PartyCommand.Invite, PartyRefusal.Failed), To<PartyCommandResultMessage>(sends, 0).Single());
        Assert.Equal(PartyText.CommandFailed, PartyText.Refusal(PartyRefusal.Failed));
        Assert.Contains(w.Log, l => l.Contains("party command Invite", StringComparison.Ordinal) && l.Contains("broken", StringComparison.Ordinal));
        w.ThrowOnLog = null;
        Assert.Equal(PartyRefusal.None, Result(w.Command(2, PartyCommand.Invite, w.Id(3))));
    }
}
