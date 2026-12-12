using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Enemies;
using Ashgate.Combat.Movement;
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
/// Shared setup for the heavy scenarios in <c>EnemyArena</c>. Records every resolved hit of the heavy's attacks on the
/// player and every hit on an enemy, with the frame each was seen.
/// </summary>
internal sealed class HeavyBench
{
    public const string HeavyScene = "res://scenes/enemies/Heavy.tscn";
    public const string SlamId = "heavy_slam";
    public const string SwingId = "heavy_swing";

    public readonly AttackWatch Keys = new();
    private Action<HitEvent>? _listener;

    public List<(int Frame, HitEvent Hit)> PlayerHits { get; } = [];

    public List<(int Frame, HitEvent Hit)> HeavyHits { get; } = [];

    public int Frame { get; private set; }

    public static EnemyAttack Attack(Enemy heavy, string id) =>
        GruntBench.Brain(heavy).Tuning.Attacks.FirstOrDefault(a => a.Id == id) ?? throw new ScenarioFailure($"{heavy.Name} has no attack {id}");

    /// <summary>The heavy's zone node (both attacks have one zone, so they share it), or null before its first attack.</summary>
    public static TelegraphZoneNode? Zone(Enemy heavy) => GruntBench.Zone(heavy);

    public static int LeadLeft(Enemy heavy) => GruntBench.LeadLeft(heavy);

    public static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    public void Start(ScenarioContext ctx, Vector3 at, float yaw = 0f)
    {
        var player = GruntBench.Player(ctx);
        player.Teleport(at, yaw);
        PlayerMovementScenario.Camera(ctx).SetLook(yaw, Mathf.DegToRad(-22));
        var playerId = player.GetInstanceId();
        _listener = hit =>
        {
            if (hit.TargetId == playerId && hit.AttackId is SlamId or SwingId) PlayerHits.Add((Frame, hit));
            else if (GodotObject.IsInstanceIdValid(hit.TargetId) && GodotObject.InstanceFromId(hit.TargetId) is Enemy) HeavyHits.Add((Frame, hit));
        };
        HitPipeline.Instance!.HitResolved += _listener;
    }

    public void Stop()
    {
        if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
        _listener = null;
    }

    /// <summary>Spawns a heavy at <paramref name="at"/>; <paramref name="configure"/> sets its exports before it is ready (a test hook).</summary>
    public static Enemy Spawn(ScenarioContext ctx, Vector3 at, string name = "Heavy", Action<Enemy>? configure = null)
    {
        if (GD.Load<PackedScene>(HeavyScene)?.Instantiate() is not Enemy heavy) throw new ScenarioFailure($"{HeavyScene} is not an Enemy scene");
        heavy.Name = name;
        configure?.Invoke(heavy);
        ctx.Scene.AddChild(heavy);
        heavy.Teleport(at);
        return heavy;
    }

    /// <summary>A scripted player-team hitbox with knockback, off. Make it a frame or more before <see cref="HitNow"/>.</summary>
    public static Hitbox ScriptedHitbox(ScenarioContext ctx, string attackId, int damage, AttackKind kind = AttackKind.Basic, int poiseDamage = -1)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = damage, Team = Team.Players, Kind = kind, HitStopTicks = 4,
            KnockbackDistance = 0.6f, KnockbackTicks = 8, PoiseDamage = poiseDamage, Size = new Vector3(0.6f, 1.6f, 0.6f), StepsItself = true,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    /// <summary>Puts <paramref name="hitbox"/> inside the heavy on the player's side (so its push is away from the player), live this tick only.</summary>
    public static void HitNow(ScenarioContext ctx, Hitbox hitbox, Enemy heavy)
    {
        var toPlayer = GruntBench.Player(ctx).GlobalPosition - heavy.GlobalPosition;
        toPlayer.Y = 0f;
        hitbox.GlobalPosition = heavy.GlobalPosition + (toPlayer.IsZeroApprox() ? Vector3.Zero : toPlayer.Normalized() * 0.3f);
        hitbox.Activate(1);
    }

    public void EveryFrame(ScenarioScript s, int from, int to, Action<ScenarioContext> each, string label = "watch")
    {
        for (var f = from; f <= to; f++)
            s.At(f, ctx =>
            {
                Frame = ctx.Frame;
                Keys.Observe(ctx);
                each(ctx);
            }, label);
    }

    public string HitsText() => string.Join(", ", PlayerHits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome}@{h.Frame}"));
}

/// <summary>
/// Poise on the heavy, with scripted player hits that carry knockback. While it is Armored (outside its spawn grace and
/// windup tail), a basic hit and a launcher in its first windup land but neither flinch it, push it, lift it, nor stop
/// the windup, which reaches its active ticks. In its next windup a basic hit is absorbed again, then the hit that takes
/// its poise to 0 flinches it, pushes it and cancels the windup, and a launcher while its poise is Broken launches it.
/// </summary>
public sealed class HeavyPoiseScenario : Scenario
{
    private const int Last = 520;
    private readonly HeavyBench _b = new();
    private Enemy? _heavy;
    private Hitbox? _basic1, _launcher1, _basic2, _breaker, _launcher2;
    private readonly List<string> _armoredProblems = [];
    private int _breakerMadeAt = -1;
    private int _basic1At = -1, _launcher1At = -1, _basic2At = -1, _breakAt = -1, _launch2At = -1;
    private Vector2 _restBefore;
    private int _firstActivatedAt = -1;
    private float _poiseBeforeBreak = -1f;
    private int _flinchAt = -1;
    private float _pushedBy = -1f;
    private (int Cancelled, int Activated) _countsAfterBreak = (-1, -1);
    private int _brokenFrames;
    private int _tellFrames;
    private readonly List<string> _tellMismatches = [];
    private long _brokenFromTick = -1;
    private long _brokenEndTick = -1;
    private int _airborneAt = -1;
    private float _maxRise;
    private bool _breakFromPoise;

