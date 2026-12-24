using System.Numerics;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Chat;

/// <summary>Where a chat line goes. Its values are on the wire.</summary>
public enum ChatChannel : byte
{
    /// <summary>In town, the players within range of the sender.</summary>
    Nearby = 1,
    /// <summary>The sender's party; in a dungeon every line goes here.</summary>
    Party = 2,
    /// <summary>A server line to one player (refusals of other actions, notices, command answers). Never sent by a client.</summary>
    System = 3,
}

/// <summary>Why the server refused a chat line. Its values are on the wire.</summary>
public enum ChatRefusal : byte
{
    None = 0,
    /// <summary>More lines than the limit within the rate window.</summary>
    RateLimited = 1,
    /// <summary>No visible character (only whitespace, joiners, marks, format or filler characters).</summary>
    Empty = 2,
    /// <summary>More characters than the limit.</summary>
    TooLong = 3,
    /// <summary>A control, format or line-break character (zero-width joiners excepted).</summary>
    ControlCharacters = 4,
    /// <summary>The sender is muted (a chat line, or a command not registered to allow it).</summary>
    Muted = 5,
    /// <summary>A party line from a player in town who is in no party.</summary>
    NotInParty = 6,
    /// <summary>A nearby line from a player the town has no position for.</summary>
    NotInWorld = 7,
    /// <summary>A channel a client can't send on.</summary>
    WrongChannel = 8,
    /// <summary>More combining marks in a row than the limit.</summary>
    TooManyMarks = 9,
}

/// <summary>Which kind of server routes the lines: the town (nearby and party) or a dungeon (party only).</summary>
public enum ChatPlace
{
    Town,
    Dungeon,
}

/// <summary>The party lookup chat routes with; the party rules provide it.</summary>
public interface IPartyLookup
{
    /// <summary>The members of <paramref name="playerId"/>'s party, the player included, wherever they are; empty when in no party.</summary>
    IReadOnlyCollection<long> MembersOf(long playerId);
}

/// <summary>Who is muted; the Moderator tools provide it.</summary>
public interface IMuteLookup
{
    bool IsMuted(long playerId, long tick);
}

/// <summary>What the server knows for one line, filled from its own state.</summary>
/// <param name="Tick">The server's tick (the rate window and mutes).</param>
public sealed record ChatContext(long Tick)
{
    /// <summary>In town, the server's position of every player in it (nearby lines); unused in a dungeon.</summary>
    public IReadOnlyDictionary<long, Vector3>? Positions { get; init; }
}

/// <summary>One line and the players (by player id) it goes to.</summary>
public sealed record ChatDelivery(ChatLineMessage Line, IReadOnlyList<long> Recipients);

/// <summary>The outcome of one line: refused (the sender is told why, nothing is delivered) or the lines to deliver.</summary>
public sealed record ChatResult(ChatRefusal Refusal, IReadOnlyList<ChatDelivery> Deliveries)
{
    public static ChatResult Refused(ChatRefusal reason) => new(reason, []);

    public bool Ok => Refusal == ChatRefusal.None;
}

/// <summary>A parsed <c>/</c> command: the lower-case ASCII name and the whitespace-separated arguments after it.</summary>
public sealed record ChatCommand(long SenderId, string SenderName, string Name, IReadOnlyList<string> Arguments, long Tick)
{
    public IReadOnlyList<string> Arguments { get; init; } = ValueList<string>.Of(Arguments);

    /// <summary>The sender is muted (only commands registered to allow it run then).</summary>
    public bool SenderMuted { get; init; }
}

/// <summary>
/// One player's chat state on a server: the id and name lines go out under, and the sender's rate windows (lines, commands). The session
/// holding the player owns it, so it goes when the player does.
/// </summary>
public sealed class ChatSender(long playerId, string name)
{
    private readonly Queue<long> _lineTicks = new();
    private readonly Queue<long> _commandTicks = new();

    public long PlayerId { get; } = playerId;

    public string Name { get; } = name ?? throw new ArgumentNullException(nameof(name));

    internal bool TakeLine(long tick, int max, int windowTicks) => Take(_lineTicks, tick, max, windowTicks);

    internal bool TakeCommand(long tick, int max, int windowTicks) => Take(_commandTicks, tick, max, windowTicks);

    private static bool Take(Queue<long> ticks, long tick, int max, int windowTicks)
    {
        // A tick below the newest one is another server's clock (a handoff): its window means nothing here.
        if (ticks.Count > 0 && tick < ticks.Last()) ticks.Clear();
        while (ticks.Count > 0 && (ticks.Count > max || ticks.Peek() <= tick - windowTicks))
            ticks.Dequeue();
        if (ticks.Count >= max) return false;
        ticks.Enqueue(tick);
        return true;
    }
}
