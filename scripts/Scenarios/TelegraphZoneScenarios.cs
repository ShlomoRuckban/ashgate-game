using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Telegraphs;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>A caster, a zone node and a log of the caster's hits on the player, in the test room's open floor south of the start.</summary>
internal sealed class ZoneBench
{
    public const string RedAttack = "zone_test_red";
    public const string OrangeAttack = "zone_test_orange";

    public Node3D? Caster { get; private set; }
    public TelegraphZoneNode? Zone { get; private set; }
    public List<(HitEvent Hit, float FeetY)> Hits { get; } = [];

    private PlayerController? _player;

    /// <summary>
    /// Quiets the post and the practice strip (so the resolver's open activations are the zones' own), adds a
    /// caster at <paramref name="at"/> facing <paramref name="yaw"/> and a self-stepping zone node, and listens for hits.
    /// </summary>
    public void Start(ScenarioContext ctx, Vector3 at, float yaw)
    {
        SparringSetup.Quiet(ctx);
        var hazard = ctx.Get<PracticeHazard>("DodgeHazard");
        hazard.CycleTicks = 0;
        hazard.Hitbox!.Cancel();
        _player = DodgeSetup.Player(ctx);
        Caster = new Node3D { Name = "ZoneCaster" };
        ctx.Scene.AddChild(Caster);
        Caster.GlobalTransform = new Transform3D(new Basis(Vector3.Up, yaw), at);
        Zone = NewZone(ctx);
        HitPipeline.Instance!.HitResolved += OnHit;
    }

    public void Stop() => HitPipeline.Instance!.HitResolved -= OnHit;

    public static TelegraphZoneNode NewZone(ScenarioContext ctx)
    {
        var zone = new TelegraphZoneNode { Name = "TestZone", StepsItself = true };
        ctx.Scene.AddChild(zone);
        return zone;
    }

    /// <summary>Starts a zone of <paramref name="shape"/> in <paramref name="colour"/> with its minimum lead, from the caster (or <paramref name="anchor"/>).</summary>
    public void Fire(ZoneShape shape, WarningColour colour, BodyPose? anchor = null, int lead = 0, TelegraphZoneNode? zone = null) =>
        FireZone(new TelegraphZone(shape, colour, Math.Max(lead, TelegraphZone.MinLeadTicks(colour)), 6), anchor, zone);

    /// <summary>Starts <paramref name="data"/> from <paramref name="caster"/> (default: the bench's caster), on the bench's zone node unless given another.</summary>
    public void FireZone(TelegraphZone data, BodyPose? anchor = null, TelegraphZoneNode? zone = null, Node3D? caster = null)
    {
        if (!(zone ?? Zone)!.Start(data, SpecFor(data.Colour), caster ?? Caster!, Team.Enemies, anchor))
            ScenarioContext.Fail("setup: the zone didn't start");
    }

    public static AttackSpec SpecFor(WarningColour colour) =>
        colour == WarningColour.Orange ? new AttackSpec(OrangeAttack, 20, GuardBreak: true) : new AttackSpec(RedAttack, 10);

    public static BodyPose PoseOf(Node3D body) =>
        new(new System.Numerics.Vector2(body.GlobalPosition.X, body.GlobalPosition.Z), body.GlobalRotation.Y);

    /// <summary>The player's hurtbox footprint (feet on the ground, bottom height, radius).</summary>
    public static (System.Numerics.Vector2 Feet, float FeetY, float Radius) Footprint(ScenarioContext ctx) =>
        DodgeSetup.Player(ctx).GetNode<Hurtbox>("Hurtbox").TryFootprint(out var feet, out var y, out var r)
            ? (feet, y, r)
            : throw new ScenarioFailure("setup: the player's hurtbox has no footprint");

    /// <summary>A world point on the zone's floor at (right, forward) in its frame.</summary>
    public static Vector3 World(PlacedZone zone, float right, float forward)
    {
        var p = zone.Origin + zone.Right * right + zone.Forward * forward;
        return new Vector3(p.X, zone.FloorY, p.Y);
    }

