using Godot;
using Godot.Collections;

namespace Ashgate.Testing;

/// <summary>
/// Installed by <see cref="ScenarioRunner"/> in scenario mode. Remembers the
/// first error the engine logs (including C# exceptions thrown in node
/// callbacks) so the scenario can fail on it. Warnings are ignored. Loggers can
/// be called from any thread, hence the lock.
/// </summary>
public partial class ScenarioErrorLogger : Logger
{
    private readonly object _lock = new();
    private string? _firstError;

    public string? FirstError
    {
        get { lock (_lock) return _firstError; }
    }

    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Array<ScriptBacktrace> scriptBacktraces)
    {
        if (errorType == (int)ErrorType.Warning) return;
        var message = string.IsNullOrEmpty(rationale) ? code : rationale;
        var firstLine = message.Split('\n', 2)[0].TrimEnd();
        lock (_lock) _firstError ??= $"{firstLine} ({file}:{line})";
    }

    public override void _LogMessage(string message, bool error)
    {
    }
}
