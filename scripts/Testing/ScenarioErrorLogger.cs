using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Godot.Collections;

namespace Ashgate.Testing;

/// <summary>
/// Installed by <see cref="ScenarioRunner"/> in scenario mode. Remembers the
/// first error the engine logs (including C# exceptions thrown in node
/// callbacks) so the scenario can fail on it, unless the scenario allowed it
/// (<see cref="AllowErrorsContaining"/>). Warnings never fail it. Warnings and
/// allowed errors are counted per text for <see cref="LoggedContaining"/>.
/// Loggers can be called from any thread, hence the lock.
/// </summary>
public partial class ScenarioErrorLogger : Logger
{
    private readonly object _lock = new();
    private string? _firstError;
    private readonly System.Collections.Generic.Dictionary<string, int> _logged = [];
    private readonly List<string> _allowed = [];

    public string? FirstError
    {
        get { lock (_lock) return _firstError; }
    }

    /// <summary>Errors containing <paramref name="text"/> no longer fail the scenario; they are counted like warnings.</summary>
    public void AllowErrorsContaining(string text)
    {
        lock (_lock) _allowed.Add(text);
        // tools/run-scenarios.sh reads this line to leave the allowed errors out of its own log check.
        GD.Print($"[scenario] allow error: {text}");
    }

    /// <summary>How many warnings and allowed errors logged so far in this run contain <paramref name="text"/>.</summary>
    public int LoggedContaining(string text)
    {
        lock (_lock) return _logged.Where(e => e.Key.Contains(text, StringComparison.Ordinal)).Sum(e => e.Value);
    }

    public override void _LogError(string function, string file, int line, string code, string rationale,
        bool editorNotify, int errorType, Array<ScriptBacktrace> scriptBacktraces)
    {
        var message = string.IsNullOrEmpty(rationale) ? code : rationale;
        lock (_lock)
        {
            if (errorType == (int)ErrorType.Warning || _allowed.Any(a => message.Contains(a, StringComparison.Ordinal)))
            {
                _logged[message] = _logged.GetValueOrDefault(message) + 1;
                return;
            }
            var firstLine = message.Split('\n', 2)[0].TrimEnd();
            _firstError ??= $"{firstLine} ({file}:{line})";
        }
    }

    public override void _LogMessage(string message, bool error)
    {
    }
}
