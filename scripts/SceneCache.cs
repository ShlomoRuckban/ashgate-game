using System.Collections.Generic;
using Godot;

namespace Ashgate;

/// <summary>
/// Scenes loaded at runtime (scene changes, spawns), each loaded once and kept for the session.
/// </summary>
public static class SceneCache
{
    // Kept so a scene's sub-resources are never owned by a C# wrapper alone: if the GC collects that wrapper and a reload
    // reuses the resource before its finalizer runs, Godot loses the wrapper's handle ("Handle is not initialized").
    private static readonly Dictionary<string, PackedScene> Scenes = [];

    /// <summary>The scene at <paramref name="path"/>, or null (with Godot's load error) if it can't be loaded.</summary>
    public static PackedScene? Load(string path)
    {
        if (Scenes.TryGetValue(path, out var scene) && GodotObject.IsInstanceValid(scene)) return scene;
        scene = GD.Load<PackedScene>(path);
        if (scene is null) Scenes.Remove(path);
        else Scenes[path] = scene;
        return scene;
    }

    /// <summary>
    /// Changes the current scene to the one at <paramref name="path"/>, as <see cref="SceneTree.ChangeSceneToFile"/>. The
    /// scene being left is kept too, so the boot scene (loaded by the engine, not here) is covered.
    /// </summary>
    public static Error ChangeTo(SceneTree tree, string path)
    {
        if (tree.CurrentScene?.SceneFilePath is { Length: > 0 } current) Load(current);
        return Load(path) is { } scene ? tree.ChangeSceneToPacked(scene) : Error.CantOpen;
    }
}
