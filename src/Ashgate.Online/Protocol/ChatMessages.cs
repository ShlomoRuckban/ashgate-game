using Ashgate.Online.Chat;

namespace Ashgate.Online.Protocol;

/// <summary>Byte limits of the chat fields.</summary>
public static class ChatWire
{
    /// <summary>Characters of room above the rules' highest cap, so a line just over it reaches the rules and gets their reason.</summary>
    public const int MarginChars = 16;

    /// <summary>The rules' highest character cap plus the margin, 4 UTF-8 bytes each.</summary>
    public const int MaxTextBytes = (ChatLimits.MaxMaxMessageChars + MarginChars) * 4;

    /// <summary>Character names are 3 to 12 ASCII characters (backend rule), with room to spare.</summary>
    public const int MaxNameBytes = 32;

    /// <summary>
    /// The reliable channel every chat kind travels on: not channel 0, so a line never waits in order behind a big item or skill
    /// state (up to 53 KB, many fragments) that channel 0 is still resending.
    /// </summary>
    public const int Channel = 3;
}

/// <summary>A line the player typed, on the channel the player chose (nearby or party); the server checks, routes or refuses it.</summary>
public sealed record ChatSendMessage(ChatChannel Channel, string Text) : IMessage
{
    public const int MaxBytes = 1 + 1 + 2 + ChatWire.MaxTextBytes;

    public MessageKind Kind => MessageKind.ChatSend;

    public void Write(PacketWriter w)
    {
        if (Channel == ChatChannel.System) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Channel);
        w.Text(Text, 0, ChatWire.MaxTextBytes);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<ChatChannel>(out var channel) || !r.Text(0, ChatWire.MaxTextBytes, out var text)) return null;
        if (channel == ChatChannel.System) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new ChatSendMessage(channel, text);
    }
}

/// <summary>A line for the client's chat: its channel, the sender's name (empty for a system line) and the text.</summary>
public sealed record ChatLineMessage(ChatChannel Channel, string SenderName, string Text) : IMessage
{
    public const int MaxBytes = 1 + 1 + 2 + ChatWire.MaxNameBytes + 2 + ChatWire.MaxTextBytes;

    public MessageKind Kind => MessageKind.ChatLine;

    public void Write(PacketWriter w)
    {
        w.Enum8(Channel);
        w.Text(SenderName, 0, ChatWire.MaxNameBytes);
        w.Text(Text, 0, ChatWire.MaxTextBytes);
    }

    public static IMessage? Read(PacketReader r) =>
        r.Enum8<ChatChannel>(out var channel) && r.Text(0, ChatWire.MaxNameBytes, out var name) && r.Text(0, ChatWire.MaxTextBytes, out var text)
            ? new ChatLineMessage(channel, name, text)
            : null;
}

/// <summary>
/// The server's chat limits the client needs, sent after a join: the input line takes at most <see cref="MaxMessageChars"/>
/// characters, so a typed or pasted line can't be refused as too long after the input is gone.
/// </summary>
public sealed record ChatSetupMessage(int MaxMessageChars) : IMessage
{
    public const int MaxBytes = 1 + 2;

    public MessageKind Kind => MessageKind.ChatSetup;

    public void Write(PacketWriter w)
    {
        if (!InRange(MaxMessageChars)) w.Fail(RefusalReason.OutOfRange);
        w.U16((ushort)Math.Clamp(MaxMessageChars, 0, ushort.MaxValue));
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.U16(out var max)) return null;
        if (!InRange(max)) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new ChatSetupMessage(max);
    }

    private static bool InRange(int max) => max is >= 1 and <= ChatLimits.MaxMaxMessageChars;
}

/// <summary>The server refused the sender's last line, saying why; the client shows it as a system line.</summary>
public sealed record ChatRefusedMessage(ChatRefusal Reason) : IMessage
{
    public const int MaxBytes = 1 + 1;

    public MessageKind Kind => MessageKind.ChatRefused;

    public void Write(PacketWriter w)
    {
        if (Reason == ChatRefusal.None) w.Fail(RefusalReason.OutOfRange);
        w.Enum8(Reason);
    }

    public static IMessage? Read(PacketReader r)
    {
        if (!r.Enum8<ChatRefusal>(out var reason)) return null;
        if (reason == ChatRefusal.None) { r.Fail(RefusalReason.OutOfRange); return null; }
        return new ChatRefusedMessage(reason);
    }
}
