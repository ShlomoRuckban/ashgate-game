using Ashgate.BackendClient;
using Ashgate.Combat.Commands;
using Ashgate.Online.Chat;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Parties;
using Ashgate.Online.Presence;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The Moderator tools in town: kick, mute and unmute by name, the log, and the role each needs.</summary>
public class TownModerationTests
{
    /// <summary>The Moderator commands (design.md, Roles: kick, mute, logs).</summary>
    public static readonly string[] ModeratorCommands = ["kick", "logs", "mute", "unmute"];

    private static readonly Dictionary<string, string> SampleLines = new()
    {
        ["kick"] = "kick Pat",
        ["mute"] = "mute Pat",
        ["unmute"] = "unmute Pat",
        ["logs"] = "logs",
    };

    private sealed class World : IDisposable
    {
        private readonly Dictionary<int, uint> _sequences = [];

        /// <summary>Mo (peer 2, <paramref name="moderator"/>'s role), Pat (peer 3, <paramref name="target"/>'s role), Sam (peer 4, a Player).</summary>
        public World(AccountRole moderator = AccountRole.Moderator, AccountRole target = AccountRole.Player, ModerationLimits? limits = null)
        {
            foreach (var (name, role) in new[] { ("Mo", moderator), ("Pat", target), ("Sam", AccountRole.Player) })
            {
                var hero = Town.Character(name);
                var (token, account) = Town.Account(name.ToLowerInvariant(), role, hero);
                Heroes.Add(hero);
                Tokens.Add(token);
                Accounts.Add(account);
                Town.Join(Peer(Heroes.Count - 1), token, hero);
            }
            Town.Run();
            Presence = new TownPresence(new PresenceTuning(), new PresencePose(0, 0, 0, 0, PoseState.Idle, PoseFlags.None), _ => { });
            foreach (var joined in Town.Events.OfType<PlayerJoined>()) Presence.Join(joined.Lease.PlayerId, joined.PeerId, joined.Result.CharacterName, Town.Tick);
            Log = new ServerLogFile(null, clock: () => new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc));
            Moderation = new TownModeration(Town.Joins, limits, Log, Printed.Add);
            Commands = new TownCommands(Town.Joins, new TownRequests(Town.Joins), line => Moderation.Write(line, Town.Tick), null,
                new ConsoleLimits { MaxPerSecond = ConsoleLimits.MaxMaxPerSecond }, Moderation);
            Registry = new PartyRegistry();
            Parties = new TownParties(Town.Joins, Registry, mutes: Moderation);
            Chat = new TownChat(Town.Joins, Presence, Registry, mutes: Moderation);
            Chat.Heard = (lease, channel, text, refusal) => Heard.Add((lease.Record.Name, channel, text, refusal));
            foreach (var joined in Town.Events.OfType<PlayerJoined>()) Parties.Joined(joined.Lease, joined.Resumed, Town.Tick);
            Town.Events.Clear();
        }

        public TownWorld Town { get; } = new();

        public List<Guid> Heroes { get; } = [];

        public List<string> Tokens { get; } = [];

        public List<JoinedAccount> Accounts { get; } = [];

        public TownPresence Presence { get; }

        public ServerLogFile Log { get; }

        public List<string> Printed { get; } = [];

        public TownModeration Moderation { get; }

        public TownCommands Commands { get; }

        public PartyRegistry Registry { get; }

        public TownParties Parties { get; }

        public TownChat Chat { get; }

        public List<(string Name, ChatChannel Channel, string Text, ChatRefusal Refusal)> Heard { get; } = [];

        public static int Peer(int index) => 2 + index;

        public TownLease? Lease(int index) => Town.Joins.Leases.FirstOrDefault(l => l.CharacterId == Heroes[index]);

        public long PlayerOf(int index) => Lease(index)!.PlayerId;

        public ConsoleResultMessage Run(string line, int index = 0)
        {
            var peer = Peer(index);
            _sequences[peer] = _sequences.GetValueOrDefault(peer) + 1;
            var answer = Commands.Handle(peer, new ConsoleSendMessage(_sequences[peer], line), Town.Tick).Result;
            Assert.NotNull(answer);
            return answer;
        }

