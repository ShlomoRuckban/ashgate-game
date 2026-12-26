using System;
using Godot;

namespace Ashgate.Online;

/// <summary>The online command-line arguments (after <c>--</c>): <c>--server town</c>, <c>--config &lt;path&gt;</c>, <c>--exit-with-parent &lt;pid&gt;</c>.</summary>
public static class OnlineArgs
{
    public const string Server = "--server";
    public const string Config = "--config";
    public const string ExitWithParent = "--exit-with-parent";

    /// <summary>The server kind asked for (<c>town</c>), or null for a normal game run.</summary>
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
