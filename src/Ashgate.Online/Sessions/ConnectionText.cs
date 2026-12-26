using Ashgate.Online.Protocol;

namespace Ashgate.Online.Sessions;

/// <summary>Player-facing text for why a connection ended (placeholder text, listed in PROVENANCE.md).</summary>
public static class ConnectionText
{
    public static string Refused(HelloRefused refused) => refused.Reason switch
    {
        HandshakeRefusal.ProtocolVersion =>
            $"The server runs another version of the game (server protocol {refused.ServerProtocolVersion}, yours {refused.ClientProtocolVersion}). Update the game and try again.",
        HandshakeRefusal.DataVersion =>
            $"The server's game data doesn't match yours (server {Short(refused.ServerDataVersion)}, yours {Short(refused.ClientDataVersion)}). Update the game and try again.",
        _ => "The server refused the connection.",
    };

    public static string Goodbye(Disconnect bye) => bye.Reason switch
    {
        DisconnectReason.ServerShutdown => "The server is shutting down.",
        DisconnectReason.ServerFull => "The server is full. Try again later.",
        DisconnectReason.HandshakeTimeout => "The server didn't hear from the game in time.",
        DisconnectReason.ProtocolError => "The server closed the connection.",
        DisconnectReason.ReplacedByNewerJoin => "Your account joined the game from somewhere else.",
        DisconnectReason.CharacterGone => "Your character no longer exists.",
        DisconnectReason.ProgressNotSaved => "Your progress can't be saved right now.",
        DisconnectReason.ClientQuit => "Disconnected.",
        _ => "Disconnected by the server.",
    };

    public const string Lost = "The connection to the server was lost.";
    public const string CouldNotConnect = "Could not reach the server.";

    private static string Short(string version) => version.Length <= 8 ? version : version[..8];
}
