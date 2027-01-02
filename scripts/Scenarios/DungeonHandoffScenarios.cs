#if DEBUG
using System;
using System.Linq;
using System.Text.RegularExpressions;
using Ashgate.Characters;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Trading;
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

    // In the dungeon the game's reports are judged against the server's real-time ticks.
    public override bool RealTime => true;

    protected virtual string ExtraConfig => "";

    /// <summary>Whether Ana's game follows the handoff itself; false, a scenario joins the dungeon with its own connection.</summary>
    protected virtual bool GameFollows => true;

    /// <summary>Frames 0 to 12: logged in, in town, ready, the countdown run and the handoff came.</summary>
    protected void SetUpToHandoff(ScenarioScript s)
    {
        // The game, link and dungeon ports picked as one distinct set: picked one at a time, two came out equal on CI.
        var ports = ServerProcess.FreeUdpPorts(3);
        var link = ports[1];
        DungeonPort = ports[2];
        SetUpAndLogIn(s, "ana", "Ana", 5, 0, extra: $"{TownWindowBench.Stone}:5", port: ports[0], config: $$"""
            { "port": {port}, "store": "memory", "dungeons": true, "link_port": {{link}}, "dungeon_first_port": {{DungeonPort}},
              "dungeon_last_port": {{DungeonPort}}, "party_start_countdown_ticks": 240, "save_change_interval_ticks": 36000{{ExtraConfig}} }
            """);
        s.At(3, _ => WorldTravel.FollowHandoffs = GameFollows, GameFollows ? "Ana's game follows handoffs" : "Ana's game stays in town when handed a dungeon");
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
            .Check(12, "the handoff names the town's address and the dungeon's port", _ => Handoff is { Address: "" } h && h.Port == DungeonPort);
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

    /// <summary>Frames 14 to 16: a root connection joins the dungeon with the handoff's token and gets Ana as the town held her.</summary>
    protected void JoinDungeonByHand(ScenarioScript s)
    {
        s.At(14, ctx => Dungeon = RootClient(ctx, "AnaDungeon", Handoff!.Port), "connect to the dungeon")
            .WaitUntil(14, "the dungeon welcomed the connection", _ => Dungeon!.Status == ConnectionStatus.Connected, NetSeconds)
            .Check(15, "the dungeon join is sent with the token", _ => Dungeon!.SendJoinDungeon(Hero, Handoff!.Token))
            .WaitUntil(15, "the dungeon answered", _ => Dungeon!.JoinResult is not null && Dungeon.OwnItems is not null && Dungeon.OwnSkills is not null, NetSeconds)
            .Check(16, "joined the dungeon as Ana, level 5 with the EXP and the 5 stones", _ =>
                Dungeon!.JoinResult is { Joined: true, CharacterName: "Ana" } r && r.CharacterId == Hero && HasStartState(Dungeon));
    }

    /// <summary>Level 5 with the EXP gained during the countdown and the 5 stones, as <paramref name="c"/> last heard.</summary>
    protected static bool HasStartState(ClientConnection c) =>
        c.OwnSkills is { Level: 5, Exp: Exp } && c.OwnItems!.Bag.Where(b => b.Item.DefinitionId == TownWindowBench.Stone).Sum(b => b.Item.Count) == 5;

    /// <summary>Ana's game leaves the town without following the handoff.</summary>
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

    /// <summary>The town logged that the dungeon process exited.</summary>
    protected bool DungeonExited() => Server!.Lines.Any(l => l.Contains($"(instance {InstanceId}) exited with code", StringComparison.Ordinal));

    protected void WaitInstanceEnded(ScenarioScript s, int frame) =>
        s.WaitUntil(frame, "the instance ended with every character saved and its process exited cleanly", _ =>
                Server!.LineWith($"instance {InstanceId} (") is not null
                && Server.Lines.Any(l => l.Contains($"instance {InstanceId} (", StringComparison.Ordinal) && l.Contains("ended, every character saved", StringComparison.Ordinal))
                && Server.Lines.Any(l => l.Contains($"(instance {InstanceId}) exited with code 0", StringComparison.Ordinal)), BootSeconds);
}

