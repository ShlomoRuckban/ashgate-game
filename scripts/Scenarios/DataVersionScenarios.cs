#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Feedback;
using Ashgate.Online;
using Ashgate.Online.Protocol;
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

/// <summary>
/// A client that keeps reconnecting with wrong data versions can't flood either log: the server warns once per distinct
/// version up to its cap for one address, with its file digests only in the first, and the client warns once for the one
/// server version it was refused by.
/// </summary>
public sealed class OnlineDataRefusalLogCappedScenario : OnlineScenario
{
    private const int Attempts = 30;
    private const int DistinctVersions = TownServer.MaxWarnedDataVersions + 4;
    private ServerProcess? _server;
    private ClientConnection? _client;
    private int _refused;

    public override string Name => "online_data_refusal_log_capped";

    private void Connect()
    {
        _client!.DataVersionOverride = (_refused % DistinctVersions).ToString("x64");
        _client.ConnectTo("127.0.0.1", _server!.Port);
    }

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.At(1, ctx =>
            {
                _client = AddClient(ctx, "WrongData");
                Connect();
            }, "connect with a wrong data version")
            .WaitUntil(1, $"{Attempts} hellos were refused for their data", _ =>
            {
                if (_client!.Status == ConnectionStatus.Connecting) return false;
                if (_client.Refusal is not { Reason: HandshakeRefusal.DataVersion })
                    ScenarioContext.Fail($"attempt {_refused + 1}: status {_client.Status}, not a data version refusal");
                if (++_refused == Attempts) return true;
                Connect();
                return false;
            }, NetSeconds * 2)
            .At(2, _ => _server!.Send("quit"), "stop the server, so all its output is read")
            .WaitUntil(2, "the server exited", _ =>
            {
                _server!.Pump();
                return !_server.Running;
            }, NetSeconds)
            .Check(3, $"the server warned once per version up to its {TownServer.MaxWarnedDataVersionsPerAddress} for one address, the digests once; "
                + "the client warned once for the one server version, naming the version its first hello carried", ctx =>
            {
                _server!.Pump();
                var warned = _server.Lines.Count(l => l.Contains("refused: its data version", StringComparison.Ordinal));
                var listed = _server.Lines.Count(l => l.Contains(" files): ", StringComparison.Ordinal));
                var client = ctx.LoggedContaining("this client's data version");
                var clientListed = ctx.LoggedContaining($"this client's data version {0.ToString("x64")} ({DataVersion.FileCount} files): ");
                ctx.Log($"{_refused} refusals; server warnings {warned}, with the file digests {listed}; client warnings {client}, with the digests {clientListed}");
                return warned == TownServer.MaxWarnedDataVersionsPerAddress && listed == 1 && client == 1 && clientListed == 1;
            })
            .End(3);
    }
}

/// <summary>
/// After a data refusal warning window ends, a new wrong data version is warned again, with the server's file
/// digests, although the window before it had reached the cap.
/// </summary>
public sealed class OnlineDataRefusalWarningsRenewScenario : OnlineScenario
{
    private ServerProcess? _server;
    private ClientConnection? _client;
    private int _refused;
    private int _mark;

    public override string Name => "online_data_refusal_warnings_renew";

    private static string Version(int i) => i.ToString("x64");

    private Func<ScenarioContext, bool> RefusedUpTo(int count) => _ =>
    {
        if (_client!.Status == ConnectionStatus.Connecting) return false;
        if (_client.Refusal is not { Reason: HandshakeRefusal.DataVersion })
            ScenarioContext.Fail($"attempt {_refused + 1}: status {_client.Status}, not a data version refusal");
        if (++_refused == count) return true;
        Connect(_refused);
        return false;
    };