    public override string Name => "heavy_poise";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, GruntBench.PlayerSpot), "player in the open, facing -Z")
            .At(1, ctx => _heavy = HeavyBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -5f)), "a heavy 5 m north: it walks in after its spawn grace")
            .At(2, ctx =>
            {
                _basic1 = HeavyBench.ScriptedHitbox(ctx, "scenario_basic_1", 10);
                _launcher1 = HeavyBench.ScriptedHitbox(ctx, "scenario_launcher_1", 14, AttackKind.Launcher);
                _basic2 = HeavyBench.ScriptedHitbox(ctx, "scenario_basic_2", 10);
                _launcher2 = HeavyBench.ScriptedHitbox(ctx, "scenario_launcher_2", 14, AttackKind.Launcher);
            }, "scripted hitboxes");
        _b.EveryFrame(s, 3, Last, ctx =>
        {
            var h = _heavy!;
            var ai = GruntBench.AI(h);
            var brain = GruntBench.Brain(h);
            var state = h.State;
            var free = !h.HitStop.Holds((long)Engine.GetPhysicsFrames());
            var windup = brain.Phase == BrainPhase.Windup;
            if (state.State == TargetState.Airborne) _maxRise = Mathf.Max(_maxRise, h.GlobalPosition.Y);
            var broken = state.Poise.State == PoiseState.Broken;
            if (broken) _brokenFrames++;
            if (h.BrokenTellShown) _tellFrames++;
            var overlaid = h.GetNode<MeshInstance3D>("Model/Torso").MaterialOverlay is not null;
            if (h.BrokenTellShown != broken || (broken && !overlaid)) _tellMismatches.Add($"{ctx.Frame}: broken {broken}, tell {h.BrokenTellShown}, overlay {overlaid}");

            // First windup: two hits while Armored, each watched until the windup ends.
            if (windup && ai.AttacksStarted == 1 && free)
            {
                if (_basic1At < 0 && brain.WindupElapsed == 2)
                {
                    RequireArmoredOnly(h, "first basic hit");
                    _restBefore = HeavyBench.Flat(h.GlobalPosition);
                    _basic1At = ctx.Frame;
                    HeavyBench.HitNow(ctx, _basic1!, h);
                }
                else if (_launcher1At < 0 && _basic1At > 0 && brain.WindupElapsed == 6)
                {
                    RequireArmoredOnly(h, "first launcher");
                    _launcher1At = ctx.Frame;
                    HeavyBench.HitNow(ctx, _launcher1!, h);
                }
            }
            if (_basic1At > 0 && ctx.Frame > _basic1At && ai.AttacksStarted == 1 && ai.AttacksActivated == 0)
            {
                if (state.State != TargetState.Standing) _armoredProblems.Add($"{state.State}@{ctx.Frame}");
                if (h.GlobalPosition.Y > 0.05f) _armoredProblems.Add($"rose {h.GlobalPosition.Y:0.00}@{ctx.Frame}");
                if (HeavyBench.Flat(h.GlobalPosition).DistanceTo(_restBefore) > 0.02f) _armoredProblems.Add($"pushed@{ctx.Frame}");
                if (brain.Phase is not (BrainPhase.Windup or BrainPhase.Attack)) _armoredProblems.Add($"brain {brain.Phase}@{ctx.Frame}");
                if (_basic1At + 1 == ctx.Frame) ctx.Screenshot("armored_hit");
            }
            if (_firstActivatedAt < 0 && ai.AttacksActivated == 1) _firstActivatedAt = ctx.Frame;

            // Second windup: an absorbed hit, then the breaking hit, then a launcher while Broken.
            if (windup && ai.AttacksStarted == 2 && free)
            {
                if (_basic2At < 0 && brain.WindupElapsed == 2)
                {
                    RequireArmoredOnly(h, "second basic hit");
                    _basic2At = ctx.Frame;
                    HeavyBench.HitNow(ctx, _basic2!, h);
                }
                else if (_breakAt < 0 && _breaker is not null && _breakerMadeAt < ctx.Frame && brain.WindupElapsed == 6)
                {
                    RequireArmoredOnly(h, "breaking hit");
                    _poiseBeforeBreak = state.Poise.Current;
                    if (_breaker.Damage != Mathf.CeilToInt(_poiseBeforeBreak)) ScenarioContext.Fail($"setup: poise changed to {_poiseBeforeBreak} after the breaker was made");
                    _restBefore = HeavyBench.Flat(h.GlobalPosition);
                    _breakAt = ctx.Frame;
                    HeavyBench.HitNow(ctx, _breaker, h);
                }
            }
            // Made once the absorbed hit resolved, dealing exactly the poise left (a hitbox's damage is fixed when it is made).
            if (_basic2At > 0 && _breaker is null && ctx.Frame >= _basic2At + 2)
            {
                _breaker = HeavyBench.ScriptedHitbox(ctx, "scenario_breaker", Mathf.CeilToInt(state.Poise.Current));
                _breakerMadeAt = ctx.Frame;
            }
            if (_basic2At > 0 && _breakAt < 0 && ctx.Frame > _basic2At && state.State != TargetState.Standing) _armoredProblems.Add($"second windup {state.State}@{ctx.Frame}");
            if (_breakAt > 0 && _flinchAt < 0 && state.State == TargetState.Flinch)
            {
                _flinchAt = ctx.Frame;
                _breakFromPoise = state.Poise.State == PoiseState.Broken;
                _brokenFromTick = state.Tick;
                ctx.Screenshot("poise_break");
            }
            if (_flinchAt > 0 && _pushedBy < 0 && ctx.Frame == _flinchAt + 12)
            {
                _pushedBy = HeavyBench.Flat(h.GlobalPosition).DistanceTo(_restBefore);
                _countsAfterBreak = (ai.WindupsCancelled, ai.AttacksActivated);
            }
            if (_pushedBy >= 0f && _launch2At < 0 && free && state.Poise.State == PoiseState.Broken)
            {
                _launch2At = ctx.Frame;
                HeavyBench.HitNow(ctx, _launcher2!, h);
            }
            if (_launch2At > 0 && _airborneAt < 0 && state.State == TargetState.Airborne)
            {
                _airborneAt = ctx.Frame;
            }
            if (_airborneAt > 0 && ctx.Frame == _airborneAt + 14) ctx.Screenshot("launched");
            if (_brokenFromTick >= 0 && _brokenEndTick < 0 && state.Poise.State != PoiseState.Broken) _brokenEndTick = state.Tick;
        }, "watch the heavy");
        s.Check(Last, "armored, a basic hit and a launcher landed in its first windup without moving it or stopping the windup", ctx =>
            {
                var hits = _b.HeavyHits.Where(x => x.Hit.AttackId is "scenario_basic_1" or "scenario_launcher_1").ToList();
                ctx.Log($"basic {_basic1At}, launcher {_launcher1At}, activated {_firstActivatedAt}, problems [{string.Join(", ", _armoredProblems.Take(6))}], "
                    + $"hits {string.Join(", ", hits.Select(x => $"{x.Hit.AttackId} {x.Hit.Outcome}@{x.Frame}"))}, cancelled {GruntBench.AI(_heavy!).WindupsCancelled}");
                return _basic1At > 0 && _launcher1At > _basic1At && hits.Count == 2 && hits.All(x => x.Hit.Outcome == HitOutcome.Hit)
                    && _firstActivatedAt > _launcher1At && _armoredProblems.Count == 0;
            })
            .Check(Last, "the hit that took its poise to 0 flinched it, pushed it and cancelled its windup", ctx =>
            {
                ctx.Log($"basic 2 {_basic2At}, break {_breakAt} (poise before {_poiseBeforeBreak:0.0}), flinch {_flinchAt} (broken {_breakFromPoise}), pushed {_pushedBy:0.00} m, "
                    + $"12 frames later cancelled {_countsAfterBreak.Cancelled}, activated {_countsAfterBreak.Activated}");
                return _basic2At > 0 && _poiseBeforeBreak > 0f && _poiseBeforeBreak < _heavy!.State.Poise.Tuning.MaxPoise
                    && _flinchAt > _breakAt && _flinchAt <= _breakAt + 2 && _breakFromPoise && _pushedBy > 0.3f
                    && _countsAfterBreak == (1, 1);
            })
            .Check(Last, "a launcher while its poise was Broken launched it", ctx =>
            {
                ctx.Log($"launcher {_launch2At}, airborne {_airborneAt}, rose {_maxRise:0.00} m");
                return _launch2At > 0 && _airborneAt > _launch2At && _airborneAt <= _launch2At + 2 && _maxRise > 0.5f;
            })
            .Check(Last, "its poise stayed Broken for its kind's broken ticks (own ticks)", ctx =>
            {
                var kindTicks = _heavy!.Kind!.PoiseBrokenTicks;
                ctx.Log($"broken from own tick {_brokenFromTick} to {_brokenEndTick}, kind {kindTicks} (default {new PoiseTuning().BrokenTicks})");
                return _brokenEndTick > 0 && _brokenEndTick - _brokenFromTick == kindTicks && kindTicks != new PoiseTuning().BrokenTicks;
            })
            .Check(Last, "the broken tell was on exactly on the frames its poise was Broken", ctx =>
            {
                ctx.Log($"broken frames {_brokenFrames}, tell frames {_tellFrames}, mismatches [{string.Join("; ", _tellMismatches.Take(5))}]");
                return _brokenFrames > 0 && _tellFrames == _brokenFrames && _tellMismatches.Count == 0;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }

    // The hit must meet only poise: no spawn grace, no windup tail, poise Armored.
    private static void RequireArmoredOnly(Enemy h, string what)
    {
        if (h.State.Unflinchable || h.SpawnGraceTicksLeft > 0 || h.State.Poise.State != PoiseState.Armored)
            ScenarioContext.Fail($"setup: {what} would not test poise alone (unflinchable {h.State.Unflinchable}, grace {h.SpawnGraceTicksLeft}, poise {h.State.Poise.State})");
    }
}

