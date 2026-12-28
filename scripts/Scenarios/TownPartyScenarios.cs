#if DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Chat;
using Ashgate.Online.Parties;
using Ashgate.Online.Protocol;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// A second player in the town for the party scenarios: an in-process connection joined as a seeded character, with the same
/// <see cref="PartyView"/> the game's party frame reads, fed by what the town sends it.
/// </summary>
internal sealed class PartyBot
{
    public PartyBot(string name) => Name = name;

    public string Name { get; }

    public Guid Character { get; set; }

    public ClientConnection? Connection { get; private set; }

    public PartyView View { get; } = new();

    public List<ChatLineMessage> Lines { get; } = [];

    /// <summary>The chat lines its party messages made, as the game would show them.</summary>
    public List<string> Notices { get; } = [];

    public long Id => Connection?.JoinResult?.PlayerId ?? 0;

    public string Token => $"token_party_{Name.ToLowerInvariant()}";

    /// <summary>Under the root: the scene the scenario started in goes at Enter world.</summary>
    public void Connect(ScenarioContext ctx, int port)
    {
        Connection = new ClientConnection { Name = $"PartyBot{Name}" };
        ctx.Tree.Root.AddChild(Connection);
        Connection.TreeExiting += () => Connection = null;
        Connection.MessageReceived += m =>
        {
            View.Self = Id;
            if (m is ChatLineMessage line) Lines.Add(line);
            if (View.Apply(m) is { } text) Notices.Add(text);
        };
        Connection.ConnectTo("127.0.0.1", port);
    }

    public void Say(string text)
    {
        if (Connection?.SendChat(ChatChannel.Nearby, text) != true) throw new ScenarioFailure($"{Name} couldn't send '{text}'");
    }

    public void Answer(long inviter, bool accept)
    {
        if (Connection?.SendPartyCommand(accept ? PartyCommand.Accept : PartyCommand.Decline, inviter) is not { } sequence)
            throw new ScenarioFailure($"{Name} couldn't answer the invite");
        View.Answering(sequence, inviter);
    }

    public bool HasInviteFrom(long inviter) => View.Invites.Any(i => i.Inviter == inviter);

    public string Describe() => $"{Name}: party {View.State.PartyId} leader {View.State.Leader} members [{string.Join(", ", View.State.Members.Select(m => $"{m.Name} Lv {m.Level} {m.Hp}/{m.MaxHp}"))}]";
}

/// <summary>Shared parts of the party scenarios: the game's party HUD and the second players.</summary>
public abstract class TownPartyScenario : EnterWorldScenario
{
    private protected readonly PartyBot Bo = new("Bo"), Cy = new("Cy"), Di = new("Di");

    protected static PartyHud Hud(ScenarioContext ctx) => PartyHud.In(ctx.Tree) ?? throw new ScenarioSetupError("no party HUD autoload");

    /// <summary>Logs the game in as Ana (level 3), seeds the three bots (levels 4, 6 and 2), enters the town and joins the bots.</summary>
    protected void SetUp(ScenarioScript s, string config = MemoryConfig)
    {
        SetUpAndLogIn(s, "ana", "Ana", 3, 0, config: config);
        var level = new Dictionary<string, int> { ["Bo"] = 4, ["Cy"] = 6, ["Di"] = 2 };
        foreach (var bot in new[] { Bo, Cy, Di })
            Seed(s, 3, bot.Name.ToLowerInvariant(), bot.Token, bot.Name, level[bot.Name], 0, id => bot.Character = id);
        BeforeEnter(s, 4);
        EnterTown(s, 4);
        var frame = 5;
        foreach (var bot in new[] { Bo, Cy, Di })
        {
            s.At(frame, ctx => bot.Connect(ctx, Server!.Port), $"connect {bot.Name}")
                .WaitUntil(frame, $"{bot.Name} is welcomed", _ => bot.Connection!.Status == ConnectionStatus.Connected, NetSeconds, setup: true);
            Join(s, frame + 1, () => bot.Connection!, bot.Token, () => bot.Character);
            s.Check(frame + 1, $"{bot.Name} joined the town", _ => bot.Connection!.JoinResult is { Joined: true });
            frame += 2;
        }
    }