/// <summary>
/// Ana walks into the archway alone and presses Ready; during the countdown her split is refused and the town grants her 5 EXP.
/// At its end the town saves her, starts a dungeon process and, once it is ready, saves and lets her character go and hands her
/// connection the dungeon's port and a token. Her own game follows it: it leaves the town, joins the dungeon with the token and
/// loads the dungeon with her as the town held her (level 5, the EXP, the 5 stones), its rooms quiet (no run, nothing spawned, no
/// boss prepared). A join of her account meanwhile is routed back to the dungeon with a fresh token (that connection doesn't
/// follow it, so she plays on). In the dungeon her split (through the windows' request path) goes through, its new stack taking
/// an id from the dungeon's range; a drop is refused; a trade request, a trade answer and a trade action each get a "not in town"
/// refusal. She walks and stops:
/// the dungeon process holds her pose where her game has her, her reports numbered again from the dungeon join with none stale, and
/// the town and the dungeon process keep every loaded data file through a full garbage collection. She gains 3 EXP in
/// the dungeon, which sends her back: it saves her and reports it, then says goodbye (returned to town), and her game joins the
/// town again on its own with the dungeon's state, on the server she picked. The one store log holds the town's reads, its saves,
/// the dungeon's reads, its saves, then the town's reads again. The dungeon process exits cleanly and the instance ends with
/// every character saved.
/// </summary>
public sealed class DungeonSoloHandoffScenario : DungeonHandoffScenario
{
    private const int DungeonExp = 3;
    private const string TownLine = "a line from before the archway";
    private ClientConnection? _early;
    private Online.Hosting.ServerEntry? _picked;
    private OwnRequests.Answer? _split, _drop;
    private readonly System.Collections.Generic.List<TradeRefusedMessage> _tradeRefusals = [];
    private Action<IMessage>? _tradeWatch;
    private uint _townReports;
    private Vector3 _stoppedAt;
    private ulong _inDungeonMs;

    /// <summary>Past the 120-tick join deadline (2 s at 60 ticks a second) with room for a slow tick.</summary>
    private const ulong PastDeadlineMs = 3000;

    public override string Name => "dungeon_solo_handoff";

    // A short join deadline on both servers: a join that didn't stop it would end her connection mid-scenario.
    protected override string ExtraConfig => ", \"join_deadline_ticks\": 120";

