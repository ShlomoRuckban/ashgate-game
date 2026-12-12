using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for scenarios around the test room's sparring post.</summary>
internal static class SparringSetup
{
    /// <summary>In the open, away from the dummy, the ledge and the practice strip; its front (-Z) turned to face +Z.</summary>
    public static readonly Vector3 PostSpot = new(-1.5f, 0, -0.5f);

    /// <summary>In the middle of the post's hit area.</summary>
    public static readonly Vector3 InFront = new(-1.5f, 0, 0.5f);

    public static SparringPost Post(ScenarioContext ctx) => ctx.Get<SparringPost>("SparringPost");

    /// <summary>Stops the post's cycle, for scenarios that count every activation in the resolver.</summary>
    public static void Quiet(ScenarioContext ctx) => Post(ctx).CycleEnabled = false;

    /// <summary>Moves the post into the open and the player into its hit area, the camera looking at both from the side.</summary>
    public static void Face(ScenarioContext ctx)
    {
        Post(ctx).GlobalTransform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), PostSpot);
        DodgeSetup.Place(ctx, InFront);
        PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(70), Mathf.DegToRad(-30));
    }

    /// <summary>
    /// Puts the player back in the middle of the hit area once a swing's knockback pushed them out: only while the
    /// post rests between swings and the player is free, and without resetting the motor (a held guard stays up).
    /// </summary>
    public static void StepBackInFront(ScenarioContext ctx)
    {
        var player = DodgeSetup.Player(ctx);
        if (Post(ctx).Cycle.Phase != SparringPhase.Rest || player.Motor.IsReacting || player.InHitStop) return;
        if (Flat(player.GlobalPosition).DistanceTo(Flat(InFront)) < 0.02f) return;
        player.GlobalPosition = new Vector3(InFront.X, player.GlobalPosition.Y, InFront.Z);
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0, v.Z);

    /// <summary>The centre of the post's zone on the floor.</summary>
    public static Vector3 ZoneCentre(SparringPost post) =>
        post.ToGlobal(new Vector3(0, 0, -(post.ZoneNearEdge + post.ZoneLength / 2)));

    /// <summary>A point on the floor beside the zone: <paramref name="beyondEdge"/> metres out from its side edge (negative = inside).</summary>
    public static Vector3 BesideZone(SparringPost post, float beyondEdge) =>
        ZoneCentre(post) + post.GlobalBasis.X.Normalized() * (post.ZoneWidth / 2 + beyondEdge);
}

/// <summary>
/// Checks, on every live tick of the post's zone, that the zone shows the live
/// swing's colour and has been up without a break for at least the minimum
/// lead. The zone counts as new whenever it comes up and whenever a warning
/// starts, so a zone that blinks or runs straight into the next swing can't
/// borrow time.
/// </summary>
internal sealed class ZoneLeadWatcher(SparringPost post)
{
    private int _shownFrame = -1;
    private SparringPhase _lastPhase = SparringPhase.Rest;

    public int ActiveFramesChecked { get; private set; }

    /// <summary>Call every frame; <paramref name="swing"/> is the latest swing that started (null before the first).</summary>
    public void Watch(ScenarioContext ctx, SparringSwing? swing)
    {
        var zone = post.Zone!;
        var shown = zone.IsShown && zone.IsVisibleInTree() && zone.GetNode<MeshInstance3D>("Mesh").Visible;
        var phase = post.Cycle.Phase;
        if (!shown) _shownFrame = -1;
        else if (_shownFrame < 0 || (phase == SparringPhase.Warning && _lastPhase != SparringPhase.Warning)) _shownFrame = ctx.Frame;
        _lastPhase = phase;

        if (!zone.IsLive) return;
        if (swing is null || post.Cycle.Phase != SparringPhase.Active) ScenarioContext.Fail("the zone is live outside a swing");
        if (!shown || zone.Colour != swing!.Colour || zone.AttackId != post.AttackIdFor(swing.Colour))
            ScenarioContext.Fail($"the zone is live without the {swing!.Colour} zone up");
        var lead = ctx.Frame - _shownFrame;
        var minimum = Mathf.Max(post.Cycle.Tuning.MinLeadTicks, TelegraphZone.MinLeadTicks(swing.Colour));
        if (lead < minimum)
            ScenarioContext.Fail($"{swing.Colour} active tick only {lead} ticks after its zone came up (minimum {minimum})");
        ActiveFramesChecked++;
    }
}

