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
        DisconnectReason.SaveRefused => "The server can't save this character's data. Ask an admin for help.",
        DisconnectReason.ReturnedToTown => "You left the dungeon.",
        DisconnectReason.DungeonFailed => "The dungeon couldn't be started. Enter the world again.",
        DisconnectReason.HandoffNotFollowed => "You were sent to a dungeon but stayed in town. Enter the world again.",
        DisconnectReason.Kicked => "A moderator removed you from the game.",
        DisconnectReason.ClientQuit => "Disconnected.",
        _ => "Disconnected by the server.",
    };

    public static string JoinRefused(JoinRefusal refusal) => refusal switch
    {
        JoinRefusal.BadSession => "Please log in again.",
        JoinRefusal.NotYourCharacter or JoinRefusal.CharacterGone => "That character is no longer on this account.",
        JoinRefusal.CheckUnavailable => "The town can't check your login right now. Try again.",
        JoinRefusal.CharacterUnavailable => "Your character can't be loaded right now. Try again.",
        JoinRefusal.HeldUntilRestart => "This character's last save didn't go through, so it can't join until the server restarts. Another character can.",
        JoinRefusal.ServerStopping => "The server is shutting down.",
        JoinRefusal.ServerStarting => "The server is starting. Try again shortly.",
        JoinRefusal.Replaced => "Your account joined the game from somewhere else.",
        JoinRefusal.CantBeSaved => "The server can't save this character's data. Ask an admin for help.",
        JoinRefusal.InDungeon => "Your character is still in a dungeon. Try again shortly.",
        JoinRefusal.BadToken => "The dungeon didn't accept the join. Enter the world again.",
        JoinRefusal.BackToTown => "Your character couldn't be loaded in the dungeon, so it went back to town.",
        _ => "The town refused the join.",
    };

    public const string Lost = "The connection to the server was lost.";
    public const string CouldNotConnect = "Could not reach the server.";
    public const string JoinNoAnswer = "The town didn't answer. Try again.";
    public const string EnterWorldTooLong = "Entering the world took too long. Try again later.";

    /// <summary>The dungeon the town handed the player to couldn't be reached at <paramref name="address"/>:<paramref name="port"/>.</summary>
    public static string CouldNotReachDungeon(string address, int port) =>
        $"Could not reach the dungeon at {address}:{port}. The server's host may need to open the dungeon ports.";

    /// <summary>
    /// Enter world ran out of its time budget of <paramref name="seconds"/>: the last failed attempt's text with a note, or
    /// <see cref="EnterWorldTooLong"/> when no attempt had failed yet.
    /// </summary>
    public static string GaveUp(string? lastFailure, double seconds) =>
        string.IsNullOrWhiteSpace(lastFailure)
            ? EnterWorldTooLong
            : $"{lastFailure.TrimEnd()} Gave up after {seconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} s.";

    private static string Short(string version) => version.Length <= 8 ? version : version[..8];
}
