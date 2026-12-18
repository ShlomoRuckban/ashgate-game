using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;
using Ashgate.Controls;
using Ashgate.Combat.Targets;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>The Wrath gauge and the shipped ultimates as the scenarios use them.</summary>
internal static class WrathBench
{
    public const string UltimateA = "warrior.ultimate_a";
    public const string UltimateB = "warrior.ultimate_b";
    public const int Slot = 9;

    public static string Key => InputActions.Skill(Slot);

    public static PlayerController Player(ScenarioContext ctx) => LaunchWatch.Player(ctx);

    public static PlayerWrath Wrath(ScenarioContext ctx) => Player(ctx).Wrath ?? throw new ScenarioFailure("the player has no Wrath record");

    public static WrathHud Hud(ScenarioContext ctx) =>
        ctx.Tree.GetFirstNodeInGroup(WrathHud.Group) as WrathHud ?? throw new ScenarioFailure("no Wrath HUD autoload");

    public static string UltimateOf(SkillSection branch) => branch == SkillSection.BranchA ? UltimateA : UltimateB;

    /// <summary>Level 10, <paramref name="branch"/> chosen in code, its ultimate learned and on key 9; the Wrath record synced.</summary>
    public static void Branch(ScenarioContext ctx, SkillSection branch)
    {
        var player = Player(ctx);
        var p = SkillBench.Progress(ctx);
        p.Level.SetLevel(10, 0);
        player.ApplyLevelGains();
        if (p.Tree.ChooseBranch(branch, 10) != SkillTreeResult.Done) throw new ScenarioFailure($"choose {branch}");
        var id = UltimateOf(branch);
        if (p.Tree.Unlock(id, 10, p.Level.SkillPointsEarned) != SkillTreeResult.Done) throw new ScenarioFailure($"learn {id}");
        if (p.Bar.Assign(Slot, id) != SkillbarResult.Done) throw new ScenarioFailure($"put {id} on key {Slot}");
        player.SyncWrath();
    }

    public static void Fill(ScenarioContext ctx)
    {
        var gauge = Wrath(ctx).Gauge;
        if (!gauge.DevSet(gauge.Max)) throw new ScenarioFailure("the gauge is locked");
    }

    /// <summary>The running skill is the ultimate.</summary>
    public static bool InUltimate(PlayerController player) => player.Motor.Chain.Skill?.Data.Role == SkillRole.Ultimate;

    public static ResolvedSkill Resolve(ScenarioContext ctx, string id) =>
        SkillBench.Progress(ctx).Tree.TryResolve(id, out var skill) ? skill : throw new ScenarioFailure($"resolve {id}");
}

/// <summary>
/// Records every frame the ultimate runs: its tick and the gauge's points after that tick's step, so a check can see the
/// gauge full through the startup and empty from the first active tick on.
/// </summary>
internal sealed class UltimateWatch
{
    public List<(int Frame, int Tick, int Gauge)> Seen { get; } = [];
    public int StartFrame { get; private set; } = -1;
    public int EndFrame { get; private set; } = -1;

    public void Observe(ScenarioContext ctx)
    {
        var player = WrathBench.Player(ctx);
        if (WrathBench.InUltimate(player))
        {
            if (StartFrame < 0) StartFrame = ctx.Frame;
            Seen.Add((ctx.Frame, player.Motor.Chain.Tick, WrathBench.Wrath(ctx).Gauge.Current));
        }
        else if (StartFrame >= 0 && EndFrame < 0) EndFrame = ctx.Frame;
    }

    /// <summary>Full on every startup tick seen, 0 on every tick from <paramref name="firstActive"/> on, and both seen.</summary>
    public bool EmptiedOnFirstActiveTick(int firstActive, int max, out string detail)
    {
        var before = Seen.Where(s => s.Tick < firstActive).ToList();
        var after = Seen.Where(s => s.Tick >= firstActive).ToList();
        detail = $"startup ticks seen {before.Count} (gauge {string.Join(",", before.Select(s => s.Gauge).Distinct())}), " +
                 $"from tick {firstActive}: {after.Count} (gauge {string.Join(",", after.Select(s => s.Gauge).Distinct())}), first after at tick " +
                 $"{(after.Count > 0 ? after[0].Tick : -1)}";
        return before.Count > 0 && after.Count > 0 && before.All(s => s.Gauge == max) && after.All(s => s.Gauge == 0)
            && after[0].Tick == firstActive;
    }
}

/// <summary>
/// Before a branch the gauge is hidden and L1 on the dummy fills nothing. With branch A chosen the gauge shows
/// empty; L1 on the dummy, brought down to 3 HP first, fills it by the data's points per HP removed (3, not L1's damage), and the sparring post's first landed swing fills it by
/// the data's points per HP lost. The HUD bar follows and stays clear of the level and HP HUDs (screenshot <c>wrath_filling</c>).
/// </summary>
public sealed class WrathFillsFromHitsScenario : Scenario
{
    private const int Last = 520;
    private const int DummyHpLeft = 3;
    private readonly LaunchWatch _w = new();
    private readonly ReactionSetup.HitLog _log = new();
    private int _hitsBefore;
    private int _afterDummy = -1;
    private int _hpBefore = -1;
    private int _hpLost = -1;
    private int _gaugeBeforePost = -1;
    private int _gaugeAfterPost = -1;

