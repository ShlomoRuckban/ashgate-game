using Ashgate.BackendClient;
using Ashgate.Combat.Commands;
using Ashgate.Combat.Progress;
using Ashgate.Combat.Skills;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Storage;
using Ashgate.Online.Tests.Storage;
using Ashgate.Online.Town;

namespace Ashgate.Online.Tests.Town;

/// <summary>The town's role-gated console: each line runs on the server for the role the join took, and is logged.</summary>
public class TownCommandsTests
{
    private const int Peer = 2;

    /// <summary>Every Dev command of the town: spawning items and the character edits (design.md, Roles).</summary>
    public static readonly string[] DevCommands = ["branch", "enhance", "exp", "forget", "give", "learn", "level"];

    private static readonly Dictionary<string, string> SampleLines = new()
    {
        ["give"] = "give material.test_ore",
        ["level"] = "level 9",
        ["exp"] = "exp 10",
        ["branch"] = "branch none",
        ["learn"] = "learn warrior.cut",
        ["forget"] = "forget warrior.rise",
        ["enhance"] = "enhance weapon",
        ["stop"] = "stop",
        ["help"] = "help",
    };

    private sealed class World : IDisposable
    {
        // The other tests send many lines on one tick, so they get the largest budget unless they name one.
        public World(AccountRole role, int level = 7, ConsoleLimits? limits = null)
        {
            Town = new TownWorld(new SaveTuning { ChangeSaveIntervalTicks = 30 });
            Hero = Town.Character("Hero", level);
            var (token, account) = Town.Account("ann", role, Hero);
            Account = account;
            Token = token;
            Town.Join(Peer, token, Hero);
            Town.Run();
            Assert.Single(Town.Events.OfType<PlayerJoined>());
            Requests = new TownRequests(Town.Joins);
            Commands = new TownCommands(Town.Joins, Requests, Log.Add, Stops.Add, limits ?? new ConsoleLimits { MaxPerSecond = ConsoleLimits.MaxMaxPerSecond });
            _writesAtJoin = Town.Writes(Hero);
        }

        private readonly int _writesAtJoin;
        private uint _sequence;

        public TownWorld Town { get; }

        public Guid Hero { get; }

        public JoinedAccount Account { get; }

        public string Token { get; }

        public TownRequests Requests { get; }

        public TownCommands Commands { get; }

        public List<string> Log { get; } = [];

        public List<string> Stops { get; } = [];

        public TownLease Lease => Town.Joins.Leases.Single(l => l.CharacterId == Hero);

        public ServerPlayer Player => Lease.Player;

        public TownCommandAnswer Run(string line, int peer = Peer) => Commands.Handle(peer, new ConsoleSendMessage(++_sequence, line), Town.Tick);

        /// <summary>Runs the town and the requests until the saves sent so far are stored.</summary>
        public void Settle()
        {
            Town.Run();
            Requests.Update(Town.Tick);
            Town.RunUntil(() => !Town.Joins.Saves.IsHeld(Hero) || Town.Joins.Saves.IsSettled(Hero));
        }

        public int WritesSinceJoin => Town.Writes(Hero) - _writesAtJoin;

        public void Dispose() => Town.Dispose();
    }

    [Theory]
    [InlineData(AccountRole.Player, new string[0])]
    [InlineData(AccountRole.Moderator, new[] { "help", "kick", "logs", "mute", "unmute" })]
    [InlineData(AccountRole.Dev, new[] { "branch", "enhance", "exp", "forget", "give", "help", "kick", "learn", "level", "logs", "mute", "unmute" })]
    [InlineData(AccountRole.Admin, new[] { "branch", "enhance", "exp", "forget", "give", "help", "kick", "learn", "level", "logs", "mute", "stop", "unmute" })]
    public void The_setup_lists_the_commands_the_role_may_run(AccountRole role, string[] expected)
    {
        using var w = new World(role);
        Assert.Equal(expected, w.Commands.SetupFor(w.Lease).Commands);
    }

