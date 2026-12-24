using Godot;
using Godot.Collections;

namespace Ashgate.Testing;

/// <summary>
/// Installed by <see cref="ScenarioRunner"/> in scenario mode. Remembers the
/// first error the engine logs (including C# exceptions thrown in node
/// callbacks) so the scenario can fail on it. Warnings never fail it; the last
/// ones are kept for <see cref="WarningsContaining"/>. Loggers can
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

    private const int KeptWarnings = 4096;
    private readonly System.Collections.Generic.Queue<string> _warnings = new();

    /// <summary>How many of the last warnings logged (up to 4096) contain <paramref name="text"/>.</summary>
    public int WarningsContaining(string text)
    {
        lock (_lock) return System.Linq.Enumerable.Count(_warnings, w => w.Contains(text, System.StringComparison.Ordinal));
    }

    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Array<ScriptBacktrace> scriptBacktraces)
    {
        var message = string.IsNullOrEmpty(rationale) ? code : rationale;
        if (errorType == (int)ErrorType.Warning)
        {
            lock (_lock)
            {
                if (_warnings.Count == KeptWarnings) _warnings.Dequeue();
                _warnings.Enqueue(message);
            }
            return;
        }
        var firstLine = message.Split('\n', 2)[0].TrimEnd();
        lock (_lock) _firstError ??= $"{firstLine} ({file}:{line})";
    }

    public override void _LogMessage(string message, bool error)
    {
    }
}