    public override string Name => "wrath_fills_from_hits";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SkillBench.Progress(ctx).Level.SetLevel(10, 0);
                _w.Setup(ctx);
            }, "level 10, no branch; the player 1 m in front of the dummy")
            .Tap(2, InputActions.AttackLeft)
            .Check(60, "before the branch L1 hit the dummy but the gauge is locked, empty and hidden", ctx =>
            {
                var wrath = WrathBench.Wrath(ctx);
                ctx.Log($"hits {_w.Hits.Count}, gauge {wrath.Gauge.Current} unlocked {wrath.Gauge.IsUnlocked}, HUD {WrathBench.Hud(ctx).IsShown}");
                return _w.Hits.Count >= 1 && !wrath.Gauge.IsUnlocked && wrath.Gauge.Current == 0 && !WrathBench.Hud(ctx).IsShown;
            })
            .At(61, ctx =>
            {
                WrathBench.Branch(ctx, SkillSection.BranchA);
                _hitsBefore = _w.Hits.Count;
            }, "branch A chosen in code")
            .Check(63, "the gauge shows, empty", ctx =>
                WrathBench.Hud(ctx) is { IsShown: true } hud && hud.Shown == (0, 10_000, 0) && WrathBench.Wrath(ctx).Gauge.Current == 0)
            .At(63, ctx =>
            {
                var health = LaunchWatch.Dummy(ctx).Health;
                health.TakeDamage(health.Hp - DummyHpLeft, 0);
            }, $"the dummy down to {DummyHpLeft} HP, less than L1's damage")
            .Tap(64, InputActions.AttackLeft)
            .Check(120, "L1 hit the dummy and filled the data's points per HP it removed, not its damage", ctx =>
            {
                var hits = _w.Hits.Skip(_hitsBefore).Where(h => h.Hit.Outcome == HitOutcome.Hit).ToList();
                _afterDummy = WrathBench.Wrath(ctx).Gauge.Current;
                var l1 = WrathBench.Player(ctx).Attacks!.ToTuning([])[new ChainStep(AttackButton.Left, 1)].Damage;
                ctx.Log($"hits {string.Join(", ", hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Damage}"))}, L1 damage {l1}, gauge {_afterDummy}");
                return hits.Count >= 1 && l1 > DummyHpLeft && _afterDummy == DummyHpLeft * WrathBench.Wrath(ctx).Gauge.Tuning.DealtPerHp;
            })
            .Check(121, "the HUD bar shows the share", ctx =>
                Mathf.IsEqualApprox(WrathBench.Hud(ctx).FillRatio, _afterDummy / 10_000f) && !WrathBench.Hud(ctx).ShowsFull)
            .Check(121, "the Wrath HUD overlaps neither the level HUD nor the HP HUD", ctx =>
            {
                var wrath = WrathBench.Hud(ctx).ScreenRects();
                var others = LevelBench.Hud(ctx).ScreenRects().Concat(LifeBench.Hud(ctx).ScreenRects()).Where(r => r.Size.X > 0 && r.Size.Y > 0).ToList();
                var clash = wrath.SelectMany(a => others.Where(b => a.Intersects(b)).Select(b => $"{a} x {b}")).ToList();
                ctx.Log($"wrath {string.Join(" ", wrath)}; clashes: {string.Join("; ", clash)}");
                return wrath.Length > 0 && others.Count > 0 && clash.Count == 0;
            })
            .Screenshot(121, "wrath_filling")
            .At(122, ctx =>
            {
                SparringSetup.Face(ctx);
                var post = SparringSetup.Post(ctx);
                post.CycleEnabled = true;
                _log.Start(ctx, post);
                _hpBefore = WrathBench.Player(ctx).Life.Hp;
                _gaugeBeforePost = WrathBench.Wrath(ctx).Gauge.Current;
            }, "the player in front of the post, its cycle on");
        for (var f = 123; f < Last; f++)
            s.At(f, ctx =>
            {
                _log.Seen(ctx);
                if (_hpLost >= 0 || _log.Hits.Count == 0) return;
                _hpLost = _hpBefore - WrathBench.Player(ctx).Life.Hp;
                _gaugeAfterPost = WrathBench.Wrath(ctx).Gauge.Current;
                SparringSetup.Post(ctx).CycleEnabled = false;
            }, "wait for the post's first landed swing");
        s.Check(Last, "the post's swing landed and filled the data's points per HP lost", ctx =>
            {
                ctx.Log($"post hits {string.Join(", ", _log.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage}"))}, " +
                        $"HP lost {_hpLost}, gauge {_gaugeBeforePost} -> {_gaugeAfterPost}");
                return _log.Hits.Count >= 1 && _log.Hits[0].Hit.Outcome == HitOutcome.Hit && _hpLost > 0
                    && _gaugeAfterPost - _gaugeBeforePost == _hpLost * WrathBench.Wrath(ctx).Gauge.Tuning.TakenPerHp;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// In a run at level 10 with no branch, L1 on the dummy fills nothing and the gauge is hidden. Branch B chosen mid-run in the
/// skill window shows the gauge empty from that tick; the next L1 fills it from 0 by what it removes.
/// </summary>
public sealed class BranchChosenMidRunWrathStartsEmptyScenario : Scenario
{
    private readonly LaunchWatch _w = new();
    private int _hitsBefore;

    public override string Name => "branch_chosen_mid_run_wrath_starts_empty";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            SkillBench.Progress(ctx).Level.SetLevel(10, 0);
            _w.Setup(ctx);
            if (RunState.Start(ctx.Tree, LifeBench.Tick) is null) throw new ScenarioFailure("start a run");
        }, "level 10, no branch, in a run; the player 1 m in front of the dummy")
        .Tap(2, InputActions.AttackLeft)
        .Check(40, "L1 hit the dummy before the branch: nothing filled and the gauge is hidden", ctx =>
            _w.Hits.Count >= 1 && WrathBench.Wrath(ctx).Gauge is { IsUnlocked: false, Current: 0 } && !WrathBench.Hud(ctx).IsShown)
        .Tap(41, InputActions.Skills)
        .At(43, ctx =>
        {
            var w = SkillWindowBench.Window(ctx);
            SkillWindowBench.Press(w.ChooseButton(SkillSection.BranchB) ?? throw new ScenarioFailure("no choose button"));
            SkillWindowBench.Press(w.ConfirmBranchButton);
        }, "choose branch B in the window and confirm")
        .Check(43, "branch B is chosen mid-run and the gauge is open and empty on the same tick", ctx =>
            SkillBench.Progress(ctx).Tree.Branch == SkillSection.BranchB && RunState.Current is not null
            && WrathBench.Wrath(ctx).Gauge is { IsUnlocked: true, Current: 0 })
        .Check(45, "the HUD shows the gauge empty", ctx => WrathBench.Hud(ctx).Shown == (0, 10_000, 0))
        .Tap(46, InputActions.Skills)
        .At(48, _ => _hitsBefore = _w.Hits.Count, "count the hits so far")
        .Tap(48, InputActions.AttackLeft)
        .Check(90, "the next L1 filled the gauge from 0 by the data's points per HP it removed", ctx =>
        {
            var removed = _w.Hits.Skip(_hitsBefore).Where(h => h.Hit.Outcome == HitOutcome.Hit).Sum(h => h.Hit.Damage);
            ctx.Log($"removed {removed}, gauge {WrathBench.Wrath(ctx).Gauge.Current}");
            return removed > 0 && WrathBench.Wrath(ctx).Gauge.Current == removed * WrathBench.Wrath(ctx).Gauge.Tuning.DealtPerHp;
        })
        .At(91, _ => RunState.Leave(), "leave the run")
        .End(91);
}