/// <summary>
/// The post swings at a player standing in front: every swing gives exactly
/// one hit event on the player, with the swing's attack; every active tick of
/// every swing comes at least the minimum lead time after its zone came up,
/// with that swing's zone still up; orange swings carry the guard-break
/// flag in the resolver's attack data and red ones don't. All keyed off the
/// observed zone and swing events, not fixed frames.
/// </summary>
public sealed class SparringPostSwingsScenario : Scenario
{
    private const int Swings = 4;
    private const int LastFrame = 720;

    private readonly List<SparringSwing> _swings = [];
    private readonly List<(int Swing, HitEvent Hit)> _hits = [];
    private readonly HashSet<WarningColour> _shot = [];
    private ZoneLeadWatcher? _lead;
    private SparringPost? _post;

    public override string Name => "sparring_post_swings";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.Check(0, "in the test room the post stands in the north-west part, facing east into the room", ctx =>
                SparringSetup.Post(ctx) is var p && p.GlobalPosition.IsEqualApprox(TestRoomLayout.PostHome)
                && (-p.GlobalBasis.Z).IsEqualApprox(Vector3.Right))
            .At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                _lead = new ZoneLeadWatcher(_post);
                _post.SwingStarted += OnSwing;
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "post in the open, player in front, listen for swings and hits")
            .Check(0, "the shipped data: minimum lead at least 0.4 s, red then orange", _ =>
                _post!.Cycle.Tuning is { MinLeadTicks: >= SparringTuning.MinLeadTicksFloor } t
                && t.Swings.Select(w => w.Colour).SequenceEqual([WarningColour.Red, WarningColour.Orange])
                && t.Swings.All(w => w.LeadTicks >= t.MinLeadTicks))
            .Check(0, "attack ids are built from the data", _ =>
                _post!.RedAttackId == $"sparring_red_{_post.RedDamage}"
                && _post.OrangeAttackId == $"sparring_orange_{_post.OrangeDamage}")
            .Check(1, "the player stands in the post's zone, nothing has hit yet", ctx =>
                SparringSetup.ZoneCentre(_post!) with { Y = 0 } is var c
                && c.DistanceTo(DodgeSetup.Player(ctx).GlobalPosition with { Y = 0 }) < 0.2f
                && DodgeSetup.Player(ctx).HitsTaken == 0 && _hits.Count == 0);

        for (var f = 1; f <= LastFrame; f++)
            s.At(f, Watch, "watch the zone");

        s.Check(LastFrame, $"at least {Swings} swings, every active tick checked", _ =>
                _swings.Count >= Swings && _lead!.ActiveFramesChecked >= Swings * _post!.ActiveTicks)
            .Check(LastFrame, "exactly one hit event on the player per swing, with that swing's attack", ctx =>
            {
                var player = DodgeSetup.Player(ctx).GetInstanceId();
                for (var i = 0; i < _swings.Count; i++)
                {
                    var hits = _hits.Where(h => h.Swing == i).Select(h => h.Hit).ToList();
                    // The last swing may still be under way at the end.
                    if (i == _swings.Count - 1 && hits.Count == 0) continue;
                    if (hits.Count != 1) ScenarioContext.Fail($"swing {i} ({_swings[i].Colour}) gave {hits.Count} hit events");
                    var hit = hits[0];
                    if (hit.TargetId != player || hit.Outcome != HitOutcome.Hit
                        || hit.AttackId != _post!.AttackIdFor(_swings[i].Colour))
                        ScenarioContext.Fail($"swing {i} ({_swings[i].Colour}): unexpected event {hit}");
                }
                return DodgeSetup.Player(ctx).HitsTaken == _hits.Count;
            })
            .Check(LastFrame, "orange swings carry the guard-break flag, red ones don't", _ =>
                _hits.Count >= Swings - 1 && _hits.All(h =>
                    HitPipeline.Instance!.Attack(h.Hit.AttackId) is { } spec
                    && spec.GuardBreak == (_swings[h.Swing].Colour == WarningColour.Orange)
                    && spec.GuardBreak == _swings[h.Swing].GuardBreak)
                && _hits.Any(h => _swings[h.Swing].Colour == WarningColour.Orange)
                && _hits.Any(h => _swings[h.Swing].Colour == WarningColour.Red))
            .At(LastFrame, _ =>
            {
                _post!.SwingStarted -= OnSwing;
                HitPipeline.Instance!.HitResolved -= OnHit;
            }, "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _lead!.Watch(ctx, _swings.LastOrDefault());
        SparringSetup.StepBackInFront(ctx);
        // One screenshot per colour, two thirds into its first warning.
        var cycle = _post!.Cycle;
        if (cycle.Phase == SparringPhase.Warning && cycle.PhaseTicksLeft == cycle.Swing.LeadTicks / 3 && _shot.Add(cycle.Swing.Colour))
            ctx.Screenshot(cycle.Swing.Colour == WarningColour.Red ? "red_zone" : "orange_zone");
    }

    private void OnSwing(SparringSwing swing) => _swings.Add(swing);

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId()) _hits.Add((_swings.Count - 1, hit));
    }
}

