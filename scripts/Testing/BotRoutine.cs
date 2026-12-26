using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Ashgate.Online.Testing;
using Godot;

namespace Ashgate.Testing;

/// <summary>
/// The bot command line (after <c>--</c>): <c>--bot &lt;routine&gt; [--connect &lt;host:port&gt;] [--net-delay ms]
/// [--net-jitter ms] [--net-drop rate] [--net-seed n] [--exit-with-parent pid]</c>. A bot run is a test run.
/// </summary>
public static class BotArgs
{
    public const string Bot = "--bot";
    public const string Connect = "--connect";
    public const string Tag = "[bot]";

    /// <summary>The line a scenario writes to a bot's standard input to stop it at its next frame (a bot it forgot).</summary>
    public const string StopLine = "stop";

    /// <summary>A line <c>signal &lt;name&gt;</c> on a bot's standard input lets a routine waiting for that name go on.</summary>
    public const string SignalPrefix = "signal ";

    public static bool IsBotRun(IReadOnlyList<string> args) => args.Contains(Bot);

    /// <summary>The server to connect to; null with no <c>--connect</c> (<paramref name="error"/> null) or a bad one (<paramref name="error"/> set).</summary>
    public static (string Host, int Port)? ConnectTo(IReadOnlyList<string> args, out string? error)
    {
        error = null;
        var i = args.ToList().IndexOf(Connect);
        if (i < 0) return null;
        var value = i + 1 < args.Count ? args[i + 1] : "";
        var colon = value.LastIndexOf(':');
        if (colon > 0 && int.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535)
            return (value[..colon], port);
        error = $"{Connect} '{value}' must be <host>:<port>";
        return null;
    }
}

/// <summary>
/// A bot routine: what a bot child (<see cref="BotProcess"/>) does, scripted like a scenario and played by the same
/// runner (<c>-- --bot &lt;name&gt;</c>), so it presses keys at set ticks and waits on observed events the same way.
/// It reports what it saw with <see cref="Report"/>, which the scenario that started it reads. Routines are found
/// by reflection and are never listed or run as scenarios.
/// </summary>
public abstract class BotRoutine : Scenario
{
    public override string ScenePath => "res://scenes/scenarios/OnlineBlank.tscn";

    /// <summary>One line the starting scenario reads by key: <c>[bot] report &lt;key&gt; &lt;value&gt;</c>.</summary>
    public static void Report(string key, string value) => GD.Print($"{BotProcess.ReportPrefix}{key} {value}");

    /// <summary>The server this bot was told to connect to; a missing or bad <c>--connect</c> is a setup error.</summary>
    protected static (string Host, int Port) Server()
    {
        var target = BotArgs.ConnectTo(OS.GetCmdlineUserArgs(), out var error);
        if (target is null) ScenarioContext.SetupError(error ?? $"this routine needs {BotArgs.Connect} <host>:<port>");
        return target.Value;
    }

    /// <summary>
    /// Holds the routine on <paramref name="frame"/> until its scenario sends <c>signal &lt;name&gt;</c>
    /// (<see cref="BotProcess.Signal"/>), for at most <paramref name="timeoutSeconds"/>, and reports <c>waiting &lt;name&gt;</c> first
    /// so the scenario knows the bot got there.
    /// </summary>
    protected static ScenarioScript WaitForSignal(ScenarioScript s, int frame, string name, double timeoutSeconds = 60) => s
        .At(frame, _ => Report("waiting", name), $"report waiting for signal {name}")
        .WaitUntil(frame, $"the scenario's signal {name}", _ => ScenarioRunner.HasSignal(name), timeoutSeconds);

    /// <summary>The value after <paramref name="flag"/> on the bot's command line; a missing one is a setup error.</summary>
    protected static string Arg(string flag)
    {
        var args = OS.GetCmdlineUserArgs();
        var i = Array.IndexOf(args, flag);
        if (i < 0 || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            ScenarioContext.SetupError($"this routine needs {flag} <value>");
        return args[i + 1];
    }

    /// <summary>The network conditions this bot was given (none by default); a bad setting is a setup error.</summary>
    protected static NetworkConditions Conditions()
    {
        var conditions = NetworkConditions.Parse(OS.GetCmdlineUserArgs(), out var error);
        if (conditions is null) ScenarioContext.SetupError(error ?? "bad network conditions");
        return conditions;
    }

    /// <summary>Every bot routine in the game assembly, sorted by name, with the same name rules as scenarios.</summary>
    public static new IReadOnlyList<BotRoutine> All()
    {
        var all = typeof(BotRoutine).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(BotRoutine).IsAssignableFrom(t))
            .Select(t => (BotRoutine)Activator.CreateInstance(t)!)
            .OrderBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
        foreach (var s in all.Where(s => !ValidName.IsMatch(s.Name)))
            throw new InvalidOperationException($"bot routine name '{s.Name}' ({s.GetType().Name}) must be lower_snake_case");
        foreach (var dup in all.GroupBy(s => s.Name).Where(g => g.Count() > 1))
            throw new InvalidOperationException($"bot routine name '{dup.Key}' is used by {string.Join(" and ", dup.Select(s => s.GetType().Name))}");
        return all;
    }

    private static readonly Regex ValidName = new("^[a-z0-9_]+$");
}
