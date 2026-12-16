using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// A test skill on key 4 with a guard window on its ticks 0 to 30 and a 6-tick perfect-guard window, fired in front of the
/// sparring post so the post's swing of one colour first touches the player a set number of ticks after the skill started.
/// </summary>
public abstract class SkillGuardPostScenario : Scenario
{
    internal const string GuardId = "warrior.test_guard";
    internal const int Slot = 4;
    internal const int PerfectTicks = 6;
    private const int Last = 420;

    private readonly ReactionSetup.HitLog _log = new();
    private SparringPost? _post;
    private int _keyFrame = -1;
    private int _hitFrame = -1;
    private long _touchAfterStart = -1;
    private long _seenStart = -1;
    private bool _staggered;
    private (int Damage, int Flinches, int Guarded, int Perfect) _before;
    private (int Damage, int Flinches, int Guarded, int Perfect) _after;
    private int _qFrame = -1;
    private bool _guardRaised;
    private int _releasedBeforeStart = -1;
    private bool _startedFresh;

    /// <summary>The swing's warning ticks left on the frame a two-frame Q tap starts, or -1 for none.</summary>
    protected virtual int QTapAtTicksLeft => -1;

    /// <summary>The colour of the post's swing the skill meets.</summary>
    protected abstract WarningColour Colour { get; }

    /// <summary>That swing's warning ticks left on the frame the skill key goes down.</summary>
    protected abstract int KeyAtTicksLeft { get; }

    /// <summary>True when the swing's first touch is meant to fall inside the skill's perfect-guard window.</summary>
    protected abstract bool TouchInPerfectWindow { get; }

    /// <summary>True when the swing must be a perfect guard; otherwise it must be only blocked.</summary>
    protected abstract bool ExpectPerfect { get; }

    /// <summary>The skill that meets the swing: by default the test guard skill on key 4.</summary>
    protected virtual string SkillId => GuardId;

    /// <summary>The skill's perfect-guard ticks and the last tick of its guard window.</summary>
    protected virtual (int Perfect, int GuardEnd) Windows => (PerfectTicks, 30);

    /// <summary>Learns and binds the skill on frame 0.</summary>
    protected virtual void SetUpSkill(ScenarioContext ctx) => TestSkill.Learn(ctx, GuardSkill(), Slot);

    /// <summary>Sends the presses that fire the skill on the next frame; <see cref="ReleaseSkill"/> follows a frame later.</summary>
    protected virtual void FireSkill(ScenarioContext ctx) => ctx.SendNextFrame(InputActions.Skill(Slot), true);