    private static bool InDungeonScene(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene is DungeonRun { Online: true } && WorldEntry.InDungeon && PlayerController.Local is { } p && p.IsNodeReady()
        && !WorldTravel.Active(ctx.Tree);

    private static bool ChatKeptTownLine(ScenarioContext ctx) => ChatWindow.In(ctx.Tree) is { } chat && chat.Lines.Any(l => l.Text == TownLine);

    public override void Build(ScenarioScript s)
    {
        s.At(5, ctx => ChatWindow.SystemLine(ctx.Tree, TownLine), "a chat line in town before the archway")
            .Check(5, "the chat shows it", ChatKeptTownLine);
        SetUpToHandoff(s);
        s.At(12, ctx =>
            {
                _picked = WorldEntry.Server;
                _townReports = Connection(ctx).Reports.Last;
            }, "note the server Ana picked and the town's last report number")
            .WaitUntil(13, "Ana's game followed the handoff into the dungeon", InDungeonScene, NetSeconds)
            .Screenshot(14, "in_dungeon")
            .At(14, ctx => ctx.Log($"in the dungeon as player {WorldEntry.PlayerId}; level {Connection(ctx).OwnSkills?.Level} exp {Connection(ctx).OwnSkills?.Exp}"), "log the dungeon's answer")
            .Check(14, "the dungeon process let her in: level 5 with the EXP and the 5 stones", ctx =>
                Connection(ctx).JoinResult is { Joined: true, CharacterName: "Ana" } r && r.CharacterId == Hero && HasStartState(Connection(ctx))
                && Server!.LineWith("joined the dungeon as player") is not null)
            .Check(14, "the local holders show the same: level 5 and the 5 stones", _ =>
                Skills.SkillSession.For(WorldEntry.PlayerId).Level.Level == 5
                && TownWindowBench.Items.Inventory.Slots.Where(i => i?.DefinitionId == TownWindowBench.Stone).Sum(i => i!.Count) == 5)
            .Check(14, "the server she picked is kept, and the dungeon's requests go to the dungeon", _ =>
                ReferenceEquals(WorldEntry.Server, _picked) && OwnRequests.Online && OwnRequests.Pending == 0)
            .Check(14, "the rooms are quiet: no run started, none of them sealed or spawned, and no boss was prepared", ctx =>
                ctx.Tree.CurrentScene is DungeonRun run && run.Run is null && run.Rooms.Count > 0
                && run.Rooms.All(room => room.Quiet && !room.SpawnedEnemies.Any() && !room.BossesPrepared))
            .Check(14, "the hop kept the chat log: the town's line is still there", ChatKeptTownLine)
            .At(14, _ => _inDungeonMs = Time.GetTicksMsec(), "note when she got into the dungeon")
            // Real time: the dungeon ticks at 60 a second, and only after the deadline can it be seen that the join stopped it.
            .WaitUntil(14, "the dungeon's join deadline passed", _ => Time.GetTicksMsec() - _inDungeonMs >= PastDeadlineMs, NetSeconds)
            .Check(14, "she is still connected to the dungeon, and it timed out no join", ctx =>
                Connection(ctx).Status == ConnectionStatus.Connected && Server!.LineWith("refused JoinTimeout") is null);
        ConnectToTown(s, 15, "AnaEarly", c => _early = c);
        s.Check(16, "a join of her account is sent while she is in the dungeon", _ => _early!.SendJoin(FakeAccountService.TokenOf("ana"), Hero))
            .WaitUntil(16, "the town routes it back to the dungeon: its port and a fresh token, no join result", _ =>
                _early!.Handoff is { Address: "" } h && h.Port == DungeonPort && h.Token != Handoff!.Token && _early.JoinResult is null, NetSeconds)
            .At(17, _ => _early!.QueueFree(), "close that connection (it doesn't follow the handoff)");
        s.At(18, _ =>
            {
                var player = PlayerController.Local!;
                var stone = TownWindowBench.IdOf(TownWindowBench.Stone);
                var facts = new OwnRequests.LocalFacts(false);
                if (!OwnRequests.Send(player, new SplitRequest(stone, 2), facts, a => _split = a)) throw new ScenarioFailure("the split wasn't sent");
                if (!OwnRequests.Send(player, new DropRequest(stone, 1), facts, a => _drop = a)) throw new ScenarioFailure("the drop wasn't sent");
            }, "Ana asks to split 2 stones off and to drop one, as the inventory window does")
            .WaitUntil(18, "the dungeon answered both", _ => _split is not null && _drop is not null, NetSeconds)
            .Check(19, "the split goes through", _ => _split is { Done: true })
            .Check(19, "the drop is refused: nothing drops in a dungeon yet", _ => _drop is { Refusal: RequestRefusal.DropInDungeon })
            .Check(19, "the 5 stones are now stacks of 3 and 2", _ => TownWindowBench.Items.Inventory.Slots.Where(i => i?.DefinitionId == TownWindowBench.Stone)
                .Select(i => i!.Count).Order().SequenceEqual([2, 3]));
        WaitRoutine(s, 19, () => "id_ranges", r =>
        {
            var parts = r[3..].Split(' ');
            if (parts.Length != 3 || parts[1] != "1" || parts[2].Split(':') is not [var id, var ranges, _] || id != $"{InstanceId}" || ranges.Split('+') is not [var first, var count])
                return false;
            var split = TownWindowBench.Items.Inventory.Slots.First(i => i?.DefinitionId == TownWindowBench.Stone && i.Count == 2)!.Id;
            var start = long.Parse(first, System.Globalization.CultureInfo.InvariantCulture);
            return split >= start && split < start + long.Parse(count, System.Globalization.CultureInfo.InvariantCulture);
        }, "the split's new stack has an id from the dungeon's one range");
        s.At(20, ctx =>
            {
                _tradeWatch = m =>
                {
                    if (m is TradeRefusedMessage r) _tradeRefusals.Add(r);
                };
                var c = Connection(ctx);
                c.MessageReceived += _tradeWatch;
                if (!c.SendTradeRequest("Bob") || !c.SendTradeAnswer("Bob", true) || !c.SendTradeAction(TradeAction.Lock)) throw new ScenarioFailure("a trade message wasn't sent");
            }, "Ana sends a trade request, a trade answer and a trade action")
            .WaitUntil(20, "each got an answer", _ => _tradeRefusals.Count >= 3, NetSeconds)
            .At(21, ctx => Connection(ctx).MessageReceived -= _tradeWatch, "stop watching the trade answers")
            .Check(21, "each is refused as not in town, the action named", _ =>
                _tradeRefusals.Count == 3 && _tradeRefusals.All(r => r.Reason == TradeRefusal.NotInTown)
                && _tradeRefusals.Select(r => r.Action).SequenceEqual([TradeAction.None, TradeAction.None, TradeAction.Lock]));
        BuildPresence(s);
        WaitRoutine(s, 50, () => $"dungeon_routine {InstanceId} add_exp {Hero} {DungeonExp}", r => r == "ok sent", $"Ana gains {DungeonExp} EXP in the dungeon");
        s.WaitUntil(50, "the dungeon granted it", _ => Server!.LineWith($"{DungeonRoutines.ReplyPrefix} add_exp ok 5 {Exp + DungeonExp}") is not null, NetSeconds);
        WaitRoutine(s, 51, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(52, "the dungeon said goodbye: returned to town", ctx => Connection(ctx).Goodbye is { Reason: DisconnectReason.ReturnedToTown }
                || WorldTravel.In(ctx.Tree) is { Leg: Online.Sessions.TravelLeg.ToTown } || InTown(ctx), NetSeconds)
            .WaitUntil(52, "the town has her back, saved by the dungeon", _ => Server!.LineWith($"character {Hero} is the town's again (saved by the dungeon)") is not null, NetSeconds)
            .WaitUntil(53, "her game joined the town again on its own", ctx => InTown(ctx) && WorldEntry.InTown && !WorldTravel.Active(ctx.Tree), NetSeconds)
            .Screenshot(54, "back_in_town")
            .Check(54, $"back in town on the server she picked, level 5 with {Exp + DungeonExp} EXP and the 5 stones", ctx =>
                ReferenceEquals(WorldEntry.Server, _picked) && WorldEntry.CharacterId == Hero
                && Connection(ctx).OwnSkills is { Level: 5 } skills && skills.Exp == Exp + DungeonExp
                && Connection(ctx).OwnItems!.Bag.Where(b => b.Item.DefinitionId == TownWindowBench.Stone).Sum(b => b.Item.Count) == 5)
            .Check(54, "the way back kept the chat log too", ChatKeptTownLine);
        WaitRoutine(s, 55, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRRW+RRR$"),
            "the store log: the town's reads, its saves, the dungeon's reads, its saves, the town's reads; every write stored");
        WaitInstanceEnded(s, 56);
        s.End(57);
    }

    /// <summary>The dungeon's own reply line to a routine relayed by the town (the latest one), or null.</summary>
    private string? DungeonReply(string routine) =>
        Server!.Lines.LastOrDefault(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal) && l.Contains($"{DungeonRoutines.ReplyPrefix} {routine} ", StringComparison.Ordinal));

    /// <summary>The ten fields of the dungeon's <c>presence</c> reply line.</summary>
    private static string[] PresenceParts(string? line)
    {
        const string ok = " presence ok ";
        var at = line?.IndexOf(ok, StringComparison.Ordinal) ?? -1;
        var parts = at < 0 ? [] : line![(at + ok.Length)..].Split(' ');
        return parts.Length == 10 ? parts : throw new ScenarioFailure($"unexpected presence reply: {line}");
    }

    /// <summary>The pose a <c>presence</c> reply says the dungeon holds.</summary>
    private static Vector3 Held(string? line)
    {
        var parts = PresenceParts(line);
        float F(int i) => float.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture);
        return new Vector3(F(0), F(1), F(2));
    }

