using Ashgate.Online.Protocol;

namespace Ashgate.Online.Dungeon;

/// <summary>
/// When a dungeon process that is <see cref="DungeonPlayers.Done"/> may exit. Its last goodbyes (<see cref="DisconnectReason.ReturnedToTown"/>)
/// and the link's last messages are only queued: closing the host before they are acknowledged would lose a goodbye on a lost
/// packet, leaving the client a bare disconnect. So it waits until the link closed and every game connection closed, or the flush
/// time passed since it was done, whichever comes first.
/// </summary>
public static class DungeonExit
{
    /// <summary>The default flush time: one second of ticks.</summary>
    public const int DefaultFlushTicks = 60;

    public static bool Due(long ticksSinceDone, bool linkOpen, int gameConnections, int flushTicks = DefaultFlushTicks) =>
        ticksSinceDone >= flushTicks || (!linkOpen && gameConnections == 0);
}
