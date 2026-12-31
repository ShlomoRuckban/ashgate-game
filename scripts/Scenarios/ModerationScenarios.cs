#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ashgate.Login;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>
/// The Moderator tools in town. Ana (the game, a Player), Mo (a bot connection whose account is a Moderator) and Bo (a bot, a
/// Player) are in town, the town writing its log of chat and commands to a file. Bo's forged <c>kick</c> is refused for his role.
/// Ana says a line Mo hears. Mo kicks Bo: Bo's connection is told it was kicked. Mo mutes Ana: her next line is refused with
/// the mute's reason on her chat, and Mo doesn't hear it. Mo's <c>logs</c> shows Ana's line, the kick, the mute and her refused
/// line, and the file holds them too. Mo unmutes Ana and hears her again.
/// </summary>
public sealed class TownModeratorKickMuteLogsScenario : EnterWorldScenario
{
    private const string Hello = "hello square";
    private const string Hushed = "can anyone hear me";
    private const string Back = "back again";

    private readonly PartyBot _mo = new("Mo"), _bo = new("Bo");
    private readonly List<ConsoleResultMessage> _moAnswers = [], _boAnswers = [];
    private readonly string _logFile = Path.Combine(Path.GetTempPath(), $"ashgate-moderation-{Guid.NewGuid():N}.log").Replace('\\', '/');

    public override string Name => "town_moderator_kick_mute_logs";

    private void MoSends(ScenarioScript s, int frame, string line) =>
        s.At(frame, _ =>
        {
            if (_mo.Connection?.SendConsole(line) is null) throw new ScenarioFailure($"Mo couldn't send '{line}'");
        }, $"Mo types '{line}' in the console");

    private bool MoHeard(string text) => _mo.Lines.Any(l => l.Channel == ChatChannel.Nearby && l.SenderName == "Ana" && l.Text == text);

