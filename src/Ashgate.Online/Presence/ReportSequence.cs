namespace Ashgate.Online.Presence;

/// <summary>
/// The client's pose report numbers (engine-free), kept on the connection. A server judges each player's reports against the
/// last number it took from that player, starting from 0 at the player's join, so the numbering starts again at 1 with every
/// join (the town, a dungeon, the town again) and goes on across scene reloads within one join. A report meant for an earlier
/// join (the scene left behind during a hop) gets no number and isn't sent: its pose belongs to another server's scene.
/// </summary>
public sealed class ReportSequence
{
    private int _join;
    private uint _last;

    /// <summary>The last number handed out (0 before the first report of the current join).</summary>
    public uint Last => _last;

    /// <summary>
    /// The next report's number on the connection's join <paramref name="join"/> (counted up on every accepted join), for a
    /// scene entered on join <paramref name="sceneJoin"/>; null when they differ.
    /// </summary>
    public uint? Next(int join, int sceneJoin)
    {
        if (join != sceneJoin) return null;
        if (join != _join)
        {
            _join = join;
            _last = 0;
        }
        return ++_last;
    }
}