    private void Connect(int i)
    {
        _client!.DataVersionOverride = Version(i);
        _client.ConnectTo("127.0.0.1", _server!.Port);
    }

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.At(1, ctx =>
            {
                _client = AddClient(ctx, "WrongData");
                Connect(0);
            }, "connect with a wrong data version")
            .WaitUntil(1, $"versions 0 to {TownServer.MaxWarnedDataVersions - 1} were refused", RefusedUpTo(TownServer.MaxWarnedDataVersions), NetSeconds * 2)
            .At(2, _ => _mark = AskRoutine(_server!, "data_warn_window 1"), "shorten the warning window to one tick")
            .WaitUntil(2, "the server took the shorter window", _ => RoutineReply(_server!, _mark, "data_warn_window") switch
            {
                null => false,
                "ok 1" => true,
                var other => throw new ScenarioSetupError($"data_warn_window answered '{other}'"),
            }, NetSeconds)
            .At(3, _ => Connect(_refused), $"connect with version {TownServer.MaxWarnedDataVersions}")
            .WaitUntil(3, $"version {TownServer.MaxWarnedDataVersions} was refused", RefusedUpTo(TownServer.MaxWarnedDataVersions + 1), NetSeconds)
            .At(4, _ => _server!.Send("quit"), "stop the server, so all its output is read")
            .WaitUntil(4, "the server exited", _ =>
            {
                _server!.Pump();
                return !_server.Running;
            }, NetSeconds)
            .Check(5, $"version {TownServer.MaxWarnedDataVersions} was warned after the window, with the file digests", ctx =>
            {
                _server!.Pump();
                var line = _server.LineWith($"its data version {Version(TownServer.MaxWarnedDataVersions)} differs");
                var listed = _server.Lines.Count(l => l.Contains(" files): ", StringComparison.Ordinal));
                ctx.Log($"version {TownServer.MaxWarnedDataVersions}'s warning: {(line is null ? "none" : "logged")}; warnings with the digests {listed}");
                return line is not null && line.Contains(" files): ", StringComparison.Ordinal) && listed == 2;
            })
            .End(5);
    }
}

/// <summary>
/// Every data file the item library, the skill catalog and the hit feedback load stays loaded through a full garbage
/// collection, and so does every other cached file under <c>res://config</c>, among them those the test room's nodes hold.
/// </summary>
public sealed class DataFilesStayLoadedScenario : Scenario
{
    // Files only the test room's scene references, so the check covers files no loader lists.
    private static readonly string[] SceneHeld = ["res://config/dodge.tres", "res://config/player_life.tres", "res://config/warrior_attacks.tres"];

    public override string Name => "data_files_stay_loaded";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static IEnumerable<string> InDir(string dir) =>
        ResourceLoader.ListDirectory(dir).Where(f => f.EndsWith(".tres", StringComparison.Ordinal)).Select(f => $"{dir}/{f}");

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            if (HitFeedback.Instance is null) ScenarioContext.SetupError("no HitFeedback autoload");
            _ = Items.ItemLibrary.Current;
            _ = Skills.SkillCatalog.Current;
            _ = TownPresenceData.Load("[scenario]");
            _ = Characters.PlayerLifeData.Load("[scenario]");
            var kept = new[] { Items.ItemLibrary.ItemsDir, Items.ItemLibrary.EnemiesDir, Items.ItemLibrary.LootDir, Skills.SkillCatalog.SkillsDir }
                .SelectMany(InDir)
                .Concat([Items.ItemLibrary.TuningPath, Items.ItemLibrary.EnhancementPath, Skills.SkillCatalog.InputPath, Skills.SkillCatalog.MpPath,
                    Skills.SkillCatalog.LimitsPath, Skills.SkillCatalog.LevelsPath, Skills.SkillCatalog.WrathPath, Skills.SkillCatalog.GuardPath, HitFeedback.DataPath, TownPresenceData.Path, Characters.PlayerLifeData.Path])
                .ToList();
            if (kept.Count < 40) ScenarioContext.SetupError($"only {kept.Count} data files listed for the loaders");
            var cached = DataVersion.Files().Where(p => ResourceLoader.HasCached(p)).ToList();
            if (SceneHeld.Except(cached).ToList() is [_, ..] missing) ScenarioContext.SetupError($"the test room's data files aren't cached: {string.Join(", ", missing)}");
            var loaded = kept.Concat(cached).Distinct().ToList();
            for (var i = 0; i < 2; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            var lost = loaded.Where(p => !ResourceLoader.HasCached(p)).ToList();
            ctx.Log($"{loaded.Count} data files ({kept.Count} from the loaders, {cached.Count} cached); lost after a full collection: [{string.Join(", ", lost)}]");
            if (lost.Count > 0) ScenarioContext.Fail($"{lost.Count} data files were collected: {string.Join(", ", lost)}");
        }, "collect and check the loaded data files")
        .End(1);
}
#endif