/// <summary>
/// With branch A's ultimate on key 9: while the gauge isn't full its slot is dimmed and the key starts nothing. Filled, the slot
/// lights and the HUD shows it full (screenshot <c>wrath_full</c>); the key fires the ultimate, the gauge stays full through
/// its startup and empties on its first active tick, and the flash shows (screenshot <c>ultimate_a_mid_hit</c> on its first
/// hit on the dummy).
/// </summary>
public sealed class UltimateNeedsFullWrathScenario : Scenario
{
    private const int Last = 200;
    private readonly LaunchWatch _w = new();
    private readonly UltimateWatch _u = new();
    private bool _startedWhileNotFull;
    private bool _flashSeen;
    private bool _shot;

    public override string Name => "ultimate_needs_full_wrath";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                WrathBench.Branch(ctx, SkillSection.BranchA);
                WrathBench.Wrath(ctx).Gauge.DevSet(9_999);
            }, "branch A, its ultimate on key 9, the gauge one point short; the player 1 m in front of the dummy")
            .Check(2, "the slot is dimmed for Wrath", ctx =>
                SkillbarBench.Hud(ctx).Shown(WrathBench.Slot) is { Status: SkillSlotStatus.WrathNotFull, Dimmed: true }
                && SkillbarBench.Hud(ctx).IsDrawnDimmed(WrathBench.Slot))
            .Tap(3, WrathBench.Key);
        for (var f = 3; f <= 30; f++)
            s.At(f, ctx => _startedWhileNotFull |= WrathBench.InUltimate(WrathBench.Player(ctx)), "watch for an ultimate start");
        s.Check(30, "the key started nothing and the gauge is unchanged", ctx =>
                !_startedWhileNotFull && WrathBench.Wrath(ctx).Gauge.Current == 9_999)
            .At(31, WrathBench.Fill, "fill the gauge")
            .Check(33, "the slot lights and the HUD shows the gauge full", ctx =>
                SkillbarBench.Hud(ctx).Shown(WrathBench.Slot) is { Status: SkillSlotStatus.Ready, Dimmed: false }
                && WrathBench.Hud(ctx) is { ShowsFull: true, ShownTitle: WrathHud.FullTitle } hud && Mathf.IsEqualApprox(hud.FillRatio, 1f))
            .Screenshot(33, "wrath_full")
            .Tap(34, WrathBench.Key);
        for (var f = 34; f < Last; f++)
            s.At(f, ctx =>
            {
                _u.Observe(ctx);
                _flashSeen |= WrathBench.Player(ctx).UltimateFlashShown;
                if (_shot || !_w.Hits.Any(h => h.Hit.AttackId.StartsWith(WrathBench.UltimateA))) return;
                _shot = true;
                ctx.Screenshot("ultimate_a_mid_hit");
            }, "watch the ultimate");
        s.Check(Last, "the ultimate ran: the gauge stayed full through its startup and emptied on its first active tick", ctx =>
            {
                var ult = WrathBench.Resolve(ctx, WrathBench.UltimateA);
                var ok = _u.EmptiedOnFirstActiveTick(ult.Data.ActiveTicks.Start, 10_000, out var detail);
                ctx.Log($"{detail}; fired {WrathBench.Player(ctx).UltimatesFired}");
                return ok && WrathBench.Player(ctx).UltimatesFired == 1;
            })
            .Check(Last, "the flash showed and the ultimate hit the dummy", _ =>
                _flashSeen && _w.Hits.Any(h => h.Hit.AttackId.StartsWith(WrathBench.UltimateA)))
            .Check(Last, "the flash reaches the corners of the ultimate's widest hitbox", ctx =>
            {
                var widest = WrathBench.Resolve(ctx, WrathBench.UltimateA).Hits.Max(h => System.MathF.Sqrt(h.Hit.HitboxSize.X * h.Hit.HitboxSize.X + h.Hit.HitboxSize.Z * h.Hit.HitboxSize.Z) / 2f);
                var radius = WrathBench.Player(ctx).UltimateFlashRadius;
                ctx.Log($"flash radius {radius:0.##} m, widest hitbox half-diagonal {widest:0.##} m");
                return radius >= widest - 0.01f;
            })
            .End(Last);
    }
}

/// <summary>
/// <c>ultimate_does_not_refill</c>: branch B's flurry fired with a full gauge lands every hit on the dummy, and the gauge is
/// still 0 when it ends (its own hits fill nothing). Screenshot <c>ultimate_b_mid_hit</c> on its fifth hit.
/// </summary>
public sealed class UltimateDoesNotRefillScenario : Scenario
{
    private const int Last = 200;
    private readonly LaunchWatch _w = new();
    private readonly UltimateWatch _u = new();
    private bool _shot;

    public override string Name => "ultimate_does_not_refill";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                WrathBench.Branch(ctx, SkillSection.BranchB);
                WrathBench.Fill(ctx);
            }, "branch B, its ultimate on key 9, the gauge full; the player 1 m in front of the dummy")
            .Tap(2, WrathBench.Key);
        for (var f = 2; f < Last; f++)
            s.At(f, ctx =>
            {
                _u.Observe(ctx);
                if (_shot || _w.Hits.Count(h => h.Hit.AttackId.StartsWith(WrathBench.UltimateB)) < 5) return;
                _shot = true;
                ctx.Screenshot("ultimate_b_mid_hit");
            }, "watch the flurry");
        s.Check(Last, "the flurry ended after landing hits on the dummy, and the gauge is still 0", ctx =>
            {
                var hits = _w.Hits.Where(h => h.Hit.AttackId.StartsWith(WrathBench.UltimateB) && h.Hit.Outcome == HitOutcome.Hit).ToList();
                var ult = WrathBench.Resolve(ctx, WrathBench.UltimateB);
                ctx.Log($"flurry hits {hits.Count} of {ult.Hits.Count} for {hits.Sum(h => h.Hit.Damage)}, ended frame {_u.EndFrame}, gauge {WrathBench.Wrath(ctx).Gauge.Current}");
                return _u.EndFrame > 0 && hits.Count == ult.Hits.Count && WrathBench.Wrath(ctx).Gauge.Current == 0
                    && _u.EmptiedOnFirstActiveTick(ult.Data.ActiveTicks.Start, 10_000, out _);
            })
            .End(Last);
    }
}

