#if DEBUG
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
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
            // dungeon holds for the player, the number of its last report taken, the reports ignored as stale (all players), its clamped ticks, the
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
                var motion = server.Motion ?? throw new InvalidOperationException("the dungeon has no movement yet");
                return FormattableString.Invariant($"{pose.X:0.###} {pose.Y:0.###} {pose.Z:0.###} {motion.LastSequenceOf(player.PlayerId)} {motion.StaleReports} {motion.ClampsOf(player.PlayerId)} ")
                    + FormattableString.Invariant($"{server.ReportsNotInDungeon} {at.X:0.###} {at.Y:0.###} {at.Z:0.###}");
            },
            // "motion <character id>": "<breaks> <clamps> <latest forced id> <pending 0|1> <re-sends> <refused reports> <town reports ignored>
            // <starts taken> <stalls> <last stall's recovery ticks, -1 for none> <round trip ticks>": the player's limit breaks and clamped ticks,
            // its latest forced state and whether it waits for its acknowledgement with its re-sends, then the reports refused for a forced-state
            // id never sent and the town pose reports ignored (all players), the player's dodge, attack and skill starts taken, its stalls, the
            // server ticks its last stall took to recover, and the round trip its cancel windows use.
            ["motion"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                var motion = server.Motion ?? throw new InvalidOperationException("the dungeon has no movement yet");
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one character id");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                var forced = motion.ForcedOf(player.PlayerId) ?? throw new InvalidOperationException($"player {player.PlayerId} has no movement");
                return $"{motion.BreaksOf(player.PlayerId)} {motion.ClampsOf(player.PlayerId)} {forced.LatestId} {(forced.Pending ? 1 : 0)} {forced.Resends} "
                    + $"{motion.RefusedReports} {server.TownReportsIgnored} {motion.StartsTakenOf(player.PlayerId)} "
                    + $"{motion.StallsOf(player.PlayerId)} {motion.LastStallRecoveryOf(player.PlayerId) ?? -1} {motion.RoundTripOf(player.PlayerId)}";
            },
            // "force <character id>": the server moves the player to the pose it holds (as a room seal would): "<forced id>".
            ["force"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one character id");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                return server.ForceForTest(player.PlayerId) is { } forcedId ? $"{forcedId}" : throw new InvalidOperationException($"player {player.PlayerId} has no movement");
            },
            // "<files checked>": every data file the dungeon loaded (and the cache holds) stays loaded through a full collection; fails naming any lost.
            ["gc_check"] = (_, _) => DataFileCheck.Routine(TownPresenceData.Path, DungeonMotionData.Path),
            // "<next> <remaining> <asked>": the next item id the dungeon issues, the ids left in its ranges, and whether it waits for a refill (1).
            ["item_ids"] = (server, _) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                var ids = global::Ashgate.Items.LootSession.Current.Ids;
                return $"{ids.Next} {ids.Remaining} {(players.RefillAsked ? 1 : 0)}";
            },
            // "hitch <ticks>": at the start of the next tick the process's main loop stalls for that many ticks of real time (a server hitch). "armed".
            ["hitch"] = (server, args) =>
            {
                if (args.Length != 1 || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks is < 1 or > 600)
                    throw new ArgumentException("expected <ticks> from 1 to 600");
                server.HitchForTest(ticks);
                return "armed";
            },
            // "hitch_on <character id> dodge_press|dodge_start|attack_start <nth> <delay> <ticks>": once the <nth> such press or start in the
            // player's taken reports is seen (counting from now), the main loop stalls for <ticks> ticks, <delay> ticks later. "armed".
            ["hitch_on"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                DungeonServer.HitchTrigger? on = args.Length > 1 ? args[1] switch
                {
                    "dodge_press" => DungeonServer.HitchTrigger.DodgePress,
                    "dodge_start" => DungeonServer.HitchTrigger.DodgeStart,
                    "attack_start" => DungeonServer.HitchTrigger.AttackStart,
                    _ => null,
                } : null;
                if (args.Length != 5 || !Guid.TryParse(args[0], out var id) || on is null
                    || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var nth) || nth < 1
                    || !int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out var delay)
                    || !int.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks is < 1 or > 600)
                    throw new ArgumentException("expected <character id> dodge_press|dodge_start|attack_start <nth from 1> <delay> <ticks from 1 to 600>");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                server.HitchOnForTest(player.PlayerId, on.Value, nth, delay, ticks);
                return "armed";
            },
            // "hitches": "<hitches> <most ticks late> <ticks dropped> <last hitch's first tick>", the process's hitches so far (ticks run 2 or
            // more late, with their catch-up), the most one ran late, the ticks the engine dropped (past the catch-up it runs back to back),
            // and the server tick the last one started on (-1 for none).
            ["hitches"] = (server, _) =>
            {
                var (count, most, lost, last) = server.Hitches;
                return $"{count} {most} {lost} {last}";
            },
            // "starts <character id>": "<kind>@<clamped own tick>:<taken|refused>:<invulnerable ticks or -1> ...", the player's last starts
            // judged, oldest first ("none" before any); a dodge's invulnerable ticks in its history are counted once its window passed.
            ["starts"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                if (args.Length != 1 || !Guid.TryParse(args[0], out var id)) throw new ArgumentException("expected one character id");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                var starts = server.StartsForTest(player.PlayerId);
                return starts.Count == 0 ? "none"
                    : string.Join(' ', starts.Select(x => FormattableString.Invariant($"{x.Kind}@{x.Start}:{(x.Refused ? "refused" : "taken")}:{x.Frames}")));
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
            // "place <character id> <x> <y> <z> <yaw>": puts the pose the dungeon holds for the player (and its node) there, as a dropped
            // player's last pose would be. "placed".
            ["place"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                var at = args.Skip(1).Select(a => float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : float.NaN).ToArray();
                if (args.Length != 5 || !Guid.TryParse(args[0], out var id) || at.Any(v => !float.IsFinite(v)))
                    throw new ArgumentException("expected <character id> <x> <y> <z> <yaw>");
                var player = players.Players.FirstOrDefault(p => p.CharacterId == id) ?? throw new InvalidOperationException($"character {id} isn't in the dungeon");
                var pose = new PresencePose(at[0], at[1], at[2], at[3], PoseState.Idle, PoseFlags.None);
                if (!pose.IsInRange) throw new ArgumentException("the pose is out of range");
                return server.PlaceForTest(player.PlayerId, pose) ? "placed" : throw new InvalidOperationException($"player {player.PlayerId} has no pose");
            },
            // "life <character id> living|dead|out [<revives left>]": sets the life the dungeon holds for the player (until the server decides
            // deaths), counted as StartLife counts it; no count means not counted. "<living|dead|out> <revives left or ->".
            ["life"] = (server, args) =>
            {
                var players = server.Players ?? throw new InvalidOperationException("the dungeon has no players yet");
                if (args.Length is < 2 or > 3 || !Guid.TryParse(args[0], out var id) || args[1] is not ("living" or "dead" or "out"))
                    throw new ArgumentException("expected <character id> living|dead|out [<revives left>]");
                int? revives = null;
                if (args.Length == 3)
                {
                    if (!int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count)) throw new ArgumentException("the revives left must be a whole number");
                    revives = count;
                }
                var life = new Dungeon.DungeonLife(args[1] switch { "dead" => StartLife.Dead, "out" => StartLife.Out, _ => StartLife.Living }, revives);
                if (!players.SetLife(id, life)) throw new InvalidOperationException($"refused: character {id} isn't in the dungeon, is leaving, or the count is out of range");
                return $"{args[1]} {(revives is { } left ? left.ToString(CultureInfo.InvariantCulture) : "-")}";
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
