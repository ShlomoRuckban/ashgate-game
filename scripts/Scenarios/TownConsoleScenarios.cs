#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Dev;
using Ashgate.Online;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared parts of the console scenarios: the console autoload, the server's state of the bag, and the answers heard.</summary>
public abstract class TownConsoleScenario : EnterWorldScenario
{
    protected const string Item = "gear.worn_sword";

    protected readonly List<ConsoleResultMessage> Answers = [];

    protected static DevConsole Console(ScenarioContext ctx) => ctx.Tree.Root.GetNode<DevConsole>("DevTools/DevConsole");

    /// <summary>Listens to the game's connection for console answers.</summary>
    protected void Listen(ScenarioScript s, int frame) =>
        s.At(frame, ctx => Connection(ctx).MessageReceived += m =>
        {
            if (m is ConsoleResultMessage answer) Answers.Add(answer);
        }, "listen for console answers");

    /// <summary>How many <see cref="Item"/> the server holds in the hero's bag now ("server_state"'s bag part, "slot:definition:count:+level").</summary>
    protected void WaitServerHolds(ScenarioScript s, int frame, int count, string description) =>
        WaitRoutine(s, frame, () => $"server_state {Hero}", r =>
        {
            if (!r.StartsWith("ok ", StringComparison.Ordinal)) throw new ScenarioFailure($"server_state answered '{r}'");
            var bag = r[3..].Split(" | ")[0];
            return bag.Split(',', StringSplitOptions.RemoveEmptyEntries).Count(e => e.Split(':') is [_, Item, ..]) == count;
        }, description);

    /// <summary>The server's log line for the console line <paramref name="line"/> with <paramref name="outcome"/> ("done", "refused").</summary>
    protected string? LogLine(string line, string outcome) =>
        Server!.Lines.FirstOrDefault(l => l.Contains("[server] command from player", StringComparison.Ordinal)
            && l.Contains($": {line} -> {outcome}", StringComparison.Ordinal));
}

/// <summary>
/// A Player account in town: the town's console setup lists no command, so the console key opens nothing (and the game still
/// reads input). A forged console packet from the same connection (sent with no console open) asking for an item is refused
/// by the server with the role it holds, logged with the caller, the line and the outcome, and the bag on the server is unchanged.
/// </summary>
public sealed class TownConsolePlayerRefusedScenario : TownConsoleScenario
{
    private const string Forged = "give " + Item;

    public override string Name => "town_console_player_refused";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "pat", "Pat", 1, 0);
        Listen(s, 4);
        EnterTown(s, 4);
        s.WaitUntil(5, "the town's console setup came", ctx => Connection(ctx).ConsoleSetups == 1, NetSeconds)
            .Check(6, "it lists no command for a Player", ctx => Connection(ctx).ConsoleCommands.Count == 0)
            .Check(6, "the console is closed", ctx => !Console(ctx).IsOpen && Console(ctx).Mode == DevConsole.ConsoleMode.Closed)
            .Tap(7, DevConsole.ToggleAction)
            .Check(9, "the console key opened nothing", ctx => !Console(ctx).IsOpen && !Controls.UiInputGate.IsHeld)
            .Check(10, "the forged console packet is sent", ctx => Connection(ctx).SendConsole(Forged) is not null)
            .WaitUntil(10, "the server answered it", _ => Answers.Count == 1, NetSeconds)
            .Check(11, "refused for the role the server holds", ctx =>
            {
                ctx.Log($"answer: {Answers[0]}");
                return Answers[0] is { Ok: false } a && a.Text.Contains("'give' needs the Dev role (yours is Player)", StringComparison.Ordinal);
            })
            .WaitUntil(11, "the server logged the refusal with the caller", ctx =>
            {
                if (LogLine(Forged, "refused") is not { } line) return false;
                ctx.Log(line);
                return line.Contains("Pat", StringComparison.Ordinal) && line.Contains("Player", StringComparison.Ordinal);
            }, NetSeconds);
        WaitServerHolds(s, 12, 0, "the server's bag holds no item from it");
        s.Check(13, "nothing ran", _ => LogLine(Forged, "done") is null)
            .End(14);
    }
}

/// <summary>
/// A Dev account in town (its role set before the join): the setup lists the Dev commands, the console key opens the console,
/// and <c>give</c> typed into it runs on the server: the item is in the bag the server holds, the game is sent its new state and
/// prints the server's answer, the server logs the run, and the store gets the item.
/// </summary>
public sealed class TownConsoleDevGiveScenario : TownConsoleScenario
{
    private static readonly string Token = Login.FakeAccountService.TokenOf("dee");
    private const string Line = "give " + Item + " rare";

