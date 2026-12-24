using System.Text.RegularExpressions;

namespace Ashgate.Combat.Tests.Diagnostics;

/// <summary>
/// Gameplay in <c>scripts/</c> reads the world tick only from <c>WorldClock</c> and names entities only by the ids
/// <c>Entities</c> assigns (ADR 0004), so the dungeon server can swap in its own tick and ids in one place. Scenario steps and
/// the scenario runner may read the engine's frame count and node instance ids.
/// </summary>
public class WorldClockGuardTests
{
    private static readonly Regex PhysicsFrames = new(@"\bGetPhysicsFrames\s*\(");
    private static readonly Regex InstanceIds = new(@"\b(GetInstanceId|InstanceFromId|IsInstanceIdValid)\s*\(");

    // Paths under scripts/ (forward slashes) and why each may use the pattern.
    private static readonly Dictionary<string, string> ClockAllowed = new()
    {
        ["World/WorldClock.cs"] = "the world clock itself",
        ["Hits/Hurtbox.cs"] = "syncs physics server transforms once per engine physics step, not a gameplay tick",
    };

    private static readonly Dictionary<string, string> InstanceIdAllowed = new()
    {
        ["World/Entities.cs"] = "maps nodes to entity ids",
        ["Controls/PlayerInput.cs"] = "tells one input event object from another, not an entity",
    };

    private static readonly string[] AllowedDirs = ["Scenarios/", "Testing/"];

    [Fact]
    public void Gameplay_reads_the_tick_only_from_the_world_clock()
    {
        var problems = Problems(Path.Combine(RepoRoot(), "scripts"), PhysicsFrames, ClockAllowed);
        Assert.True(problems.Count == 0, "Read WorldClock.Tick instead:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Gameplay_names_entities_only_by_entity_ids()
    {
        var problems = Problems(Path.Combine(RepoRoot(), "scripts"), InstanceIds, InstanceIdAllowed);
        Assert.True(problems.Count == 0, "Use Entities.Of / Entities.Find instead:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void The_checks_catch_each_pattern_outside_the_allowed_places()
    {
        var dir = Directory.CreateTempSubdirectory("clock-guard-");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Hits"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Scenarios"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "World"));
            File.WriteAllLines(Path.Combine(dir.FullName, "Hits", "Bad.cs"),
            [
                "var tick = (long)Engine.GetPhysicsFrames();",
                "var id = node.GetInstanceId();",
                "var n = GodotObject.InstanceFromId(id);",
                "if (GodotObject.IsInstanceIdValid(id)) return;",
                "// var tick = Engine.GetPhysicsFrames();",
            ]);
            File.WriteAllText(Path.Combine(dir.FullName, "Scenarios", "Fine.cs"), "var t = Engine.GetPhysicsFrames(); var i = n.GetInstanceId();");
            File.WriteAllText(Path.Combine(dir.FullName, "World", "WorldClock.cs"), "public static long Tick => (long)Engine.GetPhysicsFrames();");
            var clock = Problems(dir.FullName, PhysicsFrames, ClockAllowed);
            var ids = Problems(dir.FullName, InstanceIds, InstanceIdAllowed);
            Assert.Equal(["Hits/Bad.cs:1"], clock.Select(p => p[..p.IndexOf(": ", StringComparison.Ordinal)]));
            Assert.Equal(["Hits/Bad.cs:2", "Hits/Bad.cs:3", "Hits/Bad.cs:4"], ids.Select(p => p[..p.IndexOf(": ", StringComparison.Ordinal)]));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static List<string> Problems(string root, Regex pattern, Dictionary<string, string> allowed)
    {
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var path = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (allowed.ContainsKey(path) || AllowedDirs.Any(d => path.StartsWith(d, StringComparison.Ordinal))) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith('*')) continue;
                if (pattern.IsMatch(lines[i])) problems.Add($"{path}:{i + 1}: {trimmed}");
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
