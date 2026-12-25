#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Feedback;
using Ashgate.Online;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The data version comes from the files, not from Godot's cache. A cached data file whose C# wrapper was collected
/// while the engine still used it comes back with its class's defaults (Godot makes a new wrapper for it); this puts
/// the cached hit feedback file in that state by setting its values to a new instance's, so the case is certain.
/// </summary>
public sealed class DataVersionReadsTheFilesScenario : Scenario
{
    public override string Name => "data_version_reads_the_files";
    public override string ScenePath => "res://scenes/scenarios/OnlineBlank.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            if (DataVersion.FileCount != 0) ScenarioContext.SetupError("the data version was already worked out before the test");
            if (ResourceLoader.Load(HitFeedback.DataPath) is not HitFeedbackData cached)
                throw new ScenarioSetupError($"{HitFeedback.DataPath} did not load as hit feedback data");
            var defaults = new HitFeedbackData();
            var saved = new List<(StringName Name, Variant Value)>();
            foreach (var property in cached.GetPropertyList())
            {
                var usage = (PropertyUsageFlags)property["usage"].AsInt64();
                if ((usage & PropertyUsageFlags.ScriptVariable) == 0 || (usage & PropertyUsageFlags.Storage) == 0) continue;
                var name = property["name"].AsStringName();
                saved.Add((name, cached.Get(name)));
            }
            string during;
            try
            {
                foreach (var (name, _) in saved) cached.Set(name, defaults.Get(name));
                if (saved.All(p => GD.VarToStr(p.Value) == GD.VarToStr(cached.Get(p.Name))))
                    ScenarioContext.SetupError($"{HitFeedback.DataPath} holds only its class's defaults, so the case can't be told apart");
                during = DataVersion.Current;
            }
            finally
            {
                foreach (var (name, value) in saved) cached.Set(name, value);
            }
            var fresh = DataVersion.ComputeAgain();
            ctx.Log($"{saved.Count} values set to the defaults; version then {during}, from the files {fresh}");
            if (during != fresh) ScenarioContext.Fail("the data version took the cached values, not the file's");
        }, "set the cached file to its defaults and work out the version")
        .End(1);
}

/// <summary>Every data file loaded at boot (and the hit feedback numbers) stays loaded through a full garbage collection.</summary>
public sealed class DataFilesStayLoadedScenario : Scenario
{
    public override string Name => "data_files_stay_loaded";
    public override string ScenePath => "res://scenes/scenarios/OnlineBlank.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            if (HitFeedback.Instance is null) ScenarioContext.SetupError("no HitFeedback autoload");
            var loaded = DataVersion.Files().Where(p => ResourceLoader.HasCached(p)).Append(HitFeedback.DataPath).Distinct().ToList();
            for (var i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            var lost = loaded.Where(p => !ResourceLoader.HasCached(p)).ToList();
            ctx.Log($"{loaded.Count} data files loaded at boot; lost after a full collection: [{string.Join(", ", lost)}]");
            if (lost.Count > 0) ScenarioContext.Fail($"{lost.Count} data files were collected: {string.Join(", ", lost)}");
        }, "collect and check the loaded data files")
        .End(1);
}
#endif