/// <summary>
/// Branch A's ultimate fired with a full gauge just before a sparring swing lands: the hit stops it in the startup's opening
/// ticks, before its super armor starts, and the gauge stays full; nothing fired.
/// </summary>
public sealed class UltimateInterruptedKeepsWrathScenario : UltimateInterruptedScenario
{
    public override string Name => "ultimate_interrupted_keeps_wrath";
    protected override SkillSection Section => SkillSection.BranchA;
    protected override string UltimateId => WrathBench.UltimateA;
    protected override int LeadTicks => 12;
}

/// <summary>Branch B's flurry, the same way: the swing lands before its first cut, where its super armor starts.</summary>
public sealed class UltimateBInterruptedKeepsWrathScenario : UltimateInterruptedScenario
{
    public override string Name => "ultimate_b_interrupted_keeps_wrath";
    protected override SkillSection Section => SkillSection.BranchB;
    protected override string UltimateId => WrathBench.UltimateB;
    protected override int LeadTicks => 8;
}

/// <summary>An ultimate fired <see cref="LeadTicks"/> ticks of the warning before a red sparring swing: the swing stops it in its unarmored startup.</summary>
public abstract class UltimateInterruptedScenario : Scenario
{
    private const int Last = 300;
    private readonly ReactionSetup.HitLog _log = new();
    private readonly UltimateWatch _u = new();
    private bool _pressed;
    private int _releaseFrame = -1;
    private int _hitFrame = -1;
    private int _tickAtHit = -1;
    private bool _inUltimateAtHit;

    protected abstract SkillSection Section { get; }
    protected abstract string UltimateId { get; }

    /// <summary>The warning's ticks left when the key is sent.</summary>
    protected abstract int LeadTicks { get; }

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            WrathBench.Branch(ctx, Section);
            WrathBench.Fill(ctx);
            SparringSetup.Face(ctx);
            var post = SparringSetup.Post(ctx);
            post.CycleEnabled = true;
            _log.Start(ctx, post);
        }, "the branch, its ultimate on key 9, the gauge full; the player in front of the post, its cycle on");
        for (var f = 1; f < Last; f++) s.At(f, Watch, "fire the ultimate shortly before the red swing, watch the hit");
        s.Check(Last, "the swing landed in the ultimate's startup and stopped it", ctx =>
            {
                var ult = WrathBench.Resolve(ctx, UltimateId);
                ctx.Log($"hit frame {_hitFrame}: {(_log.Hits.Count > 0 ? $"{_log.Hits[0].Hit.Outcome} {_log.Hits[0].Hit.Damage}" : "none")}, " +
                        $"in the ultimate {_inUltimateAtHit} at tick {_tickAtHit} (super armor from {ult.Data.SuperArmorWindow.Start}), ended frame {_u.EndFrame}");
                return _pressed && _log.Hits.Count >= 1 && _log.Hits[0].Hit.Outcome == HitOutcome.Hit && _inUltimateAtHit
                    && _tickAtHit < ult.Data.SuperArmorWindow.Start && _u.EndFrame == _hitFrame;
            })
            .Check(Last, "the gauge is still full and no ultimate fired", ctx =>
                WrathBench.Wrath(ctx).Gauge.IsFull && WrathBench.Player(ctx).UltimatesFired == 0 && WrathBench.Wrath(ctx).Buff is null)
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        _u.Observe(ctx);
        var post = SparringSetup.Post(ctx);
        if (ctx.Frame == _releaseFrame) ctx.SendNextFrame(WrathBench.Key, false);
        if (!_pressed && post.Cycle is { Phase: SparringPhase.Warning } c && c.PhaseTicksLeft == LeadTicks && c.Swing.Colour == WarningColour.Red)
        {
            _pressed = true;
            _releaseFrame = ctx.Frame + 1;
            ctx.SendNextFrame(WrathBench.Key, true);
        }
        if (_hitFrame >= 0 || _log.Hits.Count == 0) return;
        // The hit resolved in the tick after the previous frame's observation: that one shows the ultimate before the hit.
        _hitFrame = ctx.Frame;
        var before = _u.Seen.LastOrDefault(x => x.Frame == ctx.Frame - 1);
        _inUltimateAtHit = before.Frame == ctx.Frame - 1;
        _tickAtHit = _inUltimateAtHit ? before.Tick : -1;
        post.CycleEnabled = false;
    }
}

/// <summary>
/// A second press of the ultimate's key during its startup neither restarts it nor fires it again: one ultimate, the gauge
/// emptied once on the first active tick.
/// </summary>
public sealed class UltimateRetapInStartupScenario : Scenario
{
    private const int Last = 160;
    private readonly LaunchWatch _w = new();
    private readonly UltimateWatch _u = new();

    public override string Name => "ultimate_retap_in_startup";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                WrathBench.Branch(ctx, SkillSection.BranchA);
                WrathBench.Fill(ctx);
            }, "branch A, its ultimate on key 9, the gauge full")
            .Tap(2, WrathBench.Key)
            .Tap(12, WrathBench.Key);
        for (var f = 2; f < Last; f++) s.At(f, ctx => _u.Observe(ctx), "watch the ultimate");
        s.Check(Last, "one ultimate ran its ticks in order, fired once, and the gauge emptied once on its first active tick", ctx =>
            {
                var ult = WrathBench.Resolve(ctx, WrathBench.UltimateA);
                var ticks = _u.Seen.Select(x => x.Tick).ToList();
                var ordered = ticks.Zip(ticks.Skip(1)).All(p => p.Second >= p.First);
                var ok = _u.EmptiedOnFirstActiveTick(ult.Data.ActiveTicks.Start, 10_000, out var detail);
                ctx.Log($"{detail}; ticks in order {ordered}; fired {WrathBench.Player(ctx).UltimatesFired}; ended {_u.EndFrame}");
                return ok && ordered && _u.EndFrame > 0 && WrathBench.Player(ctx).UltimatesFired == 1;
            })
            .End(Last);
    }
}

