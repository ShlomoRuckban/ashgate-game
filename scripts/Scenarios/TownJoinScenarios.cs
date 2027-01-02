#if DEBUG
using System;
using System.Linq;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Online.Sessions;
using Ashgate.Online.Town;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// The town's joins over the network, against a server child with the in-memory store: characters and sessions are seeded
/// through the server's <c>seed</c> routine, and a client connection sends the join itself (the game's Enter world comes later).
/// </summary>
public abstract class TownJoinScenario : OnlineScenario
{
    protected ServerProcess? Server;

    /// <summary>Starts the server (on <paramref name="port"/>, or a free one) and waits until it takes joins (its item ids started).</summary>
    protected void StartTown(ScenarioScript s, int frame, string config = MemoryConfig, int? port = null)
    {
        StartServer(s, frame, p => Server = p, config, port);
        s.WaitUntil(frame, "the town takes joins", RoutineBecomes(() => Server!, "joins_ready", "ok yes"), NetSeconds, setup: true);
    }

    /// <summary>
    /// Seeds a character and its account's session; <paramref name="keep"/> gets the character id. <paramref name="skills"/>
    /// ("id:rank,..."), <paramref name="bar"/> ("slot:id,..."), <paramref name="extra"/> (bag stacks after the gear,
    /// "definition:count,...") and <paramref name="chests"/> (one pending chest per "definition:count") are stored as given; "-" stores none.
    /// </summary>
    protected void Seed(ScenarioScript s, int frame, string account, string token, string name, int level, int items, Action<Guid> keep,
        string skills = "-", string bar = "-", string extra = "-", string chests = "-")
    {
        var mark = -1;
        s.At(frame, _ => mark = AskRoutine(Server!, $"seed {account} {token} {name} {level} {items} {skills} {bar} {extra} {chests}"), $"seed {name}")
            .WaitUntil(frame, $"{name} is seeded", _ =>
            {
                if (RoutineReply(Server!, mark, "seed") is not { } reply) return false;
                var parts = reply.Split(' ');
                if (parts.Length != 3 || parts[0] != "ok" || !Guid.TryParse(parts[2], out var id))
                    throw new ScenarioSetupError($"seed answered '{reply}'");
                keep(id);
                return true;
            }, NetSeconds, setup: true);
    }

