#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Feedback;
using Godot;

namespace Ashgate.Online;

/// <summary>
/// Debug builds only: checks that loaded data files stay loaded through a full garbage collection. A file owned by its C# wrapper
/// alone is freed by the wrapper's finalizer on the GC's thread, which crashed servers (see SceneCache); the scenario
/// <c>data_files_stay_loaded</c> runs it in the game, and the servers' <c>gc_check</c> routine in a town or dungeon process.
/// </summary>
public static class DataFileCheck
{
    private static IEnumerable<string> InDir(string dir) =>
        ResourceLoader.ListDirectory(dir).Where(f => f.EndsWith(".tres", StringComparison.Ordinal)).Select(f => $"{dir}/{f}");

    /// <summary>
    /// The files the item library, the skill catalog and (when its autoload runs) the hit feedback keep, loading the first two if
    /// they aren't yet; <paramref name="extra"/> adds files this process loaded itself.
    /// </summary>
    public static List<string> LoaderFiles(params string[] extra)
    {
        _ = Items.ItemLibrary.Current;
        _ = Skills.SkillCatalog.Current;
        var files = new[] { Items.ItemLibrary.ItemsDir, Items.ItemLibrary.EnemiesDir, Items.ItemLibrary.LootDir, Skills.SkillCatalog.SkillsDir }
            .SelectMany(InDir)
            .Concat([Items.ItemLibrary.TuningPath, Items.ItemLibrary.EnhancementPath, Skills.SkillCatalog.InputPath, Skills.SkillCatalog.MpPath,
                Skills.SkillCatalog.LimitsPath, Skills.SkillCatalog.LevelsPath, Skills.SkillCatalog.WrathPath, Skills.SkillCatalog.GuardPath])
            .Concat(extra);
        if (HitFeedback.Instance is not null) files = files.Append(HitFeedback.DataPath);
        return [.. files];
    }

    /// <summary>Data files cached now (every file the data version covers that the resource cache holds).</summary>
    public static List<string> Cached() => [.. DataVersion.Files().Where(p => ResourceLoader.HasCached(p))];

    /// <summary>Runs two full collections with their finalizers, then lists which of <paramref name="files"/> the cache no longer holds.</summary>
    public static List<string> CollectAndFindLost(IReadOnlyCollection<string> files)
    {
        for (var i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return [.. files.Where(p => !ResourceLoader.HasCached(p))];
    }

    /// <summary>The servers' routine: "&lt;files checked&gt;" when none was lost; throws naming the lost ones.</summary>
    public static string Routine(params string[] extra)
    {
        var files = LoaderFiles(extra).Concat(Cached()).Distinct().ToList();
        var lost = CollectAndFindLost(files);
        return lost.Count == 0 ? $"{files.Count}" : throw new InvalidOperationException($"{lost.Count} of {files.Count} data files were collected: {string.Join(", ", lost)}");
    }
}
#endif
