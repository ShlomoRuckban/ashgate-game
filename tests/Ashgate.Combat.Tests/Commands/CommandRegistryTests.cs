using System.Numerics;
using Ashgate.Combat.Commands;

namespace Ashgate.Combat.Tests.Commands;

public class CommandRegistryTests
{
    private static CommandRegistry WithEcho(List<IReadOnlyList<string>>? calls = null)
    {
        var registry = new CommandRegistry();
        registry.Register(new ConsoleCommand("echo", "<words...>", "Repeats the words.", args =>
        {
            calls?.Add(args.Values);
            return CommandResult.Success(string.Join(' ', args.Values));
        }));
        return registry;
    }

    [Fact]
    public void Runs_the_named_command_with_its_arguments()
    {
        var calls = new List<IReadOnlyList<string>>();
        var result = WithEcho(calls).Execute("  echo  a   b ");

        Assert.Equal(CommandResult.Success("a b"), result);
        Assert.Equal(["a", "b"], Assert.Single(calls));
    }

    [Fact]
    public void Command_names_are_case_insensitive()
    {
        Assert.True(WithEcho().Execute("ECHO hi").Ok);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_line_is_an_error(string? line)
    {
        Assert.False(new CommandRegistry().Execute(line).Ok);
    }

    [Fact]
    public void Unknown_command_is_an_error_that_names_it()
    {
        var result = new CommandRegistry().Execute("fly 3");

        Assert.False(result.Ok);
        Assert.Contains("'fly'", result.Message);
    }

    [Fact]
    public void Gate_runs_before_every_command_and_can_refuse()
    {
        var calls = new List<IReadOnlyList<string>>();
        var registry = WithEcho(calls);
        var asked = new List<string>();
        registry.Gate = (_, c, _) =>
        {
            asked.Add(c.Name);
            return c.Name == "echo" ? "Not allowed." : null;
        };

        var refused = registry.Execute("echo hi");
        var help = registry.Execute("help");

        Assert.Equal(CommandResult.Error("Not allowed."), refused);
        Assert.Empty(calls);
        Assert.True(help.Ok);
        Assert.Equal(["echo", "help"], asked);
    }

    [Fact]
    public void Gate_is_not_asked_for_unknown_commands()
    {
        var registry = new CommandRegistry();
        var asked = 0;
        registry.Gate = (_, _, _) => { asked++; return null; };

        registry.Execute("nope");

        Assert.Equal(0, asked);
    }

    private static readonly CommandCaller Player = new("pat", CommandRole.Player);
    private static readonly CommandCaller Moderator = new("mo", CommandRole.Moderator);
    private static readonly CommandCaller Dev = new("dee", CommandRole.Dev);
    private static readonly CommandCaller Admin = new("ada", CommandRole.Admin);

    /// <summary>A registry with one command per lowest role, each counting its runs.</summary>
    private static (CommandRegistry Registry, Dictionary<string, int> Runs) ByRole()
    {
        var registry = new CommandRegistry();
        var runs = new Dictionary<string, int>();
        foreach (var (name, role) in new[] { ("mute_test", CommandRole.Moderator), ("give_test", CommandRole.Dev), ("stop_test", CommandRole.Admin) })
        {
            runs[name] = 0;
            registry.Register(new ConsoleCommand(name, "", "", _ => { runs[name]++; return CommandResult.Success(name); }, role));
        }
        return (registry, runs);
    }

    [Fact]
    public void A_command_needs_the_Dev_role_unless_it_names_another()
    {
        Assert.Equal(CommandRole.Dev, new ConsoleCommand("x", "", "", _ => CommandResult.Success("")).MinRole);
        Assert.True(new CommandRegistry().TryGet(CommandRegistry.HelpCommand, out var help));
        Assert.Equal(CommandRole.Moderator, help.MinRole);
    }

    [Fact]
    public void The_role_gate_runs_a_command_only_for_its_role_and_the_roles_above()
    {
        var (registry, runs) = ByRole();
        var expected = new Dictionary<CommandCaller, string[]>
        {
            [Player] = [],
            [Moderator] = ["mute_test"],
            [Dev] = ["mute_test", "give_test"],
            [Admin] = ["mute_test", "give_test", "stop_test"],
        };
        foreach (var (caller, allowed) in expected)
            foreach (var name in runs.Keys.ToList())
            {
                var result = registry.Execute(name, caller);
                Assert.Equal(allowed.Contains(name), result.Ok);
                if (!result.Ok) Assert.Contains($"needs the", result.Message);
            }
        Assert.Equal(3, runs["mute_test"]);
        Assert.Equal(2, runs["give_test"]);
        Assert.Equal(1, runs["stop_test"]);
    }

    [Fact]
    public void An_unknown_role_is_refused_for_every_command_help_included()
    {
        var (registry, runs) = ByRole();
        foreach (var role in new CommandRole?[] { null, (CommandRole)7 })
        {
            var caller = new CommandCaller("who", role);
            foreach (var name in runs.Keys.Append(CommandRegistry.HelpCommand))
                Assert.Equal(CommandResult.Error("Your account's role isn't one this server knows, so no command runs."), registry.Execute(name, caller));
            Assert.Empty(registry.AllowedFor(caller));
        }
        Assert.All(runs.Values, n => Assert.Equal(0, n));
    }

    [Fact]
    public void A_Player_may_run_nothing_so_its_console_has_no_command()
    {
        var (registry, _) = ByRole();
        Assert.Empty(registry.AllowedFor(Player));
        Assert.False(registry.Execute("help", Player).Ok);
        Assert.Equal(["help", "mute_test"], registry.AllowedFor(Moderator).Select(c => c.Name));
    }

    [Fact]
    public void The_gate_gets_the_caller_the_command_and_its_arguments()
    {
        var (registry, runs) = ByRole();
        (CommandCaller Caller, string Name, IReadOnlyList<string> Values)? seen = null;
        registry.Gate = (caller, command, args) =>
        {
            seen = (caller, command.Name, args.Values);
            return args.Count > 0 && args[0] == "forbidden" ? "No." : null;
        };

        Assert.Equal(CommandResult.Error("No."), registry.Execute("give_test forbidden \"two words\"", Dev));
        Assert.Equal(Dev, seen!.Value.Caller);
        Assert.Equal("give_test", seen.Value.Name);
        Assert.Equal(["forbidden", "two words"], seen.Value.Values);
        Assert.Equal(0, runs["give_test"]);
    }

    [Fact]
    public void The_command_sees_who_runs_it()
    {
        var registry = new CommandRegistry();
        CommandCaller? seen = null;
        registry.Register(new ConsoleCommand("whoami", "", "", args => { seen = args.Caller; return CommandResult.Success(""); }));

        registry.Execute("whoami", Admin);
        Assert.Equal(Admin, seen);
        registry.Execute("whoami");
        Assert.Equal(CommandCaller.Local, seen);
    }

    [Fact]
    public void Help_lists_and_explains_only_the_commands_the_caller_may_use()
    {
        var (registry, _) = ByRole();
        var listed = registry.Execute("help", Moderator).Message;
        Assert.Contains("mute_test", listed);
        Assert.DoesNotContain("give_test", listed);
        Assert.DoesNotContain("stop_test", listed);
        Assert.Equal(CommandResult.Error("'give_test' needs the Dev role."), registry.Execute("help give_test", Moderator));
        Assert.True(registry.Execute("help stop_test", Admin).Ok);
    }

    [Fact]
    public void Rejects_a_command_with_an_undefined_role()
    {
        Assert.Throws<ArgumentException>(() =>
            new CommandRegistry().Register(new ConsoleCommand("odd", "", "", _ => CommandResult.Success(""), (CommandRole)9)));
    }

    [Fact]
    public void Bad_argument_comes_back_as_error_with_usage()
    {
        var registry = new CommandRegistry();
        registry.Register(new ConsoleCommand("speed", "<scale>", "Sets speed.", args =>
            CommandResult.Success(args.Float(0).ToString())));

        var result = registry.Execute("speed fast");

        Assert.False(result.Ok);
        Assert.Contains("'fast' is not a number.", result.Message);
        Assert.Contains("Usage: speed <scale>", result.Message);
    }

    [Fact]
    public void Exception_inside_a_command_is_an_error_not_a_crash()
    {
        var registry = new CommandRegistry();
        registry.Register(new ConsoleCommand("boom", "", "Throws.", _ => throw new InvalidOperationException("kaput")));

        var result = registry.Execute("boom");

        Assert.False(result.Ok);
        Assert.Contains("kaput", result.Message);
    }

    [Fact]
    public void Unclosed_quote_is_an_error()
    {
        Assert.False(WithEcho().Execute("echo \"open").Ok);
    }

    [Fact]
    public void Help_lists_every_command_sorted()
    {
        var registry = WithEcho();
        registry.Register(new ConsoleCommand("alpha", "", "First.", _ => CommandResult.Success("")));

        var result = registry.Execute("help");

        Assert.True(result.Ok);
        var alpha = result.Message.IndexOf("alpha: First.", StringComparison.Ordinal);
        var echo = result.Message.IndexOf("echo <words...>: Repeats the words.", StringComparison.Ordinal);
        var help = result.Message.IndexOf("help [command]", StringComparison.Ordinal);
        Assert.True(alpha >= 0 && echo > alpha && help > echo, result.Message);
    }

    [Fact]
    public void Help_for_one_command_shows_its_syntax()
    {
        Assert.Equal(CommandResult.Success("echo <words...>: Repeats the words."), WithEcho().Execute("help ECHO"));
        Assert.False(WithEcho().Execute("help nope").Ok);
        Assert.False(WithEcho().Execute("help a b").Ok);
    }

    [Theory]
    [InlineData("Teleport")]
    [InlineData("tele port")]
    [InlineData("1st")]
    [InlineData("")]
    public void Rejects_names_that_are_not_lower_snake_case(string name)
    {
        var registry = new CommandRegistry();
        Assert.Throws<ArgumentException>(() =>
            registry.Register(new ConsoleCommand(name, "", "", _ => CommandResult.Success(""))));
    }

    [Fact]
    public void Rejects_a_second_command_with_the_same_name()
    {
        var registry = WithEcho();
        Assert.Throws<ArgumentException>(() =>
            registry.Register(new ConsoleCommand("echo", "", "", _ => CommandResult.Success(""))));
        Assert.Throws<ArgumentException>(() =>
            registry.Register(new ConsoleCommand("help", "", "", _ => CommandResult.Success(""))));
    }
}

public class CommandArgsTests
{
    private static CommandArgs Args(params string[] values) => new("test", values);

