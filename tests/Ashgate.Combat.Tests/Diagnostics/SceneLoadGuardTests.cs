using System.Text.RegularExpressions;

namespace Ashgate.Combat.Tests.Diagnostics;

/// <summary>
/// Every runtime scene load in <c>scripts/</c> goes through <c>SceneCache</c>, which keeps scenes for the session. A scene
/// loaded around it can leave its sub-resources owned by a C# wrapper alone, and under rare GC timing Godot then loses the
/// wrapper's handle ("Handle is not initialized"), so a stray load would only fail CI at random.
/// </summary>
public class SceneLoadGuardTests
{
    private static readonly (Regex Pattern, string What)[] Forbidden =
    [
        (new Regex(@"\bChangeSceneTo(File|Packed)\s*\("), "a scene change"),
        (new Regex(@"\bPackedScene\b"), "a PackedScene"),
        (new Regex(@"\b(GD|ResourceLoader)\.Load(<[^>]*>)?\([^)]*\.tscn"), "a .tscn load"),
    ];

    private static readonly Regex Instantiate = new(@"\.Instantiate(<[^>]*>)?\(");

    [Fact]
    public void Scene_loads_and_instantiations_in_scripts_go_through_SceneCache()
    {
        var problems = Problems(Path.Combine(RepoRoot(), "scripts"));
        Assert.True(problems.Count == 0, "Use SceneCache.Load / SceneCache.ChangeTo instead:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void The_check_catches_each_pattern()
    {
        var dir = Directory.CreateTempSubdirectory("scene-guard-");
        try
        {
            File.WriteAllLines(Path.Combine(dir.FullName, "Bad.cs"),
            [
                "var a = GD.Load<PackedScene>(\"res://x.tscn\");",
                "tree.ChangeSceneToFile(\"res://x.tscn\");",
                "tree.ChangeSceneToPacked(scene);",
                "var b = ResourceLoader.Load(\"res://x.tscn\");",
                "var c = scene.Instantiate();",
                "// tree.ChangeSceneToFile(\"res://x.tscn\");",
                "var d = SceneCache.Load(path)?.Instantiate();",
            ]);
            File.WriteAllText(Path.Combine(dir.FullName, "SceneCache.cs"), "tree.ChangeSceneToPacked(scene);");
            var problems = Problems(dir.FullName);
            Assert.Equal(6, problems.Count); // the first line is both a PackedScene and a .tscn load
            Assert.All(problems, p => Assert.StartsWith("Bad.cs:", p));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static List<string> Problems(string root)
    {
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "SceneCache.cs") continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith('*')) continue;
                var where = $"{Path.GetRelativePath(root, file).Replace('\\', '/')}:{i + 1}";
                foreach (var (pattern, what) in Forbidden)
                    if (pattern.IsMatch(line)) problems.Add($"{where}: {what}: {trimmed}");
                if (Instantiate.IsMatch(line) && !line.Contains("SceneCache.Load(", StringComparison.Ordinal))
                    problems.Add($"{where}: an Instantiate call not on a SceneCache.Load result: {trimmed}");
            }
        }
        return problems;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ashgate.sln"))) return dir.FullName;
        throw new InvalidOperationException("Ashgate.sln not found above the test assembly");
    }
}