/// <summary>Heavy scenarios that start with the heavy in front of the player, close enough to attack as soon as it stands.</summary>
public abstract class HeavyCloseScenario : Scenario
{
    private protected readonly HeavyBench B = new();
    protected Enemy? Heavy;

    public override string ScenePath => GruntBench.Arena;

    /// <summary>How far in front of the player the heavy spawns.</summary>
    protected abstract float HeavyDistance { get; }

    protected ScenarioScript Setup(ScenarioScript s, Action<Enemy>? configure = null) => s
        .At(0, ctx => B.Start(ctx, GruntBench.PlayerSpot), "player in the open, facing -Z")
        .At(1, ctx => Heavy = HeavyBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -HeavyDistance), configure: configure),
            $"a heavy {HeavyDistance} m in front of the player");
}

/// <summary>
/// Inside the slam's range the heavy's first attack is the slam: an orange circle around itself. A guard raised well
/// before it (facing the heavy) doesn't stop it: the slam breaks the guard, lands and knocks the player down.
/// </summary>
public sealed class HeavySlamGuardScenario : HeavyCloseScenario
{
    private const int Last = 220;
    private int _shownAt = -1;
    private TelegraphZone? _firstZone;
    private string? _firstAttack;
    private bool _wasGuarding;
    private int _knockedDownAt = -1;

