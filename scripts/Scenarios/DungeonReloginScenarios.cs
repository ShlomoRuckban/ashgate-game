#if DEBUG
using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Ashgate.Characters;
using Ashgate.Combat.Players;
using Ashgate.Dungeon;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// The game killed in a dungeon and a new one logging in within the window (the dungeon holds a dropped player for its reconnect
/// window; here the dead connection may not even be dropped yet): a connection joins the dungeon with Ana's token and then goes silent, sending and
/// acknowledging nothing, as a killed process's does (closing the transport would send ENet's disconnect). Ana's game, still in town with the handoff it didn't follow, goes back to the login
/// screen and enters the world again as Ana. The town routes that join back to the dungeon with a fresh token instead of
/// answering it, the game follows it from the login screen, and the dungeon takes Ana over from the dead connection with her
/// state as it held it, reading nothing: at the pose it held (a routine put her on the entrance hall's floor, away from the entry)
/// and dead with 2 revives left, as a routine set her. The store sees no town read or write for her in between; once the dungeon sends her
/// back, her game joins the town again on its own, and the instance ends with every character saved.
/// </summary>
public sealed class ReloginDuringDungeonWindowScenario : DungeonHandoffScenario
{
    private const int DungeonExp = 3;
    // A pose on the Dungeon scene's entrance hall floor, 2.7 m from its entry (0, 0, 22), where the dungeon holds Ana.
    private static readonly Vector3 HeldAt = new(1, 0, 19.5f);
    private const float HeldYaw = 1.2f;
    private DungeonHandoffMessage? _routed;
    private Action<IMessage>? _watch;

    public override string Name => "relogin_during_dungeon_window";

    protected override bool GameFollows => false;

