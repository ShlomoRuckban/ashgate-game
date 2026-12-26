using System;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// The town server's node for one online player (one per lease), under the server's <c>Players</c> node. It carries the
/// server-assigned <see cref="PlayerId"/>, set before the node is added; in town the player's own client simulates its body,
/// so the server's node holds no body yet.
/// </summary>
public partial class TownPlayer : Node3D
{
    private long _playerId;

    public long PlayerId
    {
        get => _playerId;
        set
        {
            if (value != _playerId && IsInsideTree())
            {
                GD.PushWarning($"[server] {Name}: PlayerId can't change from {_playerId} to {value} while in the tree; it stays {_playerId} " +
                               "(set PlayerId before adding the node)");
                return;
            }
            _playerId = value;
        }
    }

    public Guid CharacterId { get; init; }

    public static string NodeName(long playerId) => $"Player{playerId}";
}
