#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Online.Diagnostics;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// Debug builds only (compiled out of release exports): the hook a scenario uses to ask its server to run a named
/// test routine, by writing <c>routine &lt;name&gt; [args]</c> to the server's standard input. The server answers with
/// one line, <c>[server] routine &lt;name&gt; ok &lt;result&gt;</c> or <c>... failed &lt;why&gt;</c>. Tasks that need a
/// routine add it to <see cref="All"/>.
/// </summary>
public static class ServerRoutines
{
    public const string Command = "routine";
    public const string ReplyPrefix = "[server] routine";

    /// <summary>A routine gets the server and its arguments and returns its result, or throws to fail.</summary>
    public static readonly IReadOnlyDictionary<string, Func<TownServer, string[], string>> All =
        new Dictionary<string, Func<TownServer, string[], string>>(StringComparer.Ordinal)
        {
            // "<held> <joined>": every peer the registry holds, and those that finished the handshake.
            ["peer_count"] = (server, _) =>
            {
                var reg = server.Registry ?? throw new InvalidOperationException("the server has no registry");
                var joined = reg.PeerIds.Count(id => reg.StateOf(id) == PeerState.Joined);
                return $"{reg.Count} {joined}";
            },
            // "<refused> <wrong channel> <timeouts>": packets and connections refused so far, logged or not; of those,
            // known kinds that arrived on another channel or delivery, and the handshake and leaving timeouts.
            ["refused"] = (server, _) => $"{server.RefusedTotal} {server.RefusedCount(RefusalReason.WrongChannel)} "
                + $"{server.RefusedCount(RefusalReason.HandshakeTimeout) + server.RefusedCount(RefusalReason.LeavingTimeout)}",
            // Logs one engine error, for the harness self-test that a server's engine error fails its scenario.
            ["engine_error"] = (_, _) =>
            {
                GD.PushError("[server] engine error logged on request (scenario self-test)");
                return "logged";
            },
            // Sets the data refusal warning window to <ticks> (at least 1); answers the window now in force.
            ["data_warn_window"] = (server, args) =>
            {
                if (args.Length != 1 || !long.TryParse(args[0], out var ticks) || ticks < 1)
                    throw new ArgumentException("expected one whole number of ticks, at least 1");
                server.DataWarnWindowOverride = ticks;
                return $"{ticks}";
            },
            // "<held> <connected> <closing>": the registry's peers, ENet's connections and those being closed; "0 0 0" once all are gone.
            ["leftovers"] = (server, _) =>
            {
                var (connected, closing) = server.TransportCounts;
                return $"{server.Registry?.Count ?? 0} {connected} {closing}";
            },
        };

    public static void Run(TownServer server, string line)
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