    /// <summary>Steps on <paramref name="frame"/> before Enter world is pressed.</summary>
    protected virtual void BeforeEnter(ScenarioScript s, int frame)
    {
    }

    protected static long AnaId => WorldEntry.PlayerId;

    /// <summary>A chat line the game's chat shows as a system line.</summary>
    protected static bool ShowsSystem(ScenarioContext ctx, string text) => ChatBench.Shows(ctx, ChatChannel.System, "", text);

    protected static string Describe(ScenarioContext ctx)
    {
        var view = Hud(ctx).View;
        return $"Ana: party {view.State.PartyId} leader {view.State.Leader} members [{string.Join(", ", view.State.Members.Select(m => m.Name))}] "
            + $"invites [{string.Join(", ", view.Invites.Select(i => i.InviterName))}]; frame '{Hud(ctx).Header.Text}' rows [{string.Join(" | ", Hud(ctx).RowTexts)}]";
    }

    private protected void CloseBots(ScenarioScript s, int frame) =>
        s.At(frame, _ =>
        {
            foreach (var bot in new[] { Bo, Cy, Di }) bot.Connection?.QueueFree();
        }, "close the bots");

    /// <summary>The ids of a view's members in join order.</summary>
    private protected static long[] Ids(PartyView view) => [.. view.State.Members.Select(m => m.Player)];
}

/// <summary>
/// The game (Ana, level 3) invites Bo (level 4) and Cy (level 6) by typing <c>/invite</c> in chat; both accept, and all three see
/// a party of 3 with Ana leading: the game's frame lists Bo and Cy with their levels and HP, the bots' views the three members.
/// With the chat's Tab on party, Ana's line reaches Bo and Cy as a party line and never Di (in town, outside the party); a
/// nearby line after it does reach Di, so Di's chat was live.
/// </summary>
public sealed class TownPartyChatScenario : TownPartyScenario
{
    private const string PartyLine = "party hello";
    private const string NearbyLine = "nearby check";

    public override string Name => "town_party_chat";

