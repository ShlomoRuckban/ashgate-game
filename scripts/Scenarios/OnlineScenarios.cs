#if DEBUG
using System;
using System.Linq;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Steam;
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

    /// <summary>
    /// A server's boot, with several other Godot runs on the PC (estimate: about 5 s alone); kept so a scenario's
    /// boot and two network waits stay under <c>run-scenarios.sh</c>'s 120 s timeout, a slower boot being a setup ERROR.
    /// </summary>
    protected const double BootSeconds = 45;

    /// <summary>Anything over a localhost connection.</summary>
    protected const double NetSeconds = 20;

    protected const string MemoryConfig = """{ "port": {port}, "store": "memory" }""";

    /// <summary>
    /// Starts a server (on <paramref name="port"/>, or a free one) and waits for its ready line; a server that doesn't start is a
    /// setup ERROR.
    /// </summary>
    protected static void StartServer(ScenarioScript s, int frame, Action<ServerProcess> keep, string config = MemoryConfig, int? port = null)
    {
        ServerProcess? server = null;
        s.At(frame, _ =>
        {
            server = ServerProcess.StartTown(config, out var error, port);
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

    /// <summary>
    /// Waits until the routine answers <paramref name="expected"/>, asking again after each other answer (the server's
    /// state is still changing). Fails with the last answer after <paramref name="seconds"/>.
    /// </summary>
    protected static Func<ScenarioContext, bool> RoutineBecomes(Func<ServerProcess> server, string routine, string expected, Action? each = null)
    {
        var mark = -1;
        return _ =>
        {
            each?.Invoke();
            var s = server();
            if (!s.Running) throw new ScenarioFailure($"the server exited with code {s.ExitCode}; last lines: {Tail(s)}");
            if (mark < 0) mark = AskRoutine(s, routine);
            var reply = RoutineReply(s, mark, routine);
            if (reply is null) return false;
            if (reply == expected) return true;
            mark = AskRoutine(s, routine);
            return false;
        };
    }

    /// <summary>The routine's last answer, for a failure message.</summary>
    protected static string LastReply(ServerProcess server, string routine) =>
        server.Lines.LastOrDefault(l => l.StartsWith($"{ServerRoutines.ReplyPrefix} {routine} ", StringComparison.Ordinal)) ?? "(none)";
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
            .Check(2, "the server didn't start Steam, for the server-run reason", _ =>
                _server!.LineWith($"{SteamHost.NotAvailableText} ({SteamHost.ServerRunReason})") is not null)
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
            .Check(3, "both sides logged their data version, file count and file digests; the client names the version its hello carried", ctx =>
            {
                var described = $"data version {DataVersion.Current} ({DataVersion.FileCount} files): ";
                var server = _server!.LineWith($"this server's {described}");
                return server is not null && server.Contains(" hit_feedback.tres=", StringComparison.Ordinal)
                    && ctx.LoggedContaining($"this client's data version {OtherData} ({DataVersion.FileCount} files): ") == 1;
            })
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
                // Godot's ENet logs this engine error itself when the port can't be opened; the server then stops with its own message.
                _second.ExpectedEngineError = "Couldn't create an ENet host.";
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
/// A short IPv4 form such as "127.1", which .NET parses but Godot's bind refuses (and then binds every address),
/// stops the start with a message naming <c>bind_address</c>, before anything listens.
/// </summary>
public sealed class OnlineBindShorthandRefusedScenario : OnlineScenario
{
    private ServerProcess? _server;

    public override string Name => "online_bind_shorthand_refused";

    public override void Build(ScenarioScript s) => s
        .At(0, _ =>
        {
            _server = ServerProcess.StartTown("""{ "port": {port}, "bind_address": "127.1", "store": "memory" }""", out var error);
            if (_server is null) ScenarioContext.SetupError(error ?? "the server did not start");
        }, "start a server with bind_address \"127.1\"")
        .WaitUntil(0, "the server stopped", _ => !_server!.Running, BootSeconds)
        .Check(1, "it stopped with an error exit code", _ => _server!.ExitCode == 1)
        .Check(1, "its message names bind_address", _ => _server!.LineWith("cannot start:") is { } line && line.Contains("bind_address '127.1'"))
        .Check(1, "it never printed the ready line", _ => !_server!.Ready)
        .End(1);
}

/// <summary>
/// A server stops on its own when its parent process exits (so a test run that is killed leaves none behind), and on
/// Linux on SIGTERM. Ctrl+C on Windows is the PR's manual check (a child here has no console). Both servers boot
/// together, so the scenario's worst case is one boot and two network waits.
/// </summary>
public sealed class OnlineServerStopScenario : OnlineScenario
{
    private int _parentPid = -1;
    private ServerProcess? _orphan;
    private ServerProcess? _signalled;

    public override string Name => "online_server_stop";

    public override void Build(ScenarioScript s)
    {
        var linux = !OperatingSystem.IsWindows();
        s.At(0, _ =>
            {
                // A stand-in parent that only waits: killing it plays a test run killed from outside.
                _parentPid = linux
                    ? OS.CreateProcess("sleep", ["300"])
                    : OS.CreateProcess("C:/Windows/System32/waitfor.exe", ["/t", "300", "AshgateScenarioNeverSignalled"]);
                if (_parentPid <= 0) ScenarioContext.SetupError("could not start the stand-in parent");
                ScenarioChildren.AddOther(_parentPid, "stand-in parent");
                _orphan = ServerProcess.StartTown(MemoryConfig, out var error, parentPid: _parentPid);
                if (_orphan is null) ScenarioContext.SetupError(error ?? "the server did not start");
                if (!linux) return;
                _signalled = ServerProcess.StartTown(MemoryConfig, out error);
                if (_signalled is null) ScenarioContext.SetupError(error ?? "the second server did not start");
            }, linux ? "start a server whose parent is a stand-in process, and one to signal" : "start a server whose parent is a stand-in process")
            .WaitUntil(0, "the servers are ready", _ =>
            {
                foreach (var p in new[] { _orphan, _signalled })
                    if (p is { Ready: false, Running: false }) throw new ScenarioSetupError($"a server exited before it was ready: {Tail(p)}");
                return _orphan!.Ready && (_signalled?.Ready ?? true);
            }, BootSeconds, setup: true)
            .At(1, _ =>
            {
                ScenarioChildren.Kill(_parentPid);
                if (linux) OS.Execute("kill", ["-TERM", _signalled!.Pid.ToString()]);
            }, linux ? "kill the stand-in parent and send SIGTERM to the other server" : "kill the stand-in parent")
            .WaitUntil(1, "the servers exited", _ => !_orphan!.Running && !(_signalled?.Running ?? false), NetSeconds)
            .Check(2, "it stopped cleanly because its parent exited", _ => _orphan!.ExitCode == 0
                && _orphan.LineWith($"stopping (parent process {_parentPid} exited)") is not null && _orphan.Lines.Contains(TownServer.StoppedLine));
        if (linux)
            s.Check(2, "the other stopped cleanly on SIGTERM", _ => _signalled!.ExitCode == 0
                && _signalled.LineWith("stopping (SIGTERM)") is not null && _signalled.Lines.Contains(TownServer.StoppedLine));
        else
            s.At(2, ctx => ctx.Log("SIGTERM is checked on Linux (CI); on Windows Ctrl+C is the PR's manual check"));
        s.End(2);
    }
}

/// <summary>
/// A raw ENet client (no hello, not this game's client) floods the server with junk: bytes another multiplayer layer
/// would treat as its own commands ([3], [7]; [7] is now also a player request sent before the hello), unknown kinds,
/// and pings on the wrong channel or delivery. Every reliable packet is refused, the reliable channel-2 pings as
/// <see cref="RefusalReason.WrongChannel"/>, and unreliable pings are refused the same way (ENet doesn't promise they
/// arrive, so at least one must). The refusals go through the throttled log, the engine logs no error, the silent
/// client is force-closed with nothing left behind, and a normal client is still welcomed.
/// </summary>
public sealed class OnlineRawCommandFloodScenario : OnlineScenario
{
    private const int Junk = 400;
    private const int ReliablePings = 20;
    /// <summary>Unreliable pings sent at most, one per frame until one is refused (ENet's lowest throttle still lets 1 in 32 out).</summary>
    private const int UnreliablePingCap = 200;
    private ServerProcess? _server;
    private ENetMultiplayerPeer? _raw;
    private bool _rawPolling = true;
    private ClientConnection? _client;
    private byte[] _ping = [];
    private int _unreliableSent;
    private int _refusedMark = -1;
    private bool _askedAfterTimeout;
    private bool _timedOut;

    public override string Name => "online_raw_command_flood";

    // The silent client is timed out, then force-closed when it never acknowledges the goodbye. The handshake timeout
    // (4 s) leaves the two flood steps time and must end before ENet's own peer timeout (at least 5 s after the client
    // goes silent) closes the connection without a refusal (measured with 10 s).
    private const string Config = """{ "port": {port}, "store": "memory", "handshake_timeout_ticks": 240, "leaving_timeout_ticks": 30 }""";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p, Config);
        s.At(1, ctx =>
            {
                _raw = new ENetMultiplayerPeer();
                if (_raw.CreateClient("127.0.0.1", _server!.Port) != Error.Ok) ScenarioContext.SetupError("the raw client could not be created");
                MessageCodec.TryEncode(new Ping(1, 0), out var ping, out _);
                _ping = ping;
            }, "connect a raw ENet client")
            .WaitUntil(1, "the raw client is connected", _ =>
            {
                PollRaw();
                return _raw!.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected;
            }, NetSeconds, setup: true)
            .At(2, _ =>
            {
                _raw!.SetTargetPeer(1);
                _raw.TransferChannel = 0;
                _raw.TransferMode = MultiplayerPeer.TransferModeEnum.Reliable;
                for (var i = 0; i < Junk / 4; i++)
                {
                    _raw.PutPacket([3]);
                    _raw.PutPacket([7]);
                    _raw.PutPacket([0, 1, 2]);
                    _raw.PutPacket([7, 1, 0, 0, 0, 0]);
                }
                // A real kind sent another way than its kind is (reliable on channel 0): reliable on channel 2.
                _raw.TransferChannel = 2;
                for (var i = 0; i < ReliablePings; i++) _raw.PutPacket(_ping);
            }, $"send {Junk} reliable junk packets and {ReliablePings} reliable pings on channel 2")
            .WaitUntil(2, $"the server refused all {Junk + ReliablePings} packets, the {ReliablePings} pings as WrongChannel", _ => ReliablePacketsRefused(), NetSeconds)
            .At(3, _ =>
            {
                _raw!.TransferChannel = 0;
                _raw.TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable;
            }, "switch the raw client to unreliable on channel 0")
            .WaitUntil(3, "an unreliable ping was refused as WrongChannel, and nothing else was refused", _ => UnreliablePingRefused(), NetSeconds)
            // From here the raw client is silent: it never acknowledges the server's goodbye.
            .At(4, _ => _rawPolling = false, "stop the raw client")
            .Check(4, "the server logged no engine error", _ => !_server!.Lines.Any(l => l.Contains("ERROR:")))
            .Check(4, "the refusals went through the throttled log (a few lines, not one per packet)", _ =>
            {
                var lines = _server!.Lines.Count(l => l.Contains("[online] refused"));
                return lines is >= 1 and <= 10 ? true : throw new ScenarioFailure($"{lines} refusal lines");
            })
            .WaitUntil(4, "the silent client was timed out, force-closed and forgotten", RoutineBecomes(() => _server!, "leftovers", "ok 0 0 0"), NetSeconds)
            .Check(5, "it was force-closed (the raw client never heard the disconnect)", _ => _raw!.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Connected)
            .Check(5, "the server logged the handshake timeout or the leaving timeout", _ =>
                _server!.LineWith("HandshakeTimeout") is not null || _server.LineWith("LeavingTimeout") is not null
                    ? true
                    : throw new ScenarioFailure($"refusal lines: {string.Join(" | ", _server.Lines.Where(l => l.Contains("[online]") && !l.Contains("[online] data trace:")))}"))
            .At(5, ctx =>
            {
                _client = AddClient(ctx, "Client");
                _client.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect a normal client")
            .WaitUntil(5, "the normal client is welcomed", _ => _client!.Status is ConnectionStatus.Connected
                || (_client.Status is not ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_client.Status}: {_client.StatusText}") : false), NetSeconds)
            .Check(6, "still no engine error on the server", _ => !_server!.Lines.Any(l => l.Contains("ERROR:")))
            .At(6, _ =>
            {
                _raw!.Close();
                _client!.Quit();
            }, "close both clients")
            .End(6);
    }

    /// <summary>True once the server has refused exactly the reliable packets; more, or other counts once the handshake timeout ends the flood, fail.</summary>
    private bool ReliablePacketsRefused()
    {
        if (NextCounts() is not { } counts) return false;
        var (packets, wrong, final) = counts;
        if (packets == Junk + ReliablePings && wrong == ReliablePings)
        {
            if (final) ScenarioContext.SetupError("the handshake timeout ended the flood before the scenario saw the count");
            return true;
        }
        if (final || packets > Junk + ReliablePings || wrong > ReliablePings)
            throw new ScenarioFailure($"the server refused {packets} packets, {wrong} as WrongChannel{(final ? ", final (the handshake timeout ended the flood)" : "")}; "
                + $"expected {Junk + ReliablePings}, {ReliablePings}");
        return false;
    }

    /// <summary>
    /// Sends one unreliable ping per frame up to the cap; true once the server has refused one more as WrongChannel and
    /// nothing else. Another refusal, more than were sent, or none once the handshake timeout ends the flood fails.
    /// </summary>
    private bool UnreliablePingRefused()
    {
        if (!_timedOut && _unreliableSent < UnreliablePingCap)
        {
            _raw!.PutPacket(_ping);
            _unreliableSent++;
        }
        if (NextCounts() is not { } counts) return false;
        var (packets, wrong, final) = counts;
        var newWrong = wrong - ReliablePings;
        if (packets - (Junk + ReliablePings) != newWrong)
            throw new ScenarioFailure($"the server refused {packets} packets, {wrong} as WrongChannel: something other than the unreliable pings was refused");
        if (newWrong > _unreliableSent) throw new ScenarioFailure($"{newWrong} unreliable pings refused, only {_unreliableSent} sent");
        if (final)
        {
            if (newWrong == 0) throw new ScenarioFailure($"none of {_unreliableSent} unreliable pings was refused before the handshake timeout ended the flood");
            ScenarioContext.SetupError("the handshake timeout ended the flood before the scenario saw the count");
        }
        return newWrong >= 1;
    }

    /// <summary>
    /// Polls the raw client and asks the server's <c>refused</c> routine again after each answer. Returns the packets
    /// refused (connection timeouts left out), those refused as WrongChannel, and whether the answer was asked after the
    /// server's handshake timeout goodbye (its counts are then final); null between answers.
    /// </summary>
    private (long Packets, long Wrong, bool Final)? NextCounts()
    {
        PollRaw();
        while (_raw!.GetAvailablePacketCount() > 0)
        {
            var packet = _raw.GetPacket();
            if (MessageCodec.Decode(packet).Message is Disconnect { Reason: DisconnectReason.HandshakeTimeout }) _timedOut = true;
            else throw new ScenarioFailure($"the server sent the raw client a packet of kind {(packet.Length > 0 ? packet[0] : -1)}");
        }
        if (!_server!.Running) throw new ScenarioFailure($"the server exited with code {_server.ExitCode}; last lines: {Tail(_server)}");
        if (_refusedMark < 0)
        {
            _refusedMark = AskRoutine(_server!, "refused");
            _askedAfterTimeout = _timedOut;
        }
        if (RoutineReply(_server!, _refusedMark, "refused") is not { } reply) return null;
        _refusedMark = -1;
        var n = reply.Split(' ');
        if (n.Length != 4 || n[0] != "ok" || !long.TryParse(n[1], out var total) || !long.TryParse(n[2], out var wrong) || !long.TryParse(n[3], out var timeouts))
            throw new ScenarioFailure($"unexpected answer '{reply}'");
        return (total - timeouts, wrong, _askedAfterTimeout);
    }

    private void PollRaw()
    {
        // Polling a closed peer logs an engine error, so only an open one is polled.
        if (_rawPolling && _raw is not null && _raw.GetConnectionStatus() != MultiplayerPeer.ConnectionStatus.Disconnected) _raw.Poll();
    }
}

/// <summary>
/// A server with room for one player turns a second client away: the second hears "server full" before any welcome,
/// which is a refusal (not a lost connection), and the server still holds one joined peer.
/// </summary>
public sealed class OnlineServerFullScenario : OnlineScenario
{
    private ServerProcess? _server;
    private ClientConnection? _first;
    private ClientConnection? _second;

    public override string Name => "online_server_full";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p, """{ "port": {port}, "store": "memory", "max_peers": 1 }""");
        s.At(1, ctx =>
            {
                _first = AddClient(ctx, "First");
                _first.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect the first client")
            .WaitUntil(1, "the first client is welcomed", _ => _first!.Status is ConnectionStatus.Connected
                || (_first.Status is not ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_first.Status}: {_first.StatusText}") : false), NetSeconds)
            .At(2, ctx =>
            {
                _second = AddClient(ctx, "Second");
                _second.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect a second client")
            .WaitUntil(2, "the second client got an answer", _ => _second!.Status is not ConnectionStatus.Connecting, NetSeconds)
            .Check(3, "the second was turned away with server full", _ => _second!.Goodbye?.Reason == DisconnectReason.ServerFull
                ? true
                : throw new ScenarioFailure($"status {_second.Status}, goodbye {_second.Goodbye?.Reason.ToString() ?? "none"}"))
            .Check(3, "its status is refused, not lost", _ => _second!.Status == ConnectionStatus.Refused)
            .Check(3, "it has a reason to show", _ => _second!.StatusText.Length > 0)
            .Check(3, "it was never welcomed", _ => _second!.Welcome is null)
            .WaitUntil(3, "the server holds one joined peer", RoutineBecomes(() => _server!, "peer_count", "ok 1 1"), NetSeconds)
            .WaitUntil(4, "the second client's connection closed", _ => _second!.Status != ConnectionStatus.Refused || !_second.IsPhysicsProcessing(), NetSeconds)
            .Check(5, "after the close it is still refused, not lost", _ => _second!.Status == ConnectionStatus.Refused)
            .Check(5, "the first client is still connected", _ => _first!.Status == ConnectionStatus.Connected)
            .At(5, _ => _first!.Quit(), "the first client quits")
            .End(5);
    }
}

/// <summary>
/// A client that quits while it is still connecting never joins: after the time a late connect would take, the server
/// holds no peer, the client is still closed, and a server with room for one player welcomes the next client.
/// </summary>
public sealed class OnlineQuitWhileConnectingScenario : OnlineScenario
{
    /// <summary>Longer than a localhost connect and hello take (estimate, unmeasured: well under 1 s).</summary>
    private const ulong LateConnectMs = 2000;
    private ServerProcess? _server;
    private ClientConnection? _quitter;
    private ClientConnection? _next;
    private ulong _quitMs;

    public override string Name => "online_quit_while_connecting";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p, """{ "port": {port}, "store": "memory", "max_peers": 1 }""");
        s.At(1, ctx =>
            {
                _quitter = AddClient(ctx, "Quitter");
                _quitter.ConnectTo("127.0.0.1", _server!.Port);
                _quitter.Quit();
                _quitMs = Time.GetTicksMsec();
            }, "connect a client and quit in the same step")
            .Check(1, "the client is closed", _ => _quitter!.Status == ConnectionStatus.Closed)
            // Real time: the absence of a late join can only be seen after the time it would take.
            .WaitUntil(1, "a late connect had time to land", _ => Time.GetTicksMsec() - _quitMs >= LateConnectMs, NetSeconds)
            .WaitUntil(2, "the server holds no peer", RoutineBecomes(() => _server!, "peer_count", "ok 0 0"), NetSeconds)
            .Check(3, "the server never welcomed the quitter", _ => _quitter!.Welcome is null && _server!.LineWith("joined") is null)
            .Check(3, "the quitter is still closed", _ => _quitter!.Status == ConnectionStatus.Closed
                ? true
                : throw new ScenarioFailure($"status {_quitter.Status}: {_quitter.StatusText}"))
            .At(3, ctx =>
            {
                _next = AddClient(ctx, "Next");
                _next.ConnectTo("127.0.0.1", _server!.Port);
            }, "connect the next client")
            .WaitUntil(3, "the next client is welcomed", _ => _next!.Status is ConnectionStatus.Connected
                || (_next.Status is not ConnectionStatus.Connecting
                    ? throw new ScenarioFailure($"status {_next.Status}: {_next.StatusText}, goodbye {_next.Goodbye?.Reason.ToString() ?? "none"}")
                    : false), NetSeconds)
            .At(4, _ => _next!.Quit(), "the next client quits")
            .End(4);
    }
}

/// <summary>Harness self-test: a scenario that fails while its server runs still stops the server (the runner reports it stopped, never left running).</summary>
public sealed class SelfTestOnlineCleanupScenario : OnlineScenario
{
    private ServerProcess? _server;

    public override string Name => "selftest_online_cleanup";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "check failed: deliberate failure while the server runs (expected)";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.Check(1, "the server is running", _ => _server!.Running)
            .Check(1, "deliberate failure while the server runs (expected)", _ => false)
            .End(1);
    }
}
/// <summary>
/// Expected to fail: the server logs one engine error on request and the scenario otherwise passes, so only the
/// harness's check on server errors can fail it.
/// </summary>
public sealed class SelftestOnlineServerErrorScenario : OnlineScenario
{
    private ServerProcess? _server;
    private int _mark;

    public override string Name => "selftest_online_server_error";
    public override bool ExpectFailure => true;
    public override string ExpectedFailDetail => "[server] engine error logged on request";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.At(1, _ => _mark = AskRoutine(_server!, "engine_error"), "ask the server to log an engine error")
            .WaitUntil(1, "the server answered", _ => RoutineReply(_server!, _mark, "engine_error") is not null, NetSeconds)
            .End(3);
    }
}
#endif
