using System;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// A server's node for one online player: the town's (one per lease, under the server's <c>Players</c> node) or a dungeon
/// process's (under its scene's <c>Players</c>, placed at the pose the dungeon holds). It carries the server-assigned
/// <see cref="PlayerId"/>, set before the node is added; the player's own client simulates its body, so the server's node holds no body yet.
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
