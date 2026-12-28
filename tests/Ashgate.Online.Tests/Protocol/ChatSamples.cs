using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>Chat messages for the codec tests: ordinary ones and the largest of each kind.</summary>
internal static class ChatSamples
{
    public static IMessage[] Ordinary =>
    [
        new ChatSendMessage(ChatChannel.Nearby, "hello there"),
        new ChatSendMessage(ChatChannel.Party, ""),
        new ChatSendMessage(ChatChannel.Party, "/invite Bram"),
        new ChatLineMessage(ChatChannel.Nearby, "Bram", "héllo ✓"),
        new ChatLineMessage(ChatChannel.Party, "Ilse", "go left"),
        new ChatLineMessage(ChatChannel.System, "", "Unknown command: /x"),
        new ChatRefusedMessage(ChatRefusal.RateLimited),
        new ChatRefusedMessage(ChatRefusal.WrongChannel),
        new ChatSetupMessage(ChatLimits.DefaultMaxMessageChars),
        new ChatSetupMessage(1),
    ];

    public static IMessage[] Largest =>
    [
        new ChatSendMessage(ChatChannel.Party, new string('x', ChatWire.MaxTextBytes)),
        new ChatLineMessage(ChatChannel.System, new string('n', ChatWire.MaxNameBytes), new string('x', ChatWire.MaxTextBytes)),
        new ChatRefusedMessage(ChatRefusal.WrongChannel),
        new ChatSetupMessage(ChatLimits.MaxMaxMessageChars),
    ];
}
