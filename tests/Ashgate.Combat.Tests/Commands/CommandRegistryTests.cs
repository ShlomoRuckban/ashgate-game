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
        registry.Gate = c =>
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
        registry.Gate = _ => { asked++; return null; };

        registry.Execute("nope");

        Assert.Equal(0, asked);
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