    [Theory]
    [InlineData("1.5", 1.5f)]
    [InlineData("-3", -3f)]
    [InlineData("2e1", 20f)]
    public void Float_reads_invariant_numbers(string text, float expected)
    {
        Assert.Equal(expected, Args(text).Float(0));
    }

    [Theory]
    [InlineData("1,5")]
    [InlineData("abc")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e40")]
    public void Float_rejects_non_numbers_and_non_finite(string text)
    {
        Assert.Throws<CommandArgException>(() => Args(text).Float(0));
    }

    [Fact]
    public void Float_reports_a_missing_argument()
    {
        Assert.Throws<CommandArgException>(() => Args().Float(0));
    }

    [Fact]
    public void Vector3_reads_three_numbers()
    {
        Assert.Equal(new Vector3(1, 2.5f, -3), Args("x", "1", "2.5", "-3").Vector3(1));
    }

    [Theory]
    [InlineData("on", false, true)]
    [InlineData("ON", false, true)]
    [InlineData("true", false, true)]
    [InlineData("1", false, true)]
    [InlineData("off", true, false)]
    [InlineData("false", true, false)]
    [InlineData("0", true, false)]
    public void Toggle_reads_on_and_off(string text, bool current, bool expected)
    {
        Assert.Equal(expected, Args(text).Toggle(0, current));
    }

    [Fact]
    public void Toggle_without_argument_flips()
    {
        Assert.True(Args().Toggle(0, false));
        Assert.False(Args().Toggle(0, true));
    }

    [Fact]
    public void Toggle_rejects_other_words()
    {
        Assert.Throws<CommandArgException>(() => Args("maybe").Toggle(0, false));
    }

    [Fact]
    public void Count_checks()
    {
        Assert.Throws<CommandArgException>(() => Args("a", "b").ExpectAtMost(1));
        Args("a").ExpectAtMost(1);
        Assert.Throws<CommandArgException>(() => Args("a", "b").ExpectCount(0, 3));
        Args("a", "b", "c").ExpectCount(0, 3);
    }
}

public class CommandLineTests
{
    [Theory]
    [InlineData("a b  c", new[] { "a", "b", "c" })]
    [InlineData("\tteleport 1\t2 3 ", new[] { "teleport", "1", "2", "3" })]
    [InlineData("say \"two words\" x", new[] { "say", "two words", "x" })]
    [InlineData("say \"\"", new[] { "say", "" })]
    [InlineData("", new string[0])]
    public void Splits_on_whitespace_and_keeps_quoted_words(string line, string[] expected)
    {
        Assert.Equal(expected, CommandLine.Split(line));
    }

    [Fact]
    public void Unclosed_quote_throws()
    {
        Assert.Throws<FormatException>(() => CommandLine.Split("say \"oops"));
    }
}
