using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Godot;

namespace Ashgate.World;

/// <summary>
/// The local authority's entity ids, which hit claims, hit events and the run use (ADR 0004; the dungeon server assigns them
/// in M8). A player node is named by its <see cref="PlayerController.PlayerId"/> while it is the one node in the tree holding
/// that id, so its id stays the same when its node changes (a new scene, a new body). Every other node (enemies, dummies,
/// hazards, projectiles) gets an id from <see cref="EntityIdAuthority"/> on first use and keeps it while it lives. A second
/// player node entering the tree with a <c>PlayerId</c> another node there holds, or with one outside the player range, gets
/// an issued id and is no run player (<see cref="IsRunPlayer"/>); the shared id logs one warning per pair of nodes. When the
/// holder leaves the tree, the first such node still there takes the <c>PlayerId</c> over (a new body added before the old
/// one is freed).
/// </summary>
public static class Entities
{
    private const int PruneMin = 256;

    private static readonly EntityIdAuthority Authority = new();
    // Node instance id to the id issued to it; freed nodes are pruned as the table grows.
    private static readonly Dictionary<ulong, ulong> Issued = [];
    private static readonly Dictionary<ulong, GodotObject> ById = [];
    private static readonly Dictionary<long, PlayerController> Holders = [];
    // In-tree nodes that entered while another node held their PlayerId, in entry order.
    private static readonly Dictionary<long, List<PlayerController>> Waiting = [];
    private static readonly HashSet<(ulong Holder, ulong Second)> WarnedPairs = [];
    private static int _pruneAt = PruneMin;

    /// <summary>Warnings logged so far for two player nodes sharing a <c>PlayerId</c> (one per pair).</summary>
    public static int SharedPlayerIdWarnings { get; private set; }

    /// <summary>The entity id of <paramref name="node"/>: a player's own id (0 before it first enters the tree), else the one issued to it, issued now if it has none.</summary>
    public static ulong Of(GodotObject node) => node is PlayerController player ? player.EntityId : IssuedTo(node);

    /// <summary>Like <see cref="Of"/>, but 0 for a node that has no id yet, without issuing one.</summary>
    public static ulong Peek(GodotObject node) => node is PlayerController player ? player.EntityId : Issued.GetValueOrDefault(node.GetInstanceId());

    /// <summary>The live node named by <paramref name="id"/>, or null.</summary>
    public static GodotObject? Find(ulong id) => id != 0 && ById.TryGetValue(id, out var node) && GodotObject.IsInstanceValid(node) ? node : null;

    /// <summary>Whether <paramref name="player"/> is in the tree under its own <c>PlayerId</c>, so it takes part in runs.</summary>
    public static bool IsRunPlayer(PlayerController player) =>
        player.IsInsideTree() && EntityIdAuthority.IsPlayerIdUsable(player.PlayerId) && player.EntityId == EntityIdAuthority.ForPlayer(player.PlayerId);

    /// <summary>The run players in <paramref name="tree"/>'s player group, one node per <c>PlayerId</c>, in group order.</summary>
    public static IEnumerable<PlayerController> RunPlayers(SceneTree tree) =>
        tree.GetNodesInGroup(PlayerController.Group).OfType<PlayerController>().Where(IsRunPlayer);

    /// <summary>Called by a player node entering the tree: its entity id while it is there.</summary>
    internal static ulong EnterPlayer(PlayerController player)
    {
        var playerId = player.PlayerId;
        if (!EntityIdAuthority.IsPlayerIdUsable(playerId)) return IssuedTo(player);
        if (Holders.TryGetValue(playerId, out var holder) && holder != player && GodotObject.IsInstanceValid(holder) && holder.IsInsideTree()
            && holder.PlayerId == playerId)
        {
            var issued = IssuedTo(player);
            if (!Waiting.TryGetValue(playerId, out var queue)) Waiting[playerId] = queue = [];
            if (!queue.Contains(player)) queue.Add(player);
            if (WarnedPairs.Add((holder.GetInstanceId(), player.GetInstanceId())))
            {
                SharedPlayerIdWarnings++;
                GD.PushWarning($"[player] {player.Name}: PlayerId {playerId} is already held by {holder.Name} in this scene; " +
                               $"this node gets entity id {issued} and is left out of the run");
            }
            return issued;
        }
        return Hold(player, playerId);
    }

    /// <summary>
    /// Called by a player node leaving the tree, with the <c>PlayerId</c> it entered with: that id is free, and the first node still in the tree waiting
    /// for it (entered while this one held it) takes it over (<see cref="PlayerController.TakeEntityId"/>).
    /// </summary>
    internal static void ExitPlayer(PlayerController player, long playerId, ulong entityId)
    {
        if (Waiting.TryGetValue(playerId, out var queue))
        {
            queue.Remove(player);
            if (queue.Count == 0) Waiting.Remove(playerId);
        }
        if (ById.TryGetValue(entityId, out var node) && node == player && EntityIdAuthority.IsPlayer(entityId)) ById.Remove(entityId);
        if (!Holders.TryGetValue(playerId, out var holder) || holder != player) return;
        Holders.Remove(playerId);
        if (queue is null) return;
        while (queue.Count > 0)
        {
            var next = queue[0];
            queue.RemoveAt(0);
            if (!GodotObject.IsInstanceValid(next) || !next.IsInsideTree() || next.PlayerId != playerId) continue;
            if (Issued.Remove(next.GetInstanceId(), out var issued)) ById.Remove(issued);
            next.TakeEntityId(Hold(next, playerId));
            break;
        }
        if (queue.Count == 0) Waiting.Remove(playerId);
    }

    private static ulong Hold(PlayerController player, long playerId)
    {
        Holders[playerId] = player;
        var id = EntityIdAuthority.ForPlayer(playerId);
        ById[id] = player;
        return id;
    }

    private static ulong IssuedTo(GodotObject node)
    {
        var instance = node.GetInstanceId();
        if (Issued.TryGetValue(instance, out var id)) return id;
        if (Issued.Count >= _pruneAt) Prune();
        id = Authority.Issue();
        Issued[instance] = id;
        ById[id] = node;
        return id;
    }

    // Bounds the tables over a long session: freed nodes keep nothing.
    private static void Prune()
    {
        foreach (var (instance, id) in Issued.ToList())
        {
            if (GodotObject.IsInstanceIdValid(instance)) continue;
            Issued.Remove(instance);
            ById.Remove(id);
        }
        WarnedPairs.RemoveWhere(p => !GodotObject.IsInstanceIdValid(p.Holder) || !GodotObject.IsInstanceIdValid(p.Second));
        _pruneAt = Math.Max(PruneMin, Issued.Count * 2);
    }
}