    /// <summary>Adds a client and waits for the server's welcome.</summary>
    protected void Connect(ScenarioScript s, int frame, string name, Action<ClientConnection> keep)
    {
        ClientConnection? client = null;
        s.At(frame, ctx =>
            {
                client = AddClient(ctx, name);
                keep(client);
                client.ConnectTo("127.0.0.1", Server!.Port);
            }, $"connect {name}")
            .WaitUntil(frame, $"{name} is welcomed", _ => client!.Status == ConnectionStatus.Connected
                || (client.Status != ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {client.Status}: {client.StatusText}") : false), NetSeconds);
    }

    /// <summary>Sends the join and waits for the town's answer.</summary>
    protected static void Join(ScenarioScript s, int frame, Func<ClientConnection> client, string token, Func<Guid> character)
    {
        s.Check(frame, "the join is sent", _ => client().SendJoin(token, character()))
            .WaitUntil(frame, "the town answered the join", _ => client().JoinResult is not null, NetSeconds);
    }

    /// <summary>
    /// Asks the routine <paramref name="command"/> (built when the step runs) until its answer passes <paramref name="accept"/>,
    /// asking again after each other answer, for up to <paramref name="seconds"/> of real time.
    /// </summary>
    protected ScenarioScript WaitRoutine(ScenarioScript s, int frame, Func<string> command, Func<string, bool> accept, string description,
        double seconds = NetSeconds)
    {
        var mark = -1;
        return s.WaitUntil(frame, description, _ =>
        {
            var server = Server!;
            if (!server.Running) throw new ScenarioFailure($"the server exited with code {server.ExitCode}; last lines: {Tail(server)}");
            var text = command();
            var name = text.Split(' ')[0];
            if (mark < 0) mark = AskRoutine(server, text);
            if (RoutineReply(server, mark, name) is not { } reply) return false;
            if (accept(reply)) return true;
            mark = AskRoutine(server, text);
            return false;
        }, seconds);
    }

    protected ScenarioScript WaitLeases(ScenarioScript s, int frame, string expected, string description) =>
        WaitRoutine(s, frame, () => "leases", r => r == "ok " + expected, $"{description} (leases {expected})");
}

/// <summary>
/// A client joins as a level 7 character holding two items: the town answers with the player id, character and name, then
/// the player's own item and skill state (level 7, the two items), and holds one online lease. The server booted without
/// the login screen. A second join on the joined connection isn't sent.
/// </summary>
public sealed class TownJoinServerScenario : TownJoinScenario
{
    private const string Token = "token_town_join_ann";
    private Guid _hero;
    private ClientConnection? _client;

    public override string Name => "town_join_server";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        s.WaitUntil(1, "the server boot skipped the login screen", _ => Server!.LineWith(LoginScreen.ServerSkipLine) is not null, NetSeconds)
            .Check(1, "the server's login screen never got ready", _ => Server!.LineWith("login screen ready") is null);
        Seed(s, 1, "ann", Token, "Hero", 7, 2, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        Join(s, 3, () => _client!, Token, () => _hero);
        s.Check(4, "a second join on the same connection isn't sent", _ => !_client!.SendJoin(Token, _hero))
            .Check(4, "joined as Hero with a server player id", _ => _client!.JoinResult is { Joined: true, PlayerId: >= 1, CharacterName: "Hero" } r && r.CharacterId == _hero)
            .WaitUntil(4, "the player's item and skill state came", _ => _client!.OwnItems is not null && _client.OwnSkills is not null, NetSeconds)
            .Check(5, "the skill state says level 7", _ => _client!.OwnSkills!.Level == 7)
            .Check(5, "the item state lists the two items and no chest", _ => _client!.OwnItems!.Bag.Count == 2 && _client.OwnItems.ChestCount == 0)
            .Check(5, "the client is still connected", _ => _client!.Status == ConnectionStatus.Connected)
            .WaitUntil(5, "the server logged the town join", _ => Server!.LineWith("joined the town as player") is not null, NetSeconds)
            .At(5, _ => _client!.SendJoinAgainForTest(Token, _hero), "send a second join on the joined connection anyway")
            .WaitUntil(5, "the client heard the town's refusal of it", _ => _client!.IgnoredJoinAnswers == 1, NetSeconds)
            .WaitUntil(6, "the town refused it and kept the connection", _ => Server!.LineWith("join refused (AlreadyJoining), connection kept") is not null, NetSeconds)
            .Check(6, "the client ignored it: still joined as Hero and connected", _ => _client!.JoinResult is { Joined: true, CharacterName: "Hero" }
                && _client.Status == ConnectionStatus.Connected);
        WaitLeases(s, 6, "1 0 0 0 0", "the town holds one online lease");
        WaitRoutine(s, 7, () => $"reads {_hero}", r => r == "ok 3", "the character was read once (its three parts)");
        s.End(8);
    }
}

/// <summary>
/// A second join sent right behind the first, while the town still checks the first: the town refuses the second with
/// <see cref="JoinRefusal.AlreadyJoining"/> before it answers the first, and the client never takes that refusal as its answer.
/// </summary>
public sealed class TownJoinExtraBeforeAnswerScenario : TownJoinScenario
{
    private const string Token = "token_town_extra_ann";
    private Guid _hero;
    private ClientConnection? _client;
    private bool _sawRefusal;

    public override string Name => "town_join_extra_before_answer";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "ann", Token, "Eager", 3, 0, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        WaitRoutine(s, 2, () => "hold_checks", r => r == "ok holding", "the town's join checks wait");
        s.Check(3, "the join is sent", _ => _client!.SendJoin(Token, _hero))
            .At(3, _ => _client!.SendJoinAgainForTest(Token, _hero), "send a second join right behind it")
            .WaitUntil(3, "the server refused the second join and kept the connection", _ =>
                Server!.LineWith("join refused (AlreadyJoining), connection kept") is not null, NetSeconds)
            .WaitUntil(3, "the client heard the refusal and holds no join answer yet", _ =>
                _client!.IgnoredJoinAnswers == 1 && _client.JoinResult is null, NetSeconds);
        WaitRoutine(s, 3, () => "release_checks", r => r == "ok released", "the join checks answer");
        s.WaitUntil(4, "the client heard both answers", _ =>
            {
                if (_client!.JoinResult is { Joined: false }) _sawRefusal = true;
                return _client.JoinResult is { Joined: true } && _client.IgnoredJoinAnswers == 1;
            }, NetSeconds)
            .WaitUntil(4, "the server logged the join", _ => Server!.LineWith("joined the town as player") is not null, NetSeconds)
            .Check(5, "the town refused the second join before it answered the first", _ =>
                Server!.Lines.ToList() is var lines
                && lines.FindIndex(l => l.Contains("join refused (AlreadyJoining)", StringComparison.Ordinal))
                    < lines.FindIndex(l => l.Contains("joined the town as player", StringComparison.Ordinal)))
            .Check(5, "the client never held the refusal as its join answer", _ => !_sawRefusal)
            .Check(5, "the client is joined as Eager and connected", _ =>
                _client!.JoinResult is { Joined: true, CharacterName: "Eager" } && _client.Status == ConnectionStatus.Connected);
        WaitLeases(s, 5, "1 0 0 0 0", "the town holds one online lease");
        s.End(6);
    }
}

/// <summary>
/// A join for another account's character is refused (the check faked like the backend's) with nothing read, the server
/// closes the connection, and the town hears that close: no lease, no join pending and no connection it still waits for.
/// </summary>
public sealed class TownJoinOtherAccountScenario : TownJoinScenario
{
    private const string AnnToken = "token_town_other_ann";
    private const string BobToken = "token_town_other_bob";
    private Guid _hers;
    private Guid _mine;
    private ClientConnection? _client;