    public override string Name => "town_console_dev_give";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "dee", "Dee", 1, 0);
        WaitRoutine(s, 3, () => $"set_role {Token} Dev", r => r == "ok Dev", "the account is a Dev from its next join", NetSeconds);
        Listen(s, 4);
        EnterTown(s, 4);
        s.WaitUntil(5, "the town's console setup came", ctx => Connection(ctx).ConsoleSetups == 1, NetSeconds)
            .Check(6, "it lists the Dev commands and not the Admin's", ctx =>
            {
                var listed = Connection(ctx).ConsoleCommands;
                ctx.Log($"commands: {string.Join(' ', listed)}");
                return listed.Contains("give") && listed.Contains("level") && listed.Contains("help") && !listed.Contains("stop");
            })
            .Tap(7, DevConsole.ToggleAction)
            .Check(9, "the console key opened the console online, holding the input gate", ctx =>
                Console(ctx) is { IsOpen: true, Mode: DevConsole.ConsoleMode.Online } && Controls.UiInputGate.IsOpenBy(Console(ctx)))
            .At(10, ctx =>
            {
                var field = Console(ctx).InputField;
                field.Text = Line;
                field.EmitSignal(LineEdit.SignalName.TextSubmitted, Line);
            }, "type the give line and press Enter")
            .Check(11, "the line went to the server", ctx => Console(ctx).SentToServer == 1 && Console(ctx).Output.Contains($"> {Line}"))
            .WaitUntil(11, "the server answered", _ => Answers.Count == 1, NetSeconds)
            .Check(12, "it gave the item", _ => Answers[0] is { Ok: true } a && a.Text.StartsWith($"Gave {Item} (rare", StringComparison.Ordinal))
            .Check(12, "the console prints the answer", ctx => Console(ctx).Output.Contains(Answers[0].Text))
            .Check(12, "the game holds the server's new bag", ctx =>
                Connection(ctx).OwnItems?.Bag.Count(b => b.Item.DefinitionId == Item) == 1)
            .WaitUntil(12, "the server logged the run", ctx =>
            {
                if (LogLine(Line, "done") is not { } line) return false;
                ctx.Log(line);
                return line.Contains("Dee", StringComparison.Ordinal) && line.Contains("Dev", StringComparison.Ordinal);
            }, NetSeconds);
        WaitServerHolds(s, 13, 1, "the server's bag holds the item");
        WaitRoutine(s, 13, () => $"stored_state {Hero}", r => r.Split(" | ")[0].Contains($":{Item}:", StringComparison.Ordinal), "the store has the item");
        s.Tap(14, DevConsole.ToggleAction)
            .Check(16, "the console key closed it", ctx => !Console(ctx).IsOpen && !Controls.UiInputGate.IsHeld)
            .End(17);
    }
}

/// <summary>
/// Offline cheats left on at the login screen (a slowed time scale and the hitbox overlay) are turned off when the player
/// enters the online world, where the console sends lines to the server and couldn't turn them off. The time scale is set
/// directly rather than with <c>timescale</c>, which also lowers the tick rate: the harness needs one tick per rendered frame.
/// </summary>
public sealed class TownConsoleLocalCheatsEndScenario : TownConsoleScenario
{
    public override string Name => "town_console_local_cheats_end";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "lee", "Lee", 1, 0);
        s.At(4, ctx =>
            {
                Engine.TimeScale = 0.5;
                Console(ctx).Hitboxes.Enabled = true;
                Console(ctx).RefreshCheatTag();
            }, "leave a slowed time scale and the hitbox overlay on, offline")
            .Check(4, "the corner tag shows both", ctx =>
                Console(ctx).Mode == DevConsole.ConsoleMode.Local && Console(ctx).CheatTag is { Visible: true, Text: "CHEATS: time x0.5, hitboxes" });
        EnterTown(s, 5);
        s.Check(6, "the time scale and the tick rate are back to normal", _ => Engine.TimeScale == 1.0 && Engine.PhysicsTicksPerSecond == 60)
            .Check(6, "the hitbox overlay is off", ctx => !Console(ctx).Hitboxes.Enabled)
            .Check(6, "the corner tag is hidden", ctx => !Console(ctx).CheatTag.Visible)
            .Check(6, "the console says so", ctx => Console(ctx).Output.Contains("Local cheats turned off: the online world runs at normal time."))
            .End(7);
    }
}
#endif
