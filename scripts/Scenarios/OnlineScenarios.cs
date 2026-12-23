#if DEBUG
using System;
using System.Linq;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Shared setup of the online scenarios: a town server child process on a free localhost port with the memory
/// store, clients as nodes in the scene, and the server's test routines. Waits are on observed events with a
/// real-time limit (the server runs at its own pace, the scenario faster than real time).
/// </summary>
public abstract class OnlineScenario : Scenario
{
    public override string ScenePath => "res://scenes/scenarios/OnlineBlank.tscn";

    /// <summary>A server's boot, with several other Godot runs on the PC (estimate: about 5 s alone).</summary>
    protected const double BootSeconds = 60;

    /// <summary>Anything over a localhost connection.</summary>
    protected const double NetSeconds = 20;

    protected const string MemoryConfig = """{ "port": {port}, "store": "memory" }""";

    /// <summary>Starts a server and waits for its ready line; a server that doesn't start is a setup ERROR.</summary>
    protected static void StartServer(ScenarioScript s, int frame, Action<ServerProcess> keep, string config = MemoryConfig)
    {
        ServerProcess? server = null;
        s.At(frame, _ =>
        {
            server = ServerProcess.StartTown(config, out var error);
            if (server is null) ScenarioContext.SetupError(error ?? "the server did not start");
            keep(server);
        }, "start a town server");
        s.WaitUntil(frame, "the server printed its ready line", _ =>
        {
            if (server!.Ready) return true;
            if (!server.Running)
                ScenarioContext.SetupError($"the server exited with code {server.ExitCode} before it was ready; last lines: {Tail(server)}");
            return false;
        }, BootSeconds, setup: true);
    }

    protected static ClientConnection AddClient(ScenarioContext ctx, string name)
    {
        var client = new ClientConnection { Name = name };
        ctx.Scene.AddChild(client);
        return client;
    }

    /// <summary>Asks the server to run a test routine; <see cref="RoutineReply"/> then has its answer.</summary>
    protected static int AskRoutine(ServerProcess server, string routine)
    {
        var mark = server.Lines.Count;
        server.Send($"{ServerRoutines.Command} {routine}");
        return mark;
    }

    /// <summary>The routine's result after <paramref name="mark"/> ("ok ..." or "failed ..."), or null while it hasn't answered.</summary>
    protected static string? RoutineReply(ServerProcess server, int mark, string routine) =>
        server.Lines.Skip(mark).FirstOrDefault(l => l.StartsWith($"{ServerRoutines.ReplyPrefix} {routine} ", StringComparison.Ordinal))
            ?[($"{ServerRoutines.ReplyPrefix} {routine} ").Length..];

    protected static string Tail(ServerProcess server) => string.Join(" | ", server.Lines.TakeLast(5));
}

/// <summary>A client connects to a town server, is welcomed, pings it, and the server counts one peer; the server then stops cleanly and is gone.</summary>
public sealed class OnlineConnectScenario : OnlineScenario
{
    private ServerProcess? _server;
    private ClientConnection? _client;
    private int _mark;

