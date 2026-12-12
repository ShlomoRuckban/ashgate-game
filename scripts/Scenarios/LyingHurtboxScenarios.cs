using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Feedback;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared geometry for the lying hurtbox scenarios.</summary>
internal static class LyingHurtbox
{
    /// <summary>The dummy's hurtbox node.</summary>
    public static Area3D Of(TrainingDummy dummy) => dummy.GetNode<Area3D>("Hurtbox");

    /// <summary>Angle in degrees between the hurtbox's axis and world up: 0 upright, <see cref="TrainingDummy.DownedTiltDegrees"/> lying.</summary>
    public static float AxisTiltDegrees(TrainingDummy dummy) =>
        Mathf.RadToDeg(Of(dummy).GlobalBasis.Y.Normalized().AngleTo(Vector3.Up));

    /// <summary>The horizontal direction the dummy falls toward (its -Z), along which the lying body points.</summary>
    public static Vector3 LyingDirection(TrainingDummy dummy) => (-dummy.GlobalBasis.Z with { Y = 0 }).Normalized();

    /// <summary>A scripted one-tick hitbox at <paramref name="center"/> (box centre) that steps itself.</summary>
    public static Hitbox Scripted(string id, AttackKind kind, Vector3 center, Vector3 size) => new()
    {
        Name = id, AttackId = id, Damage = 1, Kind = kind, Team = Team.Players, StepsItself = true,
        Size = size, Position = center - new Vector3(0, size.Y / 2, 0),
    };
}

/// <summary>
/// A scripted launcher puts the dummy down. While downed its hurtbox lies flat along the drawn body
/// (toward the dummy's -Z): F from beyond the head end, 2.9 m from the feet (out of reach of where the
/// upright hurtbox stood), hits it; a down-attack hitbox over the feet, above the lying body where the
/// upright hurtbox stood, finds nothing. That box overlapped the standing dummy before the launch. The hit's
/// spark sits at the head end (the hurtbox bounds' face toward the player), not inside the body.
/// </summary>
public sealed class DownedDummyHurtboxLiesFlatScenario : Scenario
{
    private const int ProbeStanding = 5;
    private const int LaunchAt = 10;
    private const int Last = 150;

    /// <summary>Feet to player along the lying body: past the head end (2.1 m × sin 80°), with F's box (0.3 m to 1.6 m in front with its lunge) reaching back over it.</summary>
    private const float PlayerFromFeet = 2.9f;

    private static readonly Vector3 AboveSize = new(0.8f, 1.2f, 2.6f);

    private readonly DownAttackWatch _w = new();
    private readonly List<string> _allHits = [];
    private Hitbox? _launcher;
    private Hitbox? _above;
    private Vector3 _feet;
    private int _passedBeforeStanding;
    private int _passedByStandingProbe = -1;
    private int _passedBeforeDowned;
    private int _passedByDownedProbe = -1;
    private int _sentAt = -1;
    private float _tiltWhenSent = -1f;
    private bool _shot;
    private float _sparkFromFace = float.NaN;
    private int _sparks = -1;

    /// <summary>Most the spark may sit off the hurtbox bounds' face toward the attacker, along the lying body.</summary>
    private const float SparkFaceTolerance = 0.1f;