    public override string Name => "town_join_other_account";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "ann", AnnToken, "Hers", 5, 1, id => _hers = id);
        Seed(s, 1, "bob", BobToken, "Mine", 5, 1, id => _mine = id);
        Connect(s, 2, "Bob", c => _client = c);
        Join(s, 3, () => _client!, BobToken, () => _hers);
        s.Check(4, "refused: not the account's character", _ => _client!.JoinResult is { Joined: false, Refusal: JoinRefusal.NotYourCharacter })
            .WaitUntil(4, "the server closed the connection", _ => _client!.Status is not ConnectionStatus.Connected, NetSeconds)
            .Check(5, "no state was sent", _ => _client!.OwnItems is null && _client.OwnSkills is null);
        WaitLeases(s, 5, "0 0 0 0 0", "no lease, no pending join, and the close reached the town");
        WaitRoutine(s, 6, () => $"reads {_hers}", r => r == "ok 0", "the other account's character was never read");
        WaitRoutine(s, 7, () => $"reads {_mine}", r => r == "ok 0", "nor bob's own");
        WaitRoutine(s, 8, () => "leftovers", r => r == "ok 0 0 0", "the server holds no connection");
        s.End(9);
    }
}

/// <summary>
/// A joined client that disconnects is saved and removed from the town: EXP gained after the load's own write (the seed has no
/// item generator, so the load stores one) reaches the store with a newer version.
/// </summary>
public sealed class TownDisconnectSavedScenario : TownJoinScenario
{
    private const string Token = "token_town_leave_ann";
    private Guid _hero;
    private uint _loadVersion;
    private ClientConnection? _client;