    protected virtual void ReleaseSkill(ScenarioContext ctx) => ctx.SendNextFrame(InputActions.Skill(Slot), false);

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SetUpSkill(ctx);
                SparringSetup.Face(ctx);
                // A raised Q turns the body to the camera; looking at the post keeps the player facing it.
                if (QTapAtTicksLeft >= 0) PostHitLog.GuardCamera(ctx);
                _post = SparringSetup.Post(ctx);
                _log.Start(ctx, _post);
            }, "test skill with a guard window on key 4; the post in front of the player");
        for (var f = 1; f <= Last; f++) s.At(f, Watch, $"fire the skill into the {Colour} warning");
        s.Check(Last, $"the {Colour} swing touched the player inside the skill's guard window, at the intended tick after its start", ctx =>
            {
                ctx.Log($"key {_keyFrame}, hit seen {_hitFrame}, first touch {_touchAfterStart} ticks after the skill's start");
                var (perfect, guardEnd) = Windows;
                return _hitFrame > 0 && _touchAfterStart >= 0 && _touchAfterStart <= guardEnd
                    && (TouchInPerfectWindow ? _touchAfterStart < perfect : _touchAfterStart >= perfect);
            });
        if (QTapAtTicksLeft < 0)
            s.Check(Last, "the skill started fresh: Q never raised, released long enough, and the use got its perfect window", ctx =>
            {
                ctx.Log($"Q released {_releasedBeforeStart} ticks before the start, guard raised {_guardRaised}, fresh {_startedFresh}");
                return !_guardRaised && _releasedBeforeStart >= DodgeSetup.Player(ctx).Motor.Guard.FreshPressTicks && _startedFresh;
            });
        else
            s.Check(Last, "Q went up and came down less than its fresh-press ticks before the start, so the use got no perfect window", ctx =>
            {
                ctx.Log($"Q tap {_qFrame}, released {_releasedBeforeStart} ticks before the start, guard raised {_guardRaised}, fresh {_startedFresh}");
                return _guardRaised && _releasedBeforeStart >= 0 && _releasedBeforeStart < DodgeSetup.Player(ctx).Motor.Guard.FreshPressTicks && !_startedFresh;
            });
        if (ExpectPerfect)
            s.Check(Last, $"the {Colour} swing was a perfect guard: no damage, perfect guards +1, no flinch, and the post staggered", ctx =>
            {
                ctx.Log($"before {_before}, after {_after}, staggered {_staggered}");
                return SwingHit(ctx) is { Outcome: HitOutcome.PerfectGuard, Damage: 0 }
                    && _after == (_before.Damage, _before.Flinches, _before.Guarded + 1, _before.Perfect + 1)
                    && _staggered;
            });
        else
            s.Check(Last, $"the {Colour} swing was only blocked: no damage, no perfect guard, no flinch, and the post didn't stagger", ctx =>
            {
                ctx.Log($"before {_before}, after {_after}, staggered {_staggered}");
                return SwingHit(ctx) is { Outcome: HitOutcome.Blocked, Damage: 0 }
                    && _after == (_before.Damage, _before.Flinches, _before.Guarded + 1, _before.Perfect)
                    && !_staggered;
            });
        s.At(Last, _ => _log.Stop(), "stop listening").End(Last);
    }

    private HitEvent? SwingHit(ScenarioContext ctx) =>
        _log.Hits.Where(h => h.Hit.AttackId == SparringSetup.Post(ctx).AttackIdFor(Colour)).Select(h => (HitEvent?)h.Hit).FirstOrDefault();

    private static (int, int, int, int) Counters(PlayerController p) => (p.DamageTaken, p.Flinches, p.HitsGuarded, p.PerfectGuards);

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var post = _post!;
        if (_seenStart < 0 && player.Motor.Chain.Skill?.Id != SkillId)
        {
            _releasedBeforeStart = player.Motor.GuardReleasedTicks;
            _guardRaised |= player.Motor.IsGuarding;
        }
        if (_keyFrame < 0)
        {
            SparringSetup.StepBackInFront(ctx);
            if (post.Cycle is { Phase: SparringPhase.Warning } q && q.Swing.Colour == Colour && q.PhaseTicksLeft == QTapAtTicksLeft)
            {
                _qFrame = ctx.Frame;
                ctx.SendNextFrame(InputActions.Guard, true);
            }
            if (_qFrame > 0 && ctx.Frame == _qFrame + 2) ctx.SendNextFrame(InputActions.Guard, false);
            if (post.Cycle is { Phase: SparringPhase.Warning } c && c.Swing.Colour == Colour && c.PhaseTicksLeft == KeyAtTicksLeft)
            {
                _keyFrame = ctx.Frame;
                _before = Counters(player);
                FireSkill(ctx);
            }
            return;
        }
        if (ctx.Frame == _keyFrame + 1) ReleaseSkill(ctx);
        if (_seenStart < 0 && player.Motor.Chain.Skill?.Id == SkillId)
        {
            _seenStart = TestSkill.StartedOn();
            _startedFresh = player.Motor.SkillPerfectGuard;
        }
        if (_hitFrame < 0 && SwingHit(ctx) is { } hit)
        {
            _hitFrame = ctx.Frame;
            _touchAfterStart = _seenStart < 0 ? -1 : hit.Tick - _seenStart;
            ctx.Log($"{Colour} first touch on tick {hit.Tick}; skill seen starting on tick {_seenStart}, the player's SkillStartTick {player.SkillStartTick}");
            ctx.Screenshot("swing_on_skill_guard");
        }
        if (_hitFrame > 0 && ctx.Frame <= _hitFrame + 3) _staggered |= post.State.State == TargetState.Staggered;
        if (_hitFrame > 0 && ctx.Frame == _hitFrame + 3) _after = Counters(player);
        post.CycleEnabled = _hitFrame < 0;
    }

    /// <summary>A ground skill on a key: no hits, no lunge, 40 ticks, a guard window on ticks 0 to 30.</summary>
    internal static SkillData GuardSkill()
    {
        var guard = new SkillData
        {
            Id = GuardId, Role = SkillRole.Normal, MpCost = 10, CooldownTicks = 600,
            Frames = new AttackData
            {
                StartupTicks = 4, ActiveTicks = 2, RecoveryTicks = 34, ChainWindow = TickWindow.None, CancelWindow = TickWindow.None,
                CancelledBy = AttackCancels.None, LungeDistance = 0f,
            },
            GuardWindow = new(0, 30), PerfectGuardTicks = PerfectTicks,
        }.Sanitized(out var problems);
        return problems.Count == 0 ? guard : throw new ScenarioFailure($"test skill: {string.Join(" | ", problems)}");
    }
}