    public override void Build(ScenarioScript s)
    {
        SetUp(s);
        s.Check(11, "the frame is hidden without a party, the chat's party tab greyed", ctx =>
                !Hud(ctx).Frame.IsVisibleInTree() && !ChatBench.Window(ctx).InParty)
            .At(11, ctx => ChatBench.Say(ctx, "/invite Bo"), "Ana types /invite Bo")
            .WaitUntil(11, "Bo got Ana's invite", _ => Bo.HasInviteFrom(AnaId), NetSeconds)
            .At(12, ctx => ChatBench.Say(ctx, "/invite cy"), "Ana types /invite cy (any case)")
            .WaitUntil(12, "Cy got Ana's invite", _ => Cy.HasInviteFrom(AnaId), NetSeconds)
            .WaitUntil(12, "the game says both invites went out", ctx =>
                ShowsSystem(ctx, "You invited Bo to your party.") && ShowsSystem(ctx, "You invited Cy to your party."), NetSeconds)
            .At(13, _ =>
            {
                Bo.Answer(AnaId, accept: true);
                Cy.Answer(AnaId, accept: true);
            }, "Bo and Cy accept")
            .WaitUntil(13, "all three see a party of 3", ctx =>
                Hud(ctx).View.State.Members.Count == 3 && Bo.View.State.Members.Count == 3 && Cy.View.State.Members.Count == 3, NetSeconds)
            .At(14, ctx => ctx.Log($"{Describe(ctx)}; {Bo.Describe()}; {Cy.Describe()}"), "log the views")
            .Check(14, "every view has Ana leading Ana, Bo and Cy in join order", ctx =>
                new[] { Hud(ctx).View, Bo.View, Cy.View }.All(v => v.State.Leader == AnaId && Ids(v).SequenceEqual([AnaId, Bo.Id, Cy.Id])))
            .Check(14, "the members' levels are the seeded ones and their HP full", _ =>
                Bo.View.State.Members.Select(m => m.Level).SequenceEqual([3, 4, 6]) && Bo.View.State.Members.All(m => m.Hp == m.MaxHp && m.MaxHp > 0))
            .Check(14, "the game's frame shows the party of 3 with Bo and Cy, their levels and HP", ctx =>
            {
                var hud = Hud(ctx);
                var others = hud.View.Others.ToList();
                return hud.Frame.IsVisibleInTree() && hud.Header.Text == PartyHud.HeaderText(3, leader: true) && others.Count == 2
                    && hud.RowTexts.SequenceEqual(others.Select(m => $"{PartyHud.MemberLine(m.Name, m.Level, false)} {HpHud.Text(m.Hp, m.MaxHp)}"))
                    && hud.RowTexts[0].StartsWith("Bo  Lv 4", StringComparison.Ordinal) && hud.RowTexts[1].StartsWith("Cy  Lv 6", StringComparison.Ordinal);
            })
            .Check(14, "the chat's party tab is live", ctx => ChatBench.Window(ctx).InParty)
            .Screenshot(15, "frame_three");

        s.Tap(16, InputActions.ChatChannel)
            .Check(17, "Tab with the chat closed changes nothing", ctx => ChatBench.Window(ctx) is { IsOpen: false, TownChannel: ChatChannel.Nearby })
            .Tap(18, InputActions.Chat)
            .Tap(20, InputActions.ChatChannel)
            .Check(21, "Tab in the open chat picked the party channel", ctx => ChatBench.Window(ctx) is { IsOpen: true, Channel: ChatChannel.Party })
            .At(21, _ => ChatBench.Type(PartyLine), "type a party line")
            .Screenshot(23, "typing_party")
            .Tap(23, InputActions.Chat)
            .WaitUntil(24, "Bo and Cy got Ana's party line", _ =>
                new[] { Bo, Cy }.All(b => b.Lines.Any(l => l is { Channel: ChatChannel.Party, SenderName: "Ana", Text: PartyLine })), NetSeconds)
            .WaitUntil(24, "the game shows its own party line", ctx => ChatBench.Shows(ctx, ChatChannel.Party, "Ana", PartyLine), NetSeconds)
            .Screenshot(25, "party_line")
            .At(25, ctx =>
            {
                ChatBench.Window(ctx).Open();
                ChatBench.Window(ctx).SwitchChannel();
                ChatBench.Window(ctx).Cancel();
                ChatBench.Say(ctx, NearbyLine);
            }, "Tab back to nearby and say a nearby line")
            .WaitUntil(25, "Di got the nearby line", _ => Di.Lines.Any(l => l is { Channel: ChatChannel.Nearby, Text: NearbyLine }), NetSeconds)
            .Check(26, "Di never got the party line (one ordered channel: it would have come first)", _ => Di.Lines.All(l => l.Text != PartyLine))
            .Check(26, "Di is in no party", _ => !Di.View.InParty);
        CloseBots(s, 27);
        s.End(28);
    }

    private const string StaleLine = "a line from before Enter world";
    private const string JoinLine = "a line that came during the join";
    private Action<IMessage>? _onJoin;