    public override void Build(ScenarioScript s)
    {
        SetUpToHandoff(s);
        JoinDungeonByHand(s);
        WaitRoutine(s, 16, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRR$"), "the dungeon read Ana once: the town's reads, its saves, the dungeon's reads");
        WaitRoutine(s, 16, () => $"dungeon_routine {InstanceId} place {Hero} 1 0 19.5 {HeldYaw.ToString(CultureInfo.InvariantCulture)}", r => r == "ok sent",
            "the dungeon holds Ana on the entrance hall's floor, away from the entry");
        s.WaitUntil(16, "it placed her", _ => DungeonLine($"{DungeonRoutines.ReplyPrefix} place ok placed"), NetSeconds);
        WaitRoutine(s, 16, () => $"dungeon_routine {InstanceId} life {Hero} dead 2", r => r == "ok sent", "and holds her dead with 2 revives left");
        s.WaitUntil(16, "it set her life", _ => DungeonLine($"{DungeonRoutines.ReplyPrefix} life ok dead 2"), NetSeconds)
            .At(17, _ => Dungeon!.HoldForTest = true, "the dungeon client's process is killed: its connection goes silent")
            .At(17, ctx => WorldEntry.Leave(ctx.Tree, "", logout: false), "Ana's game leaves the town for the login screen")
            .WaitUntil(18, "the select view shows Ana again", ctx => CurrentScreen(ctx) is { Shown: LoginScreen.View.Select, Busy: false } screen
                && screen.Selected?.Id == Hero, NetSeconds)
            .At(18, ctx =>
            {
                _watch = m =>
                {
                    if (m is DungeonHandoffMessage h) _routed ??= h;
                };
                Connection(ctx).MessageReceived += _watch;
            }, "watch the game's connection for the town's answer")
            .At(19, ctx => LoginSteps.Press(CurrentScreen(ctx)!.EnterWorldButton), "a new game of Ana's account enters the world as Ana")
            .WaitUntil(19, "the game is in the dungeon scene", InDungeonScene, NetSeconds)
            .At(20, ctx => Connection(ctx).MessageReceived -= _watch, "stop watching")
            .Check(20, "the town answered the join with the dungeon's port and a fresh token", _ =>
                _routed is { Address: "" } h && h.Port == DungeonPort && h.Token != Handoff!.Token)
            .WaitUntil(20, "the town logged the routed join", _ => Server!.LineWith($"join for character {Hero} is routed back to its dungeon") is not null, NetSeconds)
            .Check(20, "the dungeon let her in as it held her: level 5 with the EXP and the 5 stones", ctx =>
                Connection(ctx).JoinResult is { Joined: true, CharacterName: "Ana" } r && r.CharacterId == Hero && HasStartState(Connection(ctx)))
            .WaitUntil(20, "the dungeon took her over from the dead connection, reading nothing", _ =>
                DungeonLine("again (resumed, nothing read)") && DungeonLine("(resumed)"), NetSeconds)
            .WaitUntil(20, "the dungeon put her back at the pose it held, dead with 2 revives left", _ => DungeonLine("comes back at its held pose (1, 0, 19.5), dead, 2 revives left"), NetSeconds)
            .Check(20, "her game's player is there, not at the dungeon's entry", _ => PlayerController.Local is { } p
                && new Vector2(p.GlobalPosition.X - HeldAt.X, p.GlobalPosition.Z - HeldAt.Z).Length() < 0.1f && Mathf.Abs(p.GlobalPosition.Y - HeldAt.Y) < 0.2f
                && p.GlobalPosition.DistanceTo(new Vector3(0, 0, 22)) > 2 && Mathf.Abs(Mathf.AngleDifference(p.Rotation.Y, HeldYaw)) < 0.01f)
            .Check(20, "and dead", _ => PlayerController.Local is { Life.State: LifeState.Dead })
            .At(20, ctx => ctx.Screenshot("held_pose_dead"), "picture her back dead at the held pose")
            .At(20, _ => Dungeon?.QueueFree(), "close the dead connection");
        WaitRoutine(s, 21, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRR$"),
            "the store still holds only those calls: no town read or write for Ana, no second dungeon read");
        WaitRoutine(s, 22, () => $"dungeon_routine {InstanceId} add_exp {Hero} {DungeonExp}", r => r == "ok sent", $"Ana gains {DungeonExp} EXP in the dungeon");
        s.WaitUntil(22, "the dungeon granted it", _ => Server!.LineWith($"{DungeonRoutines.ReplyPrefix} add_exp ok 5 {Exp + DungeonExp}") is not null, NetSeconds);
        WaitRoutine(s, 22, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(23, "her game joined the town again on its own", ctx => InTown(ctx) && WorldEntry.InTown && !WorldTravel.Active(ctx.Tree), NetSeconds)
            .Check(24, $"back in town as Ana, level 5 with {Exp + DungeonExp} EXP: the dungeon's save of the resumed player", ctx =>
                WorldEntry.CharacterId == Hero && Connection(ctx).OwnSkills is { Level: 5 } skills && skills.Exp == Exp + DungeonExp);
        WaitRoutine(s, 24, () => $"store_log {Hero}", r => Regex.IsMatch(Calls(r), "^RRRW+RRRW+RRR$"),
            "the store log: the town's reads, its saves, the dungeon's reads, its saves, the town's reads; every write stored");
        WaitInstanceEnded(s, 25);
        s.End(26);
    }

    private bool DungeonLine(string text) => Server!.Lines.Any(l => l.Contains($"[dungeon {InstanceId}]", StringComparison.Ordinal) && l.Contains(text, StringComparison.Ordinal));

    private static bool InDungeonScene(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene is DungeonRun { Online: true } && WorldEntry.InDungeon && PlayerController.Local is { } p && p.IsNodeReady()
        && !WorldTravel.Active(ctx.Tree);
}

/// <summary>
/// One character per account across the town and its dungeons: while Ana's game plays her in the dungeon, a connection of her
/// account joins the town as Beta, another character of the account. The town asks the dungeon to drop Ana; the dungeon saves
/// her, lets her go and tells her game why (the replaced goodbye), which goes back to the select view. Only then does the town
/// read Beta: the store's one log has Ana's dungeon save before Beta's first read. Beta is the account's one online character,
/// and the instance ends with every character saved.
/// </summary>
public sealed class DungeonSameAccountJoinScenario : DungeonHandoffScenario
{
    private ClientConnection? _beta;
    private Guid _alt;

    public override string Name => "dungeon_same_account_join";

    public override void Build(ScenarioScript s)
    {
        SetUpToHandoff(s);
        var mark = -1;
        s.At(13, _ => mark = AskRoutine(Server!, $"seed_alt {FakeAccountService.TokenOf("ana")} Beta 2 0"), "seed Beta on Ana's account")
            .WaitUntil(13, "Beta is seeded", _ =>
            {
                if (RoutineReply(Server!, mark, "seed_alt") is not { } reply) return false;
                var parts = reply.Split(' ');
                if (parts.Length != 3 || parts[0] != "ok" || !Guid.TryParse(parts[2], out _alt)) throw new ScenarioSetupError($"seed_alt answered '{reply}'");
                return true;
            }, NetSeconds, setup: true)
            .WaitUntil(13, "Ana's game followed the handoff into the dungeon", ctx =>
                ctx.Tree.CurrentScene is DungeonRun { Online: true } && WorldEntry.InDungeon && !WorldTravel.Active(ctx.Tree), NetSeconds);
        // The dungeon saves only what changed, so Ana gains EXP there to give her drop a save to log.
        WaitRoutine(s, 13, () => $"dungeon_routine {InstanceId} add_exp {Hero} 3", r => r == "ok sent", "Ana gains 3 EXP in the dungeon");
        s.WaitUntil(13, "the dungeon granted it", _ => Server!.LineWith($"{DungeonRoutines.ReplyPrefix} add_exp ok 5 {Exp + 3}") is not null, NetSeconds);
        ConnectToTown(s, 14, "Beta", c => _beta = c);
        Join(s, 15, () => _beta!, FakeAccountService.TokenOf("ana"), () => _alt);
        s.Check(16, "Beta joined the town", _ => _beta!.JoinResult is { Joined: true } r && r.CharacterId == _alt)
            .WaitUntil(16, "Ana's game is back on the select view with the replaced text", SentBackReplaced, NetSeconds)
            .Check(17, "it heard the replaced goodbye from the dungeon", ctx => Connection(ctx).Goodbye?.Reason == DisconnectReason.ReplacedByNewerJoin)
            .WaitUntil(17, "the town asked the dungeon to drop Ana", _ => Server!.LineWith($"is asked to save and let go of character {Hero} (SameAccountJoin)") is not null, NetSeconds);
        WaitRoutine(s, 17, () => $"store_log {Hero} {_alt}", r => SavedBeforeRead(r),
            "the store's one log: Ana's reads and saves in town, her reads and save in the dungeon, and only then Beta's reads");
        WaitLeases(s, 17, "1 0 0 0 0", "one online lease");
        WaitRoutine(s, 18, () => "players", r => r.StartsWith("ok 1 ", StringComparison.Ordinal) && r.EndsWith($":{_alt}", StringComparison.Ordinal),
            "the town holds one player, Beta");
        WaitInstanceEnded(s, 19);
        s.At(20, _ => _beta?.QueueFree(), "close Beta's connection")
            .End(21);
    }

    // "ok <call>:<stored>:<1 Ana or 2 Beta>,...": Ana's calls end with her dungeon save, every one stored, before Beta's first call.
    private static bool SavedBeforeRead(string reply)
    {
        var entries = reply[3..].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(':')).ToList();
        var firstBeta = entries.FindIndex(e => e is [_, _, "2"]);
        if (firstBeta < 0) return false;
        var ana = string.Concat(entries.Take(firstBeta).Select(e => e switch
        {
            [var call, _, "1"] when call.StartsWith("Get", StringComparison.Ordinal) => "R",
            [var call, "s", "1"] when call.StartsWith("Set", StringComparison.Ordinal) => "W",
            _ => "-",
        }));
        return Regex.IsMatch(ana, "^RRRW+RRRW+$") && entries.Skip(firstBeta).All(e => e is [_, _, "2"]);
    }
}
#endif
