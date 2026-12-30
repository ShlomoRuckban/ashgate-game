#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Online.Diagnostics;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// Debug builds only: a dungeon process's test routines, written to its standard input as <c>routine &lt;name&gt; [args]</c> (the
/// town relays them with its <c>dungeon_routine</c> routine). Answers one line, <c>[dungeon] routine &lt;name&gt; ok|failed ...</c>.
/// </summary>
public static class DungeonRoutines
{
    public const string ReplyPrefix = "[dungeon] routine";

    public static readonly IReadOnlyDictionary<string, Func<DungeonServer, string[], string>> All =
        new Dictionary<string, Func<DungeonServer, string[], string>>(StringComparer.Ordinal)
        {
            // Sends the player playing <character id> back to the town (standing in for the run's Return): saved, reported, then the goodbye.
            ["send_back"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one character id");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                return players.SendBack(player.PlayerId) ? $"{player.PlayerId}" : throw new InvalidOperationException($"character {id} is leaving already");
            },
            // "add_exp <character id> <amount>": "<level> <exp>" after the gain, as the town's routine.
            ["add_exp"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                if (args.Length != 2 || !Guid.TryParse(args[0], out var id) || !long.TryParse(args[1], out var amount))
                    throw new ArgumentException("expected <character id> <amount>");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                if (player.Player.AddExp(amount) is null) throw new InvalidOperationException("refused: the player is leaving");
                return $"{player.Player.Level.Level} {player.Player.Level.Exp}";
            },
            // "end_run [cleared|failed]" (cleared when not given): the run ended; the end timeout starts, and after a clear the idle return. "<end timeout ticks>".
            ["end_run"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                var outcome = args switch
                {
                    [] or ["cleared"] => Instances.RunOutcome.Cleared,
                    ["failed"] => Instances.RunOutcome.Failed,
                    _ => throw new ArgumentException("expected cleared or failed"),
                };
                players.RunEnded(server.Tick, outcome);
                return $"{players.EndTimeoutTicks}";
            },
            // "presence <character id>": "<x> <y> <z> <last sequence> <stale> <clamps> <not in dungeon> <node x> <node y> <node z>", the pose the
            // dungeon holds for the player, the number of its last report taken, the reports ignored as stale and clamped (all players), the
            // reports from connections with no player here, and where the player's node stands.
            ["presence"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                var presence = server.Presence ?? throw new InvalidOperationException("the dungeon has no presence yet");
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one character id");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                var pose = presence.PoseOf(player.PlayerId) ?? throw new InvalidOperationException($"player {player.PlayerId} has no pose");
                var node = server.NodeOf(player.PlayerId) ?? throw new InvalidOperationException($"player {player.PlayerId} has no node");
                var at = node.GlobalPosition;
                return FormattableString.Invariant($"{pose.X:0.###} {pose.Y:0.###} {pose.Z:0.###} {presence.LastSequenceOf(player.PlayerId)} {presence.StaleReports} {presence.Clamps} ")
                    + FormattableString.Invariant($"{server.ReportsNotInDungeon} {at.X:0.###} {at.Y:0.###} {at.Z:0.###}");
            },
            // "<files checked>": every data file the dungeon loaded (and the cache holds) stays loaded through a full collection; fails naming any lost.
            ["gc_check"] = (_, _) => DataFileCheck.Routine(TownPresenceData.Path),
            // "<next> <remaining> <asked>": the next item id the dungeon issues, the ids left in its ranges, and whether it waits for a refill (1).
            ["item_ids"] = (server, _) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                var ids = global::Ashgate.Items.LootSession.Current.Ids;
                return $"{ids.Next} {ids.Remaining} {(players.RefillAsked ? 1 : 0)}";
            },
            // "hang": from the next tick the process's main loop blocks for good (a stuck dungeon); only a kill ends it.
            ["hang"] = (server, _) =>
            {
                server.HangForTest = true;
                return "hanging from the next tick";
            },
            // "<paused> <dropped> <outcome>": whether the run is paused (1) with no roster player connected, the players dropped and held
            // for their reconnect window, and how the run ended (Cleared, Failed, or none).
            ["run_state"] = (server, _) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                return $"{(players.Paused ? 1 : 0)} {players.Players.Count(p => p.Dropped)} {players.Outcome?.ToString() ?? "none"}";
            },
            // "window <character id>": "<ticks left> <dropped>", what is left of the player's reconnect window and whether it is dropped (1).
            ["window"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one character id");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                return $"{players.WindowLeft(player, server.Tick)} {(player.Dropped ? 1 : 0)}";
            },
            // "<ready> <players> <leaving>": joins taken, players in, and those leaving.
            ["players"] = (server, _) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                return $"{(players.Ready ? 1 : 0)} {players.Players.Count} {players.Players.Count(p => p.Leaving)}";
            },
        };

    public static void Run(DungeonServer server, string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var name = parts.Length > 0 ? parts[0] : "";
        if (!All.TryGetValue(name, out var routine))
        {
            GD.Print($"{ReplyPrefix} {LogText.Clean(name)} failed unknown routine (known: {string.Join(", ", All.Keys)})");
            return;
        }
        try
        {
            GD.Print($"{ReplyPrefix} {name} ok {routine(server, parts[1..])}");
        }
        catch (Exception e)
        {
            GD.Print($"{ReplyPrefix} {name} failed {e.GetType().Name}: {LogText.Clean(e.Message)}");
        }
    }
}
#endif