    /// <summary>Whether the zone node is drawn now.</summary>
    public static bool Drawn(TelegraphZoneNode zone) => zone.IsShown && zone.GetNode<MeshInstance3D>("Mesh").IsVisibleInTree();

    private void OnHit(HitEvent hit)
    {
        if (Caster is not null && hit.AttackerId == Caster.GetInstanceId() && hit.TargetId == _player!.GetInstanceId())
            Hits.Add((hit, _player.GlobalPosition.Y));
    }
}

/// <summary>
/// For each zone shape, at each of its edges: a player whose capsule reaches 0.05 m over the edge is hit
/// exactly once, and one whose capsule stays 0.05 m clear isn't hit at all (working assumption 10: the drawn
/// zone is what hits, and a body touching it is in it). The zones are offset and turned from their caster.
/// Every zone is drawn for at least its colour's minimum lead before its first live tick, and not live before.
/// </summary>
public sealed class ZoneShapesEdgesScenario : Scenario
{
    private const float Margin = 0.05f;
    private const int LastFrame = 800;
    private static readonly Vector3 CasterSpot = new(0, 0, 6);
    private const float CasterYaw = 0.5f;

    private readonly ZoneBench _bench = new();
    private readonly List<string> _done = [];
    private int _case = -1;
    private int _hitsBefore;
    private int _drawnFrames;
    private bool _wasLive;
    private float _radius;

    // d is the signed distance from the zone's edge to the near side of the body: negative reaches over the edge.
    private static readonly (string Name, ZoneShape Shape, WarningColour Colour, Func<float, (float, float)> At)[] Edges =
    [
        ("circle rim", ZoneShape.Circle(2f) with { Offset = new(0.5f, 1f), Yaw = 0.3f }, WarningColour.Red, d => (2f + d, 0f)),
        ("ring outer rim", ZoneShape.Ring(1.2f, 2.8f) with { Offset = new(0f, 1.5f) }, WarningColour.Orange, d => (0f, 2.8f + d)),
        ("ring hole", ZoneShape.Ring(1.2f, 2.8f) with { Offset = new(0f, 1.5f) }, WarningColour.Red, d => (1.2f - d, 0f)),
        ("rectangle side", ZoneShape.Rectangle(2f, 4f) with { Offset = new(0f, 0.5f), Yaw = -0.4f }, WarningColour.Orange, d => (1f + d, 2f)),
        ("rectangle far end", ZoneShape.Rectangle(2f, 4f) with { Offset = new(0f, 0.5f), Yaw = -0.4f }, WarningColour.Red, d => (0f, 4f + d)),
        ("cone arc", ZoneShape.Cone(3.5f, 90f) with { Yaw = 0.2f }, WarningColour.Orange, d => (0f, 3.5f + d)),
        ("cone side", ZoneShape.Cone(3.5f, 90f) with { Yaw = 0.2f }, WarningColour.Red,
            d => (MathF.Sin(MathF.PI / 4) * 2f + MathF.Cos(MathF.PI / 4) * d, MathF.Cos(MathF.PI / 4) * 2f - MathF.Sin(MathF.PI / 4) * d)),
    ];

