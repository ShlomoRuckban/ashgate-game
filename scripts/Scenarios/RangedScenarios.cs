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
/// Shared setup for the ranged enemy scenarios in <c>EnemyArena</c>. They use the open east column (x = 6), clear of
/// the pillar, with the player 8 m south of the archer, so a shot's 16 m line ends 2 m short of the south wall.
/// Records every resolved hit of the archer's bolt and every shot it fires, from firing to its end.
/// </summary>
internal sealed class RangedBench
{
    public const string RangedScene = "res://scenes/enemies/Ranged.tscn";
    public const string BoltId = "ranged_bolt";

    public static readonly Vector3 PlayerSpot = new(6, 0, 2);
    public static readonly Vector3 ArcherSpot = new(6, 0, -6);

    /// <summary>One shot, from the frame it was fired to its end.</summary>
    public sealed class Shot
    {
        public required ProjectileNode Node { get; init; }
        public int FiredFrame { get; init; }
        public Vector3 ArcherAt { get; init; }
        public ProjectileEnd End { get; set; }
        public int EndFrame { get; set; } = -1;
        public Vector3 EndPosition { get; set; }
        public List<HitEvent> Hits { get; } = [];
        public int Claims { get; set; }
        public ProjectileFlight Flight { get; init; } = null!;
    }

    public readonly AttackWatch Keys = new();
    private Action<HitEvent>? _listener;

    /// <summary>The bolt's resolved hits on the player, with the frame each was seen.</summary>
    public List<(int Frame, HitEvent Hit)> PlayerHits { get; } = [];

    /// <summary>The bolt's resolved hits on anything else (must stay empty: enemies are its own team).</summary>
    public List<(int Frame, HitEvent Hit)> OtherHits { get; } = [];

    public List<Shot> Shots { get; } = [];

    public int Frame { get; private set; }

    public static PlayerController Player(ScenarioContext ctx) => DodgeSetup.Player(ctx);

    public static EnemyAI AI(Enemy archer) => archer.GetNode<EnemyAI>("AI");

    public static EnemyBrain Brain(Enemy archer) => AI(archer).Brain ?? throw new ScenarioFailure($"{archer.Name} has no brain");

    /// <summary>The bolt attack as the brain sanitized it.</summary>
    public static EnemyAttack Bolt(Enemy archer) => Brain(archer).Tuning.Attacks[0];

    /// <summary>The zone node showing a line still in its lead, or null.</summary>
    public static TelegraphZoneNode? LineInLead(Enemy archer) => AI(archer).Zones.FirstOrDefault(z => z.Run is { Phase: TelegraphPhase.Lead });

    /// <summary>Puts the player at <paramref name="at"/> facing <paramref name="yaw"/> with the camera behind them, and starts listening.</summary>
    public void Start(ScenarioContext ctx, Vector3 at, float yaw = 0f)
    {
        var player = Player(ctx);
        player.Teleport(at, yaw);
        PlayerMovementScenario.Camera(ctx).SetLook(yaw, Mathf.DegToRad(-22));
        var playerId = player.GetInstanceId();
        _listener = hit =>
        {
            if (hit.AttackId != BoltId) return;
            if (hit.TargetId == playerId) PlayerHits.Add((Frame, hit));
            else OtherHits.Add((Frame, hit));
        };
        HitPipeline.Instance!.HitResolved += _listener;
    }

    public void Stop()
    {
        if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
        _listener = null;
    }

    /// <summary>Spawns an archer at <paramref name="at"/> and records its shots; <paramref name="configure"/> sets its exports before it is ready.</summary>
    public Enemy Spawn(ScenarioContext ctx, Vector3 at, string name = "Ranged", Action<Enemy>? configure = null)
    {
        if (GD.Load<PackedScene>(RangedScene)?.Instantiate() is not Enemy archer) throw new ScenarioFailure($"{RangedScene} is not an Enemy scene");
        archer.Name = name;
        configure?.Invoke(archer);
        ctx.Scene.AddChild(archer);
        archer.Teleport(at);
        AI(archer).ProjectileFired += node =>
        {
            var shot = new Shot { Node = node, FiredFrame = Frame, ArcherAt = archer.GlobalPosition, Flight = node.Flight! };
            Shots.Add(shot);
            node.Ended += n =>
            {
                shot.End = n.Flight!.Ended;
                shot.EndFrame = Frame;
                shot.EndPosition = n.GlobalPosition;
                shot.Hits.AddRange(n.Hits);
                shot.Claims = n.ClaimsSubmitted;
            };
        };
        return archer;
    }

    /// <summary>A copy of the archer's kind data, changed by <paramref name="change"/>, for one scenario's archer.</summary>
    public static void WithKind(Enemy archer, Action<EnemyKindData> change)
    {
        var kind = (EnemyKindData)archer.Kind!.Duplicate(true);
        change(kind);
        archer.Kind = kind;
    }

    /// <summary>
    /// World ticks until the shot in flight touches the player if they stand still (the gap along its line between
    /// its front and the player's body, over its step), or null with no shot in flight or not heading at them.
    /// </summary>
    public static float? TicksToReach(ScenarioContext ctx, Shot? shot)
    {
        if (shot is null || shot.EndFrame >= 0 || shot.Flight.Done) return null;
        var player = Player(ctx);
        if (Hurtbox.ForTarget(player.GetInstanceId()) is not { } hurtbox || !hurtbox.TryFootprint(out var feet, out _, out var radius)) return null;
        var f = shot.Flight;
        var along = System.Numerics.Vector2.Dot(feet - f.Origin, f.Forward);
        var gap = along - radius - f.Travelled;
        return gap < 0f ? null : gap / f.Spec.StepDistance;
    }

