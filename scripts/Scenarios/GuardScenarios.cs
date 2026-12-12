using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Feedback;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Records the sparring post's resolved hits on the player, with the scenario frame they were seen on.</summary>
internal sealed class PostHitLog
{
    /// <summary>
    /// The camera looks along -Z from behind the player in <see cref="SparringSetup.Face"/>, at the post:
    /// a raised guard faces the camera's forward, so this keeps the shield toward the post.
    /// </summary>
    public static void GuardCamera(ScenarioContext ctx) =>
        PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-25));

    private SparringPost? _post;
    private PlayerController? _player;

    public List<(int Frame, HitEvent Hit)> Hits { get; } = [];

    private int _frame;

    public void Start(ScenarioContext ctx)
    {
        _post = SparringSetup.Post(ctx);
        _player = DodgeSetup.Player(ctx);
        HitPipeline.Instance!.HitResolved += OnHit;
    }

    public void Stop() => HitPipeline.Instance!.HitResolved -= OnHit;

    /// <summary>Guard flashes (plain, perfect), hit sparks and damage numbers showing now.</summary>
    public static (int Block, int Perfect, int Sparks, int Numbers) Feedback(ScenarioContext ctx)
    {
        var flashes = ctx.Tree.GetNodesInGroup(GuardSpark.Group).OfType<GuardSpark>().Where(g => !g.IsQueuedForDeletion()).ToList();
        return (flashes.Count(g => !g.Perfect), flashes.Count(g => g.Perfect),
            ctx.Tree.GetNodesInGroup(HitSpark.Group).Count, ctx.Tree.GetNodesInGroup(DamageNumber.Group).Count);
    }

    /// <summary>Call at the start of every frame's step, so hits are stamped with the frame that first sees them.</summary>
    public void Seen(ScenarioContext ctx) => _frame = ctx.Frame + 1;

    private void OnHit(HitEvent hit)
    {
        if (hit.AttackerId == _post!.GetInstanceId() && hit.TargetId == _player!.GetInstanceId()) Hits.Add((_frame, hit));
    }
}

/// <summary>
/// Q held in front of the post: the red swing is blocked (no damage, one
/// Blocked event) and pushes the player straight away from the post by the
/// guard data's distance; the post isn't staggered, and the shield flashes (no spark or number). Still guarding, the orange
/// swing goes through (GuardBroken, its full damage). Keyed off the observed
/// hit events.
/// </summary>
public sealed class GuardBlockScenario : Scenario
{
    private const int LastFrame = 600;
    private const float Tolerance = 0.05f;

    private readonly PostHitLog _log = new();
    private Vector3 _atBlock;
    private int _blockFrame = -1;
    private float _pushed = float.NaN;
    private float _sideways = float.NaN;
    private bool _staggeredAfterBlock;
    private bool _placedBack;
    private (int Block, int Perfect, int Sparks, int Numbers)? _feedbackAtBlock;

    // The player's damage taken, hits taken, hits guarded and perfect guards on the frame the orange hit is seen.
    private (int, int, int, int)? _atOrange;