/// <summary>The post's red swing first touches the skill's guard about 4 ticks after the skill started: a perfect guard that staggers the post.</summary>
public sealed class SkillGuardPerfectsRedScenario : SkillGuardPostScenario
{
    public override string Name => "skill_guard_perfects_red";
    protected override WarningColour Colour => WarningColour.Red;
    protected override int KeyAtTicksLeft => 6;
    protected override bool TouchInPerfectWindow => true;
    protected override bool ExpectPerfect => true;
}

/// <summary>
/// Q tapped and released shortly before the guard skill starts (Q and perfect-guard skills share one fresh-press budget): the
/// post's red swing touches inside the skill's perfect-guard window but is only blocked, and the post doesn't stagger.
/// </summary>
public sealed class SkillGuardAfterQBlocksRedScenario : SkillGuardPostScenario
{
    public override string Name => "skill_guard_after_q_blocks_red";
    protected override WarningColour Colour => WarningColour.Red;
    protected override int QTapAtTicksLeft => 24;
    protected override int KeyAtTicksLeft => 6;
    protected override bool TouchInPerfectWindow => true;
    protected override bool ExpectPerfect => false;
}

/// <summary>
/// The post's orange swing first touches the skill's guard about 4 ticks after the skill started, inside the perfect-guard
/// window: a perfect guard like a red one (orange doesn't break a skill's guard), and the post staggers.
/// </summary>
public sealed class SkillGuardPerfectsOrangeScenario : SkillGuardPostScenario
{
    public override string Name => "skill_guard_perfects_orange";
    protected override WarningColour Colour => WarningColour.Orange;
    protected override int KeyAtTicksLeft => 6;
    protected override bool TouchInPerfectWindow => true;
    protected override bool ExpectPerfect => true;
}

/// <summary>The post's orange swing first touches the skill's guard about 12 ticks after the skill started: blocked.</summary>
public sealed class SkillGuardBlocksOrangeLateScenario : SkillGuardPostScenario
{
    public override string Name => "skill_guard_blocks_orange_late";
    protected override WarningColour Colour => WarningColour.Orange;
    protected override int KeyAtTicksLeft => 14;
    protected override bool TouchInPerfectWindow => false;
    protected override bool ExpectPerfect => false;
}

/// <summary>
/// The same guard skill, with an orange strike from behind the player 4 ticks after the skill started (inside the perfect-guard
/// window): it lands with its full damage and flinches the player, since the guard only faces forward.
/// </summary>
public sealed class SkillGuardBehindLandsScenario : Scenario
{
    private const int Damage = 20;
    private const int Last = 120;

    private readonly ReactionSetup.HitLog _log = new();
    private Hitbox? _strike;
    private int _skillFrame = -1;
    private long _touchAfterStart = -1;
    private long _seenStart = -1;
    private bool _inGuardWindow;