    public override string Name => "downed_dummy_hurtbox_lies_flat";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var dummy = DownAttackWatch.Dummy(ctx);
                _feet = dummy.GlobalPosition;
                var lying = LyingHurtbox.LyingDirection(dummy);
                var facing = -lying;
                _w.Launch.Setup(ctx, _feet + lying * PlayerFromFeet, Mathf.Atan2(-facing.X, -facing.Z));
                dummy.HitReceived += hit => _allHits.Add(hit.AttackId);
                _launcher = LyingHurtbox.Scripted("scenario_launcher", AttackKind.Launcher, _feet + Vector3.Up, new Vector3(1.6f, 1.8f, 1.6f));
                // Over the feet and the lying body, from 0.9 m up: inside the upright hurtbox, clear of the lying one (top below 0.7 m).
                _above = LyingHurtbox.Scripted("scenario_above_body", AttackKind.DownAttack,
                    _feet + lying * 1.0f + Vector3.Up * (0.9f + AboveSize.Y / 2), AboveSize);
                ctx.Scene.AddChild(_launcher);
                ctx.Scene.AddChild(_above);
            }, "player past the dummy's head end facing it; a scripted launcher and a down-attack box over the dummy")
            .Check(1, "setup: the player faces the dummy's feet, the dummy stands with an upright hurtbox", ctx =>
            {
                var player = DownAttackWatch.Player(ctx);
                var dummy = DownAttackWatch.Dummy(ctx);
                var toFeet = (_feet - player.GlobalPosition) with { Y = 0 };
                var faces = (-player.GlobalBasis.Z).Normalized().Dot(toFeet.Normalized());
                ctx.Log($"facing dot {faces:0.000}, hurtbox tilt {LyingHurtbox.AxisTiltDegrees(dummy):0.0}");
                if (faces < 0.99f) ScenarioContext.Fail("setup: the player doesn't face the dummy");
                return dummy.State.State == TargetState.Standing && LyingHurtbox.AxisTiltDegrees(dummy) < 0.5f && dummy.HurtboxTiltDegrees == 0f;
            })
            .At(ProbeStanding, _ =>
            {
                _passedBeforeStanding = HitPipeline.Instance!.PassedOverCount;
                _above!.Activate(1);
            }, "the box over the standing dummy")
            .At(ProbeStanding + 1, _ => _passedByStandingProbe = HitPipeline.Instance!.PassedOverCount - _passedBeforeStanding, "count its claims")
            .At(LaunchAt, _ => _launcher!.Activate(1), "launch the dummy with the scripted launcher");
        DownAttackWatch.EveryFrame(s, _w, LaunchAt + 1, Last, ctx =>
        {
            var dummy = DownAttackWatch.Dummy(ctx);
            if (_sentAt < 0 && dummy.State.State == TargetState.Downed)
            {
                _sentAt = ctx.Frame;
                _tiltWhenSent = LyingHurtbox.AxisTiltDegrees(dummy);
                _passedBeforeDowned = HitPipeline.Instance!.PassedOverCount;
                _above!.Activate(1);
                // For the screenshot only: a three-quarter view of the player and the lying dummy. F carries no direction, so it keeps the player's facing.
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(130), Mathf.DegToRad(-25));
                _w.TapDown(ctx);
            }
            if (_sentAt > 0 && ctx.Frame == _sentAt + 1)
                _passedByDownedProbe = HitPipeline.Instance!.PassedOverCount - _passedBeforeDowned;
            if (!_shot && _w.DownHits.Count > 0)
            {
                _shot = true;
                ctx.Screenshot("down_attack_head_end");
                MeasureSpark(ctx, dummy);
            }
        });
        s.Check(Last, "the box over the feet overlapped the standing dummy (passed over: a down attack on a standing target)", ctx =>
            {
                ctx.Log($"standing probe passed over {_passedByStandingProbe}");
                return _passedByStandingProbe == 1;
            })
            .Check(Last, "the scripted launch put the dummy down, and its hurtbox lay flat", ctx =>
            {
                ctx.Log($"sent at {_sentAt}, hurtbox axis tilt {_tiltWhenSent:0.0}");
                return _sentAt > 0 && Mathf.Abs(_tiltWhenSent - TrainingDummy.DownedTiltDegrees) < 0.5f;
            })
            .Check(Last, "the same box over the lying dummy found nothing: no hit, nothing passed over", ctx =>
            {
                ctx.Log($"downed probe passed over {_passedByDownedProbe}, hits {string.Join(", ", _allHits)}");
                return _passedByDownedProbe == 0 && !_allHits.Contains("scenario_above_body");
            })
            .Check(Last, "the down attack's spark sits at the head end face of the lying hurtbox", ctx =>
            {
                ctx.Log($"sparks {_sparks}, spark off the head end face {_sparkFromFace:0.000} m");
                return _sparks == 1 && Mathf.Abs(_sparkFromFace) <= SparkFaceTolerance;
            })
            .Check(Last, "F from past the head end hit the downed dummy once", ctx =>
            {
                var down = _w.DownHits;
                ctx.Log($"player hits: {string.Join(", ", _w.Launch.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} on {h.Before}"))}");
                return _w.Starts.Count == 1 && down.Count == 1 && down[0] is { Hit.Outcome: HitOutcome.Hit, Before: TargetState.Downed };
            })
            .End(Last);
    }

    /// <summary>On the frame after the down hit: how far the spark sits from the hurtbox bounds' far end along the lying body (the face toward the player).</summary>
    private void MeasureSpark(ScenarioContext ctx, TrainingDummy dummy)
    {
        var sparks = ctx.Tree.GetNodesInGroup(HitSpark.Group).OfType<HitSpark>().ToList();
        _sparks = sparks.Count;
        if (sparks.Count == 0 || HitFeedback.TargetBounds(dummy.GetInstanceId()) is not { } bounds) return;
        var lying = LyingHurtbox.LyingDirection(dummy);
        var face = float.MinValue;
        for (var i = 0; i < 8; i++) face = Mathf.Max(face, (bounds.GetEndpoint(i) - _feet).Dot(lying));
        _sparkFromFace = (sparks[^1].GlobalPosition - _feet).Dot(lying) - face;
    }
}