    public Shot? InFlight => Shots.LastOrDefault(s => s.EndFrame < 0);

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

    public string ShotsText() => string.Join(", ", Shots.Select(s => $"fired {s.FiredFrame} end {s.End}@{s.EndFrame} at {s.EndPosition} claims {s.Claims} hits [{string.Join(" ", s.Hits.Select(h => h.Outcome))}]"));
}

/// <summary>
/// Ranged scenarios with the player at <see cref="RangedBench.PlayerSpot"/> facing -Z and one archer at
/// <see cref="RangedBench.ArcherSpot"/>, 8 m in front of them. The archer fires as soon as it stands (it is in range
/// with a slot); the scenario watches its first shot.
/// </summary>
public abstract class RangedFrontScenario : Scenario
{
    private protected readonly RangedBench B = new();
    protected Enemy? Archer;
    protected int ShownAt = -1;

    public override string ScenePath => GruntBench.Arena;

    protected virtual Vector3 ArcherSpot => RangedBench.ArcherSpot;

    /// <summary>The player's starting yaw (0 faces -Z, toward the archer).</summary>
    protected virtual float PlayerYaw => 0f;

    protected ScenarioScript Setup(ScenarioScript s, Action<Enemy>? configure = null) => s
        .At(0, ctx => B.Start(ctx, RangedBench.PlayerSpot, PlayerYaw), "player in the east column")
        .At(1, ctx => Archer = B.Spawn(ctx, ArcherSpot, configure: configure), "an archer in front of the player");

    /// <summary>The frame whose step first sees the first shot (the same way <see cref="ShownAt"/> sees the line).</summary>
    protected int ShotSeenAt = -1;

    /// <summary>Records the frames the first line and the first shot are first seen.</summary>
    protected void WatchLine()
    {
        if (ShownAt < 0 && RangedBench.LineInLead(Archer!) is not null) ShownAt = B.Frame;
        if (ShotSeenAt < 0 && B.Shots.Count > 0) ShotSeenAt = B.Frame;
    }

    private protected RangedBench.Shot? FirstShot => B.Shots.Count > 0 ? B.Shots[0] : null;
}

/// <summary>
/// The first shot hits the still player exactly once and ends there: the red line showed for the whole windup
/// (at least the red minimum) before the shot was fired on its first active tick, and the line went away with the shot.
/// </summary>
public sealed class RangedHitsStillPlayerScenario : RangedFrontScenario
{
    private const int Last = 200;
    private bool _lineGoneWithShot;