    public override string Name => "guard_block";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                PostHitLog.GuardCamera(ctx);
                _log.Start(ctx);
            }, "post in the open, the player in front facing it, the camera behind it")
            .Press(1, InputActions.Guard)
            .Check(2, "the guard is up, facing the post", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p && Mathf.IsZeroApprox(p.Rotation.Y));

        for (var f = 2; f <= LastFrame; f++) s.At(f, Watch, "watch the swings");

        s.Check(LastFrame, "the red swing gave exactly one Blocked event, no damage", ctx =>
                _log.Hits.Count >= 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Blocked, Damage: 0 } h
                && h.AttackId == SparringSetup.Post(ctx).RedHitbox!.AttackId)
            .Check(LastFrame, $"the block pushed the player away from the post by the data distance (within {Tolerance} m)", ctx =>
                Mathf.Abs(_pushed - DodgeSetup.Player(ctx).Motor.Guard.PushbackDistance) <= Tolerance && Mathf.Abs(_sideways) <= Tolerance)
            .Check(LastFrame, "a plain block doesn't stagger the post", _ => !_staggeredAfterBlock)
            .Check(LastFrame, "the block flashed the shield (not the perfect flash), with no hit spark or damage number", ctx =>
            {
                ctx.Log($"feedback on the block's frame (block flashes, perfect flashes, sparks, numbers): {_feedbackAtBlock}");
                return _feedbackAtBlock == (1, 0, 0, 0);
            })
            .Check(LastFrame, "the orange swing went through the guard with its full damage", ctx =>
                _log.Hits.Count >= 2 && _log.Hits[1].Hit is { Outcome: HitOutcome.GuardBroken } h
                && h.Damage == SparringSetup.Post(ctx).OrangeDamage
                && _atOrange == (h.Damage, 1, 1, 0))
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var post = SparringSetup.Post(ctx);
        if (_blockFrame < 0 && _log.Hits.Count == 1)
        {
            _blockFrame = ctx.Frame;
            _atBlock = player.GlobalPosition;
            _feedbackAtBlock = PostHitLog.Feedback(ctx);
            return;
        }
        if (_blockFrame < 0) return;
        if (_atOrange is null && _log.Hits.Count >= 2)
            _atOrange = (player.DamageTaken, player.HitsTaken, player.HitsGuarded, player.PerfectGuards);
        if (post.State.State == TargetState.Staggered) _staggeredAfterBlock = true;
        if (ctx.Frame == _blockFrame + 2) ctx.Screenshot("block");
        var settle = _blockFrame + player.Motor.Guard.PushbackTicks + 4;
        if (ctx.Frame == settle)
        {
            if (!player.Motor.IsGuarding) ScenarioContext.Fail("the guard came down during the pushback");
            // The post faces +Z, the player stands straight in front of it: away is +Z.
            var moved = player.GlobalPosition - _atBlock;
            _pushed = moved.Z;
            _sideways = moved.X;
        }
        if (!_placedBack && ctx.Frame > settle && post.Cycle.Phase == SparringPhase.Rest)
        {
            // Back into the hit area for the orange swing; Q is still held, so the guard goes straight back up.
            _placedBack = true;
            player.Teleport(SparringSetup.InFront);
        }
    }
}

/// <summary>Q held with the camera looking away from the post: the guard faces away, the red swing lands as a plain hit, and the guard never turned to face it.</summary>
public sealed class GuardFromBehindScenario : Scenario
{
    private const int LastFrame = 300;
    private readonly PostHitLog _log = new();

    public override string Name => "guard_from_behind";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                DodgeSetup.Player(ctx).Teleport(SparringSetup.InFront, Mathf.Pi);
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-25));
                _log.Start(ctx);
            }, "the player in the hit area with its back to the post, the camera looking the same way")
            .Press(1, InputActions.Guard)
            .Check(2, "the guard is up, facing away from the post", ctx => DodgeSetup.Player(ctx).Motor.IsGuarding);
        for (var f = 2; f <= LastFrame; f++)
            s.At(f, ctx =>
            {
                _log.Seen(ctx);
                if (!Mathf.IsEqualApprox(Mathf.Abs(DodgeSetup.Player(ctx).Rotation.Y), Mathf.Pi, 1e-4f))
                    ScenarioContext.Fail($"the guard turned: yaw {DodgeSetup.Player(ctx).Rotation.Y}");
            }, "the facing stays away from the post");
        s.Check(LastFrame, "the red swing landed from behind with its damage", ctx =>
                _log.Hits.Count >= 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Hit } h
                && h.Damage == SparringSetup.Post(ctx).RedDamage && DodgeSetup.Player(ctx) is { HitsGuarded: 0, DamageTaken: > 0 })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }
}