    public override string Name => "zone_shapes_edges";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _bench.Start(ctx, CasterSpot, CasterYaw);
            _radius = ZoneBench.Footprint(ctx).Radius;
            if (!(_radius > Margin)) ScenarioContext.Fail($"setup: player hurtbox radius {_radius}");
        }, "a caster in the open, the post quiet");
        for (var f = 1; f <= LastFrame; f++) s.At(f, Watch, "run each edge case, inside then outside");
        s.Check(LastFrame, "every edge was tested inside and outside", ctx =>
            {
                ctx.Log($"cases done: {string.Join(", ", _done)}");
                return _done.Count == Edges.Length * 2;
            })
            .At(LastFrame, _ => _bench.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var zone = _bench.Zone!;
        if (_case >= 0 && _case < Edges.Length * 2)
        {
            var (name, _, colour, _) = Edges[_case / 2];
            var inside = _case % 2 == 0;
            var label = $"{name} {(inside ? "inside" : "outside")} ({colour})";
            if (zone.IsLive && !_wasLive)
            {
                var min = TelegraphZone.MinLeadTicks(colour);
                if (_drawnFrames < min) ScenarioContext.Fail($"{label}: live after only {_drawnFrames} drawn frames (minimum {min})");
                var (feet, feetY, r) = ZoneBench.Footprint(ctx);
                var gap = zone.Run!.Zone.SignedDistance(feet, r);
                if (inside ? gap > -Margin / 2 : gap < Margin / 2)
                    ScenarioContext.Fail($"setup: {label}: the player isn't where it was put (gap {gap:F3} m)");
            }
            else if (!zone.IsLive && ZoneBench.Drawn(zone))
            {
                if (_wasLive) ScenarioContext.Fail($"{label}: drawn again after its live ticks");
                _drawnFrames++;
            }
            _wasLive |= zone.IsLive;
            if (zone.IsShown) return;
            var hits = _bench.Hits.Skip(_hitsBefore).ToList();
            var expected = inside ? 1 : 0;
            if (hits.Count != expected || hits.Any(h => h.Hit.Outcome != HitOutcome.Hit))
                ScenarioContext.Fail($"{label}: {hits.Count} hit events ({string.Join(", ", hits.Select(h => h.Hit.Outcome))}), expected {expected} Hit");
            if (!_wasLive) ScenarioContext.Fail($"setup: {label}: the zone never went live");
            _done.Add(label);
        }
        if (zone.IsShown) return;
        _case++;
        if (_case >= Edges.Length * 2) return;
        var edge = Edges[_case / 2];
        var reach = _case % 2 == 0 ? -Margin : Margin;
        _bench.Fire(edge.Shape, edge.Colour);
        var (right, forward) = edge.At(_radius + reach);
        DodgeSetup.Player(ctx).Teleport(ZoneBench.World(zone.Run!.Zone, right, forward));
        _hitsBefore = _bench.Hits.Count;
        _drawnFrames = 0;
        _wasLive = false;
        if (_case % 2 == 0) ctx.Screenshot($"{edge.Name.Replace(' ', '_')}");
    }
}

/// <summary>
/// Zones against the guard and the jump (working assumptions 10 and 11): with Q held toward the caster, a red
/// zone over the player is Blocked and an orange one goes through (GuardBroken). A player at the top of a jump
/// inside a zone is hit: the jump is timed from a measured probe jump so the zone's first live tick comes at
/// the peak, and the hit lands with the feet within 0.1 m of that peak.
/// </summary>
public sealed class ZoneGuardJumpScenario : Scenario
{
    private const int LastFrame = 600;
    private const int Lead = 30;
    private static readonly Vector3 PlayerSpot = new(0, 0, 5);
    private static readonly Vector3 CasterSpot = new(0, 0, 2);

    private readonly ZoneBench _bench = new();
    private static readonly ZoneShape Strip = ZoneShape.Rectangle(2f, 5f);

    private int _probeFrom = -1;
    private int _probePeakFrame = -1;
    private float _probePeak = float.NegativeInfinity;
    private int _rise = -1;
    private int _jumpFrame = -1;
    private int _zoneFrame = -1;