    public override string Name => "online_connect";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.At(1, ctx =>
            {
                _client = AddClient(ctx, "Client");
                _client.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect a client")
            .WaitUntil(1, "the client is welcomed", _ => _client!.Status is ConnectionStatus.Connected
                || (_client.Status is not ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_client.Status}: {_client.StatusText}") : false), NetSeconds)
            .Check(2, "the welcome names this client's peer id (above the server's 1)", _ => _client!.Welcome is { PeerId: > 1 })
            .Check(2, "a ping can be sent", _ => _client!.SendPing())
            .WaitUntil(2, "the ping's pong came back", _ => _client!.RoundTripTicks is not null, NetSeconds)
            .Check(3, "the round trip was measured from this client's own ping", _ => _client!.RoundTripTicks >= 0)
            .At(3, _ => _mark = AskRoutine(_server!, "peer_count"), "ask the server for its peer count")
            .WaitUntil(3, "the server answered", _ => RoutineReply(_server!, _mark, "peer_count") is not null, NetSeconds)
            .Check(4, "the server holds one peer and it has joined", _ => RoutineReply(_server!, _mark, "peer_count") == "ok 1 1")
            .Check(4, "the server logged the join", _ => _server!.LineWith("joined") is not null)
            .At(4, _ => _server!.Send("quit"), "tell the server to quit")
            .WaitUntil(4, "the server process exited", _ => !OS.IsProcessRunning(_server!.Pid), NetSeconds)
            .Check(5, "the server stopped cleanly (exit code 0)", _ => _server!.ExitCode == 0)
            .Check(5, "the server printed its stopped line", _ => _server!.Lines.Contains(TownServer.StoppedLine))
            .WaitUntil(5, "the client heard the server go", _ => _client!.Status is ConnectionStatus.Lost, NetSeconds)
            .Check(6, "the client got the shutdown goodbye", _ => _client!.Goodbye?.Reason == DisconnectReason.ServerShutdown)
            .Check(6, "no packet from the server was refused", _ => _client!.RefusedPackets == 0)
            .Check(6, "the server process is gone (OS.IsProcessRunning)", _ => !OS.IsProcessRunning(_server!.Pid) && ServerProcess.IsGone(_server.Pid))
            .End(6);
    }
}

/// <summary>A client of another protocol version and one of another data version are refused with the server's reasons and stay disconnected.</summary>
public sealed class OnlineVersionRefusedScenario : OnlineScenario
{
    private const string OtherData = "0000000000000000000000000000000000000000000000000000000000000000";
    private ServerProcess? _server;
    private ClientConnection? _protocol;
    private ClientConnection? _data;
    private int _mark;

    public override string Name => "online_version_refused";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.Check(1, "the other data version differs from this build's", _ => DataVersion.Current != OtherData)
            .At(1, ctx =>
            {
                _protocol = AddClient(ctx, "OtherProtocol");
                _protocol.ProtocolVersionOverride = OnlineProtocol.Version + 1;
                _protocol.ConnectTo("127.0.0.1", _server!.Port);
                _data = AddClient(ctx, "OtherData");
                _data.DataVersionOverride = OtherData;
                _data.ConnectTo("127.0.0.1", _server.Port);
            }, "connect two clients of other versions")
            .WaitUntil(1, "both clients got an answer", _ => _protocol!.Status != ConnectionStatus.Connecting && _data!.Status != ConnectionStatus.Connecting, NetSeconds)
            .Check(2, "the other protocol was refused", _ => _protocol!.Status == ConnectionStatus.Refused)
            .Check(2, "its refusal names the protocol and both versions", _ => _protocol!.Refusal is { Reason: HandshakeRefusal.ProtocolVersion } r
                && r.ServerProtocolVersion == OnlineProtocol.Version && r.ClientProtocolVersion == OnlineProtocol.Version + 1)
            .Check(2, "the other data was refused", _ => _data!.Status == ConnectionStatus.Refused)
            .Check(2, "its refusal names the data version and both values", _ => _data!.Refusal is { Reason: HandshakeRefusal.DataVersion } r
                && r.ServerDataVersion == DataVersion.Current && r.ClientDataVersion == OtherData)
            .Check(2, "both have a reason to show", _ => _protocol!.StatusText.Length > 0 && _data!.StatusText.Length > 0)
            .At(2, _ => _mark = AskRoutine(_server!, "peer_count"), "ask the server for its peer count")
            .WaitUntil(2, "the server closed both connections", _ =>
            {
                var reply = RoutineReply(_server!, _mark, "peer_count");
                if (reply is null) return false;
                if (reply == "ok 0 0") return true;
                _mark = AskRoutine(_server!, "peer_count");
                return false;
            }, NetSeconds)
            .Check(3, "the refused clients are still refused, not joined", _ => _protocol!.Status == ConnectionStatus.Refused && _data!.Status == ConnectionStatus.Refused)
            .Check(3, "a refused client can't ping", _ => !_protocol!.SendPing() && !_data!.SendPing())
            .Check(3, "the server never welcomed either", _ => _protocol!.Welcome is null && _data!.Welcome is null && _server!.LineWith("joined") is null)
            // The refusal log prints at most one line a second, so the second refusal may only be counted.
            .Check(3, "the server logged a version refusal", _ => _server!.LineWith("WrongProtocolVersion") is not null || _server.LineWith("WrongDataVersion") is not null)
            .End(3);
    }
}

/// <summary>
/// A configuration with no backend address and the memory store starts; a second server on its port stops with a
/// message naming the port instead of hanging.
/// </summary>
public sealed class OnlinePortTakenScenario : OnlineScenario
{
    private ServerProcess? _first;
    private ServerProcess? _second;

