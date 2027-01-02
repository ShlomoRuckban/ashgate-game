#if DEBUG
using System;
using System.Globalization;
using System.Linq;
using Ashgate.Controls;
using Ashgate.Online;
using Ashgate.Online.Motion;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// Shared parts of the server hitch scenarios: Ana (the game) and Bo (a bot connection, silent) in one dungeon process at real time,
/// with 0 delay; the dungeon's main loop stalls on cue (a test routine) and then catches up its ticks back to back.
/// </summary>
public abstract class DungeonHitchScenario : DungeonDropScenario
{
    private long _hitchesBefore = -1;

    /// <summary>Frame 17: Ana's game reports to the dungeon.</summary>
    private protected void AnaReports(ScenarioScript s) =>
        s.WaitUntil(17, "Ana's game reports to the dungeon (its ping samples agreed on the server's tick)", ctx =>
            ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { Synced: true }, NetSeconds, setup: true);

    /// <summary>Asks the dungeon a routine once; the reply must pass <paramref name="accept"/>.</summary>
    private protected void AskDungeon(ScenarioScript s, int frame, Func<string> routine, Func<string, bool> accept, string description) =>
        WaitDungeon(s, frame, routine, accept, description);

    /// <summary>The dungeon's hitch count now, noted as the baseline.</summary>
    private protected void NoteHitches(ScenarioScript s, int frame) =>
        AskDungeon(s, frame, () => "hitches", r =>
        {
            if (r.Split(' ') is not ["ok", var count, ..]) return false;
            _hitchesBefore = long.Parse(count, CultureInfo.InvariantCulture);
            return true;
        }, "note the dungeon's hitches so far");

    /// <summary>
    /// The dungeon hitched <paramref name="more"/> times since the baseline, dropped no tick, and its last hitch started on the server
    /// tick that <paramref name="landedOn"/> (the clamped tick of a start that must have come in its held reports) names.
    /// </summary>
    private protected void HitchedOver(ScenarioScript s, int frame, int more, Func<long?> landedOn, string what)
    {
        var reply = "";
        s.At(frame, _ => reply = "", "forget the last hitches reply");
        // Logged first: a failed wait below names what the dungeon said.
        AskDungeon(s, frame, () => "hitches", r => (reply = r).StartsWith("ok ", StringComparison.Ordinal), "ask the dungeon for its hitches");
        s.At(frame, ctx => ctx.Measured($"dungeon hitches (count, most late, dropped, last start): {reply[3..]}, baseline {_hitchesBefore}; {what} judged at "
                + $"{landedOn()?.ToString(CultureInfo.InvariantCulture) ?? "none"}"), "log the hitches")
            .Check(frame, $"the dungeon hitched {more} more time(s) with no tick dropped, and {what} came in the last hitch's held reports (judged on its first tick)", _ =>
                reply.Split(' ') is ["ok", var count, _, var lost, var last] && long.Parse(count, CultureInfo.InvariantCulture) >= _hitchesBefore + more && lost == "0"
                && landedOn() is { } tick && tick == long.Parse(last, CultureInfo.InvariantCulture));
    }