    public override string Name => "skill_guard_behind_lands";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                TestSkill.Learn(ctx, SkillGuardPostScenario.GuardSkill(), SkillGuardPostScenario.Slot);
                SparringSetup.Face(ctx);
                SparringSetup.Quiet(ctx);
                var from = new Vector3(0, 0, 1f);
                _strike = new Hitbox
                {
                    Name = "ScenarioOrangeBehind", AttackId = "scenario_orange_behind", Damage = Damage, GuardBreak = true,
                    HitStopTicks = 6, KnockbackDistance = 0.5f, KnockbackTicks = 6, Position = SparringSetup.InFront + from, Offset = -from,
                    StepsItself = true, ShowVolume = true, Team = Team.Enemies, Size = new Vector3(1f, 1.8f, 1f),
                };
                ctx.Scene.AddChild(_strike);
                _log.Start(ctx, _strike);
            }, "test skill with a guard window on key 4; the post quiet; an orange strike behind the player")
            .Tap(10, InputActions.Skill(SkillGuardPostScenario.Slot));
        for (var f = 10; f <= Last; f++) s.At(f, Watch, "start the strike 4 ticks into the skill");
        s.Check(Last, "the strike from behind landed inside the guard and perfect windows with its full damage and flinched the player", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                ctx.Log($"skill {_skillFrame}, touch {_touchAfterStart} ticks after the start, in guard window {_inGuardWindow}, flinches {player.Flinches}, taken {player.DamageTaken}");
                return _skillFrame > 0 && _inGuardWindow && _touchAfterStart is >= 0 and < SkillGuardPostScenario.PerfectTicks
                    && _log.Hits.Count == 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit, Damage: Damage }
                    && player is { Flinches: 1, HitsGuarded: 0, PerfectGuards: 0, DamageTaken: Damage };
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        if (_skillFrame < 0)
        {
            if (player.Motor.Chain.Skill?.Id != SkillGuardPostScenario.GuardId) return;
            _skillFrame = ctx.Frame;
            _seenStart = TestSkill.StartedOn();
        }
        if (ctx.Frame == _skillFrame + 3)
        {
            _inGuardWindow = player.Motor.InSkillGuard;
            _strike!.Activate(2);
        }
        if (_log.Hits.Count < 1 || _touchAfterStart >= 0) return;
        _touchAfterStart = _log.Hits[0].Hit.Tick - _seenStart;
        ctx.Log($"strike first touch on tick {_log.Hits[0].Hit.Tick}; skill seen starting on tick {_seenStart}, the player's SkillStartTick {player.SkillStartTick}");
    }
}

/// <summary>Puts a test skill into the player's class list, learns it at rank 1 and binds it to a skillbar key.</summary>
internal static class TestSkill
{
    /// <summary>
    /// The world tick a skill started on, called from the first step that sees it running: steps run before that tick's
    /// gameplay, so the skill started on the tick before. Measured by the scenario, independent of the player's own record.
    /// </summary>
    public static long StartedOn() => (long)Engine.GetPhysicsFrames() - 1;

    public static void Learn(ScenarioContext ctx, SkillData skill, int slot)
    {
        var player = DodgeSetup.Player(ctx);
        var record = SkillSession.Replace(player.PlayerId, SkillCatalog.Current.SkillsOf(SkillSession.DefaultClass).Append(skill).ToList(),
            SkillbarBench.TreeWith(skill.Id));
        if (record.Problems.Any()) throw new ScenarioFailure($"test record: {string.Join(" | ", record.Problems)}");
        var unlock = record.Tree.Unlock(skill.Id, int.MaxValue, record.Tree.PointsSpent + record.Tree.Data.PointsPerRank);
        if (unlock != SkillTreeResult.Done) throw new ScenarioFailure($"unlock: {unlock}");
        player.ReloadSkills();
        if (player.SkillDataProblems.Count > 0) throw new ScenarioFailure($"reload: {string.Join(" | ", player.SkillDataProblems)}");
        if (record.Bar.Assign(slot, skill.Id) != SkillbarResult.Done) throw new ScenarioFailure($"binding the test skill to slot {slot}");
    }
}