    public override string Name => "town_disconnect_saved";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "ann", Token, "Leaver", 7, 2, id => _hero = id);
        WaitRoutine(s, 2, () => $"store {_hero}", r => r == "ok 1 7 0 2", "the store holds version 1 at level 7 with two items");
        Connect(s, 3, "Client", c => _client = c);
        Join(s, 4, () => _client!, Token, () => _hero);
        s.Check(5, "joined", _ => _client!.JoinResult is { Joined: true });
        WaitLeases(s, 5, "1 0 0 0 0", "the town holds the player");
        WaitRoutine(s, 5, () => $"settled {_hero}", r => r == "ok yes", "the load's own writes settled");
        WaitRoutine(s, 5, () => $"store {_hero}", r => r.Split(' ') is ["ok", var v, "7", "0", "2"] && uint.TryParse(v, out _loadVersion) && _loadVersion > 1,
            "the store holds the load's writes (a newer version, still level 7, no EXP, two items)");
        WaitRoutine(s, 6, () => $"add_exp {_hero} 10", r => r == "ok 7 10", "the player gains 10 EXP and stays level 7");
        s.At(7, _ => _client!.Quit(), "the client quits");
        WaitLeases(s, 7, "0 0 0 0 0", "the player left and its lease ended");
        WaitRoutine(s, 8, () => $"store {_hero}", r => r.Split(' ') is ["ok", var v, "7", "10", "2"] && uint.TryParse(v, out var version) && version > _loadVersion,
            "the leave save stored the 10 EXP with a version above the load's, keeping level 7 and the two items");
        s.WaitUntil(9, "the server logged the save", _ => Server!.LineWith("saved and let go") is not null, NetSeconds)
            .End(9);
    }
}

/// <summary>
/// A joined client that drops without a goodbye (its transport closed, as on a socket error) is saved and removed too: EXP
/// gained after the load's writes reaches the store with a newer version once the lease ended.
/// </summary>
public sealed class TownDropSavedScenario : TownJoinScenario
{
    private const string Token = "token_town_drop_ann";
    private Guid _hero;
    private uint _loadVersion;
    private ClientConnection? _client;

    public override string Name => "town_drop_saved";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "ann", Token, "Dropper", 7, 2, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        Join(s, 3, () => _client!, Token, () => _hero);
        s.Check(4, "joined", _ => _client!.JoinResult is { Joined: true });
        WaitLeases(s, 4, "1 0 0 0 0", "the town holds the player");
        WaitRoutine(s, 4, () => $"settled {_hero}", r => r == "ok yes", "the load's own writes settled");
        WaitRoutine(s, 4, () => $"store {_hero}", r => r.Split(' ') is ["ok", var v, "7", "0", "2"] && uint.TryParse(v, out _loadVersion),
            "the store holds the load's writes, with no EXP");
        WaitRoutine(s, 5, () => $"add_exp {_hero} 10", r => r == "ok 7 10", "the player gains 10 EXP");
        s.At(6, _ => _client!.CloseTransportForTest(), "the client's transport closes, with no goodbye")
            .WaitUntil(6, "the server saw the connection close without a goodbye", _ => Server!.LineWith("left (connection closed)") is not null, NetSeconds)
            .Check(7, "no goodbye reached the server", _ => Server!.LineWith("left (said goodbye)") is null);
        WaitLeases(s, 7, "0 0 0 0 0", "the player left and its lease ended");
        WaitRoutine(s, 8, () => $"store {_hero}", r => r.Split(' ') is ["ok", var v, "7", "10", "2"] && uint.TryParse(v, out var version) && version > _loadVersion,
            "the leave save stored the 10 EXP with a version above the load's");
        s.End(9);
    }
}

/// <summary>
/// A stop waits for the saves: with the store's writes held, a quit leaves the server running and says it waits; a second
/// quit forces the stop, exiting with the forced code and naming the character that may not be saved.
/// </summary>
public sealed class TownStopForcedScenario : TownJoinScenario
{
    private const string Token = "token_town_force_ann";
    private Guid _hero;
    private ClientConnection? _client;

    public override string Name => "town_stop_forced";