    public override string Name => "online_port_taken";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _first = p, """{ "port": {port}, "store": "memory" }""");
        s.Check(1, "the first server runs with the memory store and no backend", _ =>
                _first!.LineWith("store: memory") is not null && _first.LineWith("no backend_url") is not null)
            .At(1, _ =>
            {
                _second = ServerProcess.StartTown(MemoryConfig, out var error, _first!.Port);
                if (_second is null) ScenarioContext.SetupError(error ?? "the second server did not start");
            }, "start a second server on the same port")
            .WaitUntil(1, "the second server stopped", _ => !_second!.Running, BootSeconds)
            .Check(2, "it stopped with an error exit code", _ => _second!.ExitCode == 1)
            .Check(2, "its message names the port", _ => _second!.LineWith($"cannot start: port {_first!.Port}") is not null)
            .Check(2, "it never printed the ready line", _ => !_second!.Ready)
            .Check(2, "the first server still runs", _ => _first!.Running)
            .End(2);
    }
}

/// <summary>
/// A server stops on its own when its parent process exits (so a test run that is killed leaves none behind), and on
/// Linux on SIGTERM. Ctrl+C and the console closing on Windows are the PR's manual check (a child here has no console).
/// </summary>
public sealed class OnlineServerStopScenario : OnlineScenario
{
    private int _parentPid = -1;
    private ServerProcess? _orphan;
    private ServerProcess? _signalled;

    public override string Name => "online_server_stop";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _ =>
            {
                // A stand-in parent that only waits: killing it plays a test run killed from outside.
                _parentPid = OperatingSystem.IsWindows()
                    ? OS.CreateProcess("C:/Windows/System32/waitfor.exe", ["/t", "300", "AshgateScenarioNeverSignalled"])
                    : OS.CreateProcess("sleep", ["300"]);
                if (_parentPid <= 0) ScenarioContext.SetupError("could not start the stand-in parent");
                ScenarioChildren.AddOther(_parentPid, "stand-in parent");
                _orphan = ServerProcess.StartTown(MemoryConfig, out var error, parentPid: _parentPid);
                if (_orphan is null) ScenarioContext.SetupError(error ?? "the server did not start");
            }, "start a server whose parent is a stand-in process")
            .WaitUntil(0, "the server is ready", _ => _orphan!.Ready || (!_orphan.Running ? throw new ScenarioSetupError(Tail(_orphan)) : false), BootSeconds, setup: true)
            .At(1, _ => OS.Kill(_parentPid), "kill the stand-in parent")
            .WaitUntil(1, "the server exited", _ => !_orphan!.Running, NetSeconds)
            .Check(2, "it stopped cleanly because its parent exited", _ => _orphan!.ExitCode == 0
                && _orphan.LineWith($"stopping (parent process {_parentPid} exited)") is not null && _orphan.Lines.Contains(TownServer.StoppedLine));

        if (OperatingSystem.IsWindows())
        {
            s.At(2, ctx => ctx.Log("SIGTERM is checked on Linux (CI); on Windows Ctrl+C and the console closing are the PR's manual check")).End(2);
            return;
        }
        StartServer(s, 3, p => _signalled = p);
        s.At(4, _ => OS.Execute("kill", ["-TERM", _signalled!.Pid.ToString()]), "send SIGTERM")
            .WaitUntil(4, "the server exited", _ => !_signalled!.Running, NetSeconds)
            .Check(5, "it stopped cleanly on SIGTERM", _ => _signalled!.ExitCode == 0
                && _signalled.LineWith("stopping (SIGTERM)") is not null && _signalled.Lines.Contains(TownServer.StoppedLine))
            .End(5);
    }
}

/// <summary>Harness self-test: a scenario that fails while its server runs still stops the server (the runner reports it stopped, never left running).</summary>
public sealed class SelfTestOnlineCleanupScenario : OnlineScenario
{
    private ServerProcess? _server;

    public override string Name => "selftest_online_cleanup";
    public override bool ExpectFailure => true;

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.Check(1, "the server is running", _ => _server!.Running)
            .Check(1, "deliberate failure while the server runs (expected)", _ => false)
            .End(1);
    }
}
#endif