/// <summary>
/// Q pressed fresh 3 post ticks before the red swing's active frames: the
/// resolver decides a perfect guard (no damage, no pushback), measured from the
/// swing's first touch, its event staggers the post, and the shield shows the bright flash.
/// </summary>
public sealed class PerfectGuardScenario : Scenario
{
    private const int LastFrame = 300;
    private readonly PostHitLog _log = new();
    private bool _pressed;
    private int _seenFrame = -1;
    private Vector3 _atGuard;
    private bool _staggered;
    private float _drift = float.NaN;
    private long _pressTick = -1;
    private (int Damage, int Perfect)? _atSeen;
    private (int Block, int Perfect, int Sparks, int Numbers)? _feedbackAtSeen;

    public override string Name => "perfect_guard";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            SparringSetup.Face(ctx);
            PostHitLog.GuardCamera(ctx);
            _log.Start(ctx);
        }, "post in the open, the player in front facing it, the camera behind it, Q released");
        for (var f = 1; f <= LastFrame; f++) s.At(f, Watch, "press Q 3 ticks before the red swing, watch the outcome");
        // Read when the hit is seen: a later swing that lands clears the press.
        s.Check(LastFrame, "Q was pressed fresh before the swing", _ => _pressed && _pressTick >= 0)
            .Check(LastFrame, "the red swing gave one PerfectGuard event, no damage, inside the window from the first touch", ctx =>
                _log.Hits.Count >= 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.PerfectGuard, Damage: 0 } h
                && DodgeSetup.Player(ctx) is var p && h.Tick - _pressTick is var since
                && since >= 0 && since < p.Motor.Guard.PerfectGuardTicks
                && _atSeen == (0, 1))
            .Check(LastFrame, "the post was staggered by it", _ => _staggered)
            .Check(LastFrame, "a perfect guard isn't pushed back", _ => _drift < 0.01f)
            .Check(LastFrame, "the perfect guard flashed the shield with the perfect flash, with no hit spark or damage number", ctx =>
            {
                ctx.Log($"feedback on the perfect guard's frame (block flashes, perfect flashes, sparks, numbers): {_feedbackAtSeen}");
                return _feedbackAtSeen == (0, 1, 0, 0);
            })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var post = SparringSetup.Post(ctx);
        var player = DodgeSetup.Player(ctx);
        if (!_pressed && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 3 } c && c.Swing.Colour == WarningColour.Red)
        {
            _pressed = true;
            _atGuard = player.GlobalPosition;
            ctx.SendNextFrame(InputActions.Guard, true);
        }
        if (_seenFrame < 0 && _log.Hits.Count >= 1)
        {
            _seenFrame = ctx.Frame;
            _staggered = post.State.State == TargetState.Staggered;
            _pressTick = player.FreshGuardPressTick;
            _atSeen = (player.DamageTaken, player.PerfectGuards);
            _feedbackAtSeen = PostHitLog.Feedback(ctx);
        }
        if (_seenFrame > 0 && ctx.Frame == _seenFrame + 10) ctx.Screenshot("perfect_guard");
        if (_seenFrame > 0 && ctx.Frame == _seenFrame + 20) _drift = player.GlobalPosition.DistanceTo(_atGuard);
    }
}

/// <summary>
/// Mashing Q (4 ticks down, 3 up) from the start through four swings never
/// gives a perfect guard and never staggers the post, although a press lands
/// within the perfect-guard window before every touch and at least one red
/// swing touches while Q is down (a block, which would be perfect if every
/// press were fresh).
/// </summary>
public sealed class PerfectGuardMashScenario : Scenario
{
    private const int LastFrame = 640;
    private const int Period = 7;
    private const int HeldTicks = 4;
    private readonly PostHitLog _log = new();
    private readonly List<int> _pressFrames = [];
    private bool _staggered;