/// <summary>
/// Branch A's ultimate gives 30% damage resistance for 480 gameplay ticks, with the aura on: the sparring post's swings land
/// for 70% of their damage while it runs and for all of it once it ended, and the aura is gone then.
/// Screenshot <c>buff_aura</c> on the first resisted hit.
/// </summary>
public sealed class UltimateResistanceBuffScenario : Scenario
{
    private const int Last = 1400;
    private readonly ReactionSetup.HitLog _log = new();
    private readonly List<(HitEvent Hit, bool Buffed, bool Aura)> _hits = [];
    private bool _fired;
    private bool _toPost;
    private int _endedFrame = -1;
    private bool _shot;

    public override string Name => "ultimate_resistance_buff";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                WrathBench.Branch(ctx, SkillSection.BranchA);
                WrathBench.Fill(ctx);
                SparringSetup.Quiet(ctx);
                var player = WrathBench.Player(ctx);
                player.UseLifeTuning(player.Life.Tuning with { MaxHp = 1000 });
            }, "branch A, its ultimate on key 9, the gauge full, 1000 HP plus the level's; the post quiet")
            .Tap(2, WrathBench.Key);
        for (var f = 2; f < Last; f++) s.At(f, Watch, "after the ultimate, stand at the post and log its hits");
        s.Check(Last, "the buff ran: hits during it dealt 70%, a hit after it dealt all, and the aura showed only during it", ctx =>
            {
                ctx.Log($"buff ended frame {_endedFrame}; hits " + string.Join(", ", _hits.Select(h =>
                    $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage} buffed {h.Buffed} aura {h.Aura}")));
                var during = _hits.Where(h => h.Buffed && h.Hit.Outcome == HitOutcome.Hit).ToList();
                var after = _hits.Where(h => !h.Buffed && h.Hit.Outcome == HitOutcome.Hit).ToList();
                int Raw(HitEvent hit) => HitPipeline.Instance!.Attack(hit.AttackId)!.Damage;
                return _fired && _endedFrame > 0 && during.Count >= 1 && after.Count >= 1
                    && during.All(h => h.Hit.Damage == Raw(h.Hit) * 70 / 100 && h.Aura)
                    && after.All(h => h.Hit.Damage == Raw(h.Hit) && !h.Aura);
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = WrathBench.Player(ctx);
        var wrath = WrathBench.Wrath(ctx);
        _fired |= player.UltimatesFired == 1;
        if (_fired && !_toPost && !WrathBench.InUltimate(player))
        {
            _toPost = true;
            SparringSetup.Face(ctx);
            var post = SparringSetup.Post(ctx);
            post.CycleEnabled = true;
            _log.Start(ctx, post);
            return;
        }
        if (!_toPost) return;
        _log.Seen(ctx);
        SparringSetup.StepBackInFront(ctx);
        if (_endedFrame < 0 && wrath.Buff is null) _endedFrame = ctx.Frame;
        while (_hits.Count < _log.Hits.Count)
        {
            var hit = _log.Hits[_hits.Count].Hit;
            // The hit resolved on the tick this frame observes; the buff was read then, and it can only have ended since.
            _hits.Add((hit, _endedFrame < 0, player.BuffAuraShown));
            if (!_shot && _endedFrame < 0)
            {
                _shot = true;
                ctx.Screenshot("buff_aura");
            }
        }
        if (_endedFrame > 0 && _hits.Any(h => !h.Buffed && h.Hit.Outcome == HitOutcome.Hit)) SparringSetup.Post(ctx).CycleEnabled = false;
    }
}

/// <summary>
/// Branch B's ultimate gives +20% damage: L1 on the dummy before it deals its data damage, and the first L1 opened after the
/// flurry deals that raised by 20% (rounded once), with the red aura on.
/// </summary>
public sealed class UltimateDamageBuffScenario : Scenario
{
    private const int Last = 400;
    private readonly LaunchWatch _w = new();
    private int _baseDamage = -1;
    private string _baseId = "";
    private int _hitsBefore = -1;
    private bool _tapped;
    private int _releaseFrame = -1;
    private bool _aura;
    private int _buffLeftAtHit = -1;

    public override string Name => "ultimate_damage_buff";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                WrathBench.Branch(ctx, SkillSection.BranchB);
            }, "branch B, its ultimate on key 9; the player 1 m in front of the dummy")
            .Tap(2, InputActions.AttackLeft)
            .At(40, ctx =>
            {
                var l1 = _w.Hits.FirstOrDefault(h => h.Hit.Outcome == HitOutcome.Hit);
                if (l1.Hit.AttackId is null) throw new ScenarioFailure("L1 didn't hit the dummy");
                _baseDamage = l1.Hit.Damage;
                _baseId = l1.Hit.AttackId;
                WrathBench.Fill(ctx);
            }, "note L1's damage; fill the gauge")
            .Tap(42, WrathBench.Key);
        for (var f = 43; f < Last; f++) s.At(f, Watch, "after the flurry, L1 on the dummy again");
        s.Check(Last, "the L1 opened during the buff dealt its damage raised by 20%, with the aura on", ctx =>
            {
                var hit = _hitsBefore < 0 ? default : _w.Hits.Skip(_hitsBefore).FirstOrDefault(h => h.Hit.AttackId == _baseId);
                ctx.Log($"base {_baseId} {_baseDamage}; buffed {hit.Hit.AttackId} {hit.Hit.Damage} (expected {DamageBonus.Apply(_baseDamage, 20)}), " +
                        $"buff ticks left {_buffLeftAtHit}, aura {_aura}");
                return _baseDamage > 0 && hit.Hit.AttackId == _baseId && hit.Hit.Damage == DamageBonus.Apply(_baseDamage, 20)
                    && hit.Hit.Damage > _baseDamage && _aura;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = WrathBench.Player(ctx);
        if (ctx.Frame == _releaseFrame) ctx.SendNextFrame(InputActions.AttackLeft, false);
        if (!_tapped && player.UltimatesFired == 1 && !WrathBench.InUltimate(player) && player.Motor.Chain.Step is null)
        {
            _tapped = true;
            var dummy = LaunchWatch.Dummy(ctx);
            player.Teleport(dummy.GlobalPosition + new Vector3(0, 0, 1f));
            _hitsBefore = _w.Hits.Count;
            _buffLeftAtHit = WrathBench.Wrath(ctx).BuffTicksLeft;
            _aura = player.BuffAuraShown;
            _releaseFrame = ctx.Frame + 1;
            ctx.SendNextFrame(InputActions.AttackLeft, true);
        }
    }
}

/// <summary>
/// The gauge empties when a run starts and when the player dies: at 5000 points a run's start leaves 0; out of the run, at
/// 6000 points and 5 HP, the sparring post's swing kills the player and the gauge is 0 (the killing blow fills nothing).
/// </summary>
public sealed class WrathEmptiesOnDeathAndRunStartScenario : Scenario
{
    private const int Last = 300;

    public override string Name => "wrath_empties_on_death_and_run_start";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            WrathBench.Branch(ctx, SkillSection.BranchA);
            WrathBench.Wrath(ctx).Gauge.DevSet(5_000);
            SparringSetup.Quiet(ctx);
        }, "branch A, the gauge at 5000; the post quiet")
        .At(2, ctx =>
        {
            if (RunState.Start(ctx.Tree, LifeBench.Tick) is null) throw new ScenarioFailure("start a run");
        }, "a run starts")
        .Check(2, "the run's start emptied the gauge", ctx => WrathBench.Wrath(ctx).Gauge is { IsUnlocked: true, Current: 0 })
        .At(3, ctx =>
        {
            RunState.Leave();
            var player = WrathBench.Player(ctx);
            WrathBench.Wrath(ctx).Gauge.DevSet(6_000);
            player.Life.TakeDamage(player.Life.Hp - 5, 0, null);
            SparringSetup.Face(ctx);
            SparringSetup.Post(ctx).CycleEnabled = true;
        }, "out of the run: the gauge at 6000, the player at 5 HP in front of the post, its cycle on")
        .Check(Last, "the post's swing killed the player and the gauge is 0", ctx =>
        {
            var player = WrathBench.Player(ctx);
            ctx.Log($"HP {player.Life.Hp} {player.Life.State}, deaths {player.Deaths}, gauge {WrathBench.Wrath(ctx).Gauge.Current}");
            return player.Deaths >= 1 && WrathBench.Wrath(ctx).Gauge.Current == 0 && WrathBench.Wrath(ctx).Gauge.IsUnlocked;
        })
        .At(Last, ctx => SparringSetup.Quiet(ctx), "the post quiet")
        .End(Last);
}