/// <summary>
/// A scripted down-attack box past the feet, live from the launch until after the landing, hits the dummy
/// on the tick it lands downed: the hurtbox lies flat before hitboxes query on that tick, not one tick later.
/// </summary>
public sealed class LyingHurtboxOnLandingTickScenario : Scenario
{
    private const int LaunchAt = 10;
    private const int Last = 120;

    private readonly LaunchWatch _w = new();
    private readonly List<(string AttackId, long OwnTick)> _hits = [];
    private Hitbox? _launcher;
    private Hitbox? _headEnd;

    public override string Name => "lying_hurtbox_on_landing_tick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                var dummy = LaunchWatch.Dummy(ctx);
                var feet = dummy.GlobalPosition;
                var lying = LyingHurtbox.LyingDirection(dummy);
                dummy.HitReceived += hit => _hits.Add((hit.AttackId, dummy.State.Tick));
                _launcher = LyingHurtbox.Scripted("scenario_launcher", AttackKind.Launcher, feet + Vector3.Up, new Vector3(1.6f, 1.8f, 1.6f));
                // Around the head end of the lying body, at floor level: 1.4 m to 2.0 m from the feet, clear of the upright hurtbox.
                _headEnd = LyingHurtbox.Scripted("scenario_head_end", AttackKind.DownAttack, feet + lying * 1.7f + Vector3.Up * 0.35f, new Vector3(0.8f, 0.7f, 0.6f));
                ctx.Scene.AddChild(_launcher);
                ctx.Scene.AddChild(_headEnd);
            }, "player 1 m in front of the dummy; a scripted launcher on it and a down-attack box at its head end")
            .At(LaunchAt, _ =>
            {
                _launcher!.Activate(1);
                // Live through the whole flight: a down attack passes over an airborne target without using the activation up.
                _headEnd!.Activate(Last - LaunchAt);
            }, "launch the dummy, and keep the head end box live");
        LaunchWatch.EveryFrame(s, _w, LaunchAt + 1, Last, _ => { });
        s.Check(Last, "the dummy landed downed", ctx =>
            {
                ctx.Log($"landed on own tick {_w.LandOwnTick}, hits: {string.Join(", ", _hits.Select(h => $"{h.AttackId} on own tick {h.OwnTick}"))}");
                return _w.LandOwnTick is not null;
            })
            .Check(Last, "the head end box hit it once, on the landing tick", _ =>
            {
                var head = _hits.Where(h => h.AttackId == "scenario_head_end").ToList();
                return head.Count == 1 && head[0].OwnTick == _w.LandOwnTick;
            })
            .End(Last);
    }
}

