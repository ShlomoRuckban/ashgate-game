using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Telegraphs;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Shared setup for the grunt scenarios in <c>EnemyArena</c>: a 24 x 24 m floor with a 2 m pillar at (0, 0, -4) and a
/// baked navigation mesh. Records every resolved hit of the grunt's swing on the player, and taps keys for one frame.
/// </summary>
internal sealed class GruntBench
{
    public const string Arena = "res://scenes/scenarios/EnemyArena.tscn";
    public const string GruntScene = "res://scenes/enemies/Grunt.tscn";
    public const string SwingId = "grunt_swing";

    /// <summary>Where the player stands by default: the open south half, clear of the pillar.</summary>
    public static readonly Vector3 PlayerSpot = new(0, 0, 6);

    public readonly AttackWatch Keys = new();
    private Action<HitEvent>? _listener;

    /// <summary>The grunt swing's resolved hits on the player, with the frame each was seen.</summary>
    public List<(int Frame, HitEvent Hit)> PlayerHits { get; } = [];

    /// <summary>Resolved hits on any grunt, with the frame each was seen.</summary>
    public List<(int Frame, HitEvent Hit)> GruntHits { get; } = [];

    public int Frame { get; private set; }

    public static PlayerController Player(ScenarioContext ctx) => DodgeSetup.Player(ctx);

    public static EnemyAI AI(Enemy grunt) => grunt.GetNode<EnemyAI>("AI");

    public static EnemyBrain Brain(Enemy grunt) => AI(grunt).Brain ?? throw new ScenarioFailure($"{grunt.Name} has no brain");

    /// <summary>The grunt's swing data, as the brain sanitized it.</summary>
    public static EnemyAttack Swing(Enemy grunt) => Brain(grunt).Tuning.Attacks[0];

    /// <summary>The grunt's first zone node, or null before its first attack.</summary>
    public static TelegraphZoneNode? Zone(Enemy grunt) => AI(grunt).Zones.Count > 0 ? AI(grunt).Zones[0] : null;

    /// <summary>Lead ticks the zone still shows before its first active tick (0 once active), or -1 with no zone in its lead.</summary>
    public static int LeadLeft(Enemy grunt) =>
        Zone(grunt)?.Run is { Phase: TelegraphPhase.Lead } run ? run.Data.LeadTicks - run.LeadElapsed : -1;

    /// <summary>
    /// Ticks the grunt needs to walk from <paramref name="distance"/> into its swing's reach at its kind's speed, plus
    /// <paramref name="margin"/> ticks for turning and path corners.
    /// </summary>
    public static int WalkInTicks(Enemy grunt, float distance, int margin)
    {
        var speed = AI(grunt).MoveSpeed;
        if (speed <= 0f) throw new ScenarioFailure($"setup: {grunt.Name} has no walk speed");
        var walk = Mathf.Max(distance - Swing(grunt).Range, 0f) / speed * Engine.PhysicsTicksPerSecond;
        return Mathf.CeilToInt(walk) + margin;
    }

    /// <summary>Puts the player at <paramref name="at"/> facing <paramref name="yaw"/> with the camera behind them, and starts listening.</summary>
    public void Start(ScenarioContext ctx, Vector3 at, float yaw = 0f)
    {
        var player = Player(ctx);
        player.Teleport(at, yaw);
        PlayerMovementScenario.Camera(ctx).SetLook(yaw, Mathf.DegToRad(-22));
        var playerId = player.GetInstanceId();
        _listener = hit =>
        {
            if (hit.TargetId == playerId && hit.AttackId == SwingId) PlayerHits.Add((Frame, hit));
            else if (GodotObject.IsInstanceIdValid(hit.TargetId) && GodotObject.InstanceFromId(hit.TargetId) is Enemy) GruntHits.Add((Frame, hit));
        };
        HitPipeline.Instance!.HitResolved += _listener;
    }

    public void Stop()
    {
        if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
        _listener = null;
    }

    /// <summary>Spawns a grunt at <paramref name="at"/>; <paramref name="configure"/> sets its exports before it is ready.</summary>
    public static Enemy Spawn(ScenarioContext ctx, Vector3 at, string name, Action<Enemy>? configure = null)
    {
        if (GD.Load<PackedScene>(GruntScene)?.Instantiate() is not Enemy grunt) throw new ScenarioFailure($"{GruntScene} is not an Enemy scene");
        grunt.Name = name;
        configure?.Invoke(grunt);
        ctx.Scene.AddChild(grunt);
        grunt.Teleport(at);
        return grunt;
    }

    /// <summary>A copy of the grunt's kind data, changed by <paramref name="change"/>, for one scenario's grunt.</summary>
    public static void WithKind(Enemy grunt, Action<EnemyKindData> change)
    {
        var kind = (EnemyKindData)grunt.Kind!.Duplicate(true);
        change(kind);
        grunt.Kind = kind;
    }

    /// <summary>
    /// A scripted player-team hitbox, off. Make it a frame or more before <see cref="HitNow"/>: one added during a
    /// frame's steps only claims from the next tick.
    /// </summary>
    public static Hitbox ScriptedHitbox(ScenarioContext ctx, string attackId, int damage, AttackKind kind = AttackKind.Basic, int hitStop = 0)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = damage, Team = Team.Players, Kind = kind, HitStopTicks = hitStop,
            Size = new Vector3(0.6f, 1.6f, 0.6f), StepsItself = true,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    /// <summary>Puts <paramref name="hitbox"/> on <paramref name="grunt"/>, live this tick only (call from an At step).</summary>
    public static void HitNow(Hitbox hitbox, Enemy grunt)
    {
        hitbox.GlobalPosition = grunt.GlobalPosition;
        hitbox.Activate(1);
    }

    /// <summary>Call first on every watched frame: records the frame and sends due key releases.</summary>
    public void Observe(ScenarioContext ctx)
    {
        Frame = ctx.Frame;
        Keys.Observe(ctx);
    }

    public void EveryFrame(ScenarioScript s, int from, int to, Action<ScenarioContext> each, string label = "watch")
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                Observe(ctx);
                each(ctx);
            }, label);
    }

    public string HitsText() => string.Join(", ", PlayerHits.Select(h => $"{h.Hit.Outcome}@{h.Frame}"));
}

/// <summary>
/// A grunt spawned 8 m from the player walks to them along the navigation mesh, shows its red zone for its whole
/// windup (36 ticks of lead, at least the 24-tick red minimum) and hits the standing player exactly once with that swing.
/// </summary>
public sealed class GruntApproachSwingScenario : Scenario
{
    private const int Last = 300;
    private readonly GruntBench _b = new();
    private Enemy? _grunt;
    private int _shownAt = -1;
    private int _activeAt = -1;
    private float _distanceAtStart = -1f;
    private float _startDistance;
    private bool _walkedOnPath;