    /// <summary>
    /// A line already in the chat goes when the session begins; a line that arrives once the town answered the join (before the
    /// town scene loads, as chat on its own channel can) stays.
    /// </summary>
    protected override void BeforeEnter(ScenarioScript s, int frame)
    {
        s.At(frame, ctx =>
        {
            ChatWindow.SystemLine(ctx.Tree, StaleLine);
            var tree = ctx.Tree;
            _onJoin = m =>
            {
                if (m is not JoinResultMessage) return;
                ChatWindow.SystemLine(tree, JoinLine);
                Connection(ctx).MessageReceived -= _onJoin;
            };
            Connection(ctx).MessageReceived += _onJoin;
        }, "a line in the chat, and one more when the join is answered");
        s.Check(frame + 1, "in town, the line from before is gone and the one from the join is kept", ctx =>
        {
            ctx.Log($"lines: {ChatBench.Describe(ctx)}");
            return !ShowsSystem(ctx, StaleLine) && ShowsSystem(ctx, JoinLine);
        });
    }
}

/// <summary>
/// The party ends while Ana types a party line: Bo, her only member, types <c>/leave</c> with her chat open on party. Enter still
/// sends it as a party line, which the town refuses ("You are not in a party."), so Di, standing nearby, never gets it; once the
/// chat closes the channel is nearby again, and Ana's next line does reach Di.
/// </summary>
public sealed class TownPartyEndsWhileTypingScenario : TownPartyScenario
{
    private const string PartyLine = "for the party only";
    private const string NearbyLine = "nearby after";

    public override string Name => "town_party_ends_typing";

    public override void Build(ScenarioScript s)
    {
        SetUp(s);
        s.At(11, ctx => ChatBench.Say(ctx, "/invite Bo"), "Ana types /invite Bo")
            .WaitUntil(11, "Bo got Ana's invite", _ => Bo.HasInviteFrom(AnaId), NetSeconds)
            .At(12, _ => Bo.Answer(AnaId, accept: true), "Bo accepts")
            .WaitUntil(12, "Ana and Bo are a party", ctx => Hud(ctx).View.State.Members.Count == 2 && Bo.View.State.Members.Count == 2, NetSeconds)
            .Check(13, "the chat's party tab is live", ctx => ChatBench.Window(ctx).InParty)
            .Tap(14, InputActions.Chat)
            .Tap(16, InputActions.ChatChannel)
            .Check(17, "the open chat is on party", ctx => ChatBench.Window(ctx) is { IsOpen: true, Channel: ChatChannel.Party })
            .At(17, _ => ChatBench.Type(PartyLine), "type a party line")
            .At(18, _ => Bo.Say("/leave"), "Bo types /leave")
            .WaitUntil(18, "Ana's party ended and the chat knows", ctx => !Hud(ctx).View.InParty && !ChatBench.Window(ctx).InParty && !Bo.View.InParty, NetSeconds)
            .Check(19, "the open chat still sends what Ana picked", ctx => ChatBench.Window(ctx) is { IsOpen: true, Channel: ChatChannel.Party })
            .Tap(20, InputActions.Chat)
            .WaitUntil(21, "the town refused the party line", ctx => ShowsSystem(ctx, ChatWindow.RefusalText(ChatRefusal.NotInParty)), NetSeconds)
            .Check(22, "the closed chat is back on nearby", ctx => ChatBench.Window(ctx) is { IsOpen: false, Channel: ChatChannel.Nearby })
            .At(22, ctx => ChatBench.Say(ctx, NearbyLine), "Ana says a nearby line")
            .WaitUntil(22, "Di got the nearby line", _ => Di.Lines.Any(l => l is { Channel: ChatChannel.Nearby, SenderName: "Ana", Text: NearbyLine }), NetSeconds)
            .Check(23, "nobody got the party line (one ordered channel: it would have come first)", ctx =>
            {
                ctx.Log($"Di's lines: {string.Join(" | ", Di.Lines.Select(l => $"{l.Channel} {l.SenderName}: {l.Text}"))}");
                return new[] { Bo, Cy, Di }.All(b => b.Lines.All(l => l.Text != PartyLine));
            });
        CloseBots(s, 24);
        s.End(25);
    }
}

