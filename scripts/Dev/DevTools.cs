using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Ashgate.Combat.Commands;
using Ashgate.Online;
using Ashgate.Online.Town;
using Godot;

namespace Ashgate.Dev;

/// <summary>
/// Autoload. Adds the <c>DevConsole</c> in every build: online it sends lines to the server, which checks the account's role
/// (it ships in release exports); offline its local cheats exist only in debug builds (editor runs), and release exports
/// compile them out. With <see cref="ListFlag"/> on the command line it prints the console's command lists and quits: the
/// check on a release build's commands (<c>tools/check-release-console.sh</c>).
/// </summary>
public partial class DevTools : Node
{
    /// <summary>User argument (after <c>--</c>) that prints the console's command lists and quits.</summary>
    public const string ListFlag = "--console-commands";

    /// <summary>The offline cheats' types, looked up by name in the running assembly so a release build reports what it really holds.</summary>
    private static readonly string[] LocalCheatTypes = ["Ashgate.Dev.DevCheats", "Ashgate.Dev.HitboxOverlay"];

    /// <summary>The console's local cheat registry, a debug-only member, also looked up by name.</summary>
    private const string LocalRegistry = "Registry";

    public override void _Ready()
    {
        var console = new DevConsole { Name = nameof(DevConsole) };
        AddChild(console);
        if (Array.IndexOf(OnlineArgs.UserArgs(), ListFlag) < 0) return;
        var local = LocalCheats(console);
        GD.Print($"console window: {console.GetType().Name}");
        GD.Print($"console local: {(local.Count == 0 ? "none" : string.Join(' ', local))}");
        GD.Print($"console server: {string.Join(' ', TownCommands.CommandNames())}");
        GetTree().Quit(0);
    }

    /// <summary>The offline cheat types this assembly holds, then the commands of the console's local registry if it has one.</summary>
    private static List<string> LocalCheats(DevConsole console)
    {
        var assembly = typeof(DevTools).Assembly;
        var found = LocalCheatTypes.Where(name => assembly.GetType(name) is not null).ToList();
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        if (typeof(DevConsole).GetProperty(LocalRegistry, members)?.GetValue(console) is CommandRegistry registry)
            found.AddRange(registry.Commands.Select(c => c.Name));
        return found;
    }
}
