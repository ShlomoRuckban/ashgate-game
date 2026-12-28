using System;
using Godot;

namespace Ashgate.Online;

/// <summary>The online command-line arguments (after <c>--</c>): <c>--server town|dungeon</c>, <c>--config &lt;path&gt;</c>, <c>--exit-with-parent &lt;pid&gt;</c>.</summary>
public static class OnlineArgs
{
    public const string Server = "--server";
    public const string Config = "--config";
    public const string ExitWithParent = "--exit-with-parent";

    // A dungeon process's own arguments, given by the town that starts it.
    public const string Port = "--port";
    public const string Instance = "--instance";
    public const string Secret = "--secret";
    public const string Link = "--link";

    /// <summary>A dungeon's game port, instance id, secret and the town's link address (host:port), or why they don't parse.</summary>
    public static (int Port, long Instance, string Secret, string LinkHost, int LinkPort)? Dungeon(string[] args, out string? error)
    {
        error = null;
        if (!int.TryParse(ValueAfter(args, Port), out var port) || port is < 1 or > 65535) error = $"{Port} needs a port (1-65535)";
        else if (!long.TryParse(ValueAfter(args, Instance), out var instance) || instance < 1) error = $"{Instance} needs an instance id";
        else if (ValueAfter(args, Secret) is not { Length: > 0 } secret) error = $"{Secret} needs the instance secret";
        else
        {
            var link = ValueAfter(args, Link) ?? "";
            var colon = link.LastIndexOf(':');
            if (colon >= 1 && int.TryParse(link[(colon + 1)..], out var linkPort) && linkPort is >= 1 and <= 65535)
                return (port, instance, secret, link[..colon], linkPort);
            error = $"{Link} needs host:port";
        }
        return null;
    }

    /// <summary>The server kind asked for (<c>town</c>, <c>dungeon</c>), or null for a normal game run.</summary>
    public static string? ServerKind(string[] args) => Array.IndexOf(args, Server) < 0 ? null : ValueAfter(args, Server) ?? "";

    /// <summary>Whether this process runs as a server (any <c>--server</c>, even one without a kind).</summary>
    public static bool IsServerRun(string[] args) => ServerKind(args) is not null;

    public static string? ConfigPath(string[] args) => ValueAfter(args, Config);

    public static bool HasConfig(string[] args) => Array.IndexOf(args, Config) >= 0;

    /// <summary>The parent's process id; null when not given; -1 when given but not a number.</summary>
    public static int? ParentPid(string[] args)
    {
        if (Array.IndexOf(args, ExitWithParent) < 0) return null;
        return int.TryParse(ValueAfter(args, ExitWithParent), out var pid) && pid > 0 ? pid : -1;
    }

    public static string[] UserArgs() => OS.GetCmdlineUserArgs();

    private static string? ValueAfter(string[] args, string flag)
    {
        var i = Array.IndexOf(args, flag);
        if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) return null;
        return args[i + 1];
    }
}
