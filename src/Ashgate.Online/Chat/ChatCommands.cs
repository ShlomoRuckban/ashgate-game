using System.Diagnostics.CodeAnalysis;

namespace Ashgate.Online.Chat;

/// <summary>
/// The <c>/</c> commands a server knows, by lower-case name. Each handler returns the lines its command sends (an empty
/// list for none); party, trade and the GM tools register theirs.
/// </summary>
public sealed class ChatCommands
{
    public const int MaxNameLength = 32;

    private readonly Dictionary<string, Func<ChatCommand, IReadOnlyList<ChatDelivery>>> _handlers = new(StringComparer.Ordinal);

    public IEnumerable<string> Names => _handlers.Keys;

    /// <exception cref="ArgumentException">The name isn't 1 to 32 of a-z, 0-9 and _, or is registered already.</exception>
    public void Register(string name, Func<ChatCommand, IReadOnlyList<ChatDelivery>> handler)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(handler);
        if (name.Length is < 1 or > MaxNameLength || !name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            throw new ArgumentException($"A command name is 1 to {MaxNameLength} of a-z, 0-9 and _; got '{name}'.", nameof(name));
        if (!_handlers.TryAdd(name, handler)) throw new ArgumentException($"The command '{name}' is registered already.", nameof(name));
    }

    public bool TryGet(string name, [MaybeNullWhen(false)] out Func<ChatCommand, IReadOnlyList<ChatDelivery>> handler) =>
        _handlers.TryGetValue(name, out handler);
}
