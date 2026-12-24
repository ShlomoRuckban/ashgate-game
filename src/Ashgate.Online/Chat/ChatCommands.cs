using System.Diagnostics.CodeAnalysis;

namespace Ashgate.Online.Chat;

/// <summary>A registered command: its handler, and whether a muted sender may run it.</summary>
public sealed record RegisteredCommand(Func<ChatCommand, IReadOnlyList<ChatDelivery>> Handler, bool AllowWhenMuted);

/// <summary>
/// The <c>/</c> commands a server knows, by lower-case name. Each handler returns the lines its command sends (an empty
/// list for none); party, trade and the GM tools register theirs.
/// </summary>
public sealed class ChatCommands
{
    public const int MaxNameLength = 32;

    private readonly Dictionary<string, RegisteredCommand> _commands = new(StringComparer.Ordinal);

    public IEnumerable<string> Names => _commands.Keys;

    /// <param name="allowWhenMuted">Whether a muted sender may run it; otherwise a muted sender's command is refused as muted.</param>
    /// <exception cref="ArgumentException">The name isn't 1 to 32 of a-z, 0-9 and _, or is registered already.</exception>
    public void Register(string name, Func<ChatCommand, IReadOnlyList<ChatDelivery>> handler, bool allowWhenMuted = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(handler);
        if (name.Length is < 1 or > MaxNameLength || !name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            throw new ArgumentException($"A command name is 1 to {MaxNameLength} of a-z, 0-9 and _; got '{name}'.", nameof(name));
        if (!_commands.TryAdd(name, new RegisteredCommand(handler, allowWhenMuted)))
            throw new ArgumentException($"The command '{name}' is registered already.", nameof(name));
    }

    public bool TryGet(string name, [MaybeNullWhen(false)] out RegisteredCommand command) => _commands.TryGetValue(name, out command);
}