/// <summary>
/// The zone is the honest edge of the hit (working assumption 10, M4.2b: a body
/// that touches the drawn zone is in it): a player whose capsule stays 0.05 m clear
/// of the zone's side edge is never hit over two swings, and one whose capsule
/// reaches 0.05 m over it is.
/// </summary>
public sealed class SparringMarkerHonestScenario : Scenario
{
    private const float Margin = 0.05f;
    private const int LastFrame = 600;

    private static float Radius(ScenarioContext ctx) =>
        DodgeSetup.Player(ctx).GetNode<Hurtbox>("Hurtbox").TryFootprint(out _, out _, out var r) ? r : float.NaN;

    private float Outside => _radius + Margin;
    private float Inside => _radius - Margin;
    private float _radius = float.NaN;

    private int _hits;
    private SparringPost? _post;
    private int _movedInAtSwing = -1;
    private int _hitsBeforeMovingIn = -1;

    public override string Name => "sparring_marker_honest";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                _radius = Radius(ctx);
                if (!(_radius > Margin)) ScenarioContext.Fail($"setup: the player's hurtbox radius is {_radius}");
                DodgeSetup.Place(ctx, SparringSetup.BesideZone(_post, Outside));
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "post in the open, the player's capsule 0.05 m clear of the zone's side edge")
            .Check(1, "the player stands where it was put", ctx =>
                DodgeSetup.Player(ctx).GlobalPosition.DistanceTo(SparringSetup.BesideZone(_post!, Outside)) < 0.01f);

        for (var f = 1; f <= LastFrame; f++)
            s.At(f, Watch, "after two whole swings outside, step just inside");

        s.Check(LastFrame, "two whole swings passed with the player outside, without a hit", _ => _hitsBeforeMovingIn == 0)
            .Check(LastFrame, "reaching over the zone's edge, the swings hit again (at most once each)", _ =>
                _movedInAtSwing >= 2 && _hits >= 1 && _hits <= _post!.SwingsStarted - _movedInAtSwing)
            .At(LastFrame, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var post = _post!;
        if (_movedInAtSwing >= 0 || post.SwingsStarted < 2 || post.Cycle.Phase != SparringPhase.Recovery) return;
        _hitsBeforeMovingIn = _hits;
        _movedInAtSwing = post.SwingsStarted;
        DodgeSetup.Place(ctx, SparringSetup.BesideZone(post, Inside));
    }

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId()) _hits++;
    }
}

/// <summary>
/// The post and the dummy are both enemies: with the dummy standing in the
/// post's hit area for 300 ticks, the post swings over it, its claims are
/// dropped as same-team, and no hit event from the post reaches the dummy.
/// </summary>
public sealed class SparringIgnoresDummyScenario : Scenario
{
    private const int Ticks = 300;

    private int _postHits;
    private int _sameTeamBefore;
    private SparringPost? _post;