/// <summary>
/// A scripted launcher puts the dummy down; once it has got up and its invulnerable window is over, its
/// hurtbox is upright again where it stood, and a standing LMB from 1 m in front hits it.
/// </summary>
public sealed class DummyHurtboxUprightAfterGetUpScenario : Scenario
{
    private const int LaunchAt = 10;
    private const int Last = 240;

    private readonly LaunchWatch _w = new();
    private Hitbox? _launcher;
    private Transform3D _rest;
    private float _maxTilt;
    private int _sentAt = -1;
    private bool _uprightWhenSent;
    private bool _shot;

    public override string Name => "dummy_hurtbox_upright_after_get_up";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                var dummy = LaunchWatch.Dummy(ctx);
                _rest = LyingHurtbox.Of(dummy).Transform;
                _launcher = LyingHurtbox.Scripted("scenario_launcher", AttackKind.Launcher, dummy.GlobalPosition + Vector3.Up, new Vector3(1.6f, 1.8f, 1.6f));
                ctx.Scene.AddChild(_launcher);
            }, "player 1 m in front of the dummy, a scripted launcher on it")
            .At(LaunchAt, _ => _launcher!.Activate(1), "launch the dummy with the scripted launcher");
        LaunchWatch.EveryFrame(s, _w, LaunchAt + 1, Last, ctx =>
        {
            var dummy = LaunchWatch.Dummy(ctx);
            _maxTilt = Mathf.Max(_maxTilt, LyingHurtbox.AxisTiltDegrees(dummy));
            if (_sentAt < 0 && _w.LandOwnTick is not null && dummy.State.State == TargetState.Standing && !dummy.IsInvulnerable)
            {
                _sentAt = ctx.Frame;
                _uprightWhenSent = LyingHurtbox.Of(dummy).Transform.IsEqualApprox(_rest) && dummy.HurtboxTiltDegrees == 0f;
                _w.Attacks.Tap(ctx, InputActions.AttackLeft);
            }
            if (!_shot && _sentAt > 0 && _w.Hits.Count > 0)
            {
                _shot = true;
                ctx.Screenshot("lmb_after_get_up");
            }
        });
        s.Check(Last, "the dummy lay down (hurtbox flat) and got up", ctx =>
            {
                ctx.Log($"max hurtbox tilt {_maxTilt:0.0}, changes: {string.Join(", ", _w.Changes)}");
                return Mathf.Abs(_maxTilt - TrainingDummy.DownedTiltDegrees) < 0.5f && _sentAt > 0
                    && _w.Changes.Any(c => c.State == TargetState.GettingUp);
            })
            .Check(Last, "standing again, its hurtbox is back at its rest transform", _ => _uprightWhenSent)
            .Check(Last, "the standing LMB hit it", ctx =>
            {
                ctx.Log($"player hits: {string.Join(", ", _w.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} on {h.Before}"))}");
                return _w.Hits.Count == 1 && _w.Hits[0] is { Hit.Outcome: HitOutcome.Hit, Before: TargetState.Standing, Hit.Kind: AttackKind.Basic };
            })
            .End(Last);
    }
}

/// <summary>
/// A basic enemy (no spawn-in, no spawn grace) is put down by a scripted launcher. While downed its hurtbox
/// lies flat along its model (toward its -Z), and F from 2.7 m past its feet, beyond the head end and out of
/// reach of where the upright hurtbox stood, hits it once.
/// </summary>
public sealed class DownedEnemyHitAtHeadEndScenario : Scenario
{
    private const int LaunchAt = 10;
    private const int Last = 150;

