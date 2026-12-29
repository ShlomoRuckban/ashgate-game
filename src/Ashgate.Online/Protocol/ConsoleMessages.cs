using System.Text;

namespace Ashgate.Online.Protocol;

/// <summary>Limits of the console messages.</summary>
public static class ConsoleWire
{
    /// <summary>The longest line the console's input takes, in characters.</summary>
    public const int MaxLineChars = 256;

    /// <summary><see cref="MaxLineChars"/> at 4 UTF-8 bytes each.</summary>
    public const int MaxLineBytes = MaxLineChars * 4;

    /// <summary>The longest answer, a full <c>help</c> included; a longer one is cut (<see cref="Fit"/>).</summary>
    public const int MaxTextBytes = 8000;

    /// <summary>The most command names a setup lists.</summary>
    public const int MaxCommands = 64;

    /// <summary>Command names are lower_snake_case ASCII.</summary>
    public const int MaxNameBytes = 32;

    private const string Cut = " ...";

    /// <summary><paramref name="text"/> cut on a character boundary so it takes at most <see cref="MaxTextBytes"/> UTF-8 bytes.</summary>
    public static string Fit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Encoding.UTF8.GetByteCount(text) <= MaxTextBytes) return text;
        var budget = MaxTextBytes - Cut.Length;
        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var bytes = rune.Utf8SequenceLength;
            if (used + bytes > budget) break;
            sb.Append(rune.ToString());
            used += bytes;
        }
        return sb.Append(Cut).ToString();
    }
}

/// <summary>
/// The commands the player's role may run on this server, sent after each town join; empty for a role with none (a Player),
/// whose console doesn't open. The names are only for the console's opening and for show: the server checks every line.
/// </summary>
public sealed record ConsoleSetupMessage(ValueList<string> Commands) : IMessage
{
    public const int MaxBytes = 1 + 1 + ConsoleWire.MaxCommands * (2 + ConsoleWire.MaxNameBytes);

    public MessageKind Kind => MessageKind.ConsoleSetup;

    public void Write(PacketWriter w)
    {
        if (Commands is null || Commands.Count > ConsoleWire.MaxCommands) { w.Fail(RefusalReason.OutOfRange); return; }
        w.U8((byte)Commands.Count);
        foreach (var name in Commands) w.Text(name, 1, ConsoleWire.MaxNameBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U8(out var count)) return null;
        if (count > ConsoleWire.MaxCommands) { r.Fail(RefusalReason.OutOfRange); return null; }
        var names = new string[count];
        for (var i = 0; i < count; i++)
            if (!r.Text(1, ConsoleWire.MaxNameBytes, out names[i])) return null;
        return new ConsoleSetupMessage(new ValueList<string>(names));
    }
}

/// <summary>A console line the player typed, for the server to check against the role it holds and run; its answer carries <see cref="Sequence"/>.</summary>
public sealed record ConsoleSendMessage(uint Sequence, string Line) : IMessage
{
    public const int MaxBytes = 1 + 4 + 2 + ConsoleWire.MaxLineBytes;

    public MessageKind Kind => MessageKind.ConsoleSend;

    public void Write(PacketWriter w)
    {
        w.U32(Sequence);
        w.Text(Line, 0, ConsoleWire.MaxLineBytes);
    }

    public static IMessage? Read(PacketReader r) =>
        r.U32(out var sequence) && r.Text(0, ConsoleWire.MaxLineBytes, out var line) ? new ConsoleSendMessage(sequence, line) : null;
}

/// <summary>The server's answer to one console line: whether it ran, and the text to show.</summary>
public sealed record ConsoleResultMessage(uint Sequence, bool Ok, string Text) : IMessage
{
    public const int MaxBytes = 1 + 4 + 1 + 2 + ConsoleWire.MaxTextBytes;

    public MessageKind Kind => MessageKind.ConsoleResult;

    public void Write(PacketWriter w)
    {
        w.U32(Sequence);
        w.U8(Ok ? (byte)1 : (byte)0);
        w.Text(Text, 0, ConsoleWire.MaxTextBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U32(out var sequence) || !r.U8(out var ok) || !r.Text(0, ConsoleWire.MaxTextBytes, out var text)) return null;
        if (ok > 1) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new ConsoleResultMessage(sequence, ok == 1, text);
    }
}