/// <summary>
/// With branch A chosen, a perfect guard on the sparring post's red swing fills the gauge by one roll inside the data's range
/// (800 to 1400 points); the HUD shows it.
/// </summary>
public sealed class WrathPerfectGuardRollScenario : Scenario
{
    private const int Last = 300;
    private readonly PostHitLog _log = new();
    private bool _pressed;
    private int _seenFrame = -1;
    private (int Rolls, int Roll, int Gauge) _atSeen;

    public override string Name => "wrath_perfect_guard_roll";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            WrathBench.Branch(ctx, SkillSection.BranchA);
            SparringSetup.Face(ctx);
            PostHitLog.GuardCamera(ctx);
            _log.Start(ctx);
        }, "branch A, the gauge empty; the player in front of the post, Q released");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, "press Q 3 ticks before the red swing");
        s.Check(Last, "the swing was perfect-guarded and filled the gauge by one roll from 800 to 1400", ctx =>
            {
                var hit = _log.Hits.Count > 0 ? _log.Hits[0].Hit.Outcome.ToString() : "none";
                ctx.Log($"first hit {hit}; at the hit: rolls {_atSeen.Rolls}, roll {_atSeen.Roll}, gauge {_atSeen.Gauge}; HUD {WrathBench.Hud(ctx).Shown}");
                return _log.Hits.Count >= 1 && _log.Hits[0].Hit.Outcome == HitOutcome.PerfectGuard && _atSeen.Rolls == 1
                    && _atSeen.Roll is >= 800 and <= 1400 && _atSeen.Gauge == _atSeen.Roll;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var post = SparringSetup.Post(ctx);
        if (!_pressed && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 3 } c && c.Swing.Colour == WarningColour.Red)
        {
            _pressed = true;
            ctx.SendNextFrame(InputActions.Guard, true);
        }
        if (_seenFrame >= 0 || _log.Hits.Count == 0) return;
        _seenFrame = ctx.Frame;
        var wrath = WrathBench.Wrath(ctx);
        _atSeen = (wrath.Rolls, wrath.LastRoll, wrath.Gauge.Current);
        post.CycleEnabled = false;
    }
}

/// <summary>
/// Branch B's flurry is super armored through its finisher: three times, with the gauge refilled, the sparring post's swing
/// lands on the player at a later flurry tick (about 32, 40 and 46, past where the armor used to end) while all 11 flurry hits
/// land on the dummy in front. Each post hit lands super armored, and every flurry runs to its end with all 11 hits.
/// </summary>
public sealed class UltimateBSuperArmorCoversFlurryScenario : Scenario
{
    private const int Last = 900;

    // Post ticks to its swing's first active tick at the key's observed frame, for a hit near each flurry tick (B's own
    // hit-stops slow its clock: about 6, 8 and 10 world ticks by then).
    private static readonly int[] PressAt = [40, 50, 58];

    private readonly LaunchWatch _w = new();
    private readonly List<(int Round, int Tick, bool InUltimate, bool SuperArmored, HitOutcome Outcome)> _postHits = [];
    private readonly List<(int Hits, int LastTick)> _rounds = [];
    private ulong _player;
    private ulong _post;
    private int _round;
    private bool _armed;
    private bool _running;
    private int _releaseFrame = -1;
    private int _hitsAtStart;
    private int _lastTick = -1;

