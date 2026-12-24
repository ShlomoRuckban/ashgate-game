using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Chat;

/// <summary>
/// Checks and routes the lines players send. Every line first takes a place in the sender's rate window (refused ones
/// too; <c>/</c> commands have their own window), then is refused for control characters, for having no visible
/// character, for too many combining marks on one character or for its length (after trimming its outer whitespace).
/// A command goes to <see cref="Commands"/> (a muted sender's only if it was registered to allow that); any other line
/// is refused for a muted sender, then routed: in town a nearby line reaches every player within range of the sender, a
/// party line every member of the sender's party wherever they are (members outside this server are the caller's to
/// forward); in a dungeon every line goes to the party, and the sender always gets its own line.
/// </summary>
public sealed class ChatRules
{
    private readonly IPartyLookup _parties;
    private readonly IMuteLookup? _mutes;

    public ChatRules(ChatPlace place, IPartyLookup parties, ChatLimits? limits = null, IMuteLookup? mutes = null)
    {
        ArgumentNullException.ThrowIfNull(parties);
        Place = place;
        _parties = parties;
        _mutes = mutes;
        Limits = (limits ?? new ChatLimits()).Sanitized();
    }

    public ChatPlace Place { get; }

    public ChatLimits Limits { get; }

    public ChatCommands Commands { get; } = new();

    /// <summary>The answer to an unknown command (placeholder text).</summary>
    public static string UnknownCommandText(string name) => $"Unknown command: /{name}";

    /// <summary>The answer to a <c>/</c> with no command name right after it (placeholder text).</summary>
    public const string NoCommandNameText = "Type the command name right after the /, for example /invite name.";

    /// <summary>A server line to one player.</summary>
    public static ChatDelivery SystemLine(long playerId, string text) =>
        new(new ChatLineMessage(ChatChannel.System, "", text), [playerId]);

    public ChatResult Send(ChatSender sender, ChatChannel channel, string text, ChatContext context)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(context);
        var isCommand = text.AsSpan().TrimStart() is [ '/', .. ];
        var taken = isCommand
            ? sender.TakeCommand(context.Tick, Limits.MaxCommandsPerWindow, Limits.CommandWindowTicks)
            : sender.TakeLine(context.Tick, Limits.MaxPerWindow, Limits.RateWindowTicks);
        if (!taken) return ChatResult.Refused(ChatRefusal.RateLimited);
        if (channel is not (ChatChannel.Nearby or ChatChannel.Party)) return ChatResult.Refused(ChatRefusal.WrongChannel);
        if (HasControlCharacters(text)) return ChatResult.Refused(ChatRefusal.ControlCharacters);
        var line = text.Trim();
        if (!HasVisibleCharacter(line)) return ChatResult.Refused(ChatRefusal.Empty);
        if (LongestMarkRun(line) > Limits.MaxCombiningMarks) return ChatResult.Refused(ChatRefusal.TooManyMarks);
        if (CountChars(line) > Limits.MaxMessageChars) return ChatResult.Refused(ChatRefusal.TooLong);
        var muted = _mutes?.IsMuted(sender.PlayerId, context.Tick) == true;
        if (isCommand) return Command(sender, line, context.Tick, muted);
        if (muted) return ChatResult.Refused(ChatRefusal.Muted);

        if (Place == ChatPlace.Dungeon) return Deliver(sender, ChatChannel.Party, line, WithSender(_parties.MembersOf(sender.PlayerId), sender.PlayerId));
        if (channel == ChatChannel.Party)
        {
            var members = _parties.MembersOf(sender.PlayerId);
            if (members.Count == 0) return ChatResult.Refused(ChatRefusal.NotInParty);
            return Deliver(sender, ChatChannel.Party, line, WithSender(members, sender.PlayerId));
        }
        return Nearby(sender, line, context.Positions);
    }

    private ChatResult Nearby(ChatSender sender, string line, IReadOnlyDictionary<long, Vector3>? positions)
    {
        if (positions is null || !positions.TryGetValue(sender.PlayerId, out var from)) return ChatResult.Refused(ChatRefusal.NotInWorld);
        var rangeSquared = Limits.NearbyRange * Limits.NearbyRange;
        var recipients = new List<long>();
        foreach (var (id, at) in positions)
            if (id == sender.PlayerId || Vector3.DistanceSquared(from, at) <= rangeSquared) recipients.Add(id);
        return Deliver(sender, ChatChannel.Nearby, line, recipients);
    }

    private ChatResult Command(ChatSender sender, string line, long tick, bool muted)
    {
        var parts = line[1..].Split((char[]?)null, StringSplitOptions.None);
        var typed = parts[0];
        if (typed.Length == 0) return new ChatResult(ChatRefusal.None, [SystemLine(sender.PlayerId, NoCommandNameText)]);
        // Checked before lower-casing, which maps some non-ASCII letters to ASCII (the Kelvin sign to k).
        if (!typed.All(char.IsAscii)) return new ChatResult(ChatRefusal.None, [SystemLine(sender.PlayerId, UnknownCommandText(typed))]);
        var name = typed.ToLowerInvariant();
        var arguments = parts.Skip(1).Where(a => a.Length > 0).ToArray();
        if (!Commands.TryGet(name, out var command)) return new ChatResult(ChatRefusal.None, [SystemLine(sender.PlayerId, UnknownCommandText(name))]);
        if (muted && !command.AllowWhenMuted) return ChatResult.Refused(ChatRefusal.Muted);
        return new ChatResult(ChatRefusal.None, command.Handler(new ChatCommand(sender.PlayerId, sender.Name, name, arguments, tick) { SenderMuted = muted }));
    }

    private static ChatResult Deliver(ChatSender sender, ChatChannel channel, string line, IReadOnlyList<long> recipients) =>
        new(ChatRefusal.None, [new ChatDelivery(new ChatLineMessage(channel, sender.Name, line), recipients)]);

    private static List<long> WithSender(IReadOnlyCollection<long> members, long sender)
    {
        var all = new List<long>(members.Count + 1);
        foreach (var id in members)
            if (!all.Contains(id)) all.Add(id);
        if (!all.Contains(sender)) all.Add(sender);
        return all;
    }

    private static int CountChars(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes()) count++;
        return count;
    }

    private static bool IsJoiner(Rune rune) => rune.Value is 0x200C or 0x200D;

    private static bool IsMark(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool HasVisibleCharacter(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || IsJoiner(rune) || rune.Value is 0x3164 or 0x115F or 0x1160 or 0xFFA0 or 0x2800) continue;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) continue;
            return true;
        }
        return false;
    }

    private static int LongestMarkRun(string text)
    {
        int run = 0, longest = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            // A joiner between marks would otherwise restart the count while they still stack on one character.
            if (IsJoiner(rune)) continue;
            run = IsMark(rune) ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        return longest;
    }

    private static bool HasControlCharacters(string text)
    {
        var rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            // A lone surrogate counts too (the codec never yields one, a caller's string might).
            if (Rune.DecodeFromUtf16(rest, out var rune, out var used) != OperationStatus.Done) return true;
            rest = rest[used..];
            // Zero-width joiner and non-joiner are format characters that emoji and some scripts need.
            if (IsJoiner(rune)) continue;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return true;
        }
        return false;
    }
}