    /// <summary>Feet to player along the lying body: past the head end (1.9 m × sin 80°), with F's box reaching back over it.</summary>
    private const float PlayerFromFeet = 2.7f;

    private readonly AttackWatch _attacks = new();
    private readonly List<(HitEvent Hit, TargetState Before)> _hits = [];
    private Enemy? _enemy;
    private Hitbox? _launcher;
    private TargetState _state;
    private int _sentAt = -1;
    private float _tiltWhenSent = -1f;
    private bool _shot;

    public override string Name => "downed_enemy_hit_at_head_end";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "LyingEnemy", e =>
                {
                    e.SpawnInTicks = 0;
                    e.SpawnGraceTicks = 0;
                });
                var feet = EnemySetup.Spot;
                var lying = (-_enemy.GlobalBasis.Z with { Y = 0 }).Normalized();
                var facing = -lying;
                var at = feet + lying * PlayerFromFeet;
                EnemySetup.ClearRoom(ctx, at);
                DodgeSetup.Player(ctx).Teleport(at, Mathf.Atan2(-facing.X, -facing.Z));
                var player = DodgeSetup.Player(ctx);
                _enemy.HitReceived += hit =>
                {
                    if (hit.AttackerId == player.GetInstanceId()) _hits.Add((hit, _state));
                };
                _launcher = LyingHurtbox.Scripted("scenario_launcher", AttackKind.Launcher, feet + Vector3.Up, new Vector3(1.6f, 1.8f, 1.6f));
                ctx.Scene.AddChild(_launcher);
            }, "a basic enemy on open floor, the player past its head end facing it, a scripted launcher on it")
            .Check(1, "setup: the enemy stands with an upright hurtbox and the player faces its feet", ctx =>
            {
                var player = DodgeSetup.Player(ctx);
                var toFeet = (EnemySetup.Spot - player.GlobalPosition) with { Y = 0 };
                if ((-player.GlobalBasis.Z).Normalized().Dot(toFeet.Normalized()) < 0.99f) ScenarioContext.Fail("setup: the player doesn't face the enemy");
                return _enemy!.State.State == TargetState.Standing && _enemy.HurtboxTiltDegrees == 0f;
            })
            .At(LaunchAt, _ => _launcher!.Activate(1), "launch the enemy with the scripted launcher");
        AttackWatch.EveryFrame(s, _attacks, LaunchAt + 1, Last, ctx =>
        {
            _state = _enemy!.State.State;
            if (_sentAt < 0 && _state == TargetState.Downed)
            {
                _sentAt = ctx.Frame;
                _tiltWhenSent = Mathf.RadToDeg(_enemy.Hurtbox!.GlobalBasis.Y.Normalized().AngleTo(Vector3.Up));
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(130), Mathf.DegToRad(-25));
                _attacks.Tap(ctx, InputActions.DownAttack);
            }
            if (!_shot && _hits.Count > 0)
            {
                _shot = true;
                ctx.Screenshot("enemy_down_attack_head_end");
            }
        });
        s.Check(Last, "the enemy went down, and its hurtbox lay flat", ctx =>
            {
                ctx.Log($"sent at {_sentAt}, hurtbox axis tilt {_tiltWhenSent:0.0}");
                return _sentAt > 0 && Mathf.Abs(_tiltWhenSent - Enemy.LyingTiltDegrees) < 0.5f;
            })
            .Check(Last, "F from past the head end hit the downed enemy once", ctx =>
            {
                ctx.Log($"player hits: {string.Join(", ", _hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} on {h.Before}"))}");
                return _hits.Count == 1 && _hits[0] is { Hit.Outcome: HitOutcome.Hit, Hit.Kind: AttackKind.DownAttack, Before: TargetState.Downed };
            })
            .End(Last);
    }
}