    public override void Build(ScenarioScript s)
    {
        // The longest shutdown timeout, so a slow run can't end the stop by itself between the two quits.
        StartTown(s, 0, """{ "port": {port}, "store": "memory", "save_shutdown_timeout_ticks": 36000 }""");
        Seed(s, 1, "ann", Token, "Stuck", 3, 0, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        Join(s, 3, () => _client!, Token, () => _hero);
        s.Check(4, "joined", _ => _client!.JoinResult is { Joined: true });
        WaitRoutine(s, 4, () => $"add_exp {_hero} 10", r => r.StartsWith("ok ", StringComparison.Ordinal), "the player gains EXP, so its save has a write");
        WaitRoutine(s, 4, () => "hold_writes", r => r == "ok holding", "the store holds every write");
        s.At(5, _ => Server!.Send("quit"), "quit once")
            .WaitUntil(5, "the server says it waits for the save", _ => Server!.LineWith(TownServer.WaitingLine) is not null, NetSeconds)
            .WaitUntil(6, "the client got the shutdown goodbye", _ => _client!.Goodbye?.Reason == DisconnectReason.ServerShutdown, NetSeconds);
        // The leave save is held: the town still holds the lease as leaving while the server runs.
        WaitLeases(s, 7, "0 1 0 0 0", "the lease waits for its save");
        s.Check(8, "the server still runs", _ => Server!.Running && Server.LineWith(TownServer.StoppedLine) is null)
            .At(8, _ => Server!.Send("quit"), "quit again")
            .WaitUntil(8, "the server exited", _ => !Server!.Running, NetSeconds)
            .Check(9, "it exited with the forced code", _ => Server!.ExitCode == TownServer.ForcedExitCode)
            .WaitUntil(9, "it named the character that may not be saved", _ => Server!.LineWith("stop forced") is { } line && line.Contains(_hero.ToString()), NetSeconds)
            .End(9);
    }
}

/// <summary>
/// A stop waits for a held save longer than the goodbyes' flush time: more than three times <c>stop_flush_ticks</c> after
/// the waiting line the server still runs with the lease leaving, and once the writes go through it stops cleanly.
/// </summary>
public sealed class TownStopWaitsForSavesScenario : TownJoinScenario
{
    private const string Token = "token_town_wait_ann";
    private const int FlushTicks = 10;
    private Guid _hero;
    private ClientConnection? _client;

    public override string Name => "town_stop_waits_for_saves";

    public override void Build(ScenarioScript s)
    {
        // The longest shutdown timeout, so a slow run can't end the stop by itself before the writes are let through.
        StartTown(s, 0, $$"""{ "port": {port}, "store": "memory", "stop_flush_ticks": {{FlushTicks}}, "save_shutdown_timeout_ticks": 36000 }""");
        Seed(s, 1, "ann", Token, "Patient", 3, 0, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        Join(s, 3, () => _client!, Token, () => _hero);
        s.Check(4, "joined", _ => _client!.JoinResult is { Joined: true });
        WaitRoutine(s, 4, () => $"add_exp {_hero} 10", r => r.StartsWith("ok ", StringComparison.Ordinal), "the player gains EXP, so its save has a write");
        WaitRoutine(s, 4, () => "hold_writes", r => r == "ok holding", "the store holds every write");
        s.At(5, _ => Server!.Send("quit"), "quit once")
            .WaitUntil(5, "the server says it waits for the save", _ => Server!.LineWith(TownServer.WaitingLine) is not null, NetSeconds);
        WaitRoutine(s, 6, () => "stop_ticks", r => long.TryParse(r.Split(' ')[^1], out var t) && t > 3 * FlushTicks,
            $"more than {3 * FlushTicks} server ticks passed since the stop began");
        WaitLeases(s, 7, "0 1 0 0 0", "the lease still waits for its save");
        s.Check(8, "the server still runs", _ => Server!.Running && Server.LineWith(TownServer.StoppedLine) is null);
        // Sent without waiting for the answer: the server may exit right after it.
        s.At(8, _ => AskRoutine(Server!, "release_writes"), "the store lets the writes through")
            .WaitUntil(9, "the server exited", _ => !Server!.Running, NetSeconds)
            .Check(10, "it exited with code 0", _ => Server!.ExitCode == 0)
            .WaitUntil(10, "it printed the stopped line", _ => Server!.Lines.Contains(TownServer.StoppedLine), NetSeconds)
            .Check(10, "it gave no not-saved notice", _ => Server!.LineWith(TownServer.NotSavedLine) is null)
            .End(10);
    }
}

/// <summary>A stop whose save doesn't settle within <c>save_shutdown_timeout_ticks</c> stops by itself with the not-saved notice for the character.</summary>
public sealed class TownStopSaveTimeoutScenario : TownJoinScenario
{
    private const string Token = "token_town_timeout_ann";
    private Guid _hero;
    private ClientConnection? _client;