    /// <summary>Ana's motion in the dungeon: 0 limit breaks, 0 clamps and no forced state.</summary>
    private protected void AnaClean(ScenarioScript s, int frame) =>
        AskDungeon(s, frame, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", "0", "0", "0", "0", ..], "the dungeon took Ana's reports with 0 limit breaks, 0 clamps and no forced state");

    private protected static bool AnaNeverForced(ScenarioContext ctx) =>
        ctx.Tree.CurrentScene?.GetNodeOrNull<TownPresenceClient>(TownPresenceClient.NodeName)?.Dungeon is { ForcedApplied: 0, AppliedForcedId: 0 };

    /// <summary>The starts of a <c>starts</c> reply: kind, clamped tick, taken, invulnerable ticks.</summary>
    private protected static (string Kind, long Tick, bool Taken, int Frames)[] Starts(string reply) =>
        reply.StartsWith("ok ", StringComparison.Ordinal) && reply != "ok none"
            ? reply[3..].Split(' ').Select(x =>
            {
                var at = x.IndexOf('@');
                var parts = x[(at + 1)..].Split(':');
                return (x[..at], long.Parse(parts[0], CultureInfo.InvariantCulture), parts[1] == "taken", int.Parse(parts[2], CultureInfo.InvariantCulture));
            }).ToArray()
            : [];

    private protected void Finish(ScenarioScript s, int frame)
    {
        AnaLeavesRun(s, frame);
        WaitRoutine(s, frame + 3, () => $"dungeon_routine {InstanceId} send_back {_bo.Character}", r => r == "ok sent", "ask the dungeon to send Bo back");
        WaitInstanceEnded(s, frame + 4);
        s.At(frame + 5, _ => _bo.Connection?.QueueFree(), "close Bo")
            .End(frame + 6);
    }
}

/// <summary>
/// Ana dodges twice in a chain (the second press buffered in the first dodge's recovery); the dungeon hitches for 6 ticks right after
/// it sees the chained press, so the second dodge's start reaches it in the hitch's held reports, ahead of its tick. Two such chains
/// run about 2 s apart (a hitch repeated within 10 s). The dungeon breaks no limit, clamps nothing, refuses neither chained start and
/// holds 12 invulnerable ticks for every dodge.
/// </summary>
public sealed class HitchWithDodgeChainScenario : DungeonHitchScenario
{
    private const int Hitch = 6;
    private const int Round = 130;
    private (string Kind, long Tick, bool Taken, int Frames)[] _starts = [];

    public override string Name => "hitch_with_dodge_chain";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        AnaReports(s);
        var f = 18;
        for (var round = 1; round <= 2; round++, f += Round)
        {
            var count = round * 2;
            NoteHitches(s, f);
            AskDungeon(s, f, () => $"hitch_on {Hero} dodge_press 2 1 {Hitch}", r => r == "ok armed", $"arm a {Hitch}-tick hitch on Ana's next chained dodge press");
            s.Tap(f + 1, InputActions.Dodge)
                .Tap(f + 21, InputActions.Dodge);
            AskDungeon(s, f + 70, () => $"starts {Hero}", r =>
            {
                _starts = Starts(r).Where(x => x.Kind == "Dodge").ToArray();
                return _starts.Length >= count && _starts[^1].Frames >= 0;
            }, "the dungeon judged both dodges of the chain and counted their invulnerable ticks");
            s.At(f + 70, ctx => ctx.Measured($"round {round}: Ana's dodges as judged: {string.Join(' ', _starts.Select(x => $"{x.Tick}:{(x.Taken ? "taken" : "refused")}:{x.Frames}"))}"), "log the dodges")
                .Check(f + 70, $"Ana's {count} dodges so far were taken, each with 12 invulnerable ticks", _ =>
                    _starts.Length == count && _starts.All(x => x.Taken && x.Frames == 12));
            HitchedOver(s, f + 70, 1, () => _starts.Length == count ? _starts[^1].Tick : null, "the chained dodge's start");
            AnaClean(s, f + 70);
        }
        s.Check(f, "Ana's game was sent no forced state", AnaNeverForced);
        Finish(s, f + 1);
    }
}

/// <summary>
/// Ana does an L1 chain (three attacks 12 frames apart); the dungeon hitches for 8 ticks from 8 ticks after her first attack's start,
/// so the second attack's start reaches it in the hitch's held reports, ahead of its tick. The dungeon breaks no limit, clamps
/// nothing and takes all three starts.
/// </summary>
public sealed class HitchWithL1ChainScenario : DungeonHitchScenario
{
    private const int Hitch = 8;
    private (string Kind, long Tick, bool Taken, int Frames)[] _starts = [];