    public override string Name => "perfect_guard_mash";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            SparringSetup.Face(ctx);
            PostHitLog.GuardCamera(ctx);
            _log.Start(ctx);
        }, "post in the open, the player in front facing it, the camera behind it");
        for (var f = 1; f + HeldTicks < LastFrame; f += Period)
        {
            s.Press(f, InputActions.Guard).Release(f + HeldTicks, InputActions.Guard);
            _pressFrames.Add(f);
        }
        for (var f = 1; f <= LastFrame; f++)
            s.At(f, ctx =>
            {
                _log.Seen(ctx);
                if (SparringSetup.Post(ctx).State.State == TargetState.Staggered) _staggered = true;
                SparringSetup.StepBackInFront(ctx);
            }, "watch for a stagger, step back in front after a knockback");
        s.Check(LastFrame, "no perfect guard, the post never staggered", ctx =>
                _log.Hits.All(h => h.Hit.Outcome != HitOutcome.PerfectGuard) && !_staggered
                && DodgeSetup.Player(ctx).PerfectGuards == 0)
            .Check(LastFrame, "four swings touched the player while it mashed, a red one while Q was down", ctx =>
                _log.Hits.Count >= 4 && _log.Hits.Any(h => h.Hit.Outcome == HitOutcome.Blocked))
            .Check(LastFrame, "a press came within the perfect-guard window before each touch", ctx =>
                _log.Hits.All(h => _pressFrames.Any(p => h.Frame - p >= 0 && h.Frame - p <= DodgeSetup.Player(ctx).Motor.Guard.PerfectGuardTicks)))
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }
}

/// <summary>
/// Guard up with the camera looking at the post, then S held from 10 post ticks
/// before the red swing: the player walks backward, away from where the camera
/// looks, facing the camera's forward every tick, so the shield still faces the
/// swing and the swing is blocked.
/// </summary>
public sealed class GuardBackingOffScenario : Scenario
{
    private const int LastFrame = 300;
    private static readonly Vector3 Start = new(-1.5f, 0, 0.4f);
    private readonly PostHitLog _log = new();
    private int _backFrom = -1;
    private int _blockFrame = -1;
    private float _backAtBlock = float.NaN;

    public override string Name => "guard_backing_off";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                // The camera looks along -Z at the post, so S walks straight away from it. The body starts turned
                // 90° right (+X): only the camera's forward can turn the guard to the post.
                DodgeSetup.Place(ctx, Start);
                DodgeSetup.Player(ctx).Teleport(Start, -Mathf.Pi / 2);
                _log.Start(ctx);
            }, "the player near the front of the hit area turned 90° right of the post, camera behind it looking at the post")
            .Press(1, InputActions.Guard)
            .Check(2, "guard up, turned to the camera's forward (the post)", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p && Mathf.IsZeroApprox(p.Rotation.Y));
        for (var f = 2; f <= LastFrame; f++) s.At(f, Watch, "hold S late in the red warning, check the facing every tick");
        s.Check(LastFrame, "S was held into the swing", _ => _backFrom > 0)
            .Check(LastFrame, "the player was walking backward when the swing came", _ => _backAtBlock > 0.05f)
            .Check(LastFrame, "the red swing was still blocked", _ =>
                _log.Hits.Count >= 1 && _log.Hits[0].Hit.Outcome == HitOutcome.Blocked)
            .Check(LastFrame, "S and Q walked the player backward, still facing the post", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p && p.GlobalPosition.Z - Start.Z > 1f
                && Mathf.Abs(p.GlobalPosition.X - Start.X) < 0.05f && Mathf.IsZeroApprox(p.Rotation.Y))
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var post = SparringSetup.Post(ctx);
        if (_backFrom < 0 && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 10 } c && c.Swing.Colour == WarningColour.Red)
        {
            _backFrom = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveBack, true);
        }
        var camera = PlayerMovementScenario.Camera(ctx).Yaw;
        if (_backFrom > 0 && !Mathf.IsZeroApprox(Mathf.AngleDifference(player.Rotation.Y, camera)))
            ScenarioContext.Fail($"the guard stopped facing the camera's forward while backing off: yaw {player.Rotation.Y}, camera {camera}");
        if (_blockFrame < 0 && _log.Hits.Count >= 1)
        {
            _blockFrame = ctx.Frame;
            _backAtBlock = player.GlobalPosition.Z - Start.Z;
        }
    }
}