    public override string Name => "town_stop_save_timeout";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0, """{ "port": {port}, "store": "memory", "save_shutdown_timeout_ticks": 30 }""");
        Seed(s, 1, "ann", Token, "Late", 3, 0, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        Join(s, 3, () => _client!, Token, () => _hero);
        s.Check(4, "joined", _ => _client!.JoinResult is { Joined: true });
        WaitRoutine(s, 4, () => $"add_exp {_hero} 10", r => r.StartsWith("ok ", StringComparison.Ordinal), "the player gains EXP, so its save has a write");
        WaitRoutine(s, 4, () => "hold_writes", r => r == "ok holding", "the store holds every write");
        s.At(5, _ => Server!.Send("quit"), "quit once")
            .WaitUntil(5, "the server exited by itself", _ => !Server!.Running, NetSeconds)
            .Check(6, "it exited with code 0", _ => Server!.ExitCode == 0)
            .WaitUntil(6, "it printed the stopped line", _ => Server!.Lines.Contains(TownServer.StoppedLine), NetSeconds)
            .WaitUntil(6, "it gave the not-saved notice for the character", _ => Server!.LineWith(TownServer.NotSavedLine) is { } line && line.Contains(_hero.ToString()), NetSeconds)
            .Check(6, "it wasn't forced", _ => Server!.LineWith("stop forced") is null)
            .End(6);
    }
}

/// <summary>
/// A joined client that sends a flood of extra joins in one frame gets a few answers, then the town closes the connection.
/// The server logs a few lines about them, not one per join, and the player leaves and is let go as on any drop.
/// </summary>
public sealed class TownJoinFloodScenario : TownJoinScenario
{
    private const string Token = "token_town_flood_ann";
    private const int Extra = 500;
    private Guid _hero;
    private ClientConnection? _client;

    public override string Name => "town_join_flood";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0);
        Seed(s, 1, "ann", Token, "Flooder", 3, 0, id => _hero = id);
        Connect(s, 2, "Client", c => _client = c);
        Join(s, 3, () => _client!, Token, () => _hero);
        s.Check(4, "joined", _ => _client!.JoinResult is { Joined: true });
        WaitLeases(s, 4, "1 0 0 0 0", "the town holds the player");
        s.At(5, _ =>
            {
                for (var i = 0; i < Extra; i++) _client!.SendJoinAgainForTest(Token, _hero);
            }, $"send {Extra} extra joins in one frame")
            .WaitUntil(5, "the server closed the connection", _ => _client!.Status is not ConnectionStatus.Connected, NetSeconds);
        WaitLeases(s, 6, "0 0 0 0 0", "the player left and its lease ended");
        s.WaitUntil(7, "the last answered extra join closed the connection", _ => Server!.LineWith($"more than {TownJoins.MaxExtraJoins} extra joins") is not null, NetSeconds)
            .Check(7, $"the server logged {TownJoins.MaxExtraJoins + 2} lines at most about the extra joins", _ =>
                Server!.CountLinesWith("join refused (AlreadyJoining)") + Server.CountLinesWith("join ignored") <= TownJoins.MaxExtraJoins + 2)
            .Check(7, "the client got a few answers at most", _ => _client!.IgnoredJoinAnswers <= TownJoins.MaxExtraJoins + 1)
            .WaitUntil(7, "the player was let go after its save", _ => Server!.LineWith("saved and let go") is not null, NetSeconds);
        WaitRoutine(s, 8, () => "leftovers", r => r == "ok 0 0 0", "the server holds no connection");
        s.End(9);
    }
}

/// <summary>
/// A refused join whose client stops answering the close: the leaving timeout force-closes the connection, and
/// the town hears it there (no disconnect signal follows a forced close), so it waits for no closing peer.
/// </summary>
public sealed class TownForceClosedRefusalScenario : TownJoinScenario
{
    private const string AnnToken = "token_town_force_ann";
    private const string BobToken = "token_town_force_bob";
    private Guid _hers;
    private ClientConnection? _client;

    public override string Name => "town_force_closed_refusal";