    public override string Name => "zone_guard_jump";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _bench.Start(ctx, CasterSpot, Mathf.Pi);
                DodgeSetup.Place(ctx, PlayerSpot);
                PostHitLog.GuardCamera(ctx);
            }, "the caster 3 m north of the player, facing it; the camera behind the player")
            .Press(1, InputActions.Guard)
            .Check(3, "the guard is up, facing the caster", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p && Mathf.IsZeroApprox(p.Rotation.Y))
            .At(4, _ => _bench.Fire(Strip, WarningColour.Red), "a red strip from the caster over the player")
            .At(60, ctx => DodgeSetup.Player(ctx).Teleport(PlayerSpot), "back in place after the block's push")
            .At(62, _ => _bench.Fire(Strip, WarningColour.Orange), "an orange strip, still guarding")
            .Check(120, "red was blocked, orange broke the guard", ctx =>
            {
                ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome} {h.Hit.Damage}"))}");
                return _bench.Hits.Count == 2
                    && _bench.Hits[0].Hit is { Outcome: HitOutcome.Blocked, Damage: 0, AttackId: ZoneBench.RedAttack }
                    && _bench.Hits[1].Hit is { Outcome: HitOutcome.GuardBroken, Damage: 20, AttackId: ZoneBench.OrangeAttack };
            })
            .Release(121, InputActions.Guard)
            .At(130, ctx => DodgeSetup.Player(ctx).Teleport(PlayerSpot), "back in place, guard down")
            .At(150, ctx =>
            {
                _probeFrom = ctx.Frame;
                ctx.SendNextFrame(InputActions.Jump, true);
            }, "a probe jump, held, to measure the rise");
        for (var f = 151; f <= LastFrame; f++) s.At(f, Watch, "measure the probe jump, then time the zone to the peak");
        s.Check(LastFrame, "the probe jump rose to its peak and the timed zone ran", _ => _rise > 0 && _jumpFrame > 0 && _zoneFrame > 0)
            .Check(LastFrame, "the zone hit the player at the top of the jump", ctx =>
            {
                var hits = _bench.Hits.Skip(2).ToList();
                ctx.Log($"probe peak {_probePeak:F3} m after {_rise} frames; zone hits {string.Join(", ", hits.Select(h => $"{h.Hit.Outcome} at feet {h.FeetY:F3} m"))}");
                return hits.Count == 1 && hits[0].Hit.Outcome == HitOutcome.Hit
                    && hits[0].FeetY >= _probePeak - 0.1f && _probePeak > 1f;
            })
            .At(LastFrame, _ => _bench.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        var y = player.GlobalPosition.Y;
        if (_rise < 0)
        {
            if (y > _probePeak)
            {
                _probePeak = y;
                _probePeakFrame = ctx.Frame;
            }
            else if (_probePeakFrame > 0 && y < _probePeak - 0.2f)
            {
                _rise = _probePeakFrame - _probeFrom;
                ctx.SendNextFrame(InputActions.Jump, false);
            }
            return;
        }
        if (_zoneFrame < 0 && player.IsOnFloor() && ctx.Frame > _probePeakFrame + 60)
        {
            if (_rise >= Lead) ScenarioContext.Fail($"setup: the jump rises for {_rise} frames, not less than the lead {Lead}");
            _zoneFrame = ctx.Frame;
            _bench.Fire(Strip, WarningColour.Red, lead: Lead);
            return;
        }
        if (_zoneFrame > 0 && _jumpFrame < 0 && ctx.Frame == _zoneFrame + Lead - _rise)
        {
            _jumpFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.Jump, true);
        }
        if (_jumpFrame > 0 && ctx.Frame == _jumpFrame + _rise) ctx.Screenshot("jump_peak_in_zone");
        if (_jumpFrame > 0 && ctx.Frame == _jumpFrame + 60) ctx.SendNextFrame(InputActions.Jump, false);
    }
}

/// <summary>
/// A red zone placed on the player's own spot by a caster 3 m in front of them (working assumption 11: a zone
/// is guarded by facing whoever cast it): guarding facing away from the caster, the zone lands; guarding
/// facing the caster, it is Blocked.
/// </summary>
public sealed class PlacedZoneOnPlayerGuardFacingAwayScenario : Scenario
{
    private const int LastFrame = 160;
    private static readonly Vector3 PlayerSpot = new(0, 0, 5);
    private static readonly Vector3 CasterSpot = new(0, 0, 2);
    private static readonly ZoneShape OnPlayer = ZoneShape.Circle(1.2f);

    private readonly ZoneBench _bench = new();