    public override string Name => "hitch_with_l1_chain";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        AnaReports(s);
        NoteHitches(s, 18);
        AskDungeon(s, 18, () => $"hitch_on {Hero} attack_start 1 8 {Hitch}", r => r == "ok armed", $"arm a {Hitch}-tick hitch 8 ticks after Ana's next attack start");
        s.Tap(19, InputActions.AttackLeft)
            .Tap(31, InputActions.AttackLeft)
            .Tap(43, InputActions.AttackLeft);
        AskDungeon(s, 90, () => $"starts {Hero}", r =>
        {
            _starts = Starts(r).Where(x => x.Kind == "Attack").ToArray();
            return _starts.Length >= 3;
        }, "the dungeon judged the chain's three attack starts");
        s.At(90, ctx => ctx.Measured($"Ana's attacks as judged: {string.Join(' ', _starts.Select(x => $"{x.Tick}:{(x.Taken ? "taken" : "refused")}"))}"), "log the attacks")
            .Check(90, "all three attacks were taken", _ => _starts.Length == 3 && _starts.All(x => x.Taken));
        HitchedOver(s, 90, 1, () => _starts.Length == 3 ? _starts[1].Tick : null, "the second attack's start");
        AnaClean(s, 90);
        s.Check(91, "Ana's game was sent no forced state", AnaNeverForced);
        Finish(s, 92);
    }
}

/// <summary>
/// Ana walks while the dungeon hitches for about 2 s (110 ticks, caught up back to back), then for 3 s (180 ticks, past the catch-up: the
/// engine drops about 60 and the server's tick stays that far behind, so her clock slews back). The first breaks nothing and sends
/// no forced state; the second sends at most one (the hand-off's bound), and none is expected.
/// </summary>
public sealed class DungeonLongHitchScenario : DungeonHitchScenario
{
    private string _before = "";

    public override string Name => "dungeon_long_hitch";

    public override void Build(ScenarioScript s)
    {
        SetUpPartyInDungeon(s);
        NoteDungeonIds(s);
        AnaReports(s);
        var catchUp = DungeonMotionData.Load("[scenario]").ServerCatchUpTicks;
        s.Press(18, InputActions.MoveForward)
            .Release(19, InputActions.MoveForward)
            .Press(19, InputActions.MoveBack);
        NoteHitches(s, 30);
        AskDungeon(s, 30, () => "hitch 110", r => r == "ok armed", "the dungeon hitches for 110 ticks (a frame of about 2 s, within its catch-up)");
        AskDungeon(s, 31, () => "hitches", r => r.Split(' ') is ["ok", _, var most, "0", _] && int.Parse(most, CultureInfo.InvariantCulture) >= 100,
            "the dungeon ran about 110 ticks late and dropped none");
        s.Release(100, InputActions.MoveBack)
            .Press(100, InputActions.MoveForward);
        // Clamps are not asserted here: a loaded client may still show the view before the hitch while the server catches up (a counted view clamp, nothing more).
        AskDungeon(s, 160, () => $"motion {Hero}", r => r.Split(' ') is ["ok", "0", _, "0", "0", "0", ..], "the dungeon took Ana's reports with 0 limit breaks and no forced state");
        AskDungeon(s, 161, () => $"motion {Hero}", r =>
        {
            _before = r;
            return r.StartsWith("ok ", StringComparison.Ordinal);
        }, "note Ana's motion before the longer hitch");
        AskDungeon(s, 162, () => $"hitch {catchUp + 60}", r => r == "ok armed", $"the dungeon hitches for {catchUp + 60} ticks, past its catch-up");
        AskDungeon(s, 163, () => "hitches", r => r.Split(' ') is ["ok", _, _, var lost, _] && long.Parse(lost, CultureInfo.InvariantCulture) >= 30,
            "the engine dropped the ticks past the catch-up");
        s.Release(240, InputActions.MoveForward)
            .Press(240, InputActions.MoveBack)
            .Release(330, InputActions.MoveBack);
        var after = "";
        AskDungeon(s, 400, () => $"motion {Hero}", r => (after = r).StartsWith("ok ", StringComparison.Ordinal), "ask for Ana's motion after the longer hitch");
        s.At(400, ctx => ctx.Measured($"Ana's motion (breaks clamps forced pending resends ...) before the longer hitch: {_before[3..]}; after: {after[3..]}"), "log Ana's motion")
            .Check(400, "after ticks were dropped, Ana's honest walk broke at most one limit, with no forced state left pending", _ =>
                after.Split(' ') is ["ok", var breaks, _, _, "0", ..] && int.Parse(breaks, CultureInfo.InvariantCulture) <= 1);
        Finish(s, 401);
    }
}
#endif