    protected override float HeavyDistance => 1.8f;

    public override string Name => "heavy_slam_guard";

    public override void Build(ScenarioScript s)
    {
        Setup(s).Press(2, InputActions.Guard);
        B.EveryFrame(s, 3, Last, ctx =>
        {
            var motor = GruntBench.Player(ctx).Motor;
            var zone = HeavyBench.Zone(Heavy!);
            if (_shownAt < 0 && zone is { IsShown: true })
            {
                _shownAt = ctx.Frame;
                _firstZone = zone.Run?.Data;
                _firstAttack = GruntBench.Brain(Heavy!).CurrentAttack?.Id;
            }
            if (_shownAt > 0 && ctx.Frame == _shownAt + 30) ctx.Screenshot("slam_windup");
            // The last state seen before the slam's hit resolved.
            if (B.PlayerHits.Count == 0) _wasGuarding = motor.State == MotorState.Guarding;
            if (_knockedDownAt < 0 && motor.State == MotorState.KnockedDown)
            {
                _knockedDownAt = ctx.Frame;
                ctx.Screenshot("knocked_down");
            }
        });
        s.Check(Last, "its first attack was the slam: an orange circle around the heavy", ctx =>
            {
                ctx.Log($"shown {_shownAt}: {_firstAttack}, zone {_firstZone?.Shape.Kind} {_firstZone?.Colour}, attacks started {GruntBench.AI(Heavy!).AttacksStarted}");
                return _shownAt > 0 && _firstAttack == HeavyBench.SlamId && _firstZone is { Shape.Kind: ZoneShapeKind.Circle, Colour: WarningColour.Orange }
                    && B.PlayerHits.Count > 0 && B.PlayerHits[0].Hit.AttackId == HeavyBench.SlamId;
            })
            .Check(Last, "the slam broke the raised guard and knocked the player down", ctx =>
            {
                ctx.Log($"guarding at the hit {_wasGuarding}, hits: {B.HitsText()}, knocked down {_knockedDownAt}");
                return _wasGuarding && B.PlayerHits.Count(h => h.Hit.AttackId == HeavyBench.SlamId) == 1 && B.PlayerHits[0].Hit is { Outcome: HitOutcome.GuardBroken, Reaction.KnocksDown: true, Damage: > 0 }
                    && _knockedDownAt > 0 && _knockedDownAt <= B.PlayerHits[0].Frame + 2;
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// A dodge whose invulnerable ticks cover the slam's active ticks avoids it: the player stays inside the circle (the
/// dodge toward the heavy stops at its body), every claim resolves as invulnerable, and the player isn't knocked down.
/// </summary>
public sealed class HeavySlamDodgedScenario : HeavyCloseScenario
{
    private const int Last = 220;
    private int _dodgeSentAt = -1;
    private bool _floored;

    protected override float HeavyDistance => 1.8f;

    public override string Name => "heavy_slam_dodged";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            // Dodge startup is 3 ticks and gameplay sees the key 2 ticks after this frame: invulnerable from the lead's last tick.
            if (_dodgeSentAt < 0 && HeavyBench.Zone(Heavy!) is { IsShown: true } && HeavyBench.LeadLeft(Heavy!) == 5)
            {
                _dodgeSentAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.MoveForward, true);
                B.Keys.Tap(ctx, InputActions.Dodge);
            }
            if (_dodgeSentAt > 0 && ctx.Frame == _dodgeSentAt + 3) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (_dodgeSentAt > 0 && ctx.Frame == _dodgeSentAt + 6) ctx.Screenshot("dodge");
            _floored |= GruntBench.Player(ctx).Motor.State == MotorState.KnockedDown;
        });
        s.Check(Last, "the dodge's invulnerability covered every claim of the slam and the player stayed up", ctx =>
            {
                var slamHits = B.PlayerHits.Where(h => h.Hit.AttackId == HeavyBench.SlamId).ToList();
                ctx.Log($"dodge sent {_dodgeSentAt}, dodges {B.Keys.Dodges.Count}, hits: {B.HitsText()}, floored {_floored}");
                return _dodgeSentAt > 0 && B.Keys.Dodges.Count == 1 && slamHits.Count > 0 && slamHits.All(h => h.Hit.Outcome == HitOutcome.Invulnerable)
                    && !_floored;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Beyond the slam's range the heavy swings (a red cone). A guard pressed 3 ticks before it lands is a perfect guard,
/// which staggers the heavy though its poise is full and Armored.
/// </summary>
public sealed class HeavyPerfectGuardScenario : HeavyCloseScenario
{
    private const int Last = 220;
    private int _sentAt = -1;
    private int _staggeredAt = -1;
    private PoiseState _poiseAtStagger;
    private float _poiseValueAtStagger = -1f;

    protected override float HeavyDistance => 2.6f;

    public override string Name => "heavy_perfect_guard";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            var h = Heavy!;
            if (_sentAt < 0 && HeavyBench.Zone(h) is { IsShown: true } && HeavyBench.LeadLeft(h) == 5)
            {
                _sentAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.Guard, true);
            }
            if (_staggeredAt < 0 && h.State.State == TargetState.Staggered)
            {
                _staggeredAt = ctx.Frame;
                _poiseAtStagger = h.State.Poise.State;
                _poiseValueAtStagger = h.State.Poise.Current;
                ctx.Screenshot("staggered");
            }
        });
        s.Check(Last, "the red swing was perfect-guarded and the armored heavy was staggered right after", ctx =>
            {
                var swing = HeavyBench.Attack(Heavy!, HeavyBench.SwingId);
                ctx.Log($"guard sent {_sentAt}, hits: {B.HitsText()}, staggered {_staggeredAt}, poise then {_poiseAtStagger} {_poiseValueAtStagger:0.0}");
                return swing.Colour == WarningColour.Red && B.PlayerHits.Count >= 1
                    && B.PlayerHits[0].Hit is { AttackId: HeavyBench.SwingId, Outcome: HitOutcome.PerfectGuard }
                    && _staggeredAt > 0 && _staggeredAt <= B.PlayerHits[0].Frame + 1
                    && _poiseAtStagger == PoiseState.Armored && _poiseValueAtStagger >= Heavy!.State.Poise.Tuning.MaxPoise;
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// With its real data and a player standing close: the first attack is the slam, then only swings until the slam's
/// cooldown (from its first active tick) is over, then the slam again.
/// </summary>
public sealed class HeavyAttackChoiceScenario : HeavyCloseScenario
{
    private const int Last = 900;
    private readonly List<(int Frame, string Id)> _starts = [];
    private readonly List<int> _slamActive = [];
    private int _lastActivated;

    protected override float HeavyDistance => 1.8f;

    public override string Name => "heavy_attack_choice";

    public override void Build(ScenarioScript s)
    {
        Setup(s).At(2, _ => GruntBench.AI(Heavy!).AttackStarted += start => _starts.Add((B.Frame, start.Attack.Id)), "record attack starts");
        B.EveryFrame(s, 3, Last, ctx =>
        {
            var ai = GruntBench.AI(Heavy!);
            if (ai.AttacksActivated == _lastActivated) return;
            _lastActivated = ai.AttacksActivated;
            if (GruntBench.Brain(Heavy!).CurrentAttack?.Id == HeavyBench.SlamId) _slamActive.Add(ctx.Frame);
        });
        s.Check(Last, "slam first, then only swings until the slam cooldown ran out, then the slam again", ctx =>
            {
                var cooldown = HeavyBench.Attack(Heavy!, HeavyBench.SlamId).CooldownTicks;
                var slams = _starts.Where(x => x.Id == HeavyBench.SlamId).ToList();
                ctx.Log($"starts: {string.Join(", ", _starts.Select(x => $"{x.Id}@{x.Frame}"))}; slam active at {string.Join(", ", _slamActive)}; cooldown {cooldown}");
                if (_starts.Count == 0 || _starts[0].Id != HeavyBench.SlamId || slams.Count < 2 || _slamActive.Count < 1) return false;
                var between = _starts.Where(x => x.Frame > slams[0].Frame && x.Frame < slams[1].Frame).ToList();
                return between.Count > 0 && between.All(x => x.Id == HeavyBench.SwingId) && slams[1].Frame - _slamActive[0] >= cooldown;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>The heavy's placeholder body is clearly bigger than the grunt's: its collision, hurtbox and model are wider and taller.</summary>
public sealed class HeavyBodyScenario : Scenario
{
    private Enemy? _heavy;
    private Enemy? _grunt;

    public override string Name => "heavy_body";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => GruntBench.Player(ctx).Teleport(GruntBench.PlayerSpot, Mathf.Pi), "player in the open, facing +Z")
        .At(1, ctx =>
        {
            _heavy = HeavyBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(-1.2f, 0, 4.5f));
            _grunt = GruntBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(1.2f, 0, 4.5f), "Grunt");
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-12));
        }, "a heavy and a grunt side by side, 4.5 m away")
        .Screenshot(60, "size")
        .Check(60, "the heavy's collision, hurtbox and model are wider and taller than the grunt's", ctx =>
        {
            var (hc, gc) = (Capsule(_heavy!), Capsule(_grunt!));
            var (hh, gh) = (Hurt(_heavy!), Hurt(_grunt!));
            var (hm, gm) = (ModelBox(_heavy!), ModelBox(_grunt!));
            ctx.Log($"collision r {hc.Radius:0.00}/{gc.Radius:0.00} h {hc.Height:0.00}/{gc.Height:0.00}; hurtbox r {hh.Radius:0.00}/{gh.Radius:0.00} h {hh.Height:0.00}/{gh.Height:0.00}; "
                + $"model {hm.Size} / {gm.Size}");
            return hc.Radius >= gc.Radius * 1.5f && hc.Height >= gc.Height * 1.3f && hh.Radius >= gh.Radius * 1.5f && hh.Height >= gh.Height * 1.3f
                && hm.Size.X >= gm.Size.X * 1.5f && hm.Size.Y >= gm.Size.Y * 1.3f;
        })
        .End(60);

    private static CapsuleShape3D Capsule(Enemy e) => (CapsuleShape3D)e.GetNode<CollisionShape3D>("Collision").Shape;

    private static CylinderShape3D Hurt(Enemy e) => (CylinderShape3D)e.GetNode<CollisionShape3D>("Hurtbox/Shape").Shape;

    // The model's meshes' bounds in the enemy's frame.
    private static Aabb ModelBox(Enemy e)
    {
        Aabb? box = null;
        foreach (var mesh in e.GetNode<Node3D>("Model").GetChildren().OfType<MeshInstance3D>())
        {
            var local = (e.GlobalTransform.AffineInverse() * mesh.GlobalTransform) * mesh.GetAabb();
            box = box is { } b ? b.Merge(local) : local;
        }
        return box ?? new Aabb();
    }
}

/// <summary>
/// <c>heavy_lmb_mash</c>: the heavy 1.5 m in front, the player taps LMB every 9 ticks for 20 s (its HP raised by the
/// spawn hook so the mash can't kill it). The mash breaks its poise, and it still reaches an attack's active ticks
/// after that first break: an uninterruptible windup holds its poise at 1 (working assumption 8).
/// </summary>
public sealed class HeavyLmbMashScenario : HeavyCloseScenario
{
    private const int MashFrom = 2;
    private const int MashFrames = 1200;
    private const int Last = MashFrom + MashFrames;
    private int _firstBreakAt = -1;
    private int _activatedAtBreak = -1;
    private int _activatedAfterBreak;
    private int _breaks;
    private bool _wasBroken;

    protected override float HeavyDistance => 1.5f;

    public override string Name => "heavy_lmb_mash";

    public override void Build(ScenarioScript s)
    {
        Setup(s, h => GruntBench.WithKind(h, k => k.MaxHp = 100000));
        B.EveryFrame(s, MashFrom, Last, ctx =>
        {
            if ((ctx.Frame - MashFrom) % 9 == 0) B.Keys.Tap(ctx, InputActions.AttackLeft);
            var h = Heavy!;
            var ai = GruntBench.AI(h);
            var broken = h.State.Poise.State == PoiseState.Broken;
            if (broken && !_wasBroken)
            {
                _breaks++;
                if (_firstBreakAt < 0)
                {
                    _firstBreakAt = ctx.Frame;
                    _activatedAtBreak = ai.AttacksActivated;
                }
            }
            _wasBroken = broken;
            if (_firstBreakAt > 0) _activatedAfterBreak = ai.AttacksActivated - _activatedAtBreak;
        });
        s.Check(Last, "the mash broke its poise, and it still reached an attack's active ticks after that first break", ctx =>
            {
                var ai = GruntBench.AI(Heavy!);
                var landed = B.HeavyHits.Count(h => h.Hit.Outcome == HitOutcome.Hit);
                ctx.Log($"landed {landed}, breaks {_breaks} (first {_firstBreakAt}), windups {ai.AttacksStarted}, cancelled {ai.WindupsCancelled}, "
                    + $"activated {ai.AttacksActivated} ({_activatedAfterBreak} after the first break), HP {Heavy!.Health.Hp}");
                return landed >= 20 && _firstBreakAt > 0 && _activatedAfterBreak >= 1;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The pillar stands between the heavy and the player: the heavy walks around it along the navigation mesh and reaches
/// swing range within the time its data gives (spawn-in, plus the way around at its speed, plus a margin), and it never
/// stands still for more than 30 ticks while chasing on the way.
/// </summary>
public sealed class HeavyWalksAroundPillarScenario : Scenario
{
    private const int Last = 420;
    private static readonly Vector3 PlayerAt = new(0, 0, -7.5f);
    private static readonly Vector3 HeavyAt = new(0, 0, -1.8f);

    /// <summary>Assumption: the way around the 2 m pillar is at most the straight line plus 4 m.</summary>
    private const float Detour = 4f;

    /// <summary>Assumption: 30 ticks cover turning at the corners.</summary>
    private const int Margin = 30;

    private const int MaxStillTicks = 30;
    private readonly HeavyBench _b = new();
    private Enemy? _heavy;
    private int _standingAt = -1;
    private int _reachedAt = -1;
    private float _widest;
    private Vector3 _lastPosition;
    private int _stillRun;
    private int _longestStill;

    public override string Name => "heavy_walks_around_pillar";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _b.Start(ctx, PlayerAt, Mathf.Pi);
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-50));
            }, "player north of the pillar, facing it")
            .At(1, ctx =>
            {
                _heavy = HeavyBench.Spawn(ctx, HeavyAt);
                _lastPosition = _heavy.GlobalPosition;
            }, "a heavy south of the pillar, the player straight behind it");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var h = _heavy!;
            var brain = GruntBench.Brain(h);
            _widest = Mathf.Max(_widest, Mathf.Abs(h.GlobalPosition.X));
            if (_standingAt < 0 && !h.IsSpawning) _standingAt = ctx.Frame;
            var reach = HeavyBench.Attack(h, HeavyBench.SwingId).Range + 0.05f;
            if (_reachedAt < 0 && EnemySetup.FlatDistance(h.GlobalPosition, GruntBench.Player(ctx).GlobalPosition) <= reach) _reachedAt = ctx.Frame;
            var moved = ((h.GlobalPosition - _lastPosition) with { Y = 0f }).Length();
            _lastPosition = h.GlobalPosition;
            if (_reachedAt < 0 && brain.Phase == BrainPhase.Chase && moved < 0.25f * GruntBench.AI(h).MoveSpeed / Engine.PhysicsTicksPerSecond)
            {
                _stillRun++;
                _longestStill = Mathf.Max(_longestStill, _stillRun);
            }
            else
            {
                _stillRun = 0;
            }
            if (ctx.Frame == 140) ctx.Screenshot("around_pillar");
        });
        s.Check(Last, "the heavy went around the pillar and reached swing range in time, never standing still long while chasing", ctx =>
            {
                var h = _heavy!;
                var straight = EnemySetup.FlatDistance(HeavyAt, PlayerAt);
                var walk = (straight + Detour - HeavyBench.Attack(h, HeavyBench.SwingId).Range) / GruntBench.AI(h).MoveSpeed;
                var limit = Mathf.CeilToInt(walk * Engine.PhysicsTicksPerSecond) + Margin;
                ctx.Log($"standing {_standingAt}, reached {_reachedAt} (limit {limit} ticks after standing), widest |x| {_widest:0.00}, longest still {_longestStill} ticks, at {h.GlobalPosition}");
                return _standingAt > 0 && _reachedAt > 0 && _reachedAt - _standingAt <= limit && _widest > 1.2f && _longestStill <= MaxStillTicks;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The heavy's launch rule (`WhilePoiseBroken`), with scripted player hits. Outside any armor, a launcher whose own hit
/// breaks its poise launches it on that hit. During its spawn grace (super armor that doesn't hold poise), a breaking
/// hit is earned and flinches it, and a launcher while its poise is Broken still launches it; a heavy whose rule were
/// `Always` would take that launcher as a basic hit under the super armor.
/// </summary>
public sealed class HeavyLaunchRuleScenario : Scenario
{
    private const int Last = 300;
    private readonly HeavyBench _b = new();
    private Enemy? _walker;
    private Enemy? _fresh;
    private Hitbox? _breakingLauncher, _graceBreaker, _graceLauncher;
    private int _breakingLaunchAt = -1;
    private bool _launchedOnThatHit;
    private bool _brokenOnThatHit;
    private int _graceBreakAt = -1;
    private bool _graceFlinched;
    private int _graceLaunchAt = -1;
    private bool _graceArmoredAtLaunch;
    private bool _graceLaunched;

    public override string Name => "heavy_launch_rule";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, GruntBench.PlayerSpot), "player in the open, facing -Z")
            .At(1, ctx =>
            {
                _walker = HeavyBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(0, 0, -5f), "Walker");
                _fresh = HeavyBench.Spawn(ctx, GruntBench.PlayerSpot + new Vector3(6f, 0, -2f), "Fresh");
            }, "a heavy 5 m north (it walks in) and one to the east (hit as it stands)")
            .At(2, ctx =>
            {
                _breakingLauncher = HeavyBench.ScriptedHitbox(ctx, "scenario_breaking_launcher", 14, AttackKind.Launcher, poiseDamage: 50);
                _graceBreaker = HeavyBench.ScriptedHitbox(ctx, "scenario_grace_breaker", 50);
                _graceLauncher = HeavyBench.ScriptedHitbox(ctx, "scenario_grace_launcher", 14, AttackKind.Launcher);
            }, "scripted hitboxes");
        _b.EveryFrame(s, 3, Last, ctx =>
        {
            var w = _walker!;
            var f = _fresh!;
            var nowTick = (long)Engine.GetPhysicsFrames();
            // The walker: a launcher that breaks its full poise, early in its first windup (no grace, no tail).
            if (_breakingLaunchAt < 0 && GruntBench.Brain(w).Phase == BrainPhase.Windup && GruntBench.Brain(w).WindupElapsed == 3 && !w.HitStop.Holds(nowTick))
            {
                if (w.State.Unflinchable || w.State.Poise.State != PoiseState.Armored || w.State.Poise.Current < w.State.Poise.Tuning.MaxPoise)
                    ScenarioContext.Fail($"setup: the walker isn't plainly Armored at full poise (unflinchable {w.State.Unflinchable}, poise {w.State.Poise.State} {w.State.Poise.Current})");
                _breakingLaunchAt = ctx.Frame;
                HeavyBench.HitNow(ctx, _breakingLauncher!, w);
            }
            if (_breakingLaunchAt > 0 && ctx.Frame == _breakingLaunchAt + 1)
            {
                _launchedOnThatHit = w.State.State == TargetState.Airborne;
                _brokenOnThatHit = w.State.Poise.State == PoiseState.Broken;
            }
            // The fresh one: in its spawn grace, a breaking hit, then a launcher while it is Broken and the grace still on.
            if (_graceBreakAt < 0 && !f.IsSpawning && f.SpawnGraceTicksLeft > 0 && !f.HitStop.Holds(nowTick))
            {
                _graceBreakAt = ctx.Frame;
                HeavyBench.HitNow(ctx, _graceBreaker!, f);
            }
            if (_graceBreakAt > 0 && ctx.Frame == _graceBreakAt + 1) _graceFlinched = f.State.State == TargetState.Flinch && f.State.Poise.State == PoiseState.Broken;
            if (_graceBreakAt > 0 && _graceLaunchAt < 0 && ctx.Frame > _graceBreakAt + 1 && !f.HitStop.Holds(nowTick))
            {
                _graceLaunchAt = ctx.Frame;
                _graceArmoredAtLaunch = f.State.Unflinchable && f.SpawnGraceTicksLeft > 0 && !f.State.HoldsPoise && f.State.Poise.State == PoiseState.Broken;
                HeavyBench.HitNow(ctx, _graceLauncher!, f);
            }
            if (_graceLaunchAt > 0 && ctx.Frame == _graceLaunchAt + 1) _graceLaunched = f.State.State == TargetState.Airborne;
        });
        s.Check(Last, "outside any armor, a launcher whose hit broke its poise launched it on that hit", ctx =>
            {
                ctx.Log($"breaking launcher {_breakingLaunchAt}: airborne {_launchedOnThatHit}, broken {_brokenOnThatHit}");
                return _breakingLaunchAt > 0 && _launchedOnThatHit && _brokenOnThatHit;
            })
            .Check(Last, "in its spawn grace, the breaking hit flinched it and a launcher while Broken launched it through the super armor", ctx =>
            {
                ctx.Log($"grace break {_graceBreakAt} (flinched and broken {_graceFlinched}), launcher {_graceLaunchAt} (super armor, not holding poise, broken: {_graceArmoredAtLaunch}), launched {_graceLaunched}, rule {_fresh!.State.Tuning.Launch}");
                return _graceBreakAt > 0 && _graceFlinched && _graceLaunchAt > 0 && _graceArmoredAtLaunch && _graceLaunched;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

#if DEBUG
/// <summary>
/// <c>spawn_enemy heavy</c> facing a wall 1.5 m away puts the heavy in front of the wall by its own body radius (the
/// probe is sized from the heavy's collision capsule, not the dummy's).
/// </summary>
public sealed class SpawnHeavyFacingWallScenario : Scenario
{
    private const float NorthWallFace = TestRoomLayout.NorthWallFace;
    private const float PlayerZ = NorthWallFace + 1.5f;

    public override string Name => "spawn_heavy_facing_wall";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => DodgeSetup.Place(ctx, new Vector3(0f, 0f, PlayerZ)), "player 1.5 m from the north wall, facing it")
        .Check(2, "spawn_enemy heavy is pulled in front of the wall, clear of it by the heavy's radius", ctx =>
        {
            var console = ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
            var result = console.Submit("spawn_enemy heavy");
            var heavy = ctx.Scene.GetChildren().OfType<Enemy>().LastOrDefault(e => e.Name.ToString().StartsWith("DevEnemy"));
            var radius = ((CapsuleShape3D)heavy!.GetNode<CollisionShape3D>("Collision").Shape).Radius;
            var z = heavy.GlobalPosition.Z;
            ctx.Log($"'spawn_enemy heavy' -> {result.Message}; z {z:0.000}, wall face {NorthWallFace}, radius {radius}");
            return result.Ok && result.Message.Contains("pulled in front of a wall") && z >= NorthWallFace + radius - 0.01f;
        })
        .End(2);
}

/// <summary><c>spawn_enemy heavy</c> in the test room (no navigation mesh): the heavy walks straight in and attacks.</summary>
public sealed class SpawnHeavyConsoleScenario : Scenario
{
    private const int Last = 300;
    private Enemy? _heavy;
    private float _closest = float.MaxValue;

    public override string Name => "spawn_heavy_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => EnemySetup.ClearRoom(ctx, EnemySetup.Spot), "player on the open spot, facing -Z")
            .At(1, ctx =>
            {
                var console = ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
                var result = console.Submit($"spawn_enemy heavy {EnemySetup.Spot.X} 0 {EnemySetup.Spot.Z - 6}");
                ctx.Log($"spawn_enemy heavy -> {result.Ok}: {result.Message}");
                _heavy = ctx.Scene.GetChildren().OfType<Enemy>().FirstOrDefault(e => e.Name.ToString().StartsWith("DevEnemy"));
                if (!result.Ok || _heavy is null || _heavy.GetNodeOrNull<EnemyAI>("AI") is null) ScenarioContext.Fail("spawn_enemy heavy didn't spawn an enemy with an AI");
            }, "spawn a heavy 6 m north of the player");
        for (var f = 2; f <= Last; f++)
            s.At(f, ctx => _closest = Mathf.Min(_closest, EnemySetup.FlatDistance(_heavy!.GlobalPosition, GruntBench.Player(ctx).GlobalPosition)), "watch the heavy");
        s.Check(Last, "it is the heavy, walked into reach and started an attack", ctx =>
            {
                var ai = GruntBench.AI(_heavy!);
                ctx.Log($"kind max poise {_heavy!.Kind?.MaxPoise}, closest {_closest:0.00} m, attacks {ai.AttacksStarted}");
                return _heavy.Kind?.ResourcePath == "res://config/enemies/heavy.tres" && _closest <= HeavyBench.Attack(_heavy, HeavyBench.SwingId).Range + 0.05f
                    && ai.AttacksStarted >= 1;
            })
            .End(Last);
    }
}
#endif
