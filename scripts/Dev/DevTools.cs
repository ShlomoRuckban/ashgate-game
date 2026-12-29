using System;
using System.Linq;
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

    public override void _Ready()
    {
        var console = new DevConsole { Name = nameof(DevConsole) };
        AddChild(console);
        if (Array.IndexOf(OnlineArgs.UserArgs(), ListFlag) < 0) return;
#if DEBUG
        var local = string.Join(' ', console.Registry.Commands.Select(c => c.Name));
#else
        var local = "none";
#endif
        GD.Print($"console window: {console.GetType().Name}");
        GD.Print($"console local: {local}");
        GD.Print($"console server: {string.Join(' ', TownCommands.CommandNames())}");
        GetTree().Quit(0);
    }
}
