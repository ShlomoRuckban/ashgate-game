using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Godot.Collections;

namespace Ashgate.Testing;

/// <summary>
/// Installed by <see cref="ScenarioRunner"/> in scenario mode. Remembers the
/// first error the engine logs (including C# exceptions thrown in node
/// callbacks) so the scenario can fail on it. Warnings never fail it; they are
/// counted per text for <see cref="LoggedContaining"/>. Loggers can be called
/// from any thread, hence the lock.
/// </summary>
public partial class ScenarioErrorLogger : Logger
{
    private readonly object _lock = new();
    private string? _firstError;
    private readonly System.Collections.Generic.Dictionary<string, int> _warnings = [];

    public string? FirstError
    {
        get { lock (_lock) return _firstError; }
    }

    /// <summary>How many warnings logged so far in this run contain <paramref name="text"/>.</summary>
    public int LoggedContaining(string text)
    {
        lock (_lock) return _warnings.Where(e => e.Key.Contains(text, StringComparison.Ordinal)).Sum(e => e.Value);
    }

    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Array<ScriptBacktrace> scriptBacktraces)
    {
        var message = string.IsNullOrEmpty(rationale) ? code : rationale;
        lock (_lock)
        {
            if (errorType == (int)ErrorType.Warning)
            {
                _warnings[message] = _warnings.GetValueOrDefault(message) + 1;
                return;
            }
            var firstLine = message.Split('\n', 2)[0].TrimEnd();
            var load = Online.DataVersion.TracedLoad;
            _firstError ??= $"{firstLine} ({file}:{line})" + (load is null ? "" : $" [during the data version's load of {load}]");
        }
    }

    public override void _LogMessage(string message, bool error)
    {
    }
}