    public override string Name => "sparring_ignores_dummy";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            SparringSetup.Face(ctx);
            _post = SparringSetup.Post(ctx);
            DodgeSetup.Place(ctx, new Vector3(-1.5f, 0, 3));
            ctx.Get<TrainingDummy>("TrainingDummy").Teleport(SparringSetup.InFront);
            _sameTeamBefore = HitPipeline.Instance!.SameTeamCount;
            HitPipeline.Instance.HitResolved += OnHit;
        }, "post in the open, the dummy in its hit area, the player away")
        .Check(1, "the dummy stands in the hit area", ctx =>
            ctx.Get<TrainingDummy>("TrainingDummy").GlobalPosition.DistanceTo(SparringSetup.InFront) < 0.01f)
        .Check(Ticks, "the post swung over the dummy at least twice", _ => _post!.SwingsStarted >= 2)
        .Check(Ticks, "no hit event from the post, the dummy untouched", ctx =>
            _postHits == 0 && ctx.Get<TrainingDummy>("TrainingDummy").HitsTaken == 0)
        .Check(Ticks, "its claims on the dummy were dropped as same-team", _ => HitPipeline.Instance!.SameTeamCount > _sameTeamBefore)
        .At(Ticks, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
        .End(Ticks);

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId()) _postHits++;
    }
}

/// <summary>
/// Switching the cycle off with 3 warning ticks left and on again 10 ticks
/// later takes the zone down, cancels the swing and starts over with a full
/// rest: the same swing comes back with its whole lead, and every live tick
/// is still at least the minimum lead after its zone came up.
/// </summary>
public sealed class SparringCycleToggleScenario : Scenario
{
    private const int OffTicks = 10;
    private const int LastFrame = 480;

    private readonly List<SparringSwing> _swings = [];
    private ZoneLeadWatcher? _lead;
    private SparringPost? _post;
    private WarningColour? _interrupted;
    private int _offFrame = -1;
    private int _onFrame = -1;

    public override string Name => "sparring_cycle_toggle";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            SparringSetup.Face(ctx);
            _post = SparringSetup.Post(ctx);
            _lead = new ZoneLeadWatcher(_post);
            _post.SwingStarted += OnSwing;
        }, "post in the open, player in front");

        for (var f = 1; f <= LastFrame; f++)
            s.At(f, Watch, "toggle the cycle late in the first warning, watch every live tick");

        s.Check(LastFrame, "the cycle was switched off and on again", _ => _offFrame > 0 && _onFrame == _offFrame + OffTicks)
            .Check(LastFrame, "the interrupted swing came back first, and two swings were checked", _ =>
                _swings.Count >= 2 && _swings[0].Colour == _interrupted
                && _lead!.ActiveFramesChecked >= 2 * _post!.ActiveTicks)
            .At(LastFrame, _ => _post!.SwingStarted -= OnSwing, "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var post = _post!;
        if (_offFrame < 0 && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 3 })
        {
            _interrupted = post.Cycle.Swing.Colour;
            post.CycleEnabled = false;
            _offFrame = ctx.Frame;
        }
        else if (_offFrame > 0 && _onFrame < 0)
        {
            if (post.Zone!.IsShown || post.Zone.IsLive || post.Zone.ActivationId >= 0 || _swings.Count > 0)
                ScenarioContext.Fail("the switched-off post showed a zone or swung");
            if (ctx.Frame == _offFrame + OffTicks)
            {
                post.CycleEnabled = true;
                _onFrame = ctx.Frame;
            }
        }
        _lead!.Watch(ctx, _swings.LastOrDefault());
    }

    private void OnSwing(SparringSwing swing) => _swings.Add(swing);
}

/// <summary>
/// A post staggered while a swing is warned skips that swing: its zone
/// goes, nothing goes live and nothing hits for the whole stagger, which
/// lasts exactly the stagger ticks on the post's own clock and shows as a
/// lean with the arm dropped, and the next swing that goes live is the one
/// after. Staggered again mid-swing, its live zone switches off at once.
/// </summary>
public sealed class SparringPostStaggerScenario : Scenario
{
    private const int LastFrame = 600;
    private const float MinLeanDegrees = 5f;

    private readonly List<SparringSwing> _swings = [];
    private int _hits;
    private SparringPost? _post;
    private WarningColour? _skipped;
    private long _staggeredAt = -1;
    private long? _staggerOwnTicks;
    private bool _secondStaggerDone;
    private bool _shot;

