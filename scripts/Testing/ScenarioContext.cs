using System;
using System.Diagnostics.CodeAnalysis;
using Godot;

namespace Ashgate.Testing;

/// <summary>What a scenario step can see: the loaded scene and the current frame.</summary>
public sealed class ScenarioContext(SceneTree tree, Node scene)
{
    public SceneTree Tree { get; } = tree;

    /// <summary>Root node of the scenario's scene.</summary>
    public Node Scene { get; } = scene;

    /// <summary>Scenario frame (0 = scene ready, before the first gameplay physics tick).</summary>
    public int Frame { get; internal set; }

    /// <summary>Gets a node under the scene root, or fails the scenario if it's missing or the wrong type.</summary>
    public T Get<T>(NodePath path) where T : class
    {
        var node = Scene.GetNodeOrNull(path);
        if (node is null) Fail($"node '{path}' not found under {Scene.Name}");
        if (node is not T typed) throw new ScenarioFailure($"node '{path}' is {node.GetType().Name}, expected {typeof(T).Name}");
        return typed;
    }

    /// <summary>
    /// Presses (true) or releases (false) an InputMap action from a step, so a
    /// scenario can react to what it observed. Like a <c>Press</c> step on the
    /// next frame: gameplay sees it on frame <see cref="Frame"/> + 1.
    /// </summary>
    public Action<string, bool> SendNextFrame { get; internal init; } = (_, _) => { };

    /// <summary>How many warnings the engine logged so far in this run contain the text.</summary>
    public Func<string, int> LoggedContaining { get; internal init; } = _ => 0;

    [DoesNotReturn]
    public static void Fail(string message) => throw new ScenarioFailure(message);

    /// <summary>Ends the scenario as an ERROR: what it tests couldn't be set up (a server didn't start, no connection).</summary>
    [DoesNotReturn]
    public static void SetupError(string message) => throw new ScenarioSetupError(message);

    public void Log(string message) => GD.Print($"{(ScenarioRunner.IsBotRun ? BotArgs.Tag : "[scenario]")} frame {Frame}: {message}");

    /// <summary>Logs a measured value; <c>tools/run-scenarios.sh</c> prints these under the scenario's PASS line too.</summary>
    public void Measured(string message) => Log($"{MeasuredPrefix}{message}");

    public const string MeasuredPrefix = "measured: ";

    internal System.Action<string>? ScreenshotHandler { get; set; }

    /// <summary>
    /// Saves a screenshot now, for shots keyed off observed state (screenshot mode only).
    /// It shows the state after this frame's gameplay tick, so it is named after the next frame.
    /// </summary>
    public void Screenshot(string label) => ScreenshotHandler?.Invoke(label);
}