/// <summary>
/// Guard up with the camera (and the body) looking 90° right of the post, then the
/// mouse turns the camera 90° left onto the post: from the next tick the guard faces
/// the camera's new forward, and the red swing from that new front is blocked.
/// </summary>
public sealed class GuardTurnsWithCameraScenario : Scenario
{
    private const int LastFrame = 400;
    private const int TurnFrame = 10;

    // 90° at the camera's default 0.12 degrees per pixel; a mouse move left turns left (yaw up).
    private const float DefaultSensitivity = 0.12f;
    private const float TurnPixels = -90f / DefaultSensitivity;

    private readonly PostHitLog _log = new();
    private int _hitsBeforeTurn = -1;

    public override string Name => "guard_turns_with_camera";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                SparringSetup.Face(ctx);
                DodgeSetup.Player(ctx).Teleport(SparringSetup.InFront, -Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-25));
                if (!Mathf.IsEqualApprox(PlayerMovementScenario.Camera(ctx).MouseSensitivity, DefaultSensitivity))
                    ScenarioContext.Fail($"setup: the camera's mouse sensitivity is {PlayerMovementScenario.Camera(ctx).MouseSensitivity}, not {DefaultSensitivity}");
                _log.Start(ctx);
            }, "the player in the post's hit area, body and camera turned 90° right of the post")
            .Press(1, InputActions.Guard)
            .Check(TurnFrame - 1, "the guard is up facing 90° right of the post, nothing hit yet", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p
                && Mathf.IsZeroApprox(Mathf.AngleDifference(p.Rotation.Y, -Mathf.Pi / 2)) && _log.Hits.Count == 0)
            .At(TurnFrame, _ => _hitsBeforeTurn = _log.Hits.Count, "count the hits before the turn")
            .MouseMotion(TurnFrame, new Vector2(TurnPixels, 0))
            .Check(TurnFrame, "the camera now looks at the post", ctx =>
                Mathf.Abs(Mathf.AngleDifference(PlayerMovementScenario.Camera(ctx).Yaw, 0f)) < 1e-3f)
            .Check(TurnFrame + 1, "the guard faces the camera's new forward on the next tick", ctx =>
                DodgeSetup.Player(ctx) is { Motor.IsGuarding: true } p
                && Mathf.IsZeroApprox(Mathf.AngleDifference(p.Rotation.Y, PlayerMovementScenario.Camera(ctx).Yaw)));
        for (var f = TurnFrame + 1; f <= LastFrame; f++) s.At(f, Watch, "watch the facing and the swing");
        s.Check(LastFrame, "no swing touched the player before the turn", _ => _hitsBeforeTurn == 0)
            .Check(LastFrame, "the red swing from the new front was blocked, no damage", ctx =>
            {
                ctx.Log($"hits on the player (frame, outcome, attack): {string.Join(", ", _log.Hits.Select(x => $"({x.Frame}, {x.Hit.Outcome}, {x.Hit.AttackId})"))}");
                return _log.Hits.Count >= 1 && _log.Hits[0].Hit is { Outcome: HitOutcome.Blocked, Damage: 0 } h
                    && h.AttackId == SparringSetup.Post(ctx).RedHitbox!.AttackId;
            })
            .At(LastFrame, _ => _log.Stop(), "stop listening")
            .End(LastFrame);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var player = DodgeSetup.Player(ctx);
        var camera = PlayerMovementScenario.Camera(ctx).Yaw;
        if (_log.Hits.Count == 0 && !Mathf.IsZeroApprox(Mathf.AngleDifference(player.Rotation.Y, camera)))
            ScenarioContext.Fail($"the guard stopped facing the camera's forward: yaw {player.Rotation.Y}, camera {camera}");
        if (_log.Hits.Count == 1 && _log.Hits[0].Frame == ctx.Frame) ctx.Screenshot("block_after_turn");
    }
}
