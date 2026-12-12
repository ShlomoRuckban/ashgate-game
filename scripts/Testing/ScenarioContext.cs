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

    /// <summary>In screenshot mode, saves the state a Check on frame <see cref="Frame"/> + 1 sees, like a <c>Screenshot</c> step there.</summary>
    public Action<string> ScreenshotNextFrame { get; internal init; } = _ => { };

    [DoesNotReturn]
    public static void Fail(string message) => throw new ScenarioFailure(message);

    public void Log(string message) => GD.Print($"[scenario] frame {Frame}: {message}");
}