    private static TownPresenceClient? DungeonPresence(ScenarioContext ctx) => ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName);

    /// <summary>
    /// Frames 22 to 49: Ana walks in the dungeon and stops; the dungeon holds her pose where her game has her (and its node for her
    /// stands there), her reports numbered again from the dungeon join (no more than the dungeon scene sent, none stale, none from a
    /// connection with no player); then the town and the dungeon process each keep every loaded data file through a full collection.
    /// </summary>
    private void BuildPresence(ScenarioScript s)
    {
        string? presence = null, townGc = null;
        s.Check(22, "the dungeon scene reports Ana's pose to the dungeon", ctx => DungeonPresence(ctx) is { ReportsSent: > 0 })
            .Check(22, "the town scene had numbered its own reports", _ => _townReports > 0)
            .Press(22, InputActions.MoveForward)
            .Release(40, InputActions.MoveForward)
            .WaitUntil(41, "Ana stopped", _ => PlayerController.Local is { } p && p.Motor.Velocity.Length() < 0.001f && p.IsOnFloor(), NetSeconds)
            .At(42, ctx => _stoppedAt = PlayerController.Local!.GlobalPosition, "note where she stands");
        // The scenario's game steps much faster than the real-time dungeon, which lets each report move only as far as its own
        // ticks allow (clamping the rest), so its pose catches up a little each tick: asked again until it holds her where she stopped.
        var replies = -1;
        s.WaitUntil(43, "the dungeon holds Ana where her game has her", _ =>
            {
                var routine = $"{ServerRoutines.Command} dungeon_routine {InstanceId} presence {Hero}";
                var count = Server!.CountLinesWith($"{DungeonRoutines.ReplyPrefix} presence ");
                if (replies >= 0 && count == replies) return false;
                if (replies >= 0 && Held(presence = DungeonReply("presence")).DistanceTo(_stoppedAt) < 0.01f) return true;
                replies = count;
                Server.Send(routine);
                return false;
            }, NetSeconds)
            .At(44, ctx => ctx.Log($"dungeon presence: {presence}; she stopped at {_stoppedAt}; the dungeon scene sent {DungeonPresence(ctx)!.ReportsSent} reports, "
                + $"the town scene's last number was {_townReports}"), "log the dungeon's presence")
            .Check(44, "away from the spawn, and her node in the dungeon's scene stands there", _ =>
            {
                var parts = PresenceParts(presence);
                float F(int i) => float.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture);
                var node = new Vector3(F(7), F(8), F(9));
                return node.DistanceTo(Held(presence)) < 0.01f && Held(presence).DistanceTo(new Vector3(0, 0, 22)) > 0.5f;
            })
            .Check(44, "her reports were numbered again from the dungeon join (no more than the dungeon scene sent), none stale and none from no player", ctx =>
            {
                var parts = PresenceParts(presence);
                var last = long.Parse(parts[3], System.Globalization.CultureInfo.InvariantCulture);
                return last >= 1 && last <= DungeonPresence(ctx)!.ReportsSent && parts[4] == "0" && parts[6] == "0";
            });
        if (double.TryParse(System.Environment.GetEnvironmentVariable(HoldVariable), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var hold) && hold > 0)
        {
            s.WaitUntil(44, $"hold {hold} s idle in the dungeon", HoldWindow("idle", hold, walk: false), hold + NetSeconds)
                .WaitUntil(44, $"hold {hold} s walking in the dungeon", HoldWindow("walking", hold, walk: true), hold + NetSeconds);
        }
        WaitRoutine(s, 45, () => "gc_check", r =>
        {
            townGc = r;
            return true;
        }, "the town's data files through a full collection");
        s.Check(45, "the town lost none", ctx =>
        {
            ctx.Log($"town gc_check: {townGc}");
            return townGc!.StartsWith("ok ", StringComparison.Ordinal);
        });
        WaitRoutine(s, 46, () => $"dungeon_routine {InstanceId} gc_check", r => r == "ok sent", "the dungeon's data files through a full collection");
        s.WaitUntil(46, "the dungeon answered", _ => DungeonReply("gc_check") is not null, NetSeconds)
            .Check(47, "the dungeon lost none", ctx =>
            {
                ctx.Log($"dungeon gc_check: {DungeonReply("gc_check")}");
                return DungeonReply("gc_check")!.Contains(" gc_check ok ", StringComparison.Ordinal);
            });
    }

    /// <summary>
    /// Cost measurement only (unset in test runs, which then skip the holds): seconds to hold Ana in the dungeon idle, then
    /// walking, logging the town's and the dungeon process's CPU and memory over each hold. Run with <c>--max-fps 60</c> so the
    /// game reports at a real client's rate.
    /// </summary>
    public const string HoldVariable = "ASHGATE_DUNGEON_HOLD_SECONDS";

    private int DungeonPid()
    {
        var booted = new Regex($@"dungeon process (\d+) \(instance {InstanceId}\) booted in");
        var line = Server!.Lines.LastOrDefault(l => booted.IsMatch(l)) ?? throw new ScenarioFailure($"no boot line for instance {InstanceId}");
        return int.Parse(booted.Match(line).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>A wait that holds for <paramref name="seconds"/> of real time (walking forward and back every 2 s), then logs each server's CPU and memory over it.</summary>
    private Func<ScenarioContext, bool> HoldWindow(string name, double seconds, bool walk)
    {
        System.Diagnostics.Stopwatch? watch = null;
        (string Kind, System.Diagnostics.Process Process, TimeSpan Cpu)[] start = [];
        var leg = 0;
        return ctx =>
        {
            if (watch is null)
            {
                start = [.. new[] { ("dungeon", DungeonPid()), ("town", Server!.Pid) }.Select(k =>
                {
                    var p = System.Diagnostics.Process.GetProcessById(k.Item2);
                    return (k.Item1, p, p.TotalProcessorTime);
                })];
                watch = System.Diagnostics.Stopwatch.StartNew();
                if (walk) ctx.SendNextFrame(InputActions.MoveForward, true);
                return false;
            }
            var elapsed = watch.Elapsed.TotalSeconds;
            if (walk && (int)(elapsed / 2) != leg && elapsed < seconds)
            {
                ctx.SendNextFrame(leg % 2 == 0 ? InputActions.MoveForward : InputActions.MoveBack, false);
                leg = (int)(elapsed / 2);
                ctx.SendNextFrame(leg % 2 == 0 ? InputActions.MoveForward : InputActions.MoveBack, true);
            }
            if (elapsed < seconds) return false;
            if (walk) ctx.SendNextFrame(leg % 2 == 0 ? InputActions.MoveForward : InputActions.MoveBack, false);
            foreach (var (kind, process, cpu) in start)
            {
                process.Refresh();
                var used = (process.TotalProcessorTime - cpu).TotalSeconds;
                ctx.Measured(FormattableString.Invariant($"hold {name} {elapsed:0.0} s: {kind} process {process.Id}: cpu {used:0.00} s ({100 * used / elapsed:0.0} % of one core), ")
                    + FormattableString.Invariant($"working set {process.WorkingSet64 / 1048576} MB (peak {process.PeakWorkingSet64 / 1048576} MB), private {process.PrivateMemorySize64 / 1048576} MB"));
                process.Dispose();
            }
            return true;
        };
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

    protected override bool GameFollows => false;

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

/// <summary>
/// The dungeon's last goodbye waits for its connection (#336): a connection joins the dungeon with Ana's token, the dungeon sends
/// her back, and from then on the connection reads nothing (ENet acknowledges nothing either) until the dungeon has queued its
/// goodbye and half a second more has passed. The dungeon process is still running then, so the goodbye can still be
/// delivered; once the connection reads again it gets <see cref="DisconnectReason.ReturnedToTown"/>, and the process exits
/// cleanly with every character saved.
/// </summary>
public sealed class DungeonGoodbyeHeldScenario : DungeonHandoffScenario
{
    private const double HoldSeconds = 0.5;
    private ulong _doneAtMs;

    public override string Name => "dungeon_goodbye_held";

    protected override bool GameFollows => false;

    public override void Build(ScenarioScript s)
    {
        SetUpToHandoff(s);
        JoinDungeonByHand(s);
        LeaveTown(s, 17);
        WaitRoutine(s, 18, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.At(19, _ => Dungeon!.HoldForTest = true, "the dungeon connection stops reading")
            .WaitUntil(19, "the dungeon saved her, reported it and queued the goodbye", _ =>
                Server!.Lines.Any(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal) && l.Contains("every roster character is let go", StringComparison.Ordinal)), NetSeconds)
            .At(20, _ => _doneAtMs = Time.GetTicksMsec(), "note when")
            .WaitUntil(20, $"{HoldSeconds} s pass with the connection still not reading", _ => Time.GetTicksMsec() - _doneAtMs >= HoldSeconds * 1000 || DungeonExited(), NetSeconds)
            .Check(21, "the dungeon process is still running, its goodbye not yet through", _ => !DungeonExited() && Dungeon!.Goodbye is null)
            .At(21, _ => Dungeon!.HoldForTest = false, "the connection reads again")
            .WaitUntil(22, "it got the goodbye: returned to town", _ => Dungeon!.Goodbye is { Reason: DisconnectReason.ReturnedToTown }, NetSeconds);
        WaitInstanceEnded(s, 23);
        s.At(24, _ => Dungeon?.QueueFree(), "close the connection")
            .End(25);
    }
}
#endif
