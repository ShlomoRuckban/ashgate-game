#if DEBUG
using System;
using System.Linq;
using System.Text.RegularExpressions;
using Ashgate.Controls;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Shared parts of the dungeon handoff scenarios: a town with dungeons on (its own free link and dungeon ports), Ana entering the
/// world with 5 Enhancement Stones, walking into the archway and pressing Ready, and the handoff her connection is sent.
/// </summary>
public abstract class DungeonHandoffScenario : EnterWorldScenario
{
    protected const int Exp = 5;
    private protected DungeonHandoffMessage? Handoff;
    private protected long InstanceId;
    private protected ClientConnection? Dungeon, Back;
    private protected int DungeonPort;
    private Action<IMessage>? _watch;
    private uint? _split;
    private RequestResultMessage? _splitResult;

    protected static long AnaId => WorldEntry.PlayerId;

    protected virtual string ExtraConfig => "";

    /// <summary>Frames 0 to 12: logged in, in town, ready, the countdown run and the handoff came.</summary>
    protected void SetUpToHandoff(ScenarioScript s)
    {
        var link = ServerProcess.FreeUdpPort();
        do DungeonPort = ServerProcess.FreeUdpPort(); while (DungeonPort == link);
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5", config: $$"""
            { "port": {port}, "store": "memory", "dungeons": true, "link_port": {{link}}, "dungeon_first_port": {{DungeonPort}},
              "dungeon_last_port": {{DungeonPort}}, "party_start_countdown_ticks": 240, "save_change_interval_ticks": 36000{{ExtraConfig}} }
            """);
        EnterTown(s, 4);
        s.At(5, ctx =>
            {
                _watch = m =>
                {
                    if (m is DungeonHandoffMessage h) Handoff = h;
                    if (m is RequestResultMessage r && r.Sequence == _split) _splitResult = r;
                };
                Connection(ctx).MessageReceived += _watch;
            }, "watch Ana's connection for the handoff")
            .Press(6, InputActions.MoveForward)
            .WaitUntil(7, "walking into the archway opened Ana's ready check", ctx => StartBench.Hud(ctx).View.Start == StartView.ReadyCheck, NetSeconds)
            .Release(8, InputActions.MoveForward)
            .At(9, ctx => LoginSteps.Press(StartBench.Hud(ctx).ReadyButton), "Ana presses Ready")
            .WaitUntil(9, "the countdown runs", ctx => StartBench.Hud(ctx).View.Start == StartView.Countdown, NetSeconds);
        s.At(10, ctx => _split = Connection(ctx).SendRequest(new SplitRequest(TownWindowBench.IdOf(TownWindowBench.Stone), 2)), "Ana asks to split 2 stones off")
            .WaitUntil(10, "the town answered the split", _ => _splitResult is not null, NetSeconds)
            .Check(10, "the split is refused: the dungeon is starting", _ => _splitResult is { Refusal: RequestRefusal.PlayerFrozen, Freeze: FreezeReason.DungeonStart });
        WaitRoutine(s, 10, () => $"add_exp {Hero} {Exp}", r => r.StartsWith("ok ", StringComparison.Ordinal), $"Ana gains {Exp} EXP during the countdown");
        s.WaitUntil(11, "Ana's connection was handed its dungeon", _ => Handoff is not null, BootSeconds)
            .At(12, ctx =>
            {
                Connection(ctx).MessageReceived -= _watch;
                ctx.Log($"handoff: {Handoff}");
            }, "log the handoff")
            .Check(12, "the handoff names the town's address and the dungeon's port", _ => Handoff is { Address: "" } h && h.Port == DungeonPort)
            .Screenshot(13, "handed_off");
        WaitRoutine(s, 12, () => "instances", r =>
        {
            var parts = r.Split(' ');
            if (parts.Length != 3 || parts[1] != "1" || parts[2].Split(':') is not [var id, "Running", "None", var port] || port != $"{DungeonPort}") return false;
            InstanceId = long.Parse(id, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }, "the town runs one instance on the dungeon port");
        s.Check(12, "a second process runs it", _ => Server!.LineWith("dungeon process ") is { } line && line.Contains("started for instance", StringComparison.Ordinal)
            && !line.Contains($"dungeon process {Server.Pid} ", StringComparison.Ordinal));
    }

    /// <summary>A connection under the root (the scene the scenario started in is gone once Ana is in town), connected to <paramref name="port"/>.</summary>
    protected static ClientConnection RootClient(ScenarioContext ctx, string name, int port)
    {
        var client = new ClientConnection { Name = name };
        ctx.Tree.Root.AddChild(client);
        client.ConnectTo("127.0.0.1", port);
        return client;
    }

    /// <summary>Connects a new root connection to the town and waits for its welcome.</summary>
    protected void ConnectToTown(ScenarioScript s, int frame, string name, Action<ClientConnection> keep)
    {
        ClientConnection? client = null;
        s.At(frame, ctx =>
            {
                client = RootClient(ctx, name, Server!.Port);
                keep(client);
            }, $"connect {name}")
            .WaitUntil(frame, $"{name} is welcomed", _ => client!.Status == ConnectionStatus.Connected
                || (client.Status != ConnectionStatus.Connecting ? throw new ScenarioFailure($"status {client.Status}: {client.StatusText}") : false), NetSeconds);
    }

    /// <summary>Ana's game leaves the town, as it will on its own once it follows the handoff.</summary>
    protected static void LeaveTown(ScenarioScript s, int frame) =>
        s.At(frame, ctx => Connection(ctx).Quit(), "Ana's game leaves the town");

    /// <summary>A new connection of Ana's account joins the town again as Ana, level 5 with <paramref name="exp"/> EXP and the 5 stones.</summary>
    protected void JoinTownAgain(ScenarioScript s, int frame, long exp)
    {
        ConnectToTown(s, frame, "AnaBack", c => Back = c);
        Join(s, frame + 1, () => Back!, FakeAccountService.TokenOf("ana"), () => Hero);
        s.Check(frame + 1, "Ana is in the town again", _ => Back!.JoinResult is { Joined: true } r && r.CharacterId == Hero)
            .WaitUntil(frame + 1, "her state came", _ => Back!.OwnItems is not null && Back.OwnSkills is not null, NetSeconds)
            .Check(frame + 2, $"level 5 with {exp} EXP and the 5 stones", _ =>
                Back!.OwnSkills!.Level == 5 && Back.OwnSkills.Exp == exp
                && Back.OwnItems!.Bag.Where(b => b.Item.DefinitionId == TownWindowBench.Stone).Sum(b => b.Item.Count) == 5);
    }

    /// <summary>The town's store log for Ana as reads (R) and stored writes (W); "-" marks a write that didn't store.</summary>
    protected static string Calls(string reply) => string.Concat(reply[3..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(':') switch
    {
        [var call, _] when call.StartsWith("Get", StringComparison.Ordinal) => "R",
        [var call, "s"] when call.StartsWith("Set", StringComparison.Ordinal) => "W",
        _ => "-",
    }));

    protected void WaitInstanceEnded(ScenarioScript s, int frame) =>
        s.WaitUntil(frame, "the instance ended with every character saved and its process exited cleanly", _ =>
                Server!.LineWith($"instance {InstanceId} (") is not null
                && Server.Lines.Any(l => l.Contains($"instance {InstanceId} (", StringComparison.Ordinal) && l.Contains("ended, every character saved", StringComparison.Ordinal))
                && Server.Lines.Any(l => l.Contains($"(instance {InstanceId}) exited with code 0", StringComparison.Ordinal)), BootSeconds);
}

/// <summary>
/// Ana walks into the archway alone and presses Ready; during the countdown her split is refused and the town grants her 5 EXP. At its end the town saves
/// her, starts a dungeon process and, once it is ready, saves and lets her character go and hands her connection the dungeon's
/// port and a token. A connection joins the dungeon with that token and gets her as the town held her (level 5, the EXP, the 5
/// stones). Her game leaves the town; a join of her account meanwhile is refused as in a dungeon. She gains 3 EXP in the dungeon,
/// which sends her back: it saves her and reports it, then says goodbye (returned to town). Her account joins the town again with
/// the dungeon's state; the one store log holds the town's reads, its saves, the dungeon's reads, its saves, then the town's reads again. The dungeon process exits
/// cleanly and the instance ends with every character saved.
/// </summary>
public sealed class DungeonSoloHandoffScenario : DungeonHandoffScenario
{
    private const int DungeonExp = 3;
    private ClientConnection? _early;

    public override string Name => "dungeon_solo_handoff";

    public override void Build(ScenarioScript s)
    {
        SetUpToHandoff(s);
        s.At(14, ctx =>
            {
                Dungeon = RootClient(ctx, "AnaDungeon", Handoff!.Port);
            }, "connect to the dungeon")
            .WaitUntil(14, "the dungeon welcomed the connection", _ => Dungeon!.Status == ConnectionStatus.Connected, NetSeconds)
            .Check(15, "the dungeon join is sent with the token", _ => Dungeon!.SendJoinDungeonForTest(Hero, Handoff!.Token))
            .WaitUntil(15, "the dungeon answered", _ => Dungeon!.JoinResult is not null && Dungeon.OwnItems is not null && Dungeon.OwnSkills is not null, NetSeconds)
            .At(16, ctx => ctx.Log($"dungeon join: {Dungeon!.JoinResult}; level {Dungeon.OwnSkills?.Level} exp {Dungeon.OwnSkills?.Exp}"), "log the dungeon's answer")
            .Check(16, "joined the dungeon as Ana, level 5 with the EXP and the 5 stones", _ =>
                Dungeon!.JoinResult is { Joined: true, CharacterName: "Ana" } r && r.CharacterId == Hero
                && Dungeon.OwnSkills!.Level == 5 && Dungeon.OwnSkills.Exp == Exp
                && Dungeon.OwnItems!.Bag.Where(b => b.Item.DefinitionId == TownWindowBench.Stone).Sum(b => b.Item.Count) == 5);
        LeaveTown(s, 17);
        ConnectToTown(s, 18, "AnaEarly", c => _early = c);
        Join(s, 19, () => _early!, FakeAccountService.TokenOf("ana"), () => Hero);
        s.Check(20, "a join of her account while she is in the dungeon is refused as in a dungeon", _ => _early!.JoinResult is { Refusal: JoinRefusal.InDungeon })
            .At(20, _ => _early!.QueueFree(), "close that connection");
        WaitRoutine(s, 21, () => $"dungeon_routine {InstanceId} add_exp {Hero} {DungeonExp}", r => r == "ok sent", $"Ana gains {DungeonExp} EXP in the dungeon");
        s.WaitUntil(21, "the dungeon granted it", _ => Server!.LineWith($"{DungeonRoutines.ReplyPrefix} add_exp ok 5 {Exp + DungeonExp}") is not null, NetSeconds);
        WaitRoutine(s, 22, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(23, "the dungeon said goodbye: returned to town", _ => Dungeon!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds)
            .WaitUntil(24, "the town has her back, saved by the dungeon", _ => Server!.LineWith($"character {Hero} is the town's again (saved by the dungeon)") is not null, NetSeconds);
        JoinTownAgain(s, 25, Exp + DungeonExp);
        WaitRoutine(s, 28, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRRW+RRR$"),
            "the store log: the town's reads, its saves, the dungeon's reads, its saves, the town's reads; every write stored");
        WaitInstanceEnded(s, 29);
        s.At(30, _ =>
            {
                Dungeon?.QueueFree();
                Back?.QueueFree();
            }, "close the connections")
            .End(31);
    }
}

/// <summary>
/// The handoff goes out but nobody joins the dungeon: Ana's game leaves the town and never connects. When her token runs out
/// the dungeon lets her character go unloaded, the town has it back, the instance ends with every character saved, and her
/// account joins the town again with the state the town saved at the launch.
/// </summary>
public sealed class DungeonNoShowScenario : DungeonHandoffScenario
{
    private const int TokenExpiryTicks = 180;

    public override string Name => "dungeon_no_show";

    protected override string ExtraConfig => $", \"dungeon_token_expiry_ticks\": {TokenExpiryTicks}";

    public override void Build(ScenarioScript s)
    {
        SetUpToHandoff(s);
        LeaveTown(s, 14);
        s.WaitUntil(15, "the dungeon let Ana go once her token ran out", _ =>
                Server!.Lines.Any(l => l.Contains($"character {Hero} let go unloaded: its join token ran out unused", StringComparison.Ordinal)), NetSeconds)
            .WaitUntil(15, "the town has her back", _ => Server!.LineWith($"character {Hero} is the town's again (saved by the dungeon)") is not null, NetSeconds);
        WaitInstanceEnded(s, 16);
        JoinTownAgain(s, 17, Exp);
        WaitRoutine(s, 20, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRR$"),
            "the store log: the town's reads, its saves, then only the town's reads again (nothing read in the dungeon)");
        s.At(21, _ => Back?.QueueFree(), "close the connection")
            .End(22);
    }
}
#endif