    public override string Name => "grunt_approach_swing";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, GruntBench.PlayerSpot), "player in the open, facing -Z")
            .At(1, ctx =>
            {
                _grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -8), "Grunt");
                _startDistance = EnemySetup.FlatDistance(_grunt.GlobalPosition, GruntBench.Player(ctx).GlobalPosition);
            }, "a grunt 8 m north of the player");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var g = _grunt!;
            var ai = GruntBench.AI(g);
            _walkedOnPath |= ai.UsedPath;
            var zone = GruntBench.Zone(g);
            if (_shownAt < 0 && zone is { IsShown: true })
            {
                _shownAt = ctx.Frame;
                _distanceAtStart = EnemySetup.FlatDistance(g.GlobalPosition, GruntBench.Player(ctx).GlobalPosition);
            }
            if (_activeAt < 0 && zone?.Run is { IsActive: true }) _activeAt = ctx.Frame;
            if (_shownAt > 0 && ctx.Frame == _shownAt + 18) ctx.Screenshot("windup");
            if (_activeAt > 0 && ctx.Frame == _activeAt) ctx.Screenshot("swing");
        }, "watch the grunt");
        s.Check(Last, "the grunt walked from 8 m into its range along the navigation mesh before winding up", ctx =>
            {
                ctx.Log($"start {_startDistance:0.00} m, windup at {_distanceAtStart:0.00} m on frame {_shownAt}, path {_walkedOnPath}");
                return Mathf.Abs(_startDistance - 8f) < 0.05f && _distanceAtStart > 0f && _distanceAtStart <= GruntBench.Swing(_grunt!).Range + 0.05f && _walkedOnPath;
            })
            .Check(Last, "the red zone showed for the whole windup before its first active tick", ctx =>
            {
                var swing = GruntBench.Swing(_grunt!);
                ctx.Log($"shown {_shownAt}, active {_activeAt}, windup {swing.WindupTicks}, colour {swing.Colour}");
                return swing.Colour == WarningColour.Red && _activeAt - _shownAt == swing.WindupTicks && swing.WindupTicks >= TelegraphZone.MinRedLeadTicks;
            })
            .Check(Last, "the swing hit the standing player exactly once", ctx =>
            {
                ctx.Log($"hits: {_b.HitsText()}");
                // Hits are stamped with the frame whose tick resolved them; the zone shows active from the next frame's step.
                var firstActive = _activeAt - 1;
                var swingHits = _b.PlayerHits.Where(h => h.Frame >= firstActive && h.Frame < firstActive + GruntBench.Swing(_grunt!).ActiveTicks).ToList();
                return swingHits.Count == 1 && swingHits[0].Hit.Outcome == HitOutcome.Hit && _b.PlayerHits.All(h => h.Frame >= firstActive);
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Grunt scenarios that start with the grunt in front of the player, by default 1.4 m away (in reach, so it winds up as
/// soon as it stands, inside its spawn grace).
/// </summary>
public abstract class GruntCloseScenario : Scenario
{
    private protected readonly GruntBench B = new();
    protected Enemy? Grunt;

    public override string ScenePath => GruntBench.Arena;

    /// <summary>How far in front of the player the grunt spawns.</summary>
    protected virtual float GruntDistance => 1.4f;

    protected ScenarioScript Setup(ScenarioScript s, Action<Enemy>? configure = null) => s
        .At(0, ctx => B.Start(ctx, GruntBench.PlayerSpot), "player in the open, facing -Z")
        .At(1, ctx => Grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -GruntDistance), "Grunt", configure),
            $"a grunt {GruntDistance} m in front of the player");
}

/// <summary>
/// A dodge whose invulnerable ticks cover the swing's active ticks avoids it: the player stays in the zone (the dodge
/// stops at the grunt's body), every claim of that swing resolves as invulnerable, and none lands.
/// </summary>
public sealed class GruntSwingDodgedScenario : GruntCloseScenario
{
    private const int Last = 160;
    private int _dodgeSentAt = -1;
    private int _activeAt = -1;

    public override string Name => "grunt_swing_dodged";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            // Dodge startup is 3 ticks and gameplay sees the key 2 ticks after this frame: invulnerable from the lead's last tick.
            if (_dodgeSentAt < 0 && GruntBench.LeadLeft(Grunt!) == 5)
            {
                // Toward the grunt: the dodge stops at its body, so the player stays in the zone through the active ticks.
                _dodgeSentAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.MoveForward, true);
                B.Keys.Tap(ctx, InputActions.Dodge);
            }
            if (_dodgeSentAt > 0 && ctx.Frame == _dodgeSentAt + 3) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (_dodgeSentAt > 0 && ctx.Frame == _dodgeSentAt + 6) ctx.Screenshot("dodge");
            if (_activeAt < 0 && GruntBench.Zone(Grunt!)?.Run is { IsActive: true }) _activeAt = ctx.Frame;
        });
        s.Check(Last, "the dodge started before the swing and its invulnerability covered every claim: no hit landed", ctx =>
            {
                ctx.Log($"dodge sent {_dodgeSentAt}, active {_activeAt}, hits: {B.HitsText()}, dodges {B.Keys.Dodges.Count}");
                return _dodgeSentAt > 0 && _activeAt > 0 && B.Keys.Dodges.Count == 1 && B.PlayerHits.Count > 0
                    && B.PlayerHits.All(h => h.Hit.Outcome == HitOutcome.Invulnerable);
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>A guard raised well before the swing (not a fresh press) and facing the grunt blocks it: no damage, no stagger.</summary>
public sealed class GruntSwingGuardedScenario : GruntCloseScenario
{
    private const int Last = 160;

    public override string Name => "grunt_swing_guarded";

    public override void Build(ScenarioScript s)
    {
        Setup(s).Press(2, InputActions.Guard);
        B.EveryFrame(s, 3, Last, ctx =>
        {
            if (B.PlayerHits.Count == 1 && B.PlayerHits[0].Frame == ctx.Frame - 1) ctx.Screenshot("blocked");
        });
        s.Check(Last, "the swing was blocked once and the grunt wasn't staggered", ctx =>
            {
                ctx.Log($"hits: {B.HitsText()}, grunt {Grunt!.State.State}");
                return B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.Blocked && Grunt.State.State != TargetState.Staggered;
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>A guard pressed 3 ticks before the swing lands is a perfect guard, which staggers the grunt.</summary>
public sealed class GruntPerfectGuardScenario : GruntCloseScenario
{
    private const int Last = 220;
    private int _sentAt = -1;
    private int _staggeredAt = -1;
    private int _staggerFrames;

    /// <summary>Not the default 90, so the check shows the kind's number is the one used.</summary>
    private const int KindStaggerTicks = 75;

    public override string Name => "grunt_perfect_guard";

    public override void Build(ScenarioScript s)
    {
        Setup(s, g => GruntBench.WithKind(g, k => k.StaggerTicks = KindStaggerTicks));
        B.EveryFrame(s, 2, Last, ctx =>
        {
            if (_sentAt < 0 && GruntBench.LeadLeft(Grunt!) == 5)
            {
                _sentAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.Guard, true);
            }
            if (_staggeredAt < 0 && Grunt!.State.State == TargetState.Staggered) _staggeredAt = ctx.Frame;
            if (Grunt!.State.State == TargetState.Staggered) _staggerFrames++;
        });
        s.Check(Last, "the first swing was perfect-guarded and the grunt was staggered right after", ctx =>
            {
                ctx.Log($"guard sent {_sentAt}, hits: {B.HitsText()}, staggered {_staggeredAt}");
                // Later hits are the next swing, after the stagger ended (the guard stays held).
                return B.PlayerHits.Count >= 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.PerfectGuard
                    && B.PlayerHits.Skip(1).All(h => h.Frame > _staggeredAt + _staggerFrames)
                    && _staggeredAt > 0 && _staggeredAt <= B.PlayerHits[0].Frame + 1;
            })
            .Check(Last, "the stagger lasted the kind's stagger ticks", ctx =>
            {
                ctx.Log($"staggered for {_staggerFrames} frames, kind {KindStaggerTicks}");
                return _staggerFrames == KindStaggerTicks;
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The player walks sideways out of the zone once the windup has started: the zone and the grunt's facing stay where
/// they locked, and the swing misses. The grunt winds up as it stands (still facing away from its spawn) and its body
/// snaps to the zone's locked facing on that tick.
/// </summary>
public sealed class GruntSidestepScenario : GruntCloseScenario
{
    private const int Last = 160;
    private int _startedAt = -1;
    private Transform3D _zoneAtStart;
    private float _yawAtStart;
    private bool _moved;
    private int _activeAt = -1;
    private string? _drift;
    private float _snapError = float.NaN;

    public override string Name => "grunt_sidestep";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            var zone = GruntBench.Zone(Grunt!);
            if (_startedAt < 0 && zone is { IsShown: true })
            {
                _startedAt = ctx.Frame;
                _zoneAtStart = zone.GlobalTransform;
                _yawAtStart = Grunt!.GlobalRotation.Y;
                _snapError = Mathf.Abs(Mathf.AngleDifference(_yawAtStart, zone.Run!.Zone.Yaw));
                ctx.SendNextFrame(InputActions.MoveLeft, true);
            }
            if (_startedAt > 0 && !_moved && ctx.Frame == _startedAt + 30)
            {
                _moved = true;
                ctx.SendNextFrame(InputActions.MoveLeft, false);
            }
            if (_startedAt > 0 && zone is { IsShown: true } && _drift is null
                && (!zone.GlobalTransform.IsEqualApprox(_zoneAtStart) || Mathf.Abs(Mathf.AngleDifference(Grunt!.GlobalRotation.Y, _yawAtStart)) > 1e-4f))
                _drift = $"frame {ctx.Frame}: zone or facing moved";
            if (_activeAt < 0 && zone?.Run is { IsActive: true })
            {
                _activeAt = ctx.Frame;
                ctx.Screenshot("sidestep");
            }
        });
        s.Check(Last, "the player left the zone sideways, the zone and facing stayed locked, and the swing missed", ctx =>
            {
                var p = GruntBench.Player(ctx).GlobalPosition;
                ctx.Log($"windup {_startedAt}, body yaw off the zone's by {_snapError:0.0000} rad, active {_activeAt}, player at {p}, drift {_drift ?? "none"}, hits: {B.HitsText()}");
                return _startedAt > 0 && _activeAt > 0 && _snapError < 1e-3f && _drift is null && B.PlayerHits.Count == 0 && p.X < -1.2f;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// An L1 landing early in the windup flinches the grunt and cancels the swing: its zone disappears without an
/// active tick and the player isn't hit. The grunt walks in from 3 m, so its windup starts after its spawn grace.
/// </summary>
public sealed class GruntFlinchCancelsScenario : GruntCloseScenario
{
    private const int Last = 160;
    private int _clickAt = -1;
    private int _elapsedAtHit = -1;
    private bool _shownAfterCancel = true;

    protected override float GruntDistance => 3f;
    private int _flinchAt = -1;
    private int _cancelAt = -1;
    private bool _wasActive;
    private int _flinchTicks;
    private bool _flinchOver;

    /// <summary>Not the default 12, so the check shows the kind's number is the one used.</summary>
    private const int KindFlinchTicks = 20;

    public override string Name => "grunt_flinch_cancels";

    public override void Build(ScenarioScript s)
    {
        Setup(s, g => GruntBench.WithKind(g, k => k.FlinchTicks = KindFlinchTicks));
        B.EveryFrame(s, 2, Last, ctx =>
        {
            var g = Grunt!;
            var brain = GruntBench.Brain(g);
            if (_clickAt < 0 && brain.Phase == BrainPhase.Windup && g.SpawnGraceTicksLeft == 0)
            {
                _clickAt = ctx.Frame;
                B.Keys.Tap(ctx, InputActions.AttackLeft);
            }
            if (_flinchAt < 0 && g.State.State == TargetState.Flinch)
            {
                _flinchAt = ctx.Frame;
                _elapsedAtHit = brain.WindupElapsed;
                ctx.Screenshot("flinch");
            }
            if (_cancelAt < 0 && GruntBench.AI(g).WindupsCancelled > 0)
            {
                _cancelAt = ctx.Frame;
                _shownAfterCancel = GruntBench.Zone(g) is { IsShown: true };
            }
            _wasActive |= GruntBench.Zone(g)?.Run is { IsActive: true } && _cancelAt < 0;
            // Flinch ticks that ran (hit-stop holds the flinch clock).
            if (_flinchAt > 0 && !_flinchOver)
            {
                if (g.State.State != TargetState.Flinch) _flinchOver = true;
                else if (!g.State.Frozen) _flinchTicks++;
            }
        });
        s.Check(Last, "the L1 flinched the grunt in its windup and the swing was cancelled with no active tick and no hit", ctx =>
            {
                var g = Grunt!;
                ctx.Log($"click {_clickAt}, flinch {_flinchAt} at windup tick {_elapsedAtHit}, cancel {_cancelAt} (zone still shown {_shownAfterCancel}), grunt hits {B.GruntHits.Count}, player hits: {B.HitsText()}");
                return _clickAt > 0 && _flinchAt > 0 && _elapsedAtHit <= GruntBench.Swing(g).WindupTicks / 2 && _cancelAt == _flinchAt + 1 && !_shownAfterCancel && !_wasActive
                    && B.PlayerHits.All(h => h.Frame > _cancelAt + GruntBench.Swing(g).WindupTicks)
                    && B.GruntHits.Any(h => h.Hit.Outcome == HitOutcome.Hit);
            })
            .Check(Last, "the flinch lasted the kind's flinch ticks", ctx =>
            {
                ctx.Log($"flinch ran {_flinchTicks} ticks (over {_flinchOver}), kind {KindFlinchTicks}");
                return _flinchOver && _flinchTicks == KindFlinchTicks;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The armored-windup tell: a scripted hit on windup tick 9 flinches the grunt and cancels its swing; its next windup
/// can't be interrupted, and the tell is on from that windup's first tick to its end. On the first (fresh) windup the
/// tell was off before the uninterruptible tail and on during it.
/// </summary>
public sealed class GruntArmoredWindupTellScenario : GruntCloseScenario
{
    private const int Last = 400;
    private const int FlinchAtWindupTick = 9;
    private Hitbox? _hit;
    private int _hitAt = -1;
    private int _elapsedAtHit = -1;
    private int _freshFrames;
    private int _freshShownBeforeTail;
    private int _freshTailFrames;
    private int _freshTailShown;
    private int _armoredFirstElapsed = -1;
    private bool _armoredShownAtFirst;
    private int _armoredFrames;
    private int _armoredShown;

    protected override float GruntDistance => 3f;

    public override string Name => "grunt_armored_windup_tell";

    public override void Build(ScenarioScript s)
    {
        Setup(s).At(2, ctx => _hit = GruntBench.ScriptedHitbox(ctx, "scenario_tell_hit", 7), "a scripted hitbox");
        B.EveryFrame(s, 3, Last, ctx =>
        {
            var g = Grunt!;
            var ai = GruntBench.AI(g);
            var brain = GruntBench.Brain(g);
            var tailStart = GruntBench.Swing(g).WindupTicks - brain.Tuning.UninterruptibleTailTicks + 1;
            var inWindup = brain.Phase == BrainPhase.Windup;
            if (inWindup && ai.AttacksStarted == 1 && _hitAt < 0)
            {
                _freshFrames++;
                if (g.ArmorTellShown) _freshShownBeforeTail++;
            }
            // A hit on this tick resolves after the brain stepped: the elapsed count it will see is one more than now.
            if (_hitAt < 0 && inWindup && ai.AttacksStarted == 1 && brain.WindupElapsed == FlinchAtWindupTick - 1 && g.SpawnGraceTicksLeft == 0
                && !g.HitStop.Holds((long)Engine.GetPhysicsFrames()))
            {
                _hitAt = ctx.Frame;
                GruntBench.HitNow(_hit!, g);
                g.HitReceived += OnHit;
            }
            if (inWindup && ai.AttacksStarted == 2)
            {
                if (_armoredFirstElapsed < 0)
                {
                    _armoredFirstElapsed = brain.WindupElapsed;
                    _armoredShownAtFirst = g.ArmorTellShown;
                }
                _armoredFrames++;
                if (g.ArmorTellShown) _armoredShown++;
                if (brain.WindupElapsed == 18) ctx.Screenshot("armored_tell");
            }
            // The second windup is armored throughout; the third is fresh again: off before its tail, on in it.
            if (inWindup && ai.AttacksStarted == 3)
            {
                if (brain.WindupElapsed < tailStart && brain.WindupElapsed >= 1)
                {
                    _freshFrames++;
                    if (g.ArmorTellShown) _freshShownBeforeTail++;
                }
                else if (brain.WindupElapsed >= tailStart)
                {
                    _freshTailFrames++;
                    if (g.ArmorTellShown) _freshTailShown++;
                }
            }
        });
        s.Check(Last, "the hit on windup tick 9 flinched the grunt and cancelled the swing", ctx =>
            {
                ctx.Log($"hit sent {_hitAt}, resolved at windup tick {_elapsedAtHit}, cancelled {GruntBench.AI(Grunt!).WindupsCancelled}");
                return _elapsedAtHit == FlinchAtWindupTick && GruntBench.AI(Grunt!).WindupsCancelled == 1;
            })
            .Check(Last, "the armored windup showed the tell from its first tick to its end", ctx =>
            {
                ctx.Log($"armored windup first seen at windup tick {_armoredFirstElapsed} (tell {_armoredShownAtFirst}), tell on {_armoredShown}/{_armoredFrames} frames");
                return _armoredFirstElapsed is >= 0 and <= 1 && _armoredShownAtFirst && _armoredFrames > 0 && _armoredShown == _armoredFrames;
            })
            .Check(Last, "fresh windups showed no tell before the tail, and showed it during the tail", ctx =>
            {
                ctx.Log($"fresh before tail: tell on {_freshShownBeforeTail}/{_freshFrames} frames; tail: tell on {_freshTailShown}/{_freshTailFrames} frames");
                return _freshFrames > 0 && _freshShownBeforeTail == 0 && _freshTailFrames > 0 && _freshTailShown == _freshTailFrames;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackId != "scenario_tell_hit" || _elapsedAtHit >= 0) return;
        _elapsedAtHit = GruntBench.Brain(Grunt!).WindupElapsed;
    }
}

/// <summary>
/// The player's S+LMB launcher lands early in the grunt's windup: the swing is cancelled and the grunt goes up. L1s on
/// the airborne grunt land and keep juggling it, as on the dummy; it lands downed, gets up and never swung meanwhile.
/// </summary>
public sealed class GruntLaunchJuggleScenario : Scenario
{
    private const int Last = 360;
    private readonly GruntBench _b = new();
    private readonly LaunchWatchLite _launch = new();
    private Enemy? _grunt;
    private int _launchAt = -1;
    private int _airborneAt = -1;
    private int _downedAt = -1;
    private int _standingAgainAt = -1;
    private int _lastClick = -1;
    private int _airHits;
    private int _startsAtLaunch = -1;
    private int _startsWhileDown = -1;
    private float _maxRise;

    public override string Name => "grunt_launch_juggle";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, GruntBench.PlayerSpot), "player in the open, facing -Z")
            .At(1, ctx => _grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -4f), "Grunt"), "a grunt 4 m in front: it walks in after its spawn grace");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var g = _grunt!;
            var ai = GruntBench.AI(g);
            var state = g.State.State;
            if (_launchAt < 0 && ai.Brain!.Phase == BrainPhase.Windup)
            {
                _launchAt = ctx.Frame;
                _startsAtLaunch = ai.AttacksStarted;
                _launch.TapLaunch(ctx, _b.Keys);
            }
            // A side view for the screenshots, once the launcher has faced the camera's forward (-Z) at the grunt.
            if (_launchAt > 0 && ctx.Frame == _launchAt + AttackWatch.InputLatency + 1)
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(100), Mathf.DegToRad(-10));
            _launch.Observe(ctx);
            if (state == TargetState.Airborne) _maxRise = Mathf.Max(_maxRise, g.GlobalPosition.Y);
            if (_airborneAt < 0 && state == TargetState.Airborne) _airborneAt = ctx.Frame;
            if (_airborneAt > 0 && _downedAt < 0)
            {
                if (state == TargetState.Downed) _downedAt = ctx.Frame;
                else if (ctx.Frame - _lastClick >= 9 && !GruntBench.Player(ctx).Motor.Chain.IsAttacking)
                {
                    _lastClick = ctx.Frame;
                    _b.Keys.Tap(ctx, InputActions.AttackLeft);
                }
                if (ctx.Frame == _airborneAt + 20) ctx.Screenshot("juggle");
            }
            if (_downedAt > 0 && _standingAgainAt < 0 && state == TargetState.Standing)
            {
                _standingAgainAt = ctx.Frame;
                _startsWhileDown = ai.AttacksStarted;
            }
            _airHits = _b.GruntHits.Count(h => h.Hit.Outcome == HitOutcome.Hit && h.Hit.Kind == AttackKind.Basic && h.Frame > _airborneAt && (_downedAt < 0 || h.Frame <= _downedAt));
        });
        s.Check(Last, "the launcher cancelled the windup and launched the grunt", ctx =>
            {
                ctx.Log($"launch tapped {_launchAt}, airborne {_airborneAt}, cancelled {GruntBench.AI(_grunt!).WindupsCancelled}, activated {GruntBench.AI(_grunt!).AttacksActivated}, "
                    + $"grunt hits: {string.Join(", ", _b.GruntHits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome}@{h.Frame}"))}, player starts {string.Join(" ", _b.Keys.Starts.Select(st => $"{st.Step}@{st.Frame}"))}");
                return _launchAt > 0 && _airborneAt > 0 && GruntBench.AI(_grunt!).WindupsCancelled == 1
                    && _b.GruntHits.Any(h => h.Hit is { Kind: AttackKind.Launcher, Outcome: HitOutcome.Hit });
            })
            .Check(Last, "at least two L1s landed on it in the air, and it then lay downed and got up", ctx =>
            {
                ctx.Log($"air hits {_airHits}, downed {_downedAt}, standing again {_standingAgainAt}, rose {_maxRise:0.00} m");
                return _airHits >= 2 && _downedAt > _airborneAt && _standingAgainAt > _downedAt;
            })
            .Check(Last, "it started no swing from the launch until it stood again", _ => _startsWhileDown == _startsAtLaunch)
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }

    /// <summary>S held with the LMB tap, released a frame later.</summary>
    private sealed class LaunchWatchLite
    {
        private int _releaseBackAt = -1;

        public void TapLaunch(ScenarioContext ctx, AttackWatch keys)
        {
            ctx.SendNextFrame(InputActions.MoveBack, true);
            keys.Tap(ctx, InputActions.AttackLeft);
            _releaseBackAt = ctx.Frame + 1;
        }

        public void Observe(ScenarioContext ctx)
        {
            if (ctx.Frame == _releaseBackAt) ctx.SendNextFrame(InputActions.MoveBack, false);
        }
    }
}

/// <summary>
/// <c>grunt_lmb_mash</c>: LMB mashed on a grunt from its spawn for 5 s (a tap every 4 frames), the grunt 3 m away. It
/// still starts a windup within the ticks it needs to walk into reach once it stands, and every landed hit flinches it,
/// but the fully armored windup after a cancelled one still reaches its swing's active ticks. The grunt gets a lot of
/// HP so the mash can't kill it.
/// </summary>
public sealed class GruntLmbMashScenario : GruntCloseScenario
{
    private const int MashFrom = 2;
    private const int MashFrames = 300;
    private const int Last = MashFrom + MashFrames;

    /// <summary>Assumption: 20 ticks cover turning to the player and starting to walk.</summary>
    private const int WalkInMargin = 20;

    private int _standingAt = -1;
    private int _firstWindupAt = -1;
    private int _firstCancelAt = -1;
    private int _activatedAtCancel = -1;
    private int _activatedAfterCancel;

    protected override float GruntDistance => 3f;

    public override string Name => "grunt_lmb_mash";

    public override void Build(ScenarioScript s)
    {
        Setup(s, g => GruntBench.WithKind(g, k => k.MaxHp = 100000));
        B.EveryFrame(s, MashFrom, Last, ctx =>
        {
            if ((ctx.Frame - MashFrom) % 4 == 0) B.Keys.Tap(ctx, InputActions.AttackLeft);
            var g = Grunt!;
            var ai = GruntBench.AI(g);
            if (_standingAt < 0 && !g.IsSpawning) _standingAt = ctx.Frame;
            if (_firstWindupAt < 0 && ai.AttacksStarted > 0) _firstWindupAt = ctx.Frame;
            if (_firstCancelAt < 0 && ai.WindupsCancelled > 0)
            {
                _firstCancelAt = ctx.Frame;
                _activatedAtCancel = ai.AttacksActivated;
            }
            if (_firstCancelAt > 0) _activatedAfterCancel = ai.AttacksActivated - _activatedAtCancel;
        });
        s.Check(Last, "the grunt started a windup within the ticks it needs to walk into reach after standing", ctx =>
            {
                var limit = GruntBench.WalkInTicks(Grunt!, GruntDistance, WalkInMargin);
                ctx.Log($"standing {_standingAt}, first windup {_firstWindupAt}, limit {limit} ticks");
                return _standingAt > 0 && _firstWindupAt > 0 && _firstWindupAt - _standingAt <= limit;
            })
            .Check(Last, "the mash landed hits and cancelled a windup, and a later swing still reached its active ticks", ctx =>
            {
                var ai = GruntBench.AI(Grunt!);
                var landed = B.GruntHits.Count(h => h.Hit.Outcome == HitOutcome.Hit);
                ctx.Log($"landed {landed}, windups {ai.AttacksStarted}, first cancel {_firstCancelAt}, cancelled {ai.WindupsCancelled}, "
                    + $"activated {ai.AttacksActivated} ({_activatedAfterCancel} after the first cancel), player hits: {B.HitsText()}");
                // Setup: the mash landed hits and cancelled at least one windup; the spec's condition is the activation after it.
                return landed >= 5 && _firstCancelAt > 0 && _activatedAfterCancel >= 1;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Four grunts around one player: never more than two of them in windup or attack at once (the attack slots), and
/// each one reaches its swing's active ticks within 10 s.
/// </summary>
public sealed class GruntFourSlotsScenario : Scenario
{
    private const int Last = 600;
    private readonly GruntBench _b = new();
    private readonly List<Enemy> _grunts = [];
    private int _mostAtOnce;
    private int _mostAtFrame = -1;

    public override string Name => "grunt_four_slots";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, GruntBench.PlayerSpot), "player in the open")
            .At(1, ctx =>
            {
                Vector3[] offsets = [new(-3, 0, -3), new(3, 0, -3), new(-3, 0, 3), new(3, 0, 3)];
                for (var i = 0; i < offsets.Length; i++) _grunts.Add(GruntBench.Spawn(ctx, GruntBench.PlayerSpot + offsets[i], $"Grunt{i}"));
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-40));
            }, "four grunts at the corners of a 6 m square around the player");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var busy = _grunts.Count(g => GruntBench.Brain(g).Phase is BrainPhase.Windup or BrainPhase.Attack);
            if (busy > _mostAtOnce)
            {
                _mostAtOnce = busy;
                _mostAtFrame = ctx.Frame;
            }
            if (ctx.Frame == 200) ctx.Screenshot("pack");
        });
        s.Check(Last, "at most two winding up or attacking at once, and every grunt reached its active ticks", ctx =>
            {
                ctx.Log($"most at once {_mostAtOnce} (frame {_mostAtFrame}); activated: {string.Join(", ", _grunts.Select(g => GruntBench.AI(g).AttacksActivated))}; player hits {_b.PlayerHits.Count}");
                return _mostAtOnce == 2 && _grunts.All(g => GruntBench.AI(g).AttacksActivated >= 1);
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// <c>slots_free_on_interrupt</c>: of three grunts on one player, two hold the attack slots and the third waits. One
/// holder is launched (a scripted launcher): it gives its slot back at once, and the waiting grunt starts its windup
/// within the ticks it needs to walk from its hold distance into reach (from the grunt's data) plus a margin.
/// </summary>
public sealed class SlotsFreeOnInterruptScenario : Scenario
{
    /// <summary>Assumption: 20 ticks cover the waiter noticing the free slot, turning and the path's corners.</summary>
    private const int WalkInMargin = 20;

    private const int Last = 500;
    private readonly GruntBench _b = new();
    private readonly List<Enemy> _grunts = [];
    private Enemy? _launched;
    private Enemy? _waiter;
    private int _launchAt = -1;
    private int _waiterStartsAtLaunch;
    private int _waiterWindupAt = -1;
    private bool _launchedLeftSlot;
    private Hitbox? _launcher;

    public override string Name => "slots_free_on_interrupt";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, GruntBench.PlayerSpot), "player in the open")
            .At(1, ctx =>
            {
                Vector3[] offsets = [new(-2.5f, 0, -2.5f), new(2.5f, 0, -2.5f), new(0, 0, 3.5f)];
                for (var i = 0; i < offsets.Length; i++) _grunts.Add(GruntBench.Spawn(ctx, GruntBench.PlayerSpot + offsets[i], $"Grunt{i}"));
                _launcher = GruntBench.ScriptedHitbox(ctx, "scenario_grunt_launcher", 1, AttackKind.Launcher);
            }, "three grunts around the player, and a scripted launcher");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            if (_launchAt < 0)
            {
                var holders = _grunts.Where(g => GruntBench.Brain(g).HoldsSlot).ToList();
                var waiting = _grunts.Where(g => EnemySlots.For(g).IsWaiting(g.GetInstanceId())).ToList();
                var target = holders.FirstOrDefault(g => g.SpawnGraceTicksLeft == 0 && g.State.State == TargetState.Standing
                    && !GruntBench.Brain(g).InUninterruptibleTail && GruntBench.Brain(g).Phase is BrainPhase.Chase or BrainPhase.Windup);
                if (holders.Count == 2 && waiting.Count == 1 && target is not null)
                {
                    _launchAt = ctx.Frame;
                    _launched = target;
                    _waiter = waiting[0];
                    _waiterStartsAtLaunch = GruntBench.AI(_waiter).AttacksStarted;
                    GruntBench.HitNow(_launcher!, target);
                }
                return;
            }
            if (ctx.Frame == _launchAt + 2)
            {
                if (_launched!.State.State != TargetState.Airborne) ScenarioContext.Fail($"setup: the launched grunt is {_launched.State.State}, not airborne");
                _launchedLeftSlot = !GruntBench.Brain(_launched).HoldsSlot;
            }
            if (_waiterWindupAt < 0 && GruntBench.AI(_waiter!).AttacksStarted > _waiterStartsAtLaunch) _waiterWindupAt = ctx.Frame;
        });
        s.Check(Last, "a holder was launched, gave its slot back, and the waiting grunt started its windup in time", ctx =>
            {
                if (_waiter is null) return false;
                var limit = GruntBench.WalkInTicks(_waiter, GruntBench.Brain(_waiter).Tuning.HoldDistance, WalkInMargin);
                ctx.Log($"launch {_launchAt} on {_launched?.Name}, slot released {_launchedLeftSlot}, waiter {_waiter.Name} windup {_waiterWindupAt}, limit {limit} ticks");
                return _launchAt > 0 && _launchedLeftSlot && _waiterWindupAt > _launchAt && _waiterWindupAt - _launchAt <= limit;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The pillar stands between the grunt and the player: the grunt walks around it along the navigation mesh (it never
/// walks straight into it), facing where it walks rather than the hidden player, and reaches the player.
/// </summary>
public sealed class GruntAroundPillarScenario : Scenario
{
    private const int Last = 360;
    private static readonly Vector3 PlayerAt = new(0, 0, -7.5f);
    private static readonly Vector3 GruntAt = new(0, 0, -1.8f);
    private readonly GruntBench _b = new();
    private Enemy? _grunt;
    private float _widest;
    private int _reachedAt = -1;
    private Vector3 _lastPosition;
    private int _walkFrames;
    private int _sidewaysFrames;
    private float _worstOffDegrees;

    /// <summary>Walking with the body turned more than this far from the walk direction counts as walking sideways (assumption).</summary>
    private const float SidewaysDegrees = 60f;

    public override string Name => "grunt_around_pillar";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _b.Start(ctx, PlayerAt, Mathf.Pi);
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-50));
            }, "player north of the pillar, facing it")
            .At(1, ctx => _grunt = GruntBench.Spawn(ctx, GruntAt, "Grunt"), "a grunt south of the pillar, the player straight behind it");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var g = _grunt!;
            _widest = Mathf.Max(_widest, Mathf.Abs(g.GlobalPosition.X));
            if (_reachedAt < 0 && EnemySetup.FlatDistance(g.GlobalPosition, GruntBench.Player(ctx).GlobalPosition) <= GruntBench.Swing(g).Range + 0.05f) _reachedAt = ctx.Frame;
            var moved = (g.GlobalPosition - _lastPosition) with { Y = 0f };
            _lastPosition = g.GlobalPosition;
            // The approach only: after its swing it backs off to its hold distance still facing the player, on purpose.
            if (ctx.Frame > 2 && _reachedAt < 0 && moved.Length() > 0.5f * GruntBench.AI(g).MoveSpeed / Engine.PhysicsTicksPerSecond)
            {
                var yaw = g.GlobalRotation.Y;
                var forward = new Vector3(-Mathf.Sin(yaw), 0f, -Mathf.Cos(yaw));
                var off = Mathf.RadToDeg(forward.AngleTo(moved));
                _walkFrames++;
                _worstOffDegrees = Mathf.Max(_worstOffDegrees, off);
                if (off > SidewaysDegrees) _sidewaysFrames++;
            }
            if (ctx.Frame == 110) ctx.Screenshot("around_pillar");
        });
        s.Check(Last, "the grunt went around the pillar and reached the player", ctx =>
            {
                ctx.Log($"widest |x| {_widest:0.00}, reached on frame {_reachedAt}, grunt at {_grunt!.GlobalPosition}");
                return _widest > 1.2f && _reachedAt > 0;
            })
            .Check(Last, "it never walked sideways or backward on its way around the pillar (it faced where it walked)", ctx =>
            {
                ctx.Log($"walking frames {_walkFrames}, sideways {_sidewaysFrames}, worst {_worstOffDegrees:0} deg off the walk direction");
                return _walkFrames > 30 && _sidewaysFrames == 0;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The node order: a player hit landing on exactly the first tick of the windup's uninterruptible tail deals its
/// damage but doesn't flinch, and the swing lands. On the next swing, a hit landing on the last tick before the
/// tail flinches the grunt and cancels the swing before it hits.
/// </summary>
public sealed class GruntTailHitScenario : GruntCloseScenario
{
    private const int Last = 400;
    private int _firstHitAt = -1;
    private TargetState _stateAfterFirst = TargetState.Standing;
    private int _elapsedAtFirst = -1;
    private int _secondHitAt = -1;
    private int _elapsedAtSecond = -1;
    private int _swingsAtSecond = -1;
    private int _hpBefore;
    private string? _note;
    private Hitbox? _tailHit;
    private Hitbox? _preTailHit;
    private TargetState _stateAfterSecond = TargetState.Standing;
    private int _activatedAfterSecond = -1;

    public override string Name => "grunt_tail_hit";

    public override void Build(ScenarioScript s)
    {
        // The player guards from the start, so the landed swing shows as a block and can't push the player out of the next one.
        Setup(s).Press(2, InputActions.Guard)
            .At(2, ctx =>
            {
                _tailHit = GruntBench.ScriptedHitbox(ctx, "scenario_tail_hit", 7, hitStop: 4);
                _preTailHit = GruntBench.ScriptedHitbox(ctx, "scenario_pre_tail_hit", 7, hitStop: 4);
            }, "two scripted hitboxes");
        B.EveryFrame(s, 3, Last, ctx =>
        {
            var g = Grunt!;
            var brain = GruntBench.Brain(g);
            var swing = GruntBench.Swing(g);
            var tailStart = swing.WindupTicks - brain.Tuning.UninterruptibleTailTicks + 1;
            var frozen = g.HitStop.Holds((long)Engine.GetPhysicsFrames());
            // A hit on this tick resolves after the brain stepped: the elapsed count it will see is one more than now.
            if (_firstHitAt < 0 && brain.Phase == BrainPhase.Windup && brain.WindupElapsed == tailStart - 1 && !frozen && g.SpawnGraceTicksLeft == 0)
            {
                _firstHitAt = ctx.Frame;
                _hpBefore = g.Health.Hp;
                GruntBench.HitNow(_tailHit!, g);
                g.HitReceived += OnFirst;
            }
            if (_firstHitAt > 0 && ctx.Frame == _firstHitAt + 2) _stateAfterFirst = g.State.State;
            if (_secondHitAt > 0 && ctx.Frame == _secondHitAt + 2) _stateAfterSecond = g.State.State;
            // Past the cancelled swing's last active tick, before a new windup could reach its own.
            if (_secondHitAt > 0 && ctx.Frame == _secondHitAt + brain.Tuning.UninterruptibleTailTicks + swing.ActiveTicks + 4)
                _activatedAfterSecond = GruntBench.AI(g).AttacksActivated;
            if (_firstHitAt > 0 && _secondHitAt < 0 && GruntBench.AI(g).AttacksStarted == 2 && brain.Phase == BrainPhase.Windup
                && brain.WindupElapsed == tailStart - 2 && !frozen)
            {
                _secondHitAt = ctx.Frame;
                _swingsAtSecond = GruntBench.AI(g).AttacksActivated;
                GruntBench.HitNow(_preTailHit!, g);
                g.HitReceived += OnSecond;
            }
        });
        s.Check(Last, "the hit on the first tail tick dealt its damage, didn't flinch, and the swing still landed", ctx =>
            {
                var g = Grunt!;
                var swing = GruntBench.Swing(g);
                var tailStart = swing.WindupTicks - GruntBench.Brain(g).Tuning.UninterruptibleTailTicks + 1;
                ctx.Log($"first hit sent {_firstHitAt}, resolved at windup tick {_elapsedAtFirst} (tail starts {tailStart}), state after {_stateAfterFirst}, {_note}, player hits: {B.HitsText()}");
                return _elapsedAtFirst == tailStart && _stateAfterFirst == TargetState.Standing && _hpBefore - g.Health.Hp >= 7
                    && B.PlayerHits.Any(h => h.Frame > _firstHitAt && h.Frame <= _firstHitAt + swing.WindupTicks);
            })
            .Check(Last, "the hit on the last tick before the tail flinched it and cancelled that swing", ctx =>
            {
                var ai = GruntBench.AI(Grunt!);
                ctx.Log($"second hit sent {_secondHitAt}, resolved at windup tick {_elapsedAtSecond}, state after {_stateAfterSecond}, cancelled {ai.WindupsCancelled}, "
                    + $"activated {_activatedAfterSecond} after it (was {_swingsAtSecond})");
                return _secondHitAt > 0 && _elapsedAtSecond == GruntBench.Swing(Grunt!).WindupTicks - GruntBench.Brain(Grunt!).Tuning.UninterruptibleTailTicks
                    && _stateAfterSecond == TargetState.Flinch && ai.WindupsCancelled == 1 && _activatedAfterSecond == _swingsAtSecond
                    && B.PlayerHits.All(h => h.Frame < _secondHitAt || h.Frame > _secondHitAt + GruntBench.Brain(Grunt!).Tuning.UninterruptibleTailTicks + 8);
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }

    private void OnFirst(HitEvent hit)
    {
        if (hit.AttackId != "scenario_tail_hit" || _elapsedAtFirst >= 0) return;
        var brain = GruntBench.Brain(Grunt!);
        _elapsedAtFirst = brain.WindupElapsed;
        _note = $"tail {brain.InUninterruptibleTail}, unflinchable {Grunt!.State.Unflinchable}";
    }

    private void OnSecond(HitEvent hit)
    {
        if (hit.AttackId != "scenario_pre_tail_hit" || _elapsedAtSecond >= 0) return;
        _elapsedAtSecond = GruntBench.Brain(Grunt!).WindupElapsed;
    }
}

/// <summary>
/// A grunt taken out of the tree mid-windup (as a room reparenting its enemies does) ends that windup: its zone stops
/// showing, its armor drops and it gives its attack slot back. Put back, it winds up a fresh swing.
/// </summary>
public sealed class GruntLeavesMidWindupScenario : GruntCloseScenario
{
    private const int Last = 200;
    private const int OutTicks = 5;
    private int _removedAt = -1;
    private AttackSlots? _slots;
    private string? _afterRemoval;
    private bool _cleanAfterRemoval;
    private int _startsBefore = -1;
    private int _rewoundAt = -1;

    public override string Name => "grunt_leaves_mid_windup";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            var g = Grunt!;
            var ai = GruntBench.AI(g);
            if (_removedAt < 0 && g.IsInsideTree() && ai.Brain!.Phase == BrainPhase.Windup && GruntBench.Zone(g) is { IsShown: true } && ai.Brain.WindupElapsed >= 10)
            {
                _removedAt = ctx.Frame;
                _slots = EnemySlots.For(g);
                _startsBefore = ai.AttacksStarted;
                ctx.Scene.RemoveChild(g);
                var zone = GruntBench.Zone(g)!;
                _afterRemoval = $"zone shown {zone.IsShown}, armor {g.WindupArmor}, holds slot {_slots.HoldsAny(g.GetInstanceId())}, phase {ai.Brain.Phase}";
                _cleanAfterRemoval = !zone.IsShown && !g.WindupArmor && !_slots.HoldsAny(g.GetInstanceId()) && ai.Brain.Phase == BrainPhase.Idle;
            }
            if (_removedAt > 0 && ctx.Frame == _removedAt + OutTicks) ctx.Scene.AddChild(g);
            if (_removedAt > 0 && _rewoundAt < 0 && g.IsInsideTree() && ai.AttacksStarted > _startsBefore) _rewoundAt = ctx.Frame;
        });
        s.Check(Last, "taken out mid-windup, the grunt ended its zone and armor and gave its slot back", ctx =>
            {
                ctx.Log($"removed {_removedAt}: {_afterRemoval}");
                return _removedAt > 0 && _cleanAfterRemoval;
            })
            .Check(Last, "put back, it wound up a new swing", ctx =>
            {
                ctx.Log($"back on frame {_removedAt + OutTicks}, new windup {_rewoundAt}");
                return _rewoundAt > _removedAt + OutTicks;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

#if DEBUG
/// <summary>
/// <c>spawn_enemy grunt</c> in the test room, which has no navigation mesh: the grunt walks straight at the player
/// and winds up its swing.
/// </summary>
public sealed class SpawnGruntConsoleScenario : Scenario
{
    private const int Last = 200;
    private Enemy? _grunt;
    private bool _usedPath;
    private float _closest = float.MaxValue;

    public override string Name => "spawn_grunt_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => EnemySetup.ClearRoom(ctx, EnemySetup.Spot), "player on the open spot, facing -Z")
            .At(1, ctx =>
            {
                var console = ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
                var result = console.Submit($"spawn_enemy grunt {EnemySetup.Spot.X} 0 {EnemySetup.Spot.Z - 6}");
                ctx.Log($"spawn_enemy grunt -> {result.Ok}: {result.Message}");
                _grunt = ctx.Scene.GetChildren().OfType<Enemy>().FirstOrDefault(e => e.Name.ToString().StartsWith("DevEnemy"));
                if (!result.Ok || _grunt is null || _grunt.GetNodeOrNull<EnemyAI>("AI") is null) ScenarioContext.Fail("spawn_enemy grunt didn't spawn a grunt");
            }, "spawn a grunt 6 m north of the player");
        for (var f = 2; f <= Last; f++)
            s.At(f, ctx =>
            {
                _usedPath |= GruntBench.AI(_grunt!).UsedPath;
                _closest = Mathf.Min(_closest, EnemySetup.FlatDistance(_grunt!.GlobalPosition, GruntBench.Player(ctx).GlobalPosition));
            }, "watch the grunt");
        s.Check(Last, "it walked straight in (no path) and started its swing", ctx =>
            {
                ctx.Log($"closest {_closest:0.00} m, path {_usedPath}, swings {GruntBench.AI(_grunt!).AttacksStarted}");
                return !_usedPath && _closest <= GruntBench.Swing(_grunt!).Range + 0.05f && GruntBench.AI(_grunt!).AttacksStarted >= 1;
            })
            .End(Last);
    }
}
#endif