        public IReadOnlyList<TownChatSend> Say(int index, string text, int? peer = null) =>
            Chat.Handle(peer ?? Peer(index), new ChatSendMessage(ChatChannel.Nearby, text), Town.Tick);

        public static ChatRefusal? Refusal(IReadOnlyList<TownChatSend> sends) => sends is [{ Message: ChatRefusedMessage r }] ? r.Reason : null;

        public void Dispose()
        {
            Log.Dispose();
            Town.Dispose();
        }
    }

    [Fact]
    public void A_Player_is_refused_every_Moderator_command_logged_and_nothing_changes()
    {
        using var w = new World(moderator: AccountRole.Player);
        foreach (var name in ModeratorCommands)
        {
            var answer = w.Run(SampleLines[name]);
            Assert.False(answer.Ok, name);
            Assert.Contains($"'{name}' needs the Moderator role (yours is Player)", answer.Text);
            Assert.Contains(w.Log.Last(1), l => l.Contains($": {SampleLines[name]} -> refused", StringComparison.Ordinal));
            // A refused line is logged once per window (the throttled log).
            w.Town.Run(ConsoleLimits.WindowTicks);
        }
        Assert.Empty(w.Town.Events.OfType<PeerKicked>());
        Assert.Equal(LeaseState.Online, w.Lease(1)!.State);
        Assert.Equal(0, w.Moderation.Muted);
        Assert.Null(World.Refusal(w.Say(1, "still talking")));
    }

    [Theory]
    [InlineData(AccountRole.Moderator, new[] { "help", "kick", "logs", "mute", "unmute" })]
    [InlineData(AccountRole.Player, new string[0])]
    public void A_Moderators_setup_lists_its_tools_and_a_Players_lists_none(AccountRole role, string[] expected)
    {
        using var w = new World(moderator: role);
        Assert.Equal(expected, w.Commands.SetupFor(w.Lease(0)!).Commands);
    }

    [Fact]
    public void A_kick_ends_the_players_connection_as_kicked_saves_it_and_is_logged()
    {
        using var w = new World();
        var answer = w.Run("kick pat spamming the square");

        Assert.True(answer.Ok, answer.Text);
        Assert.Equal("Kicked Pat: disconnected from the town.", answer.Text);
        w.Town.Events.AddRange(w.Town.Joins.TakeEvents());
        Assert.Equal(new PeerKicked(World.Peer(1), DisconnectReason.Kicked), w.Town.Events.OfType<PeerKicked>().Single());
        Assert.Single(w.Town.Events.OfType<PlayerDeparted>(), d => d.Lease.CharacterId == w.Heroes[1]);
        Assert.Equal(LeaseState.Leaving, w.Lease(1)!.State);
        w.Town.RunUntil(() => w.Lease(1) is null);
        Assert.Single(w.Town.Events.OfType<LeaseEnded>(), e => e.Lease.CharacterId == w.Heroes[1] && e.Saved);
        var line = Assert.Single(w.Log.Last(10), l => l.Contains("kick by Mo:", StringComparison.Ordinal));
        Assert.Contains($"Pat (account {w.Accounts[1].AccountId}) in town is disconnected; note: spamming the square", line);
        Assert.Contains(w.Printed, p => p.Contains("kick by Mo:", StringComparison.Ordinal));
        // The kick bans nothing: Pat joins again.
        w.Town.Join(9, w.Tokens[1], w.Heroes[1]);
        w.Town.Run();
        Assert.Contains(w.Town.Events.OfType<PlayerJoined>(), j => j.PeerId == 9);
    }

    [Theory]
    [InlineData(AccountRole.Moderator, AccountRole.Moderator)]
    [InlineData(AccountRole.Moderator, AccountRole.Dev)]
    [InlineData(AccountRole.Dev, AccountRole.Admin)]
    public void Kick_and_mute_act_only_on_a_role_below_the_callers(AccountRole caller, AccountRole target)
    {
        using var w = new World(caller, target);
        foreach (var line in new[] { "kick Pat", "mute Pat" })
        {
            var answer = w.Run(line);
            Assert.False(answer.Ok, line);
            Assert.Contains("only a role below yours", answer.Text);
        }
        Assert.Empty(w.Town.Joins.TakeEvents().OfType<PeerKicked>());
        Assert.Equal(0, w.Moderation.Muted);
    }

    [Fact]
    public void An_Admin_may_kick_a_Moderator_and_nobody_may_kick_or_mute_themselves_or_a_name_not_online()
    {
        using var w = new World(AccountRole.Admin, AccountRole.Moderator);
        Assert.False(w.Run("kick Mo").Ok);
        Assert.Equal("You can't mute yourself.", w.Run("mute mo").Text);
        Assert.Equal("No player named Nobody is in town or in a dungeon.", w.Run("kick Nobody").Text);
        Assert.Empty(w.Town.Joins.TakeEvents());
        Assert.True(w.Run("kick Pat").Ok);
        Assert.Contains(w.Town.Joins.TakeEvents(), e => e is PeerKicked { PeerId: 3, Reason: DisconnectReason.Kicked });
    }

    [Fact]
    public void A_muted_players_chat_line_and_invite_are_refused_as_muted_others_still_talk_and_both_are_logged()
    {
        using var w = new World();
        Assert.Equal("Muted Pat until the server restarts.", w.Run("mute Pat").Text);

        Assert.Equal(ChatRefusal.Muted, World.Refusal(w.Say(1, "hello")));
        Assert.Contains(("Pat", ChatChannel.Nearby, "hello", ChatRefusal.Muted), w.Heard);
        Assert.Null(World.Refusal(w.Say(2, "hi there")));
        Assert.Contains(("Sam", ChatChannel.Nearby, "hi there", ChatRefusal.None), w.Heard);
        w.Parties.Handle(World.Peer(1), new PartyCommandMessage(1, PartyCommand.Invite, w.PlayerOf(2)), w.Town.Tick);
        Assert.Contains(w.Parties.TakeSends(), s => s.Message is PartyCommandResultMessage { Refusal: PartyRefusal.Muted });
        Assert.Contains(w.Log.Last(10), l => l.Contains($"mute by Mo: Pat (account {w.Accounts[1].AccountId}) until the server restarts", StringComparison.Ordinal));
    }

    [Fact]
    public void A_mute_is_held_by_account_so_a_rejoin_under_a_new_connection_stays_muted_until_unmuted()
    {
        using var w = new World();
        Assert.True(w.Run("mute Pat").Ok);
        w.Town.Leave(World.Peer(1));
        w.Town.RunUntil(() => w.Lease(1) is null);
        Assert.Equal("Unmuted Pat.", w.Run("unmute pat").Text);
        // Pat isn't online, so a new mute finds nobody.
        Assert.False(w.Run("mute Pat").Ok);
        Assert.True(w.Run("mute Sam").Ok);
        w.Town.Join(9, w.Tokens[1], w.Heroes[1]);
        w.Town.Run();
        w.Presence.Join(w.PlayerOf(1), 9, "Pat", w.Town.Tick);
        Assert.Null(World.Refusal(w.Say(1, "back", peer: 9)));

        // Sam leaves and joins again on a new connection: still muted.
        w.Town.Leave(World.Peer(2));
        w.Town.RunUntil(() => w.Lease(2) is null);
        w.Town.Join(10, w.Tokens[2], w.Heroes[2]);
        w.Town.Run();
        w.Presence.Join(w.PlayerOf(2), 10, "Sam", w.Town.Tick);
        Assert.Equal(ChatRefusal.Muted, World.Refusal(w.Say(2, "me again", peer: 10)));
    }

    [Fact]
    public void A_timed_mute_ends_at_its_tick_and_the_end_is_logged()
    {
        using var w = new World();
        Assert.Equal("Muted Pat for 2 minutes.", w.Run("mute Pat 2").Text);
        var end = w.Town.Tick + 2 * 60 * OnlineLimits.TicksPerSecond;

        Assert.True(w.Moderation.IsMuted(w.PlayerOf(1), end - 1));
        Assert.False(w.Moderation.IsMuted(w.PlayerOf(1), end));
        w.Moderation.Update(end - 1);
        Assert.Equal(1, w.Moderation.Muted);
        w.Moderation.Update(end);
        Assert.Equal(0, w.Moderation.Muted);
        Assert.Contains(w.Log.Last(5), l => l.Contains($"tick {end}: mute of Pat (account {w.Accounts[1].AccountId}) ran out", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("mute Pat 0")]
    [InlineData("mute Pat 11")]
    [InlineData("mute Pat 1.5")]
    public void A_mute_time_outside_one_to_the_data_maximum_is_refused(string line)
    {
        using var w = new World(limits: new ModerationLimits { MaxMuteMinutes = 10 });
        Assert.False(w.Run(line).Ok);
        Assert.Equal(0, w.Moderation.Muted);
    }

    [Fact]
    public void A_Moderator_muted_by_an_Admin_cant_unmute_themselves()
    {
        // Mo is a Moderator, Pat an Admin.
        using var w = new World(AccountRole.Moderator, AccountRole.Admin);
        Assert.True(w.Run("mute Mo", 1).Ok);

        var answer = w.Run("unmute Mo");
        Assert.False(answer.Ok);
        Assert.Equal("You can't unmute yourself.", answer.Text);
        Assert.True(w.Moderation.IsMuted(w.PlayerOf(0), w.Town.Tick));
        Assert.Equal(1, w.Moderation.Muted);
    }

    [Fact]
    public void A_mute_set_by_a_higher_role_cant_be_shortened_or_ended_by_a_lower_one_but_an_equal_one_may()
    {
        // Mo is an Admin, Pat a Moderator, Sam a Player.
        using var w = new World(AccountRole.Admin, AccountRole.Moderator);
        Assert.True(w.Run("mute Sam").Ok);

        var shorter = w.Run("mute Sam 1", 1);
        Assert.False(shorter.Ok);
        Assert.Equal("You can't change Sam's mute: an Admin set it.", shorter.Text);
        Assert.False(w.Run("unmute Sam", 1).Ok);
        Assert.True(w.Moderation.IsMuted(w.PlayerOf(2), w.Town.Tick + 2 * 60 * OnlineLimits.TicksPerSecond));
        w.Moderation.Update(w.Town.Tick + 2 * 60 * OnlineLimits.TicksPerSecond);
        Assert.Equal(1, w.Moderation.Muted);

        // The Admin's own mute may be changed by the Admin; then the Moderator's equal-role mute by the Moderator.
        Assert.True(w.Run("unmute Sam").Ok);
        Assert.True(w.Run("mute Sam", 1).Ok);
        Assert.True(w.Run("mute Sam 1", 1).Ok);
        Assert.True(w.Run("unmute Sam", 1).Ok);
        Assert.Equal(0, w.Moderation.Muted);
    }

    [Fact]
    public void A_Players_flood_of_forged_kicks_is_throttled_in_the_log_and_logs_still_lists_the_moderation_actions()
    {
        using var w = new World();
        Assert.True(w.Run("mute Pat").Ok);
        Assert.True(w.Run("kick Pat").Ok);
        // Sam (a Player) sends 300 forged kicks over 60 seconds, as the server's ticks run.
        var every = 60 * OnlineLimits.TicksPerSecond / 300;
        for (var i = 0; i < 300; i++)
        {
            Assert.False(w.Run("kick X", 2).Ok);
            for (var t = 0; t < every; t++)
            {
                w.Town.Run();
                w.Moderation.Update(w.Town.Tick);
                w.Commands.Flush(w.Town.Tick);
            }
        }

        var flood = w.Log.Last(ServerLogFile.KeptLines).Count(l => l.Contains(": kick X -> refused", StringComparison.Ordinal));
        Assert.InRange(flood, 1, 60 + 1);
        Assert.Contains(w.Log.Last(ServerLogFile.KeptLines), l => l.Contains("more refused without running and not logged", StringComparison.Ordinal));
        var text = w.Run($"logs {ServerLogFile.KeptLines}").Text;
        Assert.Contains("mute by Mo: Pat", text);
        Assert.Contains("kick by Mo: Pat", text);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= ConsoleWire.MaxTextBytes);
    }

    [Fact]
    public void Logs_lists_the_moderation_actions_even_when_newer_lines_fill_the_answer()
    {
        using var w = new World();
        Assert.True(w.Run("mute Pat 5").Ok);
        for (var i = 0; i < ServerLogFile.KeptLines * 2; i++) w.Moderation.Write($"line {i:D3} {new string('x', 300)}", w.Town.Tick);
        w.Moderation.Update(w.Town.Tick + 5 * 60 * OnlineLimits.TicksPerSecond);

        var lines = w.Run("logs 1").Text.Split('\n');
        Assert.Equal("Earlier moderation actions:", lines[0]);
        Assert.Contains("mute by Mo: Pat", lines[1]);
        Assert.StartsWith("The log's last 1 lines:", lines[2]);
        Assert.Contains("ran out", lines[3]);
        Assert.Equal(4, lines.Length);
    }

    [Fact]
    public void Unmuting_a_player_who_isnt_muted_says_so()
    {
        using var w = new World();
        Assert.Equal("Pat isn't muted.", w.Run("unmute Pat").Text);
    }

    [Fact]
    public void Logs_shows_the_last_lines_of_chat_and_commands_oldest_first_with_the_count_asked()
    {
        using var w = new World();
        w.Run("mute Pat");
        w.Run("kick Sam");
        var all = w.Run("logs");
        Assert.True(all.Ok, all.Text);
        var lines = all.Text.Split('\n');
        Assert.StartsWith("The log's last ", lines[0]);
        Assert.Contains("mute by Mo: Pat", lines[1]);
        Assert.Contains("command from player", lines[2]);
        Assert.Contains(": mute Pat -> done", lines[2]);
        Assert.Contains("kick by Mo: Sam", lines[3]);
        Assert.StartsWith("2026-12-30T12:00:00Z tick ", lines[1]);

        // The moderation actions before the lines asked for are listed first.
        var one = w.Run("logs 1").Text.Split('\n');
        Assert.Equal(5, one.Length);
        Assert.Equal("Earlier moderation actions:", one[0]);
        Assert.Contains("mute by Mo: Pat", one[1]);
        Assert.Contains("kick by Mo: Sam", one[2]);
        Assert.Equal("The log's last 1 lines:", one[3]);
        Assert.Contains(": logs -> done", one[4]);
        Assert.False(w.Run("logs 0").Ok);
        Assert.False(w.Run($"logs {ServerLogFile.KeptLines + 1}").Ok);
    }

    [Fact]
    public void Logs_of_long_lines_keeps_the_newest_that_fit_one_answer()
    {
        using var w = new World();
        for (var i = 0; i < ServerLogFile.KeptLines; i++) w.Moderation.Write($"line {i:D3} {new string('x', 300)}", w.Town.Tick);
        var text = w.Run($"logs {ServerLogFile.KeptLines}").Text;
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= ConsoleWire.MaxTextBytes);
        Assert.EndsWith($"line {ServerLogFile.KeptLines - 1:D3} {new string('x', 300)}", text);
        Assert.Contains("don't fit", text.Split('\n')[0]);
    }

    [Fact]
    public void Without_Moderator_tools_the_commands_answer_that_there_are_none()
    {
        using var w = new World();
        var commands = new TownCommands(w.Town.Joins, new TownRequests(w.Town.Joins));
        var answer = commands.Handle(World.Peer(0), new ConsoleSendMessage(1, "kick Pat"), w.Town.Tick).Result!;
        Assert.Equal("This server has no Moderator tools.", answer.Text);
        Assert.Empty(w.Town.Joins.TakeEvents());
    }

    [Fact]
    public void The_moderation_limits_fall_back_and_clamp()
    {
        Assert.Equal(ModerationLimits.DefaultMaxMuteMinutes, new ModerationLimits { MaxMuteMinutes = 0 }.Sanitized().MaxMuteMinutes);
        Assert.Equal(ModerationLimits.MaxMaxMuteMinutes, new ModerationLimits { MaxMuteMinutes = int.MaxValue }.Sanitized().MaxMuteMinutes);
    }
}