    public override string Name => "ultimate_b_super_armor_covers_flurry";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            WrathBench.Branch(ctx, SkillSection.BranchB);
            var player = WrathBench.Player(ctx);
            player.UseLifeTuning(player.Life.Tuning with { MaxHp = 1000 });
            _player = player.GetInstanceId();
            _post = SparringSetup.Post(ctx).GetInstanceId();
            HitPipeline.Instance!.HitResolved += OnHit;
        }, "branch B, its ultimate on key 9, 1000 HP plus the level's; the post quiet");
        for (var f = 1; f < Last; f++) s.At(f, Watch, "each round: place, run the post's cycle, fire the flurry to meet its swing");
        s.Check(Last, "three post swings landed super armored inside the flurry, past tick 29", ctx =>
            {
                ctx.Log("post hits " + string.Join(", ", _postHits.Select(h => $"round {h.Round} tick {h.Tick} in ult {h.InUltimate} armored {h.SuperArmored} {h.Outcome}")));
                var landed = _postHits.Where(h => h.Outcome.Lands()).ToList();
                return landed.Count == PressAt.Length && landed.All(h => h.InUltimate && h.SuperArmored && h.Tick > 29)
                    && landed.Select(h => h.Round).Distinct().Count() == PressAt.Length;
            })
            .Check(Last, "every flurry ran to its end and landed all 11 hits", ctx =>
            {
                var ult = WrathBench.Resolve(ctx, WrathBench.UltimateB);
                ctx.Log("rounds " + string.Join(", ", _rounds.Select(r => $"{r.Hits} hits, last tick {r.LastTick}")));
                return _rounds.Count == PressAt.Length && _rounds.All(r => r.Hits == ult.Hits.Count && r.LastTick == ult.Frames.TotalTicks - 1);
            })
            .At(Last, ctx =>
            {
                HitPipeline.Instance!.HitResolved -= OnHit;
                SparringSetup.Quiet(ctx);
            }, "stop listening")
            .End(Last);
    }

    private void OnHit(HitEvent hit)
    {
        if (hit.TargetId != _player || hit.AttackerId != _post) return;
        if (GodotObject.InstanceFromId(_player) is not PlayerController player) return;
        var inUltimate = WrathBench.InUltimate(player);
        _postHits.Add((_round, inUltimate ? player.Motor.Chain.Tick : -1, inUltimate, hit.SuperArmored, hit.Outcome));
    }

    private void Watch(ScenarioContext ctx)
    {
        if (_round >= PressAt.Length) return;
        var player = WrathBench.Player(ctx);
        var post = SparringSetup.Post(ctx);
        if (ctx.Frame == _releaseFrame) ctx.SendNextFrame(WrathBench.Key, false);
        if (_running)
        {
            if (WrathBench.InUltimate(player))
            {
                _lastTick = player.Motor.Chain.Tick;
                return;
            }
            if (_lastTick < 0) return;
            _rounds.Add((_w.Hits.Skip(_hitsAtStart).Count(h => h.Hit.AttackId.StartsWith(WrathBench.UltimateB) && h.Hit.Outcome == HitOutcome.Hit), _lastTick));
            post.CycleEnabled = false;
            _running = false;
            _armed = false;
            _round++;
            return;
        }
        if (!_armed)
        {
            if (player.Motor.IsReacting || player.InHitStop) return;
            // The dummy back on its spot, the player 1 m in front facing it, the post 1 m behind the player facing it.
            var dummy = LaunchWatch.Dummy(ctx);
            dummy.GlobalPosition = new Vector3(0, dummy.GlobalPosition.Y, -3f);
            player.Teleport(LaunchWatch.Start);
            post.GlobalTransform = new Transform3D(Basis.Identity, LaunchWatch.Start + new Vector3(0, 0, 1f));
            WrathBench.Fill(ctx);
            post.CycleEnabled = true;
            _armed = true;
            return;
        }
        var cycle = post.Cycle;
        var toActive = cycle.Phase switch
        {
            SparringPhase.Rest => cycle.PhaseTicksLeft + cycle.Swing.LeadTicks,
            SparringPhase.Warning => cycle.PhaseTicksLeft,
            _ => -1,
        };
        if (toActive != PressAt[_round]) return;
        _running = true;
        _lastTick = -1;
        _hitsAtStart = _w.Hits.Count;
        _releaseFrame = ctx.Frame + 1;
        ctx.SendNextFrame(WrathBench.Key, true);
    }
}

/// <summary>
/// Branch A's ultimate on eight basic enemies (no poise) at the pull box's corners and edge midpoints, 3.6 m out: the pull
/// hits all eight, and each is launched by the second hit and airborne on the frame after it.
/// </summary>
public sealed class UltimateALaunchesWhatItPullsScenario : Scenario
{
    private const int Last = 150;
    private const float Out = 3.6f;
    private static readonly Vector3 Centre = EnemySetup.Spot;
    private readonly List<Enemy> _enemies = [];
    private readonly Dictionary<ulong, int> _launchFrame = [];
    private readonly HashSet<ulong> _pulled = [];
    private readonly HashSet<ulong> _airborneAfter = [];
    private int _frame;

    public override string Name => "ultimate_a_launches_what_it_pulls";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, Centre);
                WrathBench.Player(ctx).Teleport(Centre);
                WrathBench.Branch(ctx, SkillSection.BranchA);
                WrathBench.Fill(ctx);
                var i = 0;
                foreach (var x in new[] { -Out, 0f, Out })
                    foreach (var z in new[] { -Out, 0f, Out })
                    {
                        if (x == 0f && z == 0f) continue;
                        _enemies.Add(EnemySetup.Spawn(ctx, Centre + new Vector3(x, 0f, z), $"Pulled{i++}", e =>
                        {
                            e.SpawnInTicks = 0;
                            e.SpawnGraceTicks = 0;
                            e.MaxHp = 10_000;
                        }));
                    }
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "branch A, the gauge full; eight enemies at the corners and edge midpoints of the 8 x 8 m pull box")
            .Tap(3, WrathBench.Key);
        for (var f = 1; f < Last; f++)
            s.At(f, ctx =>
            {
                _frame = ctx.Frame + 1;
                foreach (var (id, frame) in _launchFrame)
                    if (ctx.Frame == frame + 1 && _enemies.First(e => e.GetInstanceId() == id).State.State == TargetState.Airborne) _airborneAfter.Add(id);
            }, "watch the pull and the launch");
        s.Check(Last, "the pull hit all eight, and every pulled enemy was launched and airborne on the frame after", ctx =>
            {
                ctx.Log(string.Join("; ", _enemies.Select(e =>
                {
                    var id = e.GetInstanceId();
                    return $"{e.Name} pulled {_pulled.Contains(id)} launched at {(_launchFrame.TryGetValue(id, out var f) ? f : -1)} airborne after {_airborneAfter.Contains(id)}";
                })));
                return _pulled.Count == _enemies.Count && _pulled.All(_airborneAfter.Contains);
            })
            .At(Last, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
            .End(Last);
    }

    private void OnHit(HitEvent hit)
    {
        if (hit.Outcome != HitOutcome.Hit) return;
        if (hit.AttackId == WrathBench.UltimateA + ".h1") _pulled.Add(hit.TargetId);
        if (hit.AttackId == WrathBench.UltimateA + ".h2") _launchFrame.TryAdd(hit.TargetId, _frame);
    }
}