/// <summary>
/// Invites the game answers and the lead passing, on a town whose invites run out after 180 ticks (3 s). Di invites Ana: the
/// prompt shows Di, Ana presses Decline, nobody is in a party. Cy invites Ana and nobody answers: the invite runs out, the
/// prompt goes, still no party. Bo invites Ana, Ana presses Accept, Bo invites Cy, Cy accepts: a party of 3 led by Bo, which
/// the game's frame shows. Bo's invite to Di is declined and Ana's invite to Di runs out: the party stays as it was. Bo types
/// <c>/leave</c>: the lead passes to Ana (the longest-standing member left), and her frame says she leads.
/// </summary>
public sealed class TownPartyLeadScenario : TownPartyScenario
{
    private const int ExpiryTicks = 180;
    private long[] _party = [];

    public override string Name => "town_party_lead";

    public override void Build(ScenarioScript s)
    {
        SetUp(s, config: $$"""{ "port": {port}, "store": "memory", "party_invite_expiry_ticks": {{ExpiryTicks}} }""");

        // Declined: the prompt's Decline button.
        s.At(11, _ => Di.Say("/invite Ana"), "Di invites Ana")
            .WaitUntil(11, "the game's prompt shows Di's invite", ctx => Hud(ctx).Prompt.IsVisibleInTree() && Hud(ctx).PromptText.Text == PartyHud.PromptLine("Di"), NetSeconds)
            .Check(12, "the prompt has Accept and Decline and takes no input gate", ctx =>
                Hud(ctx).AcceptButton.IsVisibleInTree() && Hud(ctx).DeclineButton.IsVisibleInTree() && !UiInputGate.IsHeld)
            .Check(12, "the chat says who invited", ctx => ShowsSystem(ctx, PartyText.Invited("Di")))
            .Screenshot(12, "invite_prompt")
            .At(13, ctx => LoginSteps.Press(Hud(ctx).DeclineButton), "Ana presses Decline")
            .WaitUntil(13, "the prompt went and Di heard the decline", ctx =>
                !Hud(ctx).Prompt.IsVisibleInTree() && Di.Notices.Contains("Ana declined your invite."), NetSeconds)
            .Check(14, "nobody is in a party", ctx => !Hud(ctx).View.InParty && !Di.View.InParty)
            .Check(14, "the game says it declined", ctx => ShowsSystem(ctx, "You declined Di's invite."));

        // Expired: nobody answers Cy's invite.
        s.At(15, _ => Cy.Say("/invite Ana"), "Cy invites Ana")
            .WaitUntil(15, "the prompt shows Cy's invite", ctx => Hud(ctx).Prompt.IsVisibleInTree() && Hud(ctx).PromptText.Text == PartyHud.PromptLine("Cy"), NetSeconds)
            .WaitUntil(16, "the invite ran out: the prompt went and both were told", ctx =>
                !Hud(ctx).Prompt.IsVisibleInTree() && ShowsSystem(ctx, "Cy's invite ran out.") && Cy.Notices.Contains("Your invite to Ana ran out."), NetSeconds)
            .Check(17, "still nobody is in a party", ctx => !Hud(ctx).View.InParty && !Cy.View.InParty);

        // Bo's invite accepted with the prompt's Accept button, then Cy joins.
        s.At(18, _ => Bo.Say("/invite Ana"), "Bo invites Ana")
            .WaitUntil(18, "the prompt shows Bo's invite", ctx => Hud(ctx).Prompt.IsVisibleInTree() && Hud(ctx).PromptText.Text == PartyHud.PromptLine("Bo"), NetSeconds)
            .At(19, ctx => LoginSteps.Press(Hud(ctx).AcceptButton), "Ana presses Accept")
            .WaitUntil(19, "Ana is in Bo's party of 2", ctx => Hud(ctx).View.State is { Leader: var l, Members.Count: 2 } && l == Bo.Id, NetSeconds)
            .At(20, _ => Bo.Say("/invite Cy"), "Bo invites Cy")
            .WaitUntil(20, "Cy got Bo's invite", _ => Cy.HasInviteFrom(Bo.Id), NetSeconds)
            .At(21, _ => Cy.Answer(Bo.Id, accept: true), "Cy accepts")
            .WaitUntil(21, "all three see a party of 3 led by Bo", ctx =>
                new[] { Hud(ctx).View, Bo.View, Cy.View }.All(v => v.State.Members.Count == 3 && v.State.Leader == Bo.Id), NetSeconds)
            .At(22, ctx =>
            {
                _party = Ids(Hud(ctx).View);
                ctx.Log(Describe(ctx));
            }, "note the party")
            .Check(22, "the game's frame shows Bo leading and Cy, no lead mark for Ana", ctx =>
                Hud(ctx).Header.Text == PartyHud.HeaderText(3, leader: false) && Hud(ctx).RowTexts.Count == 2
                && Hud(ctx).RowTexts[0].StartsWith(PartyHud.MemberLine("Bo", 4, leads: true), StringComparison.Ordinal)
                && Hud(ctx).RowTexts[1].StartsWith(PartyHud.MemberLine("Cy", 6, leads: false), StringComparison.Ordinal))
            .Screenshot(23, "frame_bo_leads");

        // A declined and an expired invite from inside the party leave it as it was.
        s.At(24, _ => Bo.Say("/invite Di"), "Bo invites Di")
            .WaitUntil(24, "Di got Bo's invite", _ => Di.HasInviteFrom(Bo.Id), NetSeconds)
            .At(25, _ => Di.Answer(Bo.Id, accept: false), "Di declines")
            .WaitUntil(25, "Bo heard the decline", _ => Bo.Notices.Contains("Di declined your invite."), NetSeconds)
            .Check(26, "the party is unchanged after the decline", ctx => Unchanged(ctx))
            .At(26, ctx => ChatBench.Say(ctx, "/invite Di"), "Ana invites Di (any member may)")
            .WaitUntil(26, "Di got Ana's invite", _ => Di.HasInviteFrom(AnaId), NetSeconds)
            .WaitUntil(27, "Ana's invite to Di ran out", ctx => ShowsSystem(ctx, "Your invite to Di ran out.") && !Di.HasInviteFrom(AnaId), NetSeconds)
            .Check(28, "the party is unchanged after the expiry", ctx => Unchanged(ctx))
            .Check(28, "Di is in no party", _ => !Di.View.InParty);

        // The leader leaves.
        s.At(29, _ => Bo.Say("/leave"), "Bo types /leave")
            .WaitUntil(29, "Ana leads Ana and Cy in every view", ctx =>
                new[] { Hud(ctx).View, Cy.View }.All(v => v.State.Leader == AnaId && Ids(v).SequenceEqual([AnaId, Cy.Id])) && !Bo.View.InParty, NetSeconds)
            .Check(30, "the game's frame says Ana leads, with Cy", ctx =>
                Hud(ctx).Header.Text == PartyHud.HeaderText(2, leader: true) && Hud(ctx).RowTexts.Count == 1
                && Hud(ctx).RowTexts[0].StartsWith(PartyHud.MemberLine("Cy", 6, leads: false), StringComparison.Ordinal))
            .Check(30, "the chat says Bo left and Ana leads now", ctx => ShowsSystem(ctx, "Bo left the party.") && ShowsSystem(ctx, "You lead the party now."))
            .Check(30, "Cy was told Ana leads", _ => Cy.Notices.Contains("Ana leads the party now."))
            .Screenshot(31, "frame_after_leave");
        CloseBots(s, 32);
        s.End(33);
    }

    private bool Unchanged(ScenarioContext ctx)
    {
        ctx.Log($"{Describe(ctx)}; {Bo.Describe()}; {Cy.Describe()}");
        return new[] { Hud(ctx).View, Bo.View, Cy.View }.All(v => Ids(v).SequenceEqual(_party) && v.State.Leader == Bo.Id);
    }
}
#endif
