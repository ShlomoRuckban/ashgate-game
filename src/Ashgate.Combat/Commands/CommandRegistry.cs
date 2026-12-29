using System.Text;
using System.Text.RegularExpressions;

namespace Ashgate.Combat.Commands;

/// <summary>Outcome of one command line: whether it worked, and the text to show.</summary>
public sealed record CommandResult(bool Ok, string Message)
{
    public static CommandResult Success(string message) => new(true, message);
    public static CommandResult Error(string message) => new(false, message);
}

/// <summary>The roles a command can ask for, lowest first: each role may run every command of the roles below it (design.md, Roles).</summary>
public enum CommandRole
{
    Player = 0,
    Moderator = 1,
    Dev = 2,
    Admin = 3,
}

/// <summary>
/// Who runs a line: a name for logs, and the role the gate checks. A null <see cref="Role"/> is a role the caller's side
/// doesn't know (one a newer backend added), refused for every command.
/// </summary>
public sealed record CommandCaller(string Name, CommandRole? Role)
{
    /// <summary>The offline console's own player, who may run everything.</summary>
    public static CommandCaller Local { get; } = new("local", CommandRole.Admin);
}

/// <summary>
/// A named command. <see cref="Usage"/> lists its arguments, e.g. <c>&lt;x&gt; &lt;y&gt; &lt;z&gt;</c>. <see cref="MinRole"/>
/// is the lowest role allowed to run it.
/// </summary>
public sealed record ConsoleCommand(string Name, string Usage, string Description, Func<CommandArgs, CommandResult> Run,
    CommandRole MinRole = CommandRole.Dev)
{
    public string Syntax => Usage.Length == 0 ? Name : $"{Name} {Usage}";
}

/// <summary>
/// The one place commands are registered and run. Every line goes through
/// <see cref="Execute(string?, CommandCaller)"/>, which asks <see cref="Gate"/> with the caller, the command and its
/// arguments before running it, so permission checks sit in one spot.
/// </summary>
public sealed class CommandRegistry
{
    public const string HelpCommand = "help";

    private static readonly Regex ValidName = new("^[a-z][a-z0-9_]*$");
    private readonly Dictionary<string, ConsoleCommand> _commands = new(StringComparer.Ordinal);

    public CommandRegistry()
    {
        // The lowest role with any command: a Player has none, so its console doesn't open.
        Register(new ConsoleCommand(HelpCommand, "[command]", "Lists the commands you may use, or shows how to use one.", Help, CommandRole.Moderator));
    }

    /// <summary>
    /// Asked before every known command runs, <c>help</c> included, with the caller, the command and its arguments. Returns
    /// null to allow it, or the reason it is refused. <see cref="RoleGate"/> by default.
    /// </summary>
    public Func<CommandCaller, ConsoleCommand, CommandArgs, string?> Gate { get; set; } = RoleGate;

    /// <summary>Allows a caller whose role is at least the command's <see cref="ConsoleCommand.MinRole"/>; an unknown role is refused.</summary>
    public static string? RoleGate(CommandCaller caller, ConsoleCommand command, CommandArgs args)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(command);
        if (caller.Role is not { } role || !Enum.IsDefined(role)) return "Your account's role isn't one this server knows, so no command runs.";
        return role >= command.MinRole ? null : $"'{command.Name}' needs the {command.MinRole} role (yours is {role}).";
    }

    /// <summary>Whether <paramref name="caller"/>'s role reaches <paramref name="command"/>'s lowest role (no other check).</summary>
    public static bool RoleAllows(CommandCaller caller, ConsoleCommand command) =>
        caller.Role is { } role && Enum.IsDefined(role) && role >= command.MinRole;

    /// <summary>Every registered command, sorted by name.</summary>
    public IEnumerable<ConsoleCommand> Commands => _commands.Values.OrderBy(c => c.Name, StringComparer.Ordinal);

    /// <summary>The commands <paramref name="caller"/>'s role reaches, sorted by name; empty for a Player or an unknown role.</summary>
    public IReadOnlyList<ConsoleCommand> AllowedFor(CommandCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return Commands.Where(c => RoleAllows(caller, c)).ToList();
    }

    /// <summary>Adds a command. Names are lower_snake_case and unique.</summary>
    public void Register(ConsoleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!ValidName.IsMatch(command.Name))
            throw new ArgumentException($"command name '{command.Name}' must be lower_snake_case", nameof(command));
        if (!Enum.IsDefined(command.MinRole))
            throw new ArgumentException($"command '{command.Name}' has an undefined role {command.MinRole}", nameof(command));
        if (!_commands.TryAdd(command.Name, command))
            throw new ArgumentException($"command '{command.Name}' is already registered", nameof(command));
    }

    public bool TryGet(string name, out ConsoleCommand command) =>
        _commands.TryGetValue(name.ToLowerInvariant(), out command!);

    /// <summary>Runs one line as the offline console's own player (<see cref="CommandCaller.Local"/>).</summary>
    public CommandResult Execute(string? line) => Execute(line, CommandCaller.Local);

    /// <summary>
    /// Parses and runs one line for <paramref name="caller"/>. Never throws for bad input: unknown commands,
    /// bad arguments, refusals and exceptions inside a command all come back
    /// as an error result.
    /// </summary>
    public CommandResult Execute(string? line, CommandCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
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

        var args = new CommandArgs(name, tokens.Skip(1).ToList(), caller);
        if (Gate(caller, command, args) is { } refusal) return CommandResult.Error(refusal);

        try
        {
            return command.Run(args);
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
            if (!TryGet(args[0], out var command)) return CommandResult.Error($"Unknown command '{args[0]}'.");
            return RoleAllows(args.Caller, command)
                ? CommandResult.Success($"{command.Syntax}: {command.Description}")
                : CommandResult.Error($"'{command.Name}' needs the {command.MinRole} role.");
        }
        var text = new StringBuilder("Commands:");
        foreach (var c in AllowedFor(args.Caller)) text.Append('\n').Append($"  {c.Syntax}: {c.Description}");
        return CommandResult.Success(text.ToString());
    }
}