    [Fact]
    public void Each_command_names_its_lowest_role()
    {
        using var w = new World(AccountRole.Dev);
        var roles = w.Commands.Registry.Commands.ToDictionary(c => c.Name, c => c.MinRole);
        foreach (var name in DevCommands) Assert.Equal(CommandRole.Dev, roles[name]);
        Assert.Equal(CommandRole.Admin, roles["stop"]);
        Assert.Equal(CommandRole.Moderator, roles["help"]);
        foreach (var name in TownModerationTests.ModeratorCommands) Assert.Equal(CommandRole.Moderator, roles[name]);
        Assert.Equal(DevCommands.Concat(TownModerationTests.ModeratorCommands).Append("help").Append("stop").Order(StringComparer.Ordinal),
            roles.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(roles.Keys.Order(StringComparer.Ordinal), TownCommands.CommandNames());
    }

    [Theory]
    [InlineData(AccountRole.Player)]
    [InlineData(AccountRole.Moderator)]
    public void A_Player_and_a_Moderator_are_refused_every_Dev_command_and_nothing_changes(AccountRole role)
    {
        using var w = new World(role);
        var before = PlayerStateMessages.Items(w.Player);
        var skills = PlayerStateMessages.Skills(w.Player);
        foreach (var name in DevCommands.Append("stop"))
        {
            var answer = w.Run(SampleLines[name]);
            Assert.False(answer.Result!.Ok, name);
            Assert.Contains($"'{name}' needs the", answer.Result!.Text);
            Assert.Null(answer.Items);
            Assert.Null(answer.Skills);
            Assert.Contains(w.Log, l => l.Contains(SampleLines[name], StringComparison.Ordinal) && l.Contains("-> refused", StringComparison.Ordinal)
                && l.Contains(w.Account.AccountId.ToString(), StringComparison.Ordinal) && l.Contains(role.ToString(), StringComparison.Ordinal));
            // A refused line is logged once per window (the throttled log).
            w.Town.Run(ConsoleLimits.WindowTicks);
        }
        Assert.Equal(before, PlayerStateMessages.Items(w.Player));
        Assert.Equal(skills, PlayerStateMessages.Skills(w.Player));
        Assert.Empty(w.Stops);
        w.Settle();
        Assert.Equal(0, w.WritesSinceJoin);
    }

    [Fact]
    public void A_role_this_build_does_not_know_is_refused_for_every_command()
    {
        using var w = new World((AccountRole)42);
        Assert.Empty(w.Commands.SetupFor(w.Lease).Commands);
        foreach (var line in SampleLines.Values)
        {
            var answer = w.Run(line);
            Assert.False(answer.Result!.Ok);
            Assert.Equal("Your account's role isn't one this server knows, so no command runs.", answer.Result!.Text);
            w.Town.Run(ConsoleLimits.WindowTicks);
        }
        Assert.Null(TownCommands.RoleOf((AccountRole)42));
        Assert.Equal(SampleLines.Count, w.Log.Count(l => l.Contains("-> refused", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_Dev_gives_an_item_into_its_bag_on_the_server_gets_the_new_state_and_the_character_is_saved()
    {
        using var w = new World(AccountRole.Dev);
        var answer = w.Run("give gear.test_sword epic");

        Assert.True(answer.Result!.Ok, answer.Result!.Text);
        Assert.Equal(1u, answer.Result!.Sequence);
        Assert.StartsWith("Gave gear.test_sword (epic", answer.Result!.Text);
        Assert.NotNull(answer.Items);
        Assert.NotNull(answer.Skills);
        Assert.Equal(w.Player.Revision, answer.Items.Revision);
        Assert.Equal(2, w.Player.Items.Inventory.Slots.Count(i => i?.DefinitionId == "gear.test_sword"));
        Assert.Contains(answer.Items.Bag, b => b.Item.DefinitionId == "gear.test_sword" && b.Item.Id >= TownWorld.NextItemId);
        Assert.Contains(w.Log, l => l.Contains("give gear.test_sword epic -> done: Gave", StringComparison.Ordinal) && l.Contains("Dev", StringComparison.Ordinal));
        w.Settle();
        Assert.True(w.WritesSinceJoin > 0);
        Assert.Equal(2, w.Town.Store.Stored(w.Hero)!.Value.Items.Inventory.Count(i => i.Item.DefinitionId == "gear.test_sword"));
    }

    [Fact]
    public void A_failed_or_read_only_command_answers_with_no_state_and_saves_nothing()
    {
        using var w = new World(AccountRole.Dev);
        var unknown = w.Run("give nothing.here");
        var shown = w.Run("level");
        var help = w.Run("help");
        var noSuch = w.Run("fly");

        Assert.False(unknown.Result!.Ok);
        Assert.StartsWith("Unknown item 'nothing.here'", unknown.Result!.Text);
        Assert.True(shown.Result!.Ok);
        Assert.StartsWith("Level 7,", shown.Result!.Text);
        Assert.True(help.Result!.Ok);
        Assert.Contains("give <item>", help.Result!.Text);
        Assert.DoesNotContain("stop", help.Result!.Text);
        Assert.False(noSuch.Result!.Ok);
        Assert.All(new[] { unknown, shown, help, noSuch }, a => Assert.Null(a.Items));
        Assert.Contains(w.Log, l => l.Contains("give nothing.here -> failed", StringComparison.Ordinal));
        w.Settle();
        Assert.Equal(0, w.WritesSinceJoin);
    }

    [Fact]
    public void Raising_the_level_keeps_the_tree_and_lowering_it_resets_the_tree_and_clears_the_branch_before_the_save()
    {
        using var w = new World(AccountRole.Dev);
        Assert.True(w.Run("learn warrior.cut").Result!.Ok);
        Assert.True(w.Run("level 12").Result!.Ok);
        Assert.True(w.Player.Tree.IsLearned("warrior.cut"), "a raise must not reset the tree");
        var branch = w.Run("branch a");
        Assert.True(branch.Result!.Ok, branch.Result!.Text);
        Assert.Equal(SkillSection.BranchA, w.Player.Tree.Branch);
        Assert.Equal(12, w.Player.Items.Equipment.Level);
        w.Settle();

        var lowered = w.Run("level 5");
        Assert.True(lowered.Result!.Ok, lowered.Result!.Text);
        Assert.Contains("Skills reset", lowered.Result!.Text);
        Assert.Contains("Advanced branch cleared", lowered.Result!.Text);
        Assert.Null(w.Player.Tree.Branch);
        Assert.False(w.Player.Tree.IsLearned("warrior.cut"));
        Assert.Equal(5, w.Player.Level.Level);
        Assert.Equal(5, w.Player.Items.Equipment.Level);
        Assert.NotNull(lowered.Skills);
        Assert.Equal(5, lowered.Skills.Level);

        // The change interval holds the save; once it passes, the lowered level is stored with no branch.
        for (var i = 0; i < 40; i++) w.Settle();
        var stored = w.Town.Store.Stored(w.Hero)!.Value;
        Assert.Equal(5, stored.Character.Level);
        Assert.Null(stored.Skills.AdvancedClass);
        Assert.False(w.Town.Joins.Saves.IsHeld(w.Hero) && !w.Town.Joins.Saves.IsSettled(w.Hero));
        Assert.Equal(LeaseState.Online, w.Lease.State);
    }

    [Fact]
    public void Learn_refuses_a_skill_above_the_level_and_changes_nothing()
    {
        using var w = new World(AccountRole.Dev, level: 1);
        var skills = PlayerStateMessages.Skills(w.Player);
        var answer = w.Run("learn warrior.cut");

        Assert.False(answer.Result!.Ok);
        Assert.Equal("warrior.cut needs level 3; use 'level 3' first.", answer.Result!.Text);
        Assert.Null(answer.Skills);
        Assert.False(w.Player.Tree.IsLearned("warrior.cut"));
        Assert.Equal(skills, PlayerStateMessages.Skills(w.Player));
        w.Settle();
        Assert.Equal(0, w.WritesSinceJoin);
        Assert.DoesNotContain(w.Town.Store.Stored(w.Hero)!.Value.Skills.Skills, s => s.SkillId == "warrior.cut");
    }

    [Fact]
    public void Learn_at_the_level_ignores_points_and_the_client_and_a_rejoin_keep_the_skill()
    {
        // Level 3 earns 2 points; rank 5 costs 5.
        using var w = new World(AccountRole.Dev, level: 3);
        var answer = w.Run("learn warrior.cut 5");

        Assert.True(answer.Result!.Ok, answer.Result!.Text);
        Assert.Equal(5, w.Player.Tree.Find("warrior.cut")!.Rank);
        Assert.True(w.Player.Tree.PointsSpent > w.Player.Level.SkillPointsEarned);
        Assert.NotNull(answer.Skills);
        var rules = SaveWorld.Rules.Classes[CharacterClass.Warrior];
        var tree = new SkillTree(rules.Tree, rules.Skills);
        var lines = OwnState.ApplySkills(answer.Skills, new LevelProgress(SaveWorld.Rules.Levels), tree, new Skillbar(tree));
        Assert.DoesNotContain(lines, l => l.Contains("not shown", StringComparison.Ordinal));
        Assert.Equal(5, tree.Find("warrior.cut")!.Rank);

        w.Town.Leave(Peer);
        w.Town.RunUntil(() => w.Town.Events.OfType<LeaseEnded>().Any());
        w.Town.Join(Peer, w.Token, w.Hero);
        w.Town.Run();
        Assert.Equal(2, w.Town.Events.OfType<PlayerJoined>().Count());
        Assert.Equal(5, w.Town.Joins.LeaseOf(Peer)!.Player.Tree.Find("warrior.cut")!.Rank);
    }

    [Fact]
    public void Exp_levels_up_and_reaches_the_gear()
    {
        using var w = new World(AccountRole.Dev, level: 1);
        var answer = w.Run($"exp {w.Player.Level.ExpToNext}");
        Assert.True(answer.Result!.Ok, answer.Result!.Text);
        Assert.Contains("1 level up", answer.Result!.Text);
        Assert.Equal(2, w.Player.Level.Level);
        Assert.Equal(2, w.Player.Items.Equipment.Level);
        Assert.NotNull(answer.Skills);
    }

    [Fact]
    public void Enhance_sets_a_worn_item_unless_a_trade_froze_it()
    {
        using var w = new World(AccountRole.Dev);
        Assert.Equal(Combat.Items.ItemRefusal.None, w.Player.Items.Equipment.TryEquip(0));
        var set = w.Run("enhance weapon 3");
        Assert.True(set.Result!.Ok, set.Result!.Text);
        Assert.Equal(3, w.Player.Items.Equipment.In("weapon")!.Level);

        w.Player.FreezeItem(w.Player.Items.Equipment.In("weapon")!.Id, FreezeReason.Trade);
        var frozen = w.Run("enhance weapon 5");
        Assert.False(frozen.Result!.Ok);
        Assert.Contains("frozen", frozen.Result!.Text);
        Assert.Equal(3, w.Player.Items.Equipment.In("weapon")!.Level);
    }

    [Fact]
    public void A_frozen_player_or_a_frozen_stack_refuses_the_edits()
    {
        using var w = new World(AccountRole.Dev);
        w.Player.FreezeItem(11, FreezeReason.Trade);
        var ore = w.Run("give material.test_ore common 3");
        Assert.False(ore.Result!.Ok);
        Assert.Contains("frozen", ore.Result!.Text);
        Assert.True(w.Run("give gear.test_sword").Result!.Ok);

        w.Player.Freeze(FreezeReason.DungeonStart);
        foreach (var line in new[] { "give gear.test_sword", "level 9", "exp 5", "learn warrior.cut", "forget warrior.rise" })
        {
            var answer = w.Run(line);
            Assert.False(answer.Result!.Ok, line);
            Assert.Contains("frozen", answer.Result!.Text);
        }
        Assert.True(w.Run("level").Result!.Ok);
    }

    [Fact]
    public void Only_an_Admin_stops_the_server()
    {
        using var dev = new World(AccountRole.Dev);
        Assert.False(dev.Run("stop").Result!.Ok);
        Assert.Empty(dev.Stops);

        using var admin = new World(AccountRole.Admin);
        var answer = admin.Run("stop");
        Assert.True(answer.Result!.Ok);
        Assert.Equal(["stop command from Hero"], admin.Stops);
        Assert.Contains(admin.Log, l => l.Contains("stop -> done", StringComparison.Ordinal));
    }

    [Fact]
    public void A_line_from_a_connection_with_no_character_in_town_is_refused_and_logged()
    {
        using var w = new World(AccountRole.Admin);
        var answer = w.Run("give gear.test_sword", peer: 9);
        Assert.False(answer.Result!.Ok);
        Assert.Equal(0, answer.PlayerId);
        Assert.Contains(w.Log, l => l.StartsWith("command from peer 9 (no character in town): give gear.test_sword -> refused", StringComparison.Ordinal));
        Assert.Single(w.Player.Items.Inventory.Slots, i => i?.DefinitionId == "gear.test_sword");
    }

    [Fact]
    public void A_flood_of_lines_runs_only_the_budget_and_logs_one_refusal_and_one_summary()
    {
        using var w = new World(AccountRole.Player, limits: new ConsoleLimits());
        var budget = ConsoleLimits.DefaultMaxPerSecond;
        var tick = w.Town.Tick;
        // An unknown command reaches no gate, so each line within the budget is logged in full.
        var answers = Enumerable.Range(0, 1000).Select(_ => w.Run("nothing here")).ToList();

        Assert.All(answers.Take(budget), a => Assert.Contains("Unknown command 'nothing'", a.Result!.Text));
        Assert.Contains("Too many lines", answers[budget].Result!.Text);
        Assert.All(answers.Skip(budget + 1), a => Assert.Null(a.Result));
        Assert.Equal(budget + 1, w.Log.Count);
        Assert.Equal(budget, w.Log.Count(l => l.Contains("-> failed: Unknown command 'nothing'", StringComparison.Ordinal)));
        Assert.Contains($"-> refused: over {budget} lines a second", w.Log[budget]);
        // No command ran, so none took the change check's snapshot.
        Assert.Equal(0, w.Commands.StampsTaken);
        Assert.Equal(1000 - budget, w.Commands.Throttled);

        w.Commands.Flush(tick + ConsoleLimits.WindowTicks - 1);
        Assert.Equal(budget + 1, w.Log.Count);
        w.Commands.Flush(tick + ConsoleLimits.WindowTicks);
        Assert.Equal(budget + 2, w.Log.Count);
        Assert.StartsWith($"{1000 - budget - 1} more console lines refused without running", w.Log[^1]);
        w.Commands.Flush(tick + 10 * ConsoleLimits.WindowTicks);
        Assert.Equal(budget + 2, w.Log.Count);
    }

    [Fact]
    public void Lines_the_role_gate_refuses_are_answered_but_logged_once_a_window_with_a_count()
    {
        using var w = new World(AccountRole.Player);
        var tick = w.Town.Tick;
        var answers = Enumerable.Range(0, 100).Select(_ => w.Run("give gear.test_sword")).ToList();

        Assert.All(answers, a => Assert.Contains("needs the Dev role", a.Result!.Text));
        var line = Assert.Single(w.Log);
        Assert.Contains("-> refused: 'give' needs the Dev role", line);
        Assert.EndsWith("(0 more refused without running and not logged since the last line, 1 in all)", line);
        Assert.Equal(0, w.Commands.StampsTaken);
        Assert.Equal(100, w.Commands.Throttled);
        w.Commands.Flush(tick + ConsoleLimits.WindowTicks);
        Assert.StartsWith("99 more console lines refused without running", w.Log[^1]);
    }

    [Fact]
    public void A_line_runs_again_once_the_window_has_passed_and_only_a_line_that_runs_is_snapshotted()
    {
        using var w = new World(AccountRole.Dev, limits: new ConsoleLimits { MaxPerSecond = 1 });
        var tick = w.Town.Tick;
        int Swords() => w.Player.Items.Inventory.Slots.Count(i => i?.DefinitionId == "gear.test_sword");
        var swords = Swords();
        Assert.True(w.Commands.Handle(Peer, new ConsoleSendMessage(1, "give gear.test_sword"), tick).Result!.Ok);
        Assert.Equal(2, w.Commands.StampsTaken);
        Assert.Contains("Too many lines", w.Commands.Handle(Peer, new ConsoleSendMessage(2, "give gear.test_sword"), tick + 1).Result!.Text);
        Assert.Equal(2, w.Commands.StampsTaken);
        Assert.True(w.Commands.Handle(Peer, new ConsoleSendMessage(3, "give gear.test_sword"), tick + ConsoleLimits.WindowTicks).Result!.Ok);
        Assert.Equal(swords + 2, Swords());
        // An unknown name runs no command, so it takes no snapshot either.
        w.Commands.Handle(Peer, new ConsoleSendMessage(4, "nosuch"), tick + 2 * ConsoleLimits.WindowTicks);
        Assert.Equal(4, w.Commands.StampsTaken);
    }

    [Fact]
    public void A_line_over_the_limit_is_refused_and_a_logged_line_cannot_forge_another()
    {
        using var w = new World(AccountRole.Dev);
        var tooLong = w.Run("give " + new string('x', ConsoleWire.MaxLineChars));
        Assert.False(tooLong.Result!.Ok);
        Assert.Contains(w.Log, l => l.Contains("-> refused: line too long", StringComparison.Ordinal));

        w.Run("give x\n[server] fake line");
        Assert.All(w.Log, l => Assert.DoesNotContain('\n', l));
    }

    [Fact]
    public void The_role_is_the_one_the_join_took()
    {
        using var w = new World(AccountRole.Dev);
        // The backend's role changing later reaches the town only at the next join (plan assumption 12).
        w.Town.Check.Add(w.Token, w.Account with { Role = AccountRole.Player }, []);
        Assert.Equal(CommandRole.Dev, TownCommands.CallerOf(w.Lease).Role);
        Assert.Equal("Hero", TownCommands.CallerOf(w.Lease).Name);
        Assert.True(w.Run("give gear.test_sword").Result!.Ok);
    }
}