    public override string Name => "ranged_hits_still_player";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            WatchLine();
            if (ShownAt > 0 && ctx.Frame == ShownAt + 21) ctx.Screenshot("line_zone");
            if (FirstShot is { EndFrame: < 0 } shot && ctx.Frame == shot.FiredFrame + 12) ctx.Screenshot("in_flight");
            if (FirstShot is { EndFrame: >= 0 } done && ctx.Frame == done.EndFrame + 1)
            {
                _lineGoneWithShot = RangedBench.AI(Archer!).Zones.All(z => !z.IsShown);
                ctx.Screenshot("hit");
            }
        });
        s.Check(Last, "the line showed for the whole windup, at least the red minimum, before the shot", ctx =>
            {
                var bolt = RangedBench.Bolt(Archer!);
                ctx.Log($"line {ShownAt}, shot seen {ShotSeenAt}, shots: {B.ShotsText()}, windup {bolt.WindupTicks}, colour {bolt.Colour}");
                return FirstShot is not null && bolt.Colour == WarningColour.Red && ShotSeenAt - ShownAt == bolt.WindupTicks
                    && bolt.WindupTicks >= TelegraphZone.MinRedLeadTicks;
            })
            .Check(Last, "it hit the still player exactly once and ended on them, taking its line with it", ctx =>
            {
                ctx.Log($"hits: {B.HitsText()}, shots: {B.ShotsText()}, line gone {_lineGoneWithShot}");
                return B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.Hit && B.PlayerHits[0].Hit.Damage == RangedBench.Bolt(Archer!).Damage
                    && FirstShot is { End: ProjectileEnd.Target } shot && shot.Hits.Count == 1 && _lineGoneWithShot && B.OtherHits.Count == 0;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>A guard raised well before the shot (not a fresh press) and facing the archer blocks it, and the shot ends on the guard.</summary>
public sealed class RangedGuardedScenario : RangedFrontScenario
{
    private const int Last = 200;

    public override string Name => "ranged_guarded";

    public override void Build(ScenarioScript s)
    {
        Setup(s).Press(2, InputActions.Guard);
        B.EveryFrame(s, 3, Last, ctx =>
        {
            if (B.PlayerHits.Count == 1 && B.PlayerHits[0].Frame == ctx.Frame - 1) ctx.Screenshot("blocked");
        });
        s.Check(Last, "the shot was blocked once and ended on the guard", ctx =>
            {
                ctx.Log($"hits: {B.HitsText()}, shots: {B.ShotsText()}, archer {Archer!.State.State}");
                return B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.Blocked
                    && FirstShot is { End: ProjectileEnd.Target } && Archer.State.State != TargetState.Staggered;
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The archer stands 45° off to the player's front left, and right after it fires it is moved to the player's right,
/// outside the guard's frontal arc. The guard still blocks: a shot is guarded by facing where the shot came from, not
/// where the archer is now.
/// </summary>
public sealed class RangedGuardSideScenario : RangedFrontScenario
{
    private const int Last = 200;
    private bool _moved;
    private float _offAtHit = -1f;

    public override string Name => "ranged_guard_side";

    protected override Vector3 ArcherSpot => RangedBench.PlayerSpot + new Vector3(-Mathf.Sin(Mathf.Pi / 4f), 0f, -Mathf.Cos(Mathf.Pi / 4f)) * 8f;

    private static readonly Vector3 AsideSpot = RangedBench.PlayerSpot + new Vector3(5f, 0f, 0f);

    public override void Build(ScenarioScript s)
    {
        Setup(s).Press(2, InputActions.Guard);
        B.EveryFrame(s, 3, Last, ctx =>
        {
            if (!_moved && FirstShot is not null)
            {
                _moved = true;
                if (!Archer!.Teleport(AsideSpot)) ScenarioContext.Fail("setup: couldn't move the archer aside");
            }
            if (B.PlayerHits.Count == 1 && B.PlayerHits[0].Frame == ctx.Frame - 1)
            {
                // Where the archer stood, seen from the player, when the shot was resolved.
                var p = RangedBench.Player(ctx);
                var toArcher = Archer!.GlobalPosition - p.GlobalPosition;
                _offAtHit = Mathf.RadToDeg(Mathf.Abs(Mathf.AngleDifference(p.GlobalRotation.Y, Mathf.Atan2(-toArcher.X, -toArcher.Z))));
                ctx.Screenshot("blocked_side");
            }
        });
        s.Check(Last, "the archer was moved outside the guard's arc after firing, and the shot was still blocked", ctx =>
            {
                ctx.Log($"archer {_offAtHit:0} deg off the player's facing at the hit, hits: {B.HitsText()}, shots: {B.ShotsText()}");
                return _moved && _offAtHit > 75f && B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.Blocked && FirstShot is { End: ProjectileEnd.Target };
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// A held guard facing away from where the shot came from doesn't block it: the shot lands as one full Hit with the
/// bolt's damage and ends on the player. Derived scenarios set how far the player is turned from the archer.
/// </summary>
public abstract class RangedGuardTurnedScenario : RangedFrontScenario
{
    private const int Last = 200;
    private float _turnedAtHit = -1f;

    /// <summary>How far the player is turned from facing the archer, in degrees.</summary>
    protected abstract float TurnedDegrees { get; }

    protected override float PlayerYaw => Mathf.DegToRad(TurnedDegrees);

    public override void Build(ScenarioScript s)
    {
        Setup(s).Press(2, InputActions.Guard);
        B.EveryFrame(s, 3, Last, ctx =>
        {
            if (B.PlayerHits.Count == 1 && B.PlayerHits[0].Frame == ctx.Frame - 1)
            {
                var p = RangedBench.Player(ctx);
                var toArcher = Archer!.GlobalPosition - p.GlobalPosition;
                _turnedAtHit = Mathf.RadToDeg(Mathf.Abs(Mathf.AngleDifference(p.GlobalRotation.Y, Mathf.Atan2(-toArcher.X, -toArcher.Z))));
                ctx.Screenshot("hit_guard_turned");
            }
        });
        s.Check(Last, "the player was still turned away from the archer when the shot landed", ctx =>
            {
                ctx.Log($"player {_turnedAtHit:0} deg off the archer at the hit, wanted {TurnedDegrees:0}");
                return Mathf.Abs(_turnedAtHit - TurnedDegrees) < 5f;
            })
            .Check(Last, "the guard didn't block: one full Hit with the bolt's damage, and the shot ended on the player", ctx =>
            {
                ctx.Log($"hits: {B.HitsText()}, shots: {B.ShotsText()}");
                return B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.Hit
                    && B.PlayerHits[0].Hit.Damage == RangedBench.Bolt(Archer!).Damage && FirstShot is { End: ProjectileEnd.Target };
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>Guard held with the player's back to the archer.</summary>
public sealed class RangedGuardFacingAwayScenario : RangedGuardTurnedScenario
{
    public override string Name => "ranged_guard_facing_away";

    protected override float TurnedDegrees => 180f;
}

/// <summary>Guard held with the player turned 90° from the line of fire (outside the guard's 120° arc).</summary>
public sealed class RangedGuardTurnedAsideScenario : RangedGuardTurnedScenario
{
    public override string Name => "ranged_guard_turned_aside";

    protected override float TurnedDegrees => 90f;
}

/// <summary>A guard pressed 3 ticks before the shot reaches the player is a perfect guard, which staggers the archer.</summary>
public sealed class RangedPerfectGuardScenario : RangedFrontScenario
{
    private const int Last = 220;
    private int _sentAt = -1;
    private int _staggeredAt = -1;

    public override string Name => "ranged_perfect_guard";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            // The guard press is seen 2 ticks after this frame, so the shot touches about 3 ticks after the press.
            if (_sentAt < 0 && RangedBench.TicksToReach(ctx, B.InFlight) is { } eta && eta <= 5f)
            {
                _sentAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.Guard, true);
            }
            if (_staggeredAt < 0 && Archer!.State.State == TargetState.Staggered)
            {
                _staggeredAt = ctx.Frame;
                ctx.Screenshot("archer_staggered");
            }
        });
        s.Check(Last, "the shot was perfect-guarded and the archer was staggered right after", ctx =>
            {
                ctx.Log($"guard sent {_sentAt}, hits: {B.HitsText()}, staggered {_staggeredAt}, shots: {B.ShotsText()}");
                return B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.PerfectGuard
                    && _staggeredAt > 0 && _staggeredAt <= B.PlayerHits[0].Frame + 1 && FirstShot is { End: ProjectileEnd.Target };
            })
            .Release(Last, InputActions.Guard)
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// A dodge toward the archer, timed so its invulnerable window covers the shot reaching the player: every claim on the
/// player is invulnerable, none lands, and the shot flies on past them to the end of its range.
/// </summary>
public sealed class RangedDodgeThroughScenario : RangedFrontScenario
{
    private const int Last = 220;
    private int _dodgeSentAt = -1;

    public override string Name => "ranged_dodge_through";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            // Invulnerable from 5 ticks after this frame (2 ticks input, 3 startup) for 12 ticks; the dodge closes the gap faster.
            if (_dodgeSentAt < 0 && RangedBench.TicksToReach(ctx, B.InFlight) is { } eta && eta <= 9f)
            {
                _dodgeSentAt = ctx.Frame;
                ctx.SendNextFrame(InputActions.MoveForward, true);
                B.Keys.Tap(ctx, InputActions.Dodge);
            }
            if (_dodgeSentAt > 0 && ctx.Frame == _dodgeSentAt + 3) ctx.SendNextFrame(InputActions.MoveForward, false);
            if (_dodgeSentAt > 0 && ctx.Frame == _dodgeSentAt + 7) ctx.Screenshot("dodge_through");
        });
        s.Check(Last, "the dodge's invulnerability met the shot: claims on the player were all invulnerable and none landed", ctx =>
            {
                ctx.Log($"dodge sent {_dodgeSentAt}, dodges {B.Keys.Dodges.Count}, hits: {B.HitsText()}, shots: {B.ShotsText()}");
                return _dodgeSentAt > 0 && B.Keys.Dodges.Count == 1 && B.PlayerHits.Count > 0 && B.PlayerHits.All(h => h.Hit.Outcome == HitOutcome.Invulnerable);
            })
            .Check(Last, "the shot passed through and flew on to the end of its range", ctx =>
            {
                var p = RangedBench.Player(ctx).GlobalPosition;
                return FirstShot is { End: ProjectileEnd.Range } shot && shot.EndPosition.Z > p.Z + 2f;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>A wall dropped between the archer and the player once the line shows stops the shot at the wall; the player isn't touched.</summary>
public sealed class RangedWallStopsScenario : RangedFrontScenario
{
    private const int Last = 200;
    private const float WallZ = -2f;
    private const float WallThickness = 0.3f;
    private bool _placed;

    public override string Name => "ranged_wall_stops";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            WatchLine();
            if (!_placed && ShownAt > 0)
            {
                _placed = true;
                var wall = new StaticBody3D { Name = "ScenarioWall", CollisionLayer = 1, CollisionMask = 0 };
                var size = new Vector3(4f, 3f, WallThickness);
                wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = new Vector3(0, size.Y / 2f, 0) });
                wall.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = new Vector3(0, size.Y / 2f, 0) });
                ctx.Scene.AddChild(wall);
                wall.GlobalPosition = new Vector3(RangedBench.ArcherSpot.X, 0f, WallZ);
            }
            if (FirstShot is { EndFrame: >= 0 } done && ctx.Frame == done.EndFrame + 1) ctx.Screenshot("wall_stop");
        });
        s.Check(Last, "the shot ended on the wall's near face and never reached the player", ctx =>
            {
                ctx.Log($"placed {_placed}, hits: {B.HitsText()}, shots: {B.ShotsText()}");
                var nearFace = WallZ - WallThickness / 2f;
                return _placed && FirstShot is { End: ProjectileEnd.Wall } shot && Mathf.Abs(shot.EndPosition.Z - nearFace) < 0.05f
                    && shot.Claims == 0 && B.PlayerHits.Count == 0;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>Another enemy standing on the line of fire is passed through (no claim, no event on it), and the shot hits the player behind it.</summary>
public sealed class RangedThroughEnemyScenario : RangedFrontScenario
{
    private const int Last = 200;
    private Enemy? _other;
    private float _otherAlong = float.NaN;
    private bool _passedOther;

    public override string Name => "ranged_through_enemy";

    public override void Build(ScenarioScript s)
    {
        Setup(s).At(1, ctx => _other = EnemySetup.Spawn(ctx, (RangedBench.PlayerSpot + RangedBench.ArcherSpot) / 2f, "Bystander"),
            "an enemy halfway between them, on the line");
        B.EveryFrame(s, 2, Last, ctx =>
        {
            if (FirstShot is { EndFrame: < 0 } shot)
            {
                var o = _other!.GlobalPosition;
                _otherAlong = System.Numerics.Vector2.Dot(new System.Numerics.Vector2(o.X, o.Z) - shot.Flight.Origin, shot.Flight.Forward);
                if (!_passedOther && shot.Flight.Travelled > _otherAlong)
                {
                    _passedOther = true;
                    ctx.Screenshot("through_enemy");
                }
            }
        });
        s.Check(Last, "the shot flew through the other enemy without a claim or event on it and hit the player", ctx =>
            {
                ctx.Log($"bystander {_otherAlong:0.00} m along the line, passed {_passedOther}, other hits {B.OtherHits.Count}, hits: {B.HitsText()}, shots: {B.ShotsText()}");
                return _passedOther && B.OtherHits.Count == 0 && FirstShot is { End: ProjectileEnd.Target, Claims: 1 }
                    && B.PlayerHits.Count == 1 && B.PlayerHits[0].Hit.Outcome == HitOutcome.Hit && _other!.Health.Hp == _other.Health.MaxHp;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The player walks sideways out of the line once it shows: the line and the archer's facing stay where they locked,
/// and the shot flies past the player to the end of its range.
/// </summary>
public sealed class RangedSidestepScenario : RangedFrontScenario
{
    private const int Last = 220;
    private Transform3D _lineAtStart;
    private float _yawAtStart;
    private TelegraphZoneNode? _line;
    private string? _drift;
    private bool _moved;

    public override string Name => "ranged_sidestep";

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            WatchLine();
            if (_line is null && ShownAt > 0)
            {
                _line = RangedBench.LineInLead(Archer!)!;
                _lineAtStart = _line.GlobalTransform;
                _yawAtStart = Archer!.GlobalRotation.Y;
                ctx.SendNextFrame(InputActions.MoveLeft, true);
            }
            if (_line is not null && !_moved && ctx.Frame == ShownAt + 30)
            {
                _moved = true;
                ctx.SendNextFrame(InputActions.MoveLeft, false);
            }
            // Only the first attack: the zone node is reused by the next one.
            if (_line is { IsShown: true } && _drift is null && FirstShot is not { EndFrame: >= 0 } && Archer!.State.State == TargetState.Standing
                && (!_line.GlobalTransform.IsEqualApprox(_lineAtStart) || (RangedBench.Brain(Archer).Phase is BrainPhase.Windup or BrainPhase.Attack or BrainPhase.Recover
                    && Mathf.Abs(Mathf.AngleDifference(Archer.GlobalRotation.Y, _yawAtStart)) > 1e-4f)))
                _drift = $"frame {ctx.Frame}: line or facing moved";
            if (FirstShot is { EndFrame: < 0 } shot && ctx.Frame == shot.FiredFrame + 20) ctx.Screenshot("sidestep");
        });
        s.Check(Last, "the player left the line sideways, it stayed locked, and the shot flew past to its range", ctx =>
            {
                var p = RangedBench.Player(ctx).GlobalPosition;
                ctx.Log($"line {ShownAt}, player at {p}, drift {_drift ?? "none"}, hits: {B.HitsText()}, shots: {B.ShotsText()}");
                return _line is not null && _drift is null && B.PlayerHits.Count == 0 && p.X < RangedBench.PlayerSpot.X - 1.2f
                    && FirstShot is { End: ProjectileEnd.Range, Claims: 0 } shot && shot.EndPosition.Z > RangedBench.PlayerSpot.Z + 2f;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Data asking for a 5-tick windup is raised to the 24-tick red minimum: the line shows on every frame from its first
/// to the shot, which comes exactly 24 ticks after it appeared.
/// </summary>
public sealed class RangedMinLeadScenario : RangedFrontScenario
{
    private const int Last = 160;
    private const int DataWindup = 5;
    private string? _gap;

    public override string Name => "ranged_min_lead";

    public override void Build(ScenarioScript s)
    {
        Setup(s, a => RangedBench.WithKind(a, k => k.Attacks[0].WindupTicks = DataWindup));
        B.EveryFrame(s, 2, Last, ctx =>
        {
            WatchLine();
            if (ShownAt > 0 && FirstShot is null && _gap is null && !RangedBench.AI(Archer!).Zones.Any(z => z.IsShown)) _gap = $"frame {ctx.Frame}: no line before the shot";
        });
        s.Check(Last, "the shot came exactly the red minimum after the line appeared, which showed all along", ctx =>
            {
                ctx.Log($"line {ShownAt}, shot seen {ShotSeenAt}, shots: {B.ShotsText()}, windup {RangedBench.Bolt(Archer!).WindupTicks}, gap {_gap ?? "none"}");
                return FirstShot is not null && ShownAt > 0 && ShotSeenAt - ShownAt == TelegraphZone.MinRedLeadTicks && _gap is null
                    && RangedBench.Bolt(Archer!).WindupTicks == TelegraphZone.MinRedLeadTicks;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>A hit early in the windup flinches the archer and cancels the shot: the line goes away and nothing is fired for that windup.</summary>
public sealed class RangedFlinchCancelsScenario : RangedFrontScenario
{
    private const int Last = 160;
    private Hitbox? _hitbox;
    private int _hitAt = -1;
    private int _cancelledAt = -1;
    private int _shotsAtCancel = -1;
    private TelegraphRun? _hitRun;
    private string? _lineStayed;

    public override string Name => "ranged_flinch_cancels";

    public override void Build(ScenarioScript s)
    {
        // No spawn grace, so its first windup (started as it stands) can be interrupted.
        Setup(s, a => a.SpawnGraceTicks = 0).At(2, ctx => _hitbox = GruntBench.ScriptedHitbox(ctx, "scenario_jab", 1), "a scripted player hitbox, off");
        B.EveryFrame(s, 3, Last, ctx =>
        {
            WatchLine();
            var brain = RangedBench.Brain(Archer!);
            if (_hitAt < 0 && brain.Phase == BrainPhase.Windup && brain.WindupElapsed == 6 && !brain.InUninterruptibleTail)
            {
                _hitAt = ctx.Frame;
                _hitRun = RangedBench.LineInLead(Archer!)?.Run;
                GruntBench.HitNow(_hitbox!, Archer!);
            }
            if (_hitAt > 0 && _cancelledAt < 0 && RangedBench.AI(Archer!).WindupsCancelled > 0)
            {
                _cancelledAt = ctx.Frame;
                _shotsAtCancel = RangedBench.AI(Archer!).ProjectilesFired;
            }
            // The cancelled windup's line must be gone from the frame after the cancel on, and never go active.
            if (_cancelledAt > 0 && ctx.Frame > _cancelledAt && _hitRun is not null && _lineStayed is null
                && (_hitRun.Phase != TelegraphPhase.Done || _hitRun.IsActive))
                _lineStayed = $"frame {ctx.Frame}: the cancelled line is still {_hitRun.Phase}";
        });
        s.Check(Last, "the hit flinched the archer, its line went away, and nothing was fired from that windup", ctx =>
            {
                var ai = RangedBench.AI(Archer!);
                ctx.Log($"hit {_hitAt}, cancelled {_cancelledAt}, shots at cancel {_shotsAtCancel}, cancels {ai.WindupsCancelled}, line {_lineStayed ?? "gone"}, shots: {B.ShotsText()}");
                return _hitAt > 0 && _cancelledAt > 0 && _cancelledAt - _hitAt <= 2 && _shotsAtCancel == 0 && _hitRun is not null && _lineStayed is null
                    && B.Shots.All(shot => shot.FiredFrame > _cancelledAt + RangedBench.Bolt(Archer!).WindupTicks) && B.PlayerHits.All(h => h.Frame > _cancelledAt);
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// On the frame the first shot is first seen, the archer is reset from outside (its brain reset and its zones in lead
/// ended, as a room putting it back does) and reparented under a new node: the shot's line stays shown on every frame
/// until the shot ends, and goes with it.
/// </summary>
public sealed class RangedResetKeepsLineScenario : RangedFrontScenario
{
    private const int Last = 200;
    private TelegraphZoneNode? _line;
    private TelegraphRun? _lineRun;
    private Node3D? _pack;
    private bool _reset;
    private int _shownInFlight;
    private string? _lineGone;
    private bool _goneAfter;

    public override string Name => "ranged_reset_keeps_line";

    private bool LineShown => _line is not null && ReferenceEquals(_line.Run, _lineRun) && _line.IsShown;

    public override void Build(ScenarioScript s)
    {
        Setup(s);
        B.EveryFrame(s, 2, Last, ctx =>
        {
            if (!_reset && FirstShot is not null)
            {
                _reset = true;
                var ai = RangedBench.AI(Archer!);
                _line = ai.Zones.FirstOrDefault(z => z.Run is { IsActive: true });
                _lineRun = _line?.Run;
                RangedBench.Brain(Archer!).Reset();
                ai.CancelZonesInLead();
                _pack = new Node3D { Name = "ScenarioPack" };
                ctx.Scene.AddChild(_pack);
                Archer!.Reparent(_pack);
            }
            if (!_reset || FirstShot is not { } shot) return;
            if (shot.EndFrame < 0)
            {
                if (LineShown) _shownInFlight++;
                else _lineGone ??= $"frame {ctx.Frame}: the line is gone with the shot in flight";
                if (ctx.Frame == shot.FiredFrame + 8) ctx.Screenshot("line_after_reset");
            }
            else if (ctx.Frame == shot.EndFrame + 1) _goneAfter = !LineShown;
        });
        s.Check(Last, "the archer was reset and reparented on the fire tick, with the shot's line active", ctx =>
                _reset && _lineRun is not null && Archer!.GetParent() == _pack)
            .Check(Last, "the line stayed shown on every frame of the flight and went away with the shot", ctx =>
            {
                ctx.Log($"shown {_shownInFlight} frames in flight, {_lineGone ?? "never gone early"}, gone after {_goneAfter}, shots: {B.ShotsText()}");
                return _lineGone is null && _shownInFlight >= 5 && _goneAfter && FirstShot is { End: ProjectileEnd.Target or ProjectileEnd.Range };
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// A low wall stands just in front of the archer: under its eyes (it sees the player over it) but above its muzzle.
/// The drawn line stops at the wall's near face, and the shot ends there without touching the player.
/// </summary>
public sealed class RangedLineTrimmedScenario : RangedFrontScenario
{
    private const int Last = 200;
    private const float WallZ = -5f;
    private const float WallThickness = 0.3f;
    private const float WallHeight = 1.25f;
    private float _lineLength = -1f;

    public override string Name => "ranged_line_trimmed";

    private static float NearFaceDistance => WallZ - WallThickness / 2f - RangedBench.ArcherSpot.Z;

    public override void Build(ScenarioScript s)
    {
        Setup(s).At(1, ctx =>
        {
            var wall = new StaticBody3D { Name = "ScenarioLowWall", CollisionLayer = 1, CollisionMask = 0 };
            var size = new Vector3(3f, WallHeight, WallThickness);
            wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size }, Position = new Vector3(0, size.Y / 2f, 0) });
            wall.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size }, Position = new Vector3(0, size.Y / 2f, 0) });
            ctx.Scene.AddChild(wall);
            wall.GlobalPosition = new Vector3(RangedBench.ArcherSpot.X, 0f, WallZ);
        }, "a low wall just in front of the archer");
        B.EveryFrame(s, 2, Last, ctx =>
        {
            WatchLine();
            if (_lineLength < 0f && RangedBench.LineInLead(Archer!)?.Run is { } run)
            {
                _lineLength = run.Zone.Shape.Length;
                ctx.Screenshot("line_trimmed");
            }
        });
        s.Check(Last, "the line was drawn only up to the wall's near face", ctx =>
            {
                ctx.Log($"line {_lineLength:0.000} m, near face {NearFaceDistance:0.000} m");
                return _lineLength > 0f && Mathf.Abs(_lineLength - NearFaceDistance) < 0.05f;
            })
            .Check(Last, "the shot ended on the wall and never touched the player", ctx =>
            {
                ctx.Log($"hits: {B.HitsText()}, shots: {B.ShotsText()}");
                return FirstShot is { End: ProjectileEnd.Wall } shot && shot.Claims == 0 && B.PlayerHits.Count == 0;
            })
            .At(Last, _ => B.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// The player stands just behind the pillar from an archer 9 m away. Out of sight it walks the path toward them only
/// down to its keep distance and then circles them, so when it first sees them again it is still at least its back-off
/// distance away (walking straight at them it would come round the pillar right next to them).
/// </summary>
public sealed class RangedPillarLureScenario : Scenario
{
    private const int Last = 600;
    private static readonly Vector3 PlayerAt = new(0f, 0f, -1.5f);
    private static readonly Vector3 ArcherAt = new(0f, 0f, -10.5f);
    private readonly RangedBench _b = new();
    private Enemy? _archer;
    private int _targetFrame = -1;
    private bool _blindAtFirst;
    private int _seenFrame = -1;
    private float _seenDistance = -1f;

    public override string Name => "ranged_pillar_lure";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, PlayerAt), "player just south of the pillar, facing it")
            .At(1, ctx => _archer = _b.Spawn(ctx, ArcherAt), "an archer 9 m north of the player, behind the pillar");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var ai = RangedBench.AI(_archer!);
            if (ai.Brain?.TargetId is null) return;
            if (_targetFrame < 0)
            {
                _targetFrame = ctx.Frame;
                _blindAtFirst = !ai.SeesTarget;
            }
            if (_seenFrame < 0 && ai.SeesTarget)
            {
                _seenFrame = ctx.Frame;
                _seenDistance = EnemySetup.FlatDistance(_archer!.GlobalPosition, RangedBench.Player(ctx).GlobalPosition);
                ctx.Screenshot("sees_round_pillar");
            }
        });
        s.Check(Last, "it started with the pillar hiding the player", ctx =>
            {
                ctx.Log($"target from frame {_targetFrame}, blind then {_blindAtFirst}");
                return _targetFrame > 0 && _blindAtFirst;
            })
            .Check(Last, "when it first saw the player again it was at least its back-off distance away", ctx =>
            {
                var tuning = ((RangedTactics)RangedBench.AI(_archer!).Tactics!).Tuning;
                ctx.Log($"first seen on frame {_seenFrame} at {_seenDistance:0.00} m (back off {tuning.BackOffDistance}, keep {tuning.KeepDistance})");
                return _seenFrame > 0 && _seenDistance >= tuning.BackOffDistance;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// Spawned 14 m away, the archer walks in, fires its first shot once the player is in its 12 m range, walks on to its
/// 8 m keep distance and holds there, standing still, until it fires again from there. Its cooldown is doubled here so
/// the hold lasts long enough to see.
/// </summary>
public sealed class RangedKeepsDistanceScenario : Scenario
{
    private const int Last = 450;
    private const int Cooldown = 240;
    private readonly RangedBench _b = new();
    private Enemy? _archer;
    private float _firstShotDistance = -1f;
    private float _secondShotDistance = -1f;
    private int _heldFrames;
    private bool _heldShot;
    private Vector3 _lastPosition;
    private float _closest = float.MaxValue;

    public override string Name => "ranged_keeps_distance";
    public override string ScenePath => GruntBench.Arena;

    private static readonly Vector3 Far = RangedBench.PlayerSpot + new Vector3(0, 0, -14);

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, RangedBench.PlayerSpot), "player in the east column, facing -Z")
            .At(1, ctx =>
            {
                _archer = _b.Spawn(ctx, Far, configure: a => RangedBench.WithKind(a, k => k.Attacks[0].CooldownTicks = Cooldown));
                _lastPosition = _archer.GlobalPosition;
            }, "an archer 14 m north of the player");
        _b.EveryFrame(s, 2, Last, ctx =>
        {
            var a = _archer!;
            var d = EnemySetup.FlatDistance(a.GlobalPosition, RangedBench.Player(ctx).GlobalPosition);
            _closest = Mathf.Min(_closest, d);
            if (_b.Shots.Count == 1 && _firstShotDistance < 0f) _firstShotDistance = d;
            if (_b.Shots.Count == 2 && _secondShotDistance < 0f) _secondShotDistance = d;
            // Standing still between the shots, once it reached its keep distance.
            if (_b.Shots.Count == 1 && _b.Shots[0].EndFrame >= 0 && a.GlobalPosition.DistanceTo(_lastPosition) < 1e-3f && RangedBench.Brain(a).Phase == BrainPhase.Chase) _heldFrames++;
            _lastPosition = a.GlobalPosition;
            if (_heldFrames == 60 && !_heldShot)
            {
                _heldShot = true;
                ctx.Screenshot("held_line");
            }
        });
        s.Check(Last, "it walked in and fired its first shot from within its range", ctx =>
            {
                var bolt = RangedBench.Bolt(_archer!);
                ctx.Log($"first shot at {_firstShotDistance:0.00} m (range {bolt.Range}), shots: {_b.ShotsText()}");
                return _firstShotDistance > 0f && _firstShotDistance <= bolt.Range + 0.05f && _firstShotDistance < 13.9f;
            })
            .Check(Last, "it held its keep distance, standing still, and fired again from there", ctx =>
            {
                var keep = ((RangedTactics)RangedBench.AI(_archer!).Tactics!).Tuning.KeepDistance;
                ctx.Log($"second shot at {_secondShotDistance:0.00} m (keep {keep}), held {_heldFrames} frames, closest {_closest:0.00} m");
                return _secondShotDistance > 0f && Mathf.Abs(_secondShotDistance - keep) <= RangedTactics.ArriveTolerance + 0.1f
                    && _heldFrames >= 60 && _closest >= keep - 0.1f;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

/// <summary>
/// After its first shot (the next one is far off for this archer), the player walks at the archer: once they come
/// within its back-off distance it backs away from them, and when the player stops it stands again at its keep distance.
/// </summary>
public sealed class RangedBacksOffScenario : Scenario
{
    private const int Last = 330;
    private const int WalkFrames = 90;
    private const float StopWalkingAt = 4f;
    private int _walkTo = -1;
    private readonly RangedBench _b = new();
    private Enemy? _archer;
    private int _walkFrom = -1;
    private float _archerZAtWalk;
    private bool _sawBackOff;
    private float _closest = float.MaxValue;

    public override string Name => "ranged_backs_off";
    public override string ScenePath => GruntBench.Arena;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, RangedBench.PlayerSpot), "player in the east column, facing -Z")
            .Press(2, InputActions.Guard)
            .At(1, ctx => _archer = _b.Spawn(ctx, RangedBench.ArcherSpot, configure: a => RangedBench.WithKind(a, k => k.Attacks[0].CooldownTicks = 3000)),
                "an archer 8 m north whose bolt has a long cooldown");
        _b.EveryFrame(s, 3, Last, ctx =>
        {
            var a = _archer!;
            if (_walkFrom < 0 && _b.Shots.Count == 1 && _b.Shots[0].EndFrame >= 0 && RangedBench.Brain(a).Phase == BrainPhase.Chase)
            {
                _walkFrom = ctx.Frame;
                _archerZAtWalk = a.GlobalPosition.Z;
                ctx.SendNextFrame(InputActions.Guard, false);
                ctx.SendNextFrame(InputActions.MoveForward, true);
            }
            // Stop well inside the back-off distance but early enough that the archer has room behind it to reach its keep distance.
            if (_walkFrom > 0 && _walkTo < 0 && (ctx.Frame == _walkFrom + WalkFrames
                    || EnemySetup.FlatDistance(a.GlobalPosition, RangedBench.Player(ctx).GlobalPosition) < StopWalkingAt))
            {
                _walkTo = ctx.Frame;
                ctx.SendNextFrame(InputActions.MoveForward, false);
            }
            if (_walkFrom > 0)
            {
                _closest = Mathf.Min(_closest, EnemySetup.FlatDistance(a.GlobalPosition, RangedBench.Player(ctx).GlobalPosition));
                if (((RangedTactics)RangedBench.AI(a).Tactics!).Approaching == false && !_sawBackOff)
                {
                    _sawBackOff = true;
                    ctx.Screenshot("backing_off");
                }
            }
        });
        s.Check(Last, "the player walked in within its back-off distance and it backed away from them", ctx =>
            {
                var tuning = ((RangedTactics)RangedBench.AI(_archer!).Tactics!).Tuning;
                ctx.Log($"walk from {_walkFrom}, archer z {_archerZAtWalk:0.00} -> {_archer!.GlobalPosition.Z:0.00}, closest {_closest:0.00} m (back off {tuning.BackOffDistance}), saw back-off {_sawBackOff}");
                return _walkFrom > 0 && _sawBackOff && _closest < tuning.BackOffDistance && _archer.GlobalPosition.Z < _archerZAtWalk - 1.5f;
            })
            .Check(Last, "with the player still, it stands at its keep distance", ctx =>
            {
                var keep = ((RangedTactics)RangedBench.AI(_archer!).Tactics!).Tuning.KeepDistance;
                var d = EnemySetup.FlatDistance(_archer!.GlobalPosition, RangedBench.Player(ctx).GlobalPosition);
                ctx.Log($"distance {d:0.00} m, keep {keep}, move target {RangedBench.AI(_archer).LastOutput.MoveTarget?.ToString() ?? "none"}");
                return Mathf.Abs(d - keep) <= RangedTactics.ArriveTolerance + 0.1f && RangedBench.AI(_archer).LastOutput.MoveTarget is null;
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }
}

#if DEBUG
/// <summary><c>spawn_enemy ranged</c> in the test room spawns an archer that shows its line and fires.</summary>
public sealed class SpawnRangedConsoleScenario : Scenario
{
    private const int Last = 200;
    private Enemy? _archer;

    public override string Name => "spawn_ranged_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => EnemySetup.ClearRoom(ctx, EnemySetup.Spot), "player on the open spot, facing -Z")
            .At(1, ctx =>
            {
                var console = ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
                var result = console.Submit($"spawn_enemy ranged {EnemySetup.Spot.X} 0 {EnemySetup.Spot.Z - 8}");
                ctx.Log($"spawn_enemy ranged -> {result.Ok}: {result.Message}");
                _archer = ctx.Scene.GetChildren().OfType<Enemy>().FirstOrDefault(e => e.Name.ToString().StartsWith("DevEnemy"));
                if (!result.Ok || _archer is null || _archer.GetNodeOrNull<EnemyAI>("AI")?.Tactics is not RangedTactics) ScenarioContext.Fail("spawn_enemy ranged didn't spawn a ranged enemy");
            }, "spawn an archer 8 m north of the player");
        s.Check(Last, "it showed its line and fired", ctx =>
            {
                var ai = RangedBench.AI(_archer!);
                ctx.Log($"attacks {ai.AttacksStarted}, shots {ai.ProjectilesFired}");
                return ai.AttacksStarted >= 1 && ai.ProjectilesFired >= 1;
            })
            .End(Last);
    }
}
#endif