/// <summary>
/// The ultimate's key pressed one point short of a full gauge is dropped, not kept in the buffer: the "not ready" line names the
/// ultimate and its slot flashes, and filling the gauge 3 ticks later (well inside the 18-tick skill buffer) fires nothing.
/// </summary>
public sealed class UltimatePressBeforeFullIsDroppedScenario : Scenario
{
    private const int Last = 60;
    private readonly LaunchWatch _w = new();
    private bool _started;
    private bool _cueSeen;
    private string _cueLine = "";
    private bool _flashSeen;

    public override string Name => "ultimate_press_before_full_is_dropped";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                WrathBench.Branch(ctx, SkillSection.BranchA);
                WrathBench.Wrath(ctx).Gauge.DevSet(9_999);
            }, "branch A, its ultimate on key 9, the gauge one point short")
            .Tap(3, WrathBench.Key)
            .At(6, WrathBench.Fill, "fill the gauge 3 ticks after the press");
        for (var f = 3; f <= Last; f++)
            s.At(f, ctx =>
            {
                _started |= WrathBench.InUltimate(WrathBench.Player(ctx));
                var hud = SkillbarBench.Hud(ctx);
                if (!hud.NotReadyShown) return;
                _cueSeen = true;
                _cueLine = hud.NotReadyLine;
                _flashSeen |= hud.IsFlashing(WrathBench.Slot);
            }, "watch for an ultimate start and the not-ready cue");
        s.Check(Last, "the press fired nothing, even once the gauge was full, and the gauge is still full", ctx =>
            {
                ctx.Log($"started {_started}, gauge {WrathBench.Wrath(ctx).Gauge.Current}, fired {WrathBench.Player(ctx).UltimatesFired}");
                return !_started && WrathBench.Wrath(ctx).Gauge.IsFull && WrathBench.Player(ctx).UltimatesFired == 0;
            })
            .Check(Last, "the not-ready line named the ultimate and its slot flashed", ctx =>
            {
                var name = SkillCatalog.Current.NameOf(WrathBench.UltimateA);
                ctx.Log($"cue {_cueSeen} '{_cueLine}', flash {_flashSeen}");
                return _cueSeen && _cueLine == $"{SkillbarHud.NotReadyText}: {name}" && _flashSeen;
            })
            .End(Last);
    }
}

/// <summary>
/// An ultimate whose gauge empties during its startup (the console here) is stopped on its first active tick: it fires
/// nothing, lands no hit on the dummy, and the player is free again.
/// </summary>
public sealed class UltimateRefusedWithoutFullGaugeStopsScenario : Scenario
{
    private const int Last = 120;
    private readonly LaunchWatch _w = new();
    private readonly UltimateWatch _u = new();

    public override string Name => "ultimate_refused_without_full_gauge_stops";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                WrathBench.Branch(ctx, SkillSection.BranchA);
                WrathBench.Fill(ctx);
            }, "branch A, its ultimate on key 9, the gauge full; the player 1 m in front of the dummy")
            .Tap(2, WrathBench.Key);
        for (var f = 2; f < Last; f++) s.At(f, ctx => _u.Observe(ctx), "watch the ultimate");
        s.At(10, ctx =>
            {
                if (!WrathBench.InUltimate(WrathBench.Player(ctx))) throw new ScenarioFailure("the ultimate isn't in its startup");
                WrathBench.Wrath(ctx).Gauge.DevSet(5_000);
            }, "empty half the gauge in the startup");
        s.Check(Last, "the ultimate stopped on its first active tick: nothing fired, no hit, the gauge untouched, the player free", ctx =>
            {
                var ult = WrathBench.Resolve(ctx, WrathBench.UltimateA);
                var player = WrathBench.Player(ctx);
                var maxTick = _u.Seen.Count > 0 ? _u.Seen.Max(x => x.Tick) : -1;
                ctx.Log($"ticks seen up to {maxTick} (first active {ult.Data.ActiveTicks.Start}), ended frame {_u.EndFrame}, fired {player.UltimatesFired}, " +
                        $"hits {_w.Hits.Count}, gauge {WrathBench.Wrath(ctx).Gauge.Current}, state {player.Motor.State}");
                return _u.EndFrame > 0 && maxTick < ult.Data.ActiveTicks.Start && player.UltimatesFired == 0 && _w.Hits.Count == 0
                    && WrathBench.Wrath(ctx).Gauge.Current == 5_000 && player.Motor.State != Ashgate.Combat.Movement.MotorState.Attacking;
            })
            .End(Last);
    }
}

#if DEBUG
/// <summary>
/// The console's <c>wrath</c>: refused before a branch; with one, <c>wrath full</c> fills it, <c>wrath empty</c> empties it,
/// and no argument reports it.
/// </summary>
public sealed class WrathConsoleScenario : Scenario
{
    public override string Name => "wrath_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .Check(1, "before a branch 'wrath full' is refused", ctx =>
        {
            var result = LevelConsoleScenario.Console(ctx).Submit("wrath full");
            ctx.Log($"{result.Ok}: {result.Message}");
            return !result.Ok && result.Message.Contains("advanced branch") && WrathBench.Wrath(ctx).Gauge.Current == 0;
        })
        .At(2, ctx => WrathBench.Branch(ctx, SkillSection.BranchB), "branch B")
        .Check(3, "'wrath full' fills it", ctx =>
        {
            var result = LevelConsoleScenario.Console(ctx).Submit("wrath full");
            ctx.Log($"{result.Ok}: {result.Message}");
            return result.Ok && WrathBench.Wrath(ctx).Gauge.IsFull && result.Message.Contains("(full)");
        })
        .Check(4, "'wrath' reports it", ctx =>
        {
            var result = LevelConsoleScenario.Console(ctx).Submit("wrath");
            return result.Ok && result.Message.StartsWith("Wrath 10000 / 10000");
        })
        .Check(5, "'wrath empty' empties it, and a bad argument is refused", ctx =>
        {
            var empty = LevelConsoleScenario.Console(ctx).Submit("wrath empty");
            var bad = LevelConsoleScenario.Console(ctx).Submit("wrath half");
            ctx.Log($"{empty.Message} | {bad.Message}");
            return empty.Ok && WrathBench.Wrath(ctx).Gauge.Current == 0 && !bad.Ok;
        })
        .End(6);
}
#endif