    // The leaving timeout (0.5 s) must end before ENet's own peer timeout (at least 5 s) would close the connection.
    private const string Config = """{ "port": {port}, "store": "memory", "leaving_timeout_ticks": 30 }""";

    public override void Build(ScenarioScript s)
    {
        StartTown(s, 0, Config);
        Seed(s, 1, "ann", AnnToken, "Hers", 5, 0, id => _hers = id);
        Seed(s, 1, "bob", BobToken, "Mine", 5, 0, _ => { });
        Connect(s, 2, "Bob", c => _client = c);
        // It stops polling on the tick it sees the refusal, before ENet can answer the close that follows the refusal's
        // acknowledgement; closing its transport instead sends the server a disconnect.
        s.Check(3, "the join is sent", _ => _client!.SendJoin(BobToken, _hers))
            .WaitUntil(3, "the town answered the join, and the client stops answering", _ =>
            {
                if (_client!.JoinResult is null) return false;
                _client.SetPhysicsProcess(false);
                return true;
            }, NetSeconds)
            .Check(4, "refused: not the account's character", _ => _client!.JoinResult is { Joined: false, Refusal: JoinRefusal.NotYourCharacter })
            .WaitUntil(4, "the server force-closed the connection", _ => Server!.LineWith(TownServer.ForceClosedLine) is not null, NetSeconds);
        WaitLeases(s, 5, "0 0 0 0 0", "no lease, no pending join, and the town waits for no closing peer");
        WaitRoutine(s, 6, () => "leftovers", r => r == "ok 0 0 0", "the server holds no connection");
        s.End(7);
    }
}

/// <summary>
/// A host name is looked up off the main thread before the connect: "localhost" reaches the server, and a name that doesn't
/// exist fails as an unreachable server.
/// </summary>
public sealed class OnlineConnectHostNameScenario : OnlineScenario
{
    private ServerProcess? _server;
    private ClientConnection? _named;
    private ClientConnection? _missing;

    public override string Name => "online_connect_host_name";

    public override void Build(ScenarioScript s)
    {
        StartServer(s, 0, p => _server = p);
        s.At(1, ctx =>
            {
                _named = AddClient(ctx, "Named");
                _named.ConnectTo("localhost", _server!.Port);
                _missing = AddClient(ctx, "Missing");
                _missing.AnswerTimeoutMs = 5000;
                _missing.ConnectTo("no-such-host.invalid", _server.Port);
            }, "connect to localhost, and to a name that doesn't exist")
            .Check(1, "both start as connecting while the names are looked up", _ =>
                _named!.Status == ConnectionStatus.Connecting && _missing!.Status == ConnectionStatus.Connecting)
            .WaitUntil(1, "localhost is welcomed", _ => _named!.Status == ConnectionStatus.Connected
                || (_named.Status != ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_named.Status}: {_named.StatusText}") : false), NetSeconds)
            .WaitUntil(2, "the missing name fails", _ => _missing!.Status == ConnectionStatus.Failed
                || (_missing.Status != ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_missing.Status}") : false), NetSeconds)
            .Check(3, "as could not connect", _ => _missing!.StatusText == ConnectionText.CouldNotConnect)
            .End(3);
    }
}

/// <summary>A connection that fails (no answer in time) ends its session: a later quit keeps the failed status and its text.</summary>
public sealed class OnlineFailedConnectQuitScenario : OnlineScenario
{
    private ClientConnection? _client;
    private int _port;

    public override string Name => "online_failed_connect_quit";

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            _port = ServerProcess.FreeUdpPort();
            _client = AddClient(ctx, "Client");
            _client.AnswerTimeoutMs = 500;
            _client.ConnectTo("127.0.0.1", _port);
        }, "connect to a port no server listens on")
        .WaitUntil(1, "the connection failed", _ => _client!.Status == ConnectionStatus.Failed
            || (_client.Status != ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {_client.Status}") : false), NetSeconds)
        .At(2, _ => _client!.Quit(), "quit")
        .Check(3, "the status is still failed", _ => _client!.Status == ConnectionStatus.Failed)
        .Check(3, "with the could-not-connect text", _ => _client!.StatusText == ConnectionText.CouldNotConnect)
        .End(3);
}
#endif