    private string ReadLogFile()
    {
        // The town keeps it open and shares it for reading.
        using var stream = new FileStream(_logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public override void Build(ScenarioScript s)
    {
        s.At(0, _ =>
        {
            // Files a failed run left behind, so the temp folder doesn't fill up.
            foreach (var old in Directory.GetFiles(Path.GetTempPath(), "ashgate-moderation-*.log*"))
            {
                try
                {
                    File.Delete(old);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // In use; the next run clears it.
                }
            }
        }, "clear old moderation log files");
        SetUpAndLogIn(s, "ana", "Ana", 3, 0, config: $$"""{ "port": {port}, "store": "memory", "server_log_file": "{{_logFile}}" }""");
        Seed(s, 3, "mo", _mo.Token, "Mo", 5, 0, id => _mo.Character = id);
        Seed(s, 3, "bo", _bo.Token, "Bo", 4, 0, id => _bo.Character = id);
        WaitRoutine(s, 3, () => $"set_role {_mo.Token} Moderator", r => r == "ok Moderator", "Mo's account is a Moderator from its next join", NetSeconds);
        EnterTown(s, 4);
        var frame = 5;
        foreach (var (bot, answers) in new[] { (_mo, _moAnswers), (_bo, _boAnswers) })
        {
            s.At(frame, ctx =>
                {
                    bot.Connect(ctx, Server!.Port);
                    bot.Connection!.MessageReceived += m =>
                    {
                        if (m is ConsoleResultMessage answer) answers.Add(answer);
                    };
                }, $"connect {bot.Name}")
                .WaitUntil(frame, $"{bot.Name} is welcomed", _ => bot.Connection!.Status == ConnectionStatus.Connected, NetSeconds, setup: true);
            Join(s, frame + 1, () => bot.Connection!, bot.Token, () => bot.Character);
            s.Check(frame + 1, $"{bot.Name} joined the town", _ => bot.Connection!.JoinResult is { Joined: true });
            frame += 2;
        }

        s.WaitUntil(9, "Mo's console setup lists the Moderator tools and no Dev command", _ =>
                _mo.Connection!.ConsoleCommands is var listed && new[] { "kick", "mute", "unmute", "logs" }.All(listed.Contains) && !listed.Contains("give"), NetSeconds)
            .At(10, _ =>
            {
                if (_bo.Connection?.SendConsole("kick Mo") is null) throw new ScenarioFailure("Bo couldn't send");
            }, "Bo sends a forged console line: kick Mo")
            .WaitUntil(10, "the town refused it for Bo's role", _ =>
                _boAnswers.Count == 1 && _boAnswers[0] is { Ok: false } a && a.Text.Contains("'kick' needs the Moderator role (yours is Player)", StringComparison.Ordinal), NetSeconds)
            .Check(10, "Mo is still connected", _ => _mo.Connection!.Goodbye is null)
            .At(11, ctx => ChatBench.Say(ctx, Hello), "Ana says a line")
            .WaitUntil(11, "Mo heard it", _ => MoHeard(Hello), NetSeconds);

        MoSends(s, 12, "kick Bo being rude");
        s.WaitUntil(12, "the town answered Mo: Bo is kicked", _ => _moAnswers.Count == 1 && _moAnswers[0] is { Ok: true, Text: "Kicked Bo: disconnected from the town." }, NetSeconds)
            .WaitUntil(12, "Bo's connection was told it was kicked", _ => _bo.Connection?.Goodbye is { Reason: DisconnectReason.Kicked }, NetSeconds)
            .WaitUntil(12, "the town saved Bo and let him go", _ =>
                Server!.Lines.Any(l => l.Contains($"character {_bo.Character} (player", StringComparison.Ordinal) && l.Contains(") saved and let go", StringComparison.Ordinal)), NetSeconds);

        MoSends(s, 13, "mute Ana 5");
        s.WaitUntil(13, "the town answered Mo: Ana is muted", _ => _moAnswers.Count == 2 && _moAnswers[1] is { Ok: true, Text: "Muted Ana for 5 minutes." }, NetSeconds)
            .At(14, ctx => ChatBench.Say(ctx, Hushed), "Ana says another line")
            .WaitUntil(14, "her chat shows the mute's reason", ctx => ChatBench.Shows(ctx, ChatChannel.System, "", ChatWindow.RefusalText(ChatRefusal.Muted)), NetSeconds)
            .Check(15, "Mo didn't hear it", _ => !MoHeard(Hushed));

        MoSends(s, 16, "logs");
        s.WaitUntil(16, "the town answered Mo's logs", _ => _moAnswers.Count == 3, NetSeconds)
            .Check(17, "logs shows Ana's line, the kick, the mute and her refused line", ctx =>
            {
                var text = _moAnswers[2].Text;
                ctx.Log($"logs: {text.Replace('\n', '|')}");
                return _moAnswers[2].Ok && text.Contains($"chat [Nearby] from player {AnaId} (Ana, ", StringComparison.Ordinal) && text.Contains($"): {Hello}", StringComparison.Ordinal)
                    && text.Contains("kick by Mo: Bo (account ", StringComparison.Ordinal) && text.Contains("note: being rude", StringComparison.Ordinal)
                    && text.Contains("mute by Mo: Ana (account ", StringComparison.Ordinal)
                    && text.Contains($"): {Hushed} -> refused: Muted", StringComparison.Ordinal);
            })
            .WaitUntil(17, "the log file on the town's PC holds them too", _ =>
            {
                var file = ReadLogFile();
                return file.Contains("kick by Mo: Bo", StringComparison.Ordinal) && file.Contains("mute by Mo: Ana", StringComparison.Ordinal)
                    && file.Contains($"{Hushed} -> refused: Muted", StringComparison.Ordinal) && file.Contains(": logs -> done", StringComparison.Ordinal);
            }, NetSeconds);

        MoSends(s, 18, "unmute Ana");
        s.WaitUntil(18, "the town answered Mo: Ana is unmuted", _ => _moAnswers.Count == 4 && _moAnswers[3] is { Ok: true, Text: "Unmuted Ana." }, NetSeconds)
            .At(19, ctx => ChatBench.Say(ctx, Back), "Ana says a line again")
            .WaitUntil(19, "Mo hears her again", _ => MoHeard(Back), NetSeconds)
            .At(20, _ =>
            {
                _mo.Connection?.QueueFree();
                _bo.Connection?.QueueFree();
                // The town opens its log shared for deleting, so it goes now though the town still runs.
                File.Delete(_logFile);
                File.Delete(_logFile + ".1");
            }, "close the bots and delete the log file")
            .Check(20, "the log file is gone", _ => !File.Exists(_logFile))
            .End(21);
    }

    private static long AnaId => WorldEntry.PlayerId;
}

/// <summary>
/// The Moderator tools on a dungeon's player. Ana (the game, her account a Moderator) and Bo (a bot) run a dungeon as a party;
/// the dungeon sends Ana back to town. From town she mutes Bo: the town tells his dungeon, and his party line there is refused as
/// muted and never reaches Ana. Then she kicks him: his dungeon tells him he was kicked, saves him and lets him go, the town has
/// his character back, and the dungeon process exits with nobody left in it.
/// </summary>
public sealed class DungeonModeratorMuteKickScenario : DungeonPartyScenario
{
    private const string Hushed = "bo from below";
    private readonly List<ConsoleResultMessage> _answers = [];
    private readonly List<ChatRefusal> _boRefusals = [];

    public override string Name => "dungeon_moderator_mute_kick";

    protected override void BeforeEnter(ScenarioScript s, int frame) =>
        WaitRoutine(s, frame, () => $"set_role {FakeAccountService.TokenOf("ana")} Moderator", r => r == "ok Moderator", "Ana's account is a Moderator from its next join", NetSeconds);

    private void AnaSends(ScenarioScript s, int frame, string line) =>
        s.At(frame, ctx =>
        {
            if (Connection(ctx).SendConsole(line) is null) throw new ScenarioFailure($"Ana couldn't send '{line}'");
        }, $"Ana sends '{line}' from her console");

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        s.At(17, ctx =>
        {
            Connection(ctx).MessageReceived += m =>
            {
                if (m is ConsoleResultMessage answer) _answers.Add(answer);
            };
            _bo.Connection!.MessageReceived += m =>
            {
                if (m is ChatRefusedMessage refused) _boRefusals.Add(refused.Reason);
            };
        }, "listen for Ana's console answers and Bo's chat refusals");
        WaitRoutine(s, 17, () => $"dungeon_routine {InstanceId} send_back {Hero}", r => r == "ok sent", "ask the dungeon to send Ana back");
        s.WaitUntil(18, "Ana's game joined the town again on its own", BackInTown, NetSeconds)
            .WaitUntil(18, "the town's console setup lists the Moderator tools for her", ctx => Connection(ctx).ConsoleCommands.Contains("mute"), NetSeconds);

        AnaSends(s, 19, "mute Bo");
        s.WaitUntil(19, "the town answered: Bo is muted", _ => _answers.Count == 1 && _answers[0] is { Ok: true, Text: "Muted Bo until the server restarts." }, NetSeconds)
            .WaitUntil(19, "Bo's dungeon took the mute", _ => Server!.LineWith(DungeonServer.MuteLine(_bo.Character, true)) is not null, NetSeconds)
            .At(20, _ => _bo.Say(Hushed), "Bo says a line in the dungeon")
            .WaitUntil(20, "the dungeon refused it as muted", _ => _boRefusals.Contains(ChatRefusal.Muted), NetSeconds)
            .Check(21, "it reached nobody: not Bo's own chat, not Ana's in town", ctx =>
                !BoGot(ChatChannel.Party, "Bo", Hushed) && !ChatBench.Shows(ctx, ChatChannel.Party, "Bo", Hushed));

        AnaSends(s, 22, "kick Bo");
        s.WaitUntil(22, "the town answered: Bo's dungeon drops him", _ => _answers.Count == 2 && _answers[1] is { Ok: true, Text: "Kicked Bo: its dungeon saves it and disconnects it." }, NetSeconds)
            .WaitUntil(22, "the dungeon told Bo he was kicked", _ => _bo.Connection!.Goodbye is { Reason: DisconnectReason.Kicked }, NetSeconds)
            .WaitUntil(22, "the dungeon saved Bo and let him go", _ => Server!.LineWith($"saved and let go of character {_bo.Character}") is not null, NetSeconds)
            .WaitUntil(22, "the town has Bo's character back", _ => Server!.LineWith($"character {_bo.Character} is the town's again (saved by the dungeon)") is not null, NetSeconds);
        WaitInstanceEnded(s, 23);
        s.At(24, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(25);
    }
}
#endif