    public override string Name => "placed_zone_on_player_guard_facing_away";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _bench.Start(ctx, CasterSpot, Mathf.Pi);
            DodgeSetup.Player(ctx).Teleport(PlayerSpot, Mathf.Pi);
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-25));
        }, "the caster 3 m north, facing the player; the player and camera facing away (south)")
        .Press(1, InputActions.Guard)
        .Check(3, "the guard is up, facing away from the caster", ctx =>
            DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p && Mathf.IsEqualApprox(Mathf.Abs(p.Rotation.Y), Mathf.Pi, 1e-3f))
        .At(4, ctx => _bench.Fire(OnPlayer, WarningColour.Red, ZoneBench.PoseOf(DodgeSetup.Player(ctx))), "a red circle placed on the player's spot")
        .Check(5, "the zone sits on the player, the caster outside it", ctx =>
            _bench.Zone!.Run!.Zone is var z && z.Contains(ZoneBench.Footprint(ctx).Feet, 0f, 0f)
            && !z.Contains(new System.Numerics.Vector2(CasterSpot.X, CasterSpot.Z), 0f, 0f))
        .Check(50, "facing away, the zone landed", ctx =>
        {
            ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => h.Hit.Outcome))}");
            return _bench.Hits.Count == 1 && _bench.Hits[0].Hit is { Outcome: HitOutcome.Hit, Damage: 10 };
        })
        .At(60, ctx =>
        {
            DodgeSetup.Player(ctx).Teleport(PlayerSpot);
            PostHitLog.GuardCamera(ctx);
        }, "the player and camera turned to face the caster, Q still held")
        .Check(62, "the guard faces the caster", ctx => DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p && Mathf.IsZeroApprox(p.Rotation.Y))
        .At(64, ctx => _bench.Fire(OnPlayer, WarningColour.Red, ZoneBench.PoseOf(DodgeSetup.Player(ctx))), "the same zone again")
        .Check(110, "facing the caster, it was Blocked", ctx =>
        {
            ctx.Log($"hits: {string.Join(", ", _bench.Hits.Select(h => h.Hit.Outcome))}");
            return _bench.Hits.Count == 2 && _bench.Hits[1].Hit is { Outcome: HitOutcome.Blocked, Damage: 0 };
        })
        .Release(111, InputActions.Guard)
        .At(LastFrame, _ => _bench.Stop(), "stop listening")
        .End(LastFrame);
}

/// <summary>
/// The fill grows on every drawn lead frame, is what the material draws, stays below the edge during the lead
/// and reaches it (1) on the first live tick, the first tick drawn with the live look. Orange is drawn above red.
/// A zone node freed mid-lead never opens an activation or hits, and one freed while live closes its activation on that tick.
/// </summary>
public sealed class ZoneFillAndFreeScenario : Scenario
{
    private const int LastFrame = 260;
    private static readonly Vector3 PlayerSpot = new(0, 0, 5);
    private static readonly ZoneShape OnPlayer = ZoneShape.Circle(1.5f);

    private readonly ZoneBench _bench = new();
    private readonly List<float> _fills = [];
    private float _fillOnLive = float.NaN;
    private int _openBaseline = -1;
    private TelegraphZoneNode? _doomed;
    private int _freeLeadAt = -1;
    private int _openAfterLeadFree = -1;
    private bool _freedLive;
    private int _openWhileLive = -1;
    private int _openAfterLiveFree = -1;

