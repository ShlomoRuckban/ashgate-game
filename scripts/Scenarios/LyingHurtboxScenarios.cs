using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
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
/// upright hurtbox stood, finds nothing. That box overlapped the standing dummy before the launch.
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
            .Check(Last, "F from past the head end hit the downed dummy once", ctx =>
            {
                var down = _w.DownHits;
                ctx.Log($"player hits: {string.Join(", ", _w.Launch.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} on {h.Before}"))}");
                return _w.Starts.Count == 1 && down.Count == 1 && down[0] is { Hit.Outcome: HitOutcome.Hit, Before: TargetState.Downed };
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
