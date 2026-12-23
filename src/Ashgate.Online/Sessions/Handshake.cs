using Ashgate.Online.Protocol;

namespace Ashgate.Online.Sessions;

/// <summary>Checks a client's hello against the server's own protocol and data versions.</summary>
public static class Handshake
{
    /// <summary>Null when the hello is accepted, otherwise the refusal to send back (naming both sides' values).</summary>
    public static HelloRefused? Check(Hello hello, ushort serverProtocolVersion, string serverDataVersion)
    {
        HandshakeRefusal? reason =
            hello.ProtocolVersion != serverProtocolVersion ? HandshakeRefusal.ProtocolVersion
            : !string.Equals(hello.DataVersion, serverDataVersion, StringComparison.Ordinal) ? HandshakeRefusal.DataVersion
            : null;
        return reason is { } r
            ? new HelloRefused(r, serverProtocolVersion, hello.ProtocolVersion, serverDataVersion, hello.DataVersion)
            : null;
    }
}