    public override string Name => "zone_fill_and_free";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _bench.Start(ctx, new Vector3(0, 0, 2), Mathf.Pi);
                DodgeSetup.Place(ctx, PlayerSpot);
            }, "a caster north of the player")
            .At(2, ctx =>
            {
                _openBaseline = HitPipeline.Instance!.OpenActivations;
                _bench.Fire(OnPlayer, WarningColour.Orange, ZoneBench.PoseOf(DodgeSetup.Player(ctx)));
            }, "an orange zone on the player")
            .Check(2, "orange is lifted higher and drawn later than red", _ => DrawnAbove(_bench.Zone!, TelegraphZoneNode.OrangeLift, 1));
        for (var f = 3; f <= 60; f++) s.At(f, WatchFill, "record the fill");
        s.Check(60, "the fill grew every drawn lead frame, matched the material, stayed below 1, and was 1 on the first live tick", ctx =>
            {
                ctx.Log($"lead fills {_fills.Count}: first {_fills.FirstOrDefault():F3}, last {_fills.LastOrDefault():F3}; on the live tick {_fillOnLive:F3}");
                return _fills.Count >= TelegraphZone.MinOrangeLeadTicks
                    && _fills.Zip(_fills.Skip(1)).All(p => p.Second > p.First)
                    && _fills.All(f => f > 0f && f < 1f)
                    && _fillOnLive == 1f;
            })
            .At(70, ctx =>
            {
                _doomed = ZoneBench.NewZone(ctx);
                _bench.Fire(OnPlayer, WarningColour.Red, ZoneBench.PoseOf(DodgeSetup.Player(ctx)), zone: _doomed);
            }, "a second zone node on the player")
            .Check(70, "red sits at its own, lower lift and draws first", _ => DrawnAbove(_doomed!, TelegraphZoneNode.RedLift, 0)
                && TelegraphZoneNode.OrangeLift > TelegraphZoneNode.RedLift)
            .At(80, ctx =>
            {
                if (!_doomed!.IsShown || _doomed.IsLive) ScenarioContext.Fail("setup: the zone isn't mid-lead");
                _freeLeadAt = _bench.Hits.Count;
                _doomed.Free();
                _doomed = null;
            }, "freed mid-lead");
        for (var f = 81; f <= 130; f++)
            s.At(f, _ =>
            {
                var open = HitPipeline.Instance!.OpenActivations;
                if (open != _openBaseline) ScenarioContext.Fail($"{open} open activations after the mid-lead free (baseline {_openBaseline})");
                _openAfterLeadFree = open;
            }, "no activation ever opens");
        s.Check(130, "the freed zone never hit", _ => _bench.Hits.Count == _freeLeadAt && _openAfterLeadFree == _openBaseline)
            .At(140, ctx =>
            {
                _doomed = ZoneBench.NewZone(ctx);
                _bench.Fire(OnPlayer, WarningColour.Red, ZoneBench.PoseOf(DodgeSetup.Player(ctx)), zone: _doomed);
            }, "a third zone node on the player");
        for (var f = 141; f <= 200; f++) s.At(f, WatchLiveFree, "free it on its first live tick");
        s.Check(201, "freed while live, its activation closed on that tick", _ =>
                _freedLive && _openWhileLive == _openBaseline + 1 && _openAfterLiveFree == _openBaseline
                && HitPipeline.Instance!.OpenActivations == _openBaseline)
            .At(LastFrame, _ => _bench.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void WatchFill(ScenarioContext ctx)
    {
        var zone = _bench.Zone!;
        if (!float.IsNaN(_fillOnLive) || !zone.IsShown) return;
        if (!Mathf.IsEqualApprox(zone.DrawnFill, zone.Run!.Fill)) ScenarioContext.Fail($"drawn fill {zone.DrawnFill} isn't the run's {zone.Run.Fill}");
        if (zone.DrawnLive != zone.IsLive) ScenarioContext.Fail($"drawn live look {zone.DrawnLive} on a tick where the zone is live: {zone.IsLive}");
        if (zone.IsLive)
        {
            _fillOnLive = zone.DrawnFill;
            ctx.Screenshot("fill_full_on_first_live_tick");
            return;
        }
        if (ZoneBench.Drawn(zone)) _fills.Add(zone.DrawnFill);
        if (_fills.Count == TelegraphZone.MinOrangeLeadTicks / 2) ctx.Screenshot("fill_half");
    }

    private static bool DrawnAbove(TelegraphZoneNode zone, float lift, int renderPriority) =>
        Mathf.IsEqualApprox(zone.GlobalPosition.Y - zone.Run!.Zone.FloorY, lift, 1e-4f)
        && zone.GetNode<MeshInstance3D>("Mesh").MaterialOverride.RenderPriority == renderPriority;

    private void WatchLiveFree(ScenarioContext ctx)
    {
        if (_freedLive && _openAfterLiveFree < 0) _openAfterLiveFree = HitPipeline.Instance!.OpenActivations;
        if (_freedLive || _doomed is not { IsLive: true } zone) return;
        _openWhileLive = HitPipeline.Instance!.OpenActivations;
        zone.Free();
        _doomed = null;
        _freedLive = true;
    }
}

