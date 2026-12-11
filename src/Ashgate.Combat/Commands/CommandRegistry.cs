using System.Text;
using System.Text.RegularExpressions;

namespace Ashgate.Combat.Commands;

/// <summary>Outcome of one command line: whether it worked, and the text to show.</summary>
public sealed record CommandResult(bool Ok, string Message)
{
    public static CommandResult Success(string message) => new(true, message);
    public static CommandResult Error(string message) => new(false, message);
}

/// <summary>A named command. <see cref="Usage"/> lists its arguments, e.g. <c>&lt;x&gt; &lt;y&gt; &lt;z&gt;</c>.</summary>
public sealed record ConsoleCommand(string Name, string Usage, string Description, Func<CommandArgs, CommandResult> Run)
{
    public string Syntax => Usage.Length == 0 ? Name : $"{Name} {Usage}";
}

/// <summary>
/// The one place commands are registered and run. Every line goes through
/// <see cref="Execute"/>, which asks <see cref="Gate"/> before running a
/// command, so permission checks (roles, in milestone 8) sit in one spot.
/// </summary>
public sealed class CommandRegistry
{
    public const string HelpCommand = "help";

    private static readonly Regex ValidName = new("^[a-z][a-z0-9_]*$");
    private readonly Dictionary<string, ConsoleCommand> _commands = new(StringComparer.Ordinal);

    public CommandRegistry()
    {
        Register(new ConsoleCommand(HelpCommand, "[command]", "Lists commands, or shows how to use one.", Help));
    }

    /// <summary>
    /// Asked before every command runs, <c>help</c> included. Returns null to
    /// allow it, or the reason it is refused. Allows everything by default.
    /// </summary>
    public Func<ConsoleCommand, string?> Gate { get; set; } = _ => null;

    /// <summary>Every registered command, sorted by name.</summary>
    public IEnumerable<ConsoleCommand> Commands => _commands.Values.OrderBy(c => c.Name, StringComparer.Ordinal);

    /// <summary>Adds a command. Names are lower_snake_case and unique.</summary>
    public void Register(ConsoleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!ValidName.IsMatch(command.Name))
            throw new ArgumentException($"command name '{command.Name}' must be lower_snake_case", nameof(command));
        if (!_commands.TryAdd(command.Name, command))
            throw new ArgumentException($"command '{command.Name}' is already registered", nameof(command));
    }

    public bool TryGet(string name, out ConsoleCommand command) =>
        _commands.TryGetValue(name.ToLowerInvariant(), out command!);

    /// <summary>
    /// Parses and runs one line. Never throws for bad input: unknown commands,
    /// bad arguments, refusals and exceptions inside a command all come back
    /// as an error result.
    /// </summary>
    public CommandResult Execute(string? line)
    {
        List<string> tokens;
        try
        {
            tokens = CommandLine.Split(line ?? "");
        }
        catch (FormatException e)
        {
            return CommandResult.Error(e.Message);
        }
        if (tokens.Count == 0) return CommandResult.Error("Type a command. 'help' lists them.");

        var name = tokens[0].ToLowerInvariant();
        if (!_commands.TryGetValue(name, out var command))
            return CommandResult.Error($"Unknown command '{tokens[0]}'. 'help' lists them.");

        if (Gate(command) is { } refusal) return CommandResult.Error(refusal);

        try
        {
            return command.Run(new CommandArgs(name, tokens.Skip(1).ToList()));
        }
        catch (CommandArgException e)
        {
            return CommandResult.Error($"{e.Message} Usage: {command.Syntax}");
        }
        catch (Exception e)
        {
            return CommandResult.Error($"'{name}' failed: {e.Message}");
        }
    }

    private CommandResult Help(CommandArgs args)
    {
        args.ExpectAtMost(1);
        if (args.Count == 1)
        {
            return TryGet(args[0], out var command)
                ? CommandResult.Success($"{command.Syntax}: {command.Description}")
                : CommandResult.Error($"Unknown command '{args[0]}'.");
        }
        var text = new StringBuilder("Commands:");
        foreach (var c in Commands) text.Append('\n').Append($"  {c.Syntax}: {c.Description}");
        return CommandResult.Success(text.ToString());
    }
}
