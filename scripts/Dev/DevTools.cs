using Godot;

namespace Ashgate.Dev;

/// <summary>
/// Autoload. In debug builds (editor runs) it adds the <c>DevConsole</c>; in
/// release exports <c>DEBUG</c> is undefined, the console is compiled out and
/// this node does nothing.
/// </summary>
public partial class DevTools : Node
{
    public override void _Ready()
    {
#if DEBUG
        AddChild(new DevConsole { Name = nameof(DevConsole) });
#endif
    }
}