/// <summary>
/// The test room's zone practice spot fires nothing until a player comes near; then it fires every shape in
/// turn, red then orange (circle, ring, rectangle, cone), each drawn for at least its minimum lead, and a player
/// standing beside it outside every zone is never hit. Screenshots of each zone mid-fill.
/// </summary>
public sealed class ZonePracticeShapesScenario : Scenario
{
    private const int Arrive = 100;
    private const int LastFrame = 1040;
    private static readonly Vector3 Beside = new(10.5f, 0, 5.5f);

    private readonly List<int> _started = [];
    private readonly HashSet<int> _shot = [];
    private ZonePractice? _practice;
    private int _hits;
    private int _drawnFrames;
    private bool _wasLive;

    public override string Name => "zone_practice_shapes";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static readonly (ZoneShapeKind Kind, WarningColour Colour)[] Expected =
    [
        (ZoneShapeKind.Circle, WarningColour.Red), (ZoneShapeKind.Circle, WarningColour.Orange),
        (ZoneShapeKind.Ring, WarningColour.Red), (ZoneShapeKind.Ring, WarningColour.Orange),
        (ZoneShapeKind.Rectangle, WarningColour.Red), (ZoneShapeKind.Rectangle, WarningColour.Orange),
        (ZoneShapeKind.Cone, WarningColour.Red), (ZoneShapeKind.Cone, WarningColour.Orange),
    ];

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Quiet(ctx);
                _practice = ctx.Get<ZonePractice>("ZonePractice");
                _practice.ZoneStarted += i => _started.Add(i);
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "the player at the start, far from the practice spot")
            .Check(0, "the practice spot stands in the south-east part, facing west", _ =>
                _practice!.GlobalPosition.IsEqualApprox(new Vector3(10.5f, 0, 10.5f)) && (-_practice.GlobalBasis.Z).IsEqualApprox(Vector3.Left))
            .Check(0, "it fires each shape in turn, red then orange", _ =>
                _practice!.Sequence.Select(z => (z.Shape.Kind, z.Colour)).SequenceEqual(Expected))
            .Check(Arrive - 1, "nothing fired with the player away", _ => _started.Count == 0 && !_practice!.Zone!.IsShown && !_practice.PlayerNear)
            .At(Arrive, ctx =>
            {
                DodgeSetup.Player(ctx).Teleport(Beside);
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-58));
                _practice!.Restart();
            }, "the player beside the spot, outside every zone, looking at it");
        for (var f = Arrive + 1; f <= LastFrame; f++) s.At(f, Watch, "watch each zone");
        s.Check(LastFrame, "all eight zones fired in order", ctx =>
            {
                ctx.Log($"started {string.Join(",", _started)}");
                return _started.Take(8).SequenceEqual(Enumerable.Range(0, 8));
            })
            .Check(LastFrame, "the player beside the spot was never hit", ctx => _hits == 0 && DodgeSetup.Player(ctx).HitsTaken == 0)
            .At(LastFrame, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var zone = _practice!.Zone!;
        if (!zone.IsShown)
        {
            _drawnFrames = 0;
            _wasLive = false;
            return;
        }
        if (zone.IsLive && !_wasLive)
        {
            var min = TelegraphZone.MinLeadTicks(zone.Colour);
            if (_drawnFrames < min) ScenarioContext.Fail($"zone {_practice.Index} live after {_drawnFrames} drawn frames (minimum {min})");
        }
        else if (!zone.IsLive && ZoneBench.Drawn(zone))
        {
            _drawnFrames++;
        }
        _wasLive |= zone.IsLive;
        if (zone.Run!.Fill >= 0.5f && _shot.Add(_practice.Index))
        {
            var (kind, colour) = Expected[_practice.Index];
            ctx.Screenshot($"{kind.ToString().ToLowerInvariant()}_{colour.ToString().ToLowerInvariant()}_mid_fill");
        }
    }

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _practice!.GetInstanceId()) _hits++;
    }
}