    public override string Name => "sparring_post_stagger";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                _post.SwingStarted += OnSwing;
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "post in the open, player in front, listen for swings and hits")
            .Check(1, "standing upright, arm level", _ => Lean() == 0f && _post!.Arm!.Rotation.X == 0f);

        for (var f = 1; f <= LastFrame; f++)
            s.At(f, Watch, "stagger on the first zone, then watch");

        s.Check(LastFrame, "the first stagger happened while a swing was warned", _ => _skipped is not null)
            .Check(LastFrame, "the stagger lasted exactly the stagger ticks on the post's own clock", _ =>
                _staggerOwnTicks == _post!.StaggerTicks && _post.StaggerTicks > 0)
            .Check(LastFrame, "the warned swing was skipped: the first live swing is the next one in the pattern", _ =>
                _swings.Count >= 1 && _swings[0] == _post!.Cycle.Tuning.Swings[1 % _post.Cycle.Tuning.Swings.Count]
                && _swings[0].Colour != _skipped)
            .Check(LastFrame, "the second stagger, mid-swing, switched the live zone off at once", _ => _secondStaggerDone)
            .At(LastFrame, _ =>
            {
                _post!.SwingStarted -= OnSwing;
                HitPipeline.Instance!.HitResolved -= OnHit;
            }, "stop listening")
            .End(LastFrame);
    }

    private float Lean() => Mathf.RadToDeg(_post!.Upper!.Rotation.X);

    private void Watch(ScenarioContext ctx)
    {
        var post = _post!;
        var staggered = post.State.State == TargetState.Staggered;

        var zone = post.Zone!;
        if (_skipped is null && zone.IsShown)
        {
            if (_swings.Count != 0 || _hits != 0) ScenarioContext.Fail("a swing went live before the first zone");
            _skipped = post.Cycle.Swing.Colour;
            _staggeredAt = post.State.Tick;
            post.Stagger();
            if (post.State.State != TargetState.Staggered || zone.IsShown || zone.GetNode<MeshInstance3D>("Mesh").Visible)
                ScenarioContext.Fail("Stagger() didn't stagger the post and take its zone down");
            return;
        }

        if (staggered)
        {
            if (Lean() < MinLeanDegrees || Mathf.RadToDeg(post.Arm!.Rotation.X) > -30f)
                ScenarioContext.Fail($"the staggered post doesn't look staggered (lean {Lean():0.0}°, arm {Mathf.RadToDeg(post.Arm!.Rotation.X):0.0}°)");
            if (!_shot && post.State.StateTicksLeft == post.StaggerTicks - 10)
            {
                _shot = true;
                ctx.Screenshot("staggered");
            }
        }
        else if (Lean() != 0f)
        {
            ScenarioContext.Fail($"the post still leans {Lean():0.0}° after the stagger");
        }

        if (staggered && _staggerOwnTicks is null)
        {
            if (zone.IsShown || zone.IsLive || _swings.Count != 0 || _hits != 0)
                ScenarioContext.Fail("the staggered post showed a zone, swung or hit");
            if (post.Cycle is not { Phase: SparringPhase.Rest } cycle || cycle.PhaseTicksLeft != cycle.Tuning.RestTicks)
                ScenarioContext.Fail("the swing cycle ran while the post was staggered");
        }
        else if (!staggered && _staggeredAt >= 0 && _staggerOwnTicks is null)
        {
            _staggerOwnTicks = post.State.Tick - _staggeredAt;
        }

        if (!_secondStaggerDone && _swings.Count == 1 && zone.IsLive)
        {
            var openBefore = HitPipeline.Instance!.OpenActivations;
            post.Stagger();
            if (zone.IsLive || zone.IsShown || zone.ActivationId >= 0 || zone.GetNode<MeshInstance3D>("Mesh").Visible)
                ScenarioContext.Fail("a mid-swing stagger left the zone on");
            if (openBefore < 1) ScenarioContext.Fail($"setup: the live zone had no open activation ({openBefore})");
            _secondStaggerDone = true;
        }
    }

    private void OnSwing(SparringSwing swing) => _swings.Add(swing);

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId()) _hits++;
    }
}
