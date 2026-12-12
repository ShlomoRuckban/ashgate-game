using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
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
}

/// <summary>
/// The post swings at a player standing in front: every swing gives exactly
/// one hit event on the player, with the swing's attack; every active tick of
/// every swing comes at least the minimum lead time after its marker came up,
/// with that swing's marker still up; orange swings carry the guard-break
/// flag in the resolver's attack data and red ones don't. All keyed off the
/// observed marker, hitbox and swing events, not fixed frames.
/// </summary>
public sealed class SparringPostSwingsScenario : Scenario
{
    private const int Swings = 4;
    private const int LastFrame = 720;

    private readonly List<SparringSwing> _swings = [];
    private readonly List<(int Swing, HitEvent Hit)> _hits = [];
    private int _markerShownFrame = -1;
    private int _activeFramesChecked;
    private SparringPost? _post;

    public override string Name => "sparring_post_swings";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.Check(0, "in the test room the post stands in the north-west corner, facing east into the room", ctx =>
                SparringSetup.Post(ctx) is var p && p.GlobalPosition.IsEqualApprox(new Vector3(-3.5f, 0, -3.5f))
                && (-p.GlobalBasis.Z).IsEqualApprox(Vector3.Right))
            .At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                _post = SparringSetup.Post(ctx);
                _post.SwingStarted += OnSwing;
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "post in the open, player in front, listen for swings and hits")
            .Check(0, "the shipped data: minimum lead at least 0.4 s, red then orange", _ =>
                _post!.Cycle.Tuning is { MinLeadTicks: >= SparringTuning.MinLeadTicksFloor } t
                && t.Swings.Select(w => w.Colour).SequenceEqual([WarningColour.Red, WarningColour.Orange])
                && t.Swings.All(w => w.LeadTicks >= t.MinLeadTicks))
            .Check(1, "the player stands in the post's hit area, nothing has hit yet", ctx =>
                _post!.RedHitbox!.GetNode<CollisionShape3D>("Shape").GlobalPosition with { Y = 0 } is var c
                && c.DistanceTo(DodgeSetup.Player(ctx).GlobalPosition with { Y = 0 }) < 0.2f
                && DodgeSetup.Player(ctx).HitsTaken == 0 && _hits.Count == 0);

        for (var f = 1; f <= LastFrame; f++)
            s.At(f, Watch, "watch the marker and the hitboxes");

        s.Screenshot(85, "red_marker")
            .Screenshot(228, "orange_marker")
            .Check(LastFrame, $"at least {Swings} swings, every active tick checked", _ =>
                _swings.Count >= Swings && _activeFramesChecked >= Swings * _post!.ActiveTicks)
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
                        || hit.AttackId != _post!.HitboxFor(_swings[i])!.AttackId)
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
        var post = _post!;
        var marker = post.ShownMarker;
        if (marker is null) _markerShownFrame = -1;
        else if (_markerShownFrame < 0) _markerShownFrame = ctx.Frame;

        foreach (var hitbox in new[] { post.RedHitbox!, post.OrangeHitbox! })
        {
            if (!hitbox.IsLive) continue;
            var swing = _swings.LastOrDefault();
            if (swing is null || post.HitboxFor(swing) != hitbox) ScenarioContext.Fail($"{hitbox.Name} is live outside its swing");
            var expected = swing!.Colour == WarningColour.Orange ? post.OrangeMarker : post.RedMarker;
            if (marker != expected || !marker!.IsVisibleInTree())
                ScenarioContext.Fail($"{hitbox.Name} is live without the {swing.Colour} marker up");
            var lead = ctx.Frame - _markerShownFrame;
            if (lead < post.Cycle.Tuning.MinLeadTicks)
                ScenarioContext.Fail($"{swing.Colour} active tick only {lead} ticks after its marker (minimum {post.Cycle.Tuning.MinLeadTicks})");
            _activeFramesChecked++;
        }
    }

    private void OnSwing(SparringSwing swing) => _swings.Add(swing);

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId()) _hits.Add((_swings.Count - 1, hit));
    }
}

/// <summary>
/// A post staggered while a swing is warned skips that swing: its marker
/// goes, nothing goes live and nothing hits for the whole stagger, which
/// lasts exactly the stagger ticks on the post's own clock, and the next swing
/// that goes live is the one after. Staggered again mid-swing, its live
/// hitbox switches off at once.
/// </summary>
public sealed class SparringPostStaggerScenario : Scenario
{
    private const int LastFrame = 600;

    private readonly List<SparringSwing> _swings = [];
    private int _hits;
    private SparringPost? _post;
    private WarningColour? _skipped;
    private long _staggeredAt = -1;
    private long? _staggerOwnTicks;
    private bool _secondStaggerDone;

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
            }, "post in the open, player in front, listen for swings and hits");

        for (var f = 1; f <= LastFrame; f++)
            s.At(f, Watch, "stagger on the first marker, then watch");

        s.Screenshot(70, "staggered")
            .Check(LastFrame, "the first stagger happened while a swing was warned", _ => _skipped is not null)
            .Check(LastFrame, "the stagger lasted exactly the stagger ticks on the post's own clock", _ =>
                _staggerOwnTicks == _post!.StaggerTicks && _post.StaggerTicks > 0)
            .Check(LastFrame, "the warned swing was skipped: the first live swing is the next one in the pattern", _ =>
                _swings.Count >= 1 && _swings[0] == _post!.Cycle.Tuning.Swings[1 % _post.Cycle.Tuning.Swings.Count]
                && _swings[0].Colour != _skipped)
            .Check(LastFrame, "the second stagger, mid-swing, switched the live hitbox off at once", _ => _secondStaggerDone)
            .At(LastFrame, _ =>
            {
                _post!.SwingStarted -= OnSwing;
                HitPipeline.Instance!.HitResolved -= OnHit;
            }, "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        var post = _post!;
        var staggered = post.State.State == TargetState.Staggered;

        if (_skipped is null && post.ShownMarker is not null)
        {
            if (_swings.Count != 0 || _hits != 0) ScenarioContext.Fail("a swing went live before the first marker");
            _skipped = post.Cycle.Swing.Colour;
            _staggeredAt = post.State.Tick;
            post.Stagger();
            if (post.State.State != TargetState.Staggered || post.ShownMarker is not null)
                ScenarioContext.Fail("Stagger() didn't stagger the post and take its marker down");
            return;
        }

        if (staggered && _staggerOwnTicks is null)
        {
            if (post.ShownMarker is not null || post.RedHitbox!.IsLive || post.OrangeHitbox!.IsLive || _swings.Count != 0 || _hits != 0)
                ScenarioContext.Fail("the staggered post showed a marker, swung or hit");
            if (post.Cycle is not { Phase: SparringPhase.Rest } cycle || cycle.PhaseTicksLeft != cycle.Tuning.RestTicks)
                ScenarioContext.Fail("the swing cycle ran while the post was staggered");
        }
        else if (!staggered && _staggeredAt >= 0 && _staggerOwnTicks is null)
        {
            _staggerOwnTicks = post.State.Tick - _staggeredAt;
        }

        if (!_secondStaggerDone && _swings.Count == 1 && post.HitboxFor(_swings[0]) is { IsLive: true } live)
        {
            post.Stagger();
            if (live.IsActive || live.IsLive || !live.GetNode<CollisionShape3D>("Shape").Disabled || post.ShownMarker is not null)
                ScenarioContext.Fail("a mid-swing stagger left the hitbox or the marker on");
            _secondStaggerDone = true;
        }
    }

    private void OnSwing(SparringSwing swing) => _swings.Add(swing);

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId()) _hits++;
    }
}
