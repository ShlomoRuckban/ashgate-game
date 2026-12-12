using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Controls;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Held W stops the player against the dummy's body (centres 0.70 m apart);
/// LMB there hits it exactly once: the hitbox reaches back to the player's front.
/// </summary>
public sealed class LmbPointBlankScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 200;
    private const float Contact = 0.70f;
    private const int StallFrames = 5;
    private const int SettleFrames = 15;

    private readonly AttackWatch _w = new();
    private float _closest = float.MaxValue;
    private int _stalled;
    private int _releasedFrame = -1;
    private float _blockedDistance;
    private int _clickFrame = -1;

    public override string Name => "lmb_point_blank_hits";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy")
            .Press(Begin, InputActions.MoveForward);
        AttackWatch.EveryFrame(s, _w, Begin + 1, Last, Drive);
        s.Check(Last, "W held: blocked by the dummy's body at the contact distance", ctx =>
            {
                ctx.Log($"blocked at {_blockedDistance:F3} m from the dummy's centre");
                return _releasedFrame > 0 && Mathf.Abs(_blockedDistance - Contact) < 0.03f;
            })
            .Check(Last, "LMB at point blank: one attack, exactly one hit event", _ =>
                _clickFrame > 0 && _w.Starts.Count == 1 && _w.Hits.Count == 1)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var d = Distance(ctx);
        if (_releasedFrame < 0)
        {
            _stalled = d < _closest - 0.001f ? 0 : _stalled + 1;
            _closest = Mathf.Min(_closest, d);
            if (_stalled < StallFrames) return;
            _blockedDistance = d;
            ctx.SendNextFrame(InputActions.MoveForward, false);
            _releasedFrame = ctx.Frame;
            return;
        }
        if (ctx.Frame == _releasedFrame + SettleFrames)
        {
            _clickFrame = ctx.Frame;
            _w.Tap(ctx, InputActions.AttackLeft);
        }
    }

    public static float Distance(ScenarioContext ctx)
    {
        var p = AttackWatch.Player(ctx).GlobalPosition;
        var d = AttackWatch.Dummy(ctx).GlobalPosition;
        return new Vector2(p.X - d.X, p.Z - d.Z).Length();
    }
}

/// <summary>With the dummy 2.0 m ahead, L1 (lunge included) falls short: no hit. Its hitbox ends at the blade's reach.</summary>
public sealed class AttackOutOfReachScenario : Scenario
{
    private const int Begin = 20;
    private const int Last = 80;

    private readonly AttackWatch _w = new();

    public override string Name => "attack_l1_out_of_reach";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                DodgeSetup.Place(ctx, new Vector3(0, 0, -1f));
            }, "place the player 2.0 m in front of the dummy")
            .Check(Begin - 1, "2.0 m between the centres", ctx => Mathf.Abs(LmbPointBlankScenario.Distance(ctx) - 2f) < 0.01f)
            .Tap(Begin, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Begin, Last, _ => { });
        s.Check(Last, "L1 swung and missed", ctx =>
            {
                var l1 = AttackWatch.Player(ctx).Motor.Chain.Tuning.Left[0];
                ctx.Log($"L1 hitbox ends {-l1.HitboxOffset.Z + l1.HitboxSize.Z / 2:F2} m ahead, lunge {l1.LungeDistance} m, ended {LmbPointBlankScenario.Distance(ctx):F2} m from the dummy");
                return _w.Starts.Count == 1 && _w.Hits.Count == 0 && !AttackWatch.Player(ctx).Motor.Chain.IsAttacking;
            })
            .End(Last);
    }
}

/// <summary>
/// On the test-room ledge, 0.4 m from its edge and facing out, L L L lunges
/// toward the edge: the lunge stops there and the player is on the floor on
/// every tick until the chain ends. A dodge afterwards still goes off it.
/// </summary>
public sealed class AttackLungeStopsAtLedgeScenario : Scenario
{
    private const int Begin = 30;
    private const int Last = 260;
    private const float LedgeTop = TestRoomLayout.LedgeTop;
    private const float LedgeEdgeX = TestRoomLayout.LedgeEdgeX;

    private readonly AttackWatch _w = new();
    private int _offFloorFrame = -1;
    private int _chainEndFrame = -1;
    private int _dodgeFrame = -1;
    private float _lowestAfterDodge = float.MaxValue;

    public override string Name => "attack_lunge_stops_at_ledge";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        // Facing +X (yaw -90 degrees): the ledge spans x -15 to -13, so the edge is 0.4 m ahead.
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                AttackWatch.Player(ctx).Teleport(new Vector3(LedgeEdgeX - 0.4f, LedgeTop + 0.05f, 0), -Mathf.Pi / 2);
                PlayerMovementScenario.Camera(ctx).SetLook(-Mathf.Pi / 2, Mathf.DegToRad(-15));
            }, "stand on the ledge 0.4 m from the edge, facing out")
            .Check(Begin - 1, "standing on the ledge", ctx => AttackWatch.Player(ctx).StandsOnFloor)
            .Tap(Begin, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "three attacks: L1 L2 L3", _ => AttackWatch.Names(_w.Starts.Select(st => st.Step)) == "L1 L2 L3" && _chainEndFrame > 0)
            .Check(Last, "on the floor on every tick until the chain ended", ctx =>
            {
                if (_offFloorFrame >= 0) ctx.Log($"off the floor on frame {_offFloorFrame}");
                return _offFloorFrame < 0;
            })
            .Check(Last, "a dodge toward the edge afterwards still went off the ledge", _ =>
                _dodgeFrame > 0 && _lowestAfterDodge < LedgeTop - 0.3f)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var p = AttackWatch.Player(ctx);
        var chain = p.Motor.Chain;
        if (_chainEndFrame < 0)
        {
            if (_w.Starts.Count > 0 && chain.IsAttacking && !p.StandsOnFloor && _offFloorFrame < 0) _offFloorFrame = ctx.Frame;
            if (chain is { Step: { } step, Attack: { } attack } && !chain.Tuning.IsFinisher(step)
                && chain.Tick == attack.ChainWindow.Start + 1 - AttackWatch.InputLatency)
                _w.Tap(ctx, InputActions.AttackLeft);
            if (_w.Starts.Count == 3 && !chain.IsAttacking) _chainEndFrame = ctx.Frame;
            return;
        }
        if (ctx.Frame == _chainEndFrame + 10)
        {
            ctx.SendNextFrame(InputActions.MoveForward, true);
            _w.Tap(ctx, InputActions.Dodge);
            _dodgeFrame = ctx.Frame;
        }
        if (ctx.Frame == _chainEndFrame + 13) ctx.SendNextFrame(InputActions.MoveForward, false);
        if (_dodgeFrame > 0) _lowestAfterDodge = Mathf.Min(_lowestAfterDodge, p.GlobalPosition.Y);
    }
}

/// <summary>
/// The swing owns the weapon sockets only during an attack: a pose set by
/// someone else (later the guard or the stowed pose) stays while the player
/// isn't attacking; an attack takes them over and puts them back to rest.
/// </summary>
public sealed class WeaponPoseKeptWhenIdleScenario : Scenario
{
    private const int SetAt = 20;
    private const int AttackAt = 40;
    private const int Last = 120;
    private static readonly Transform3D Raised = new(Basis.FromEuler(new Vector3(0, 0.6f, 0)), new Vector3(-0.2f, 1.3f, -0.5f));

    private readonly AttackWatch _w = new();
    private Transform3D _rest;

    public override string Name => "weapon_pose_kept_when_idle";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx);
                _rest = Shield(ctx).Transform;
            }, "note the shield's rest pose")
            .At(SetAt, ctx => Shield(ctx).Transform = Raised, "raise the shield (another pose owner)")
            .Check(SetAt + 2, "two ticks later, no attack: the raised pose is still there", ctx => Shield(ctx).Transform.IsEqualApprox(Raised))
            .Check(AttackAt - 1, "still there before the attack", ctx => Shield(ctx).Transform.IsEqualApprox(Raised))
            .Tap(AttackAt, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, AttackAt, Last, _ => { });
        s.Check(Last, "the attack ran and left the shield at rest", ctx =>
                _w.Starts.Count == 1 && !AttackWatch.Player(ctx).Motor.Chain.IsAttacking && Shield(ctx).Transform.IsEqualApprox(_rest))
            .End(Last);
    }

    private static Node3D Shield(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/ShieldSocket");
}

/// <summary>
/// A click buffered during an attack's startup, followed by the menu or console
/// taking input away, never fires: not behind the menu, not once it closes.
/// </summary>
public sealed class AttackClickDroppedWhenInputOffScenario : Scenario
{
    private const int Begin = 20;
    private const int ClickTick = 3;
    private const int OffFrames = 60;
    private const int Last = 160;

    private readonly AttackWatch _w = new();
    private int _offFrame = -1;
    private bool _clickSeen;

    public override string Name => "attack_click_dropped_when_input_off";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, _w.Setup, "place the player in front of the dummy")
            .Tap(Begin, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, Begin, Last, Drive);
        s.Check(Last, "the second click reached gameplay during L1's startup", _ => _clickSeen)
            .Check(Last, "input went off right after it, and back on later", ctx => _offFrame > 0 && AttackWatch.Pi(ctx).Enabled)
            .Check(Last, "only L1 ran: the buffered click was dropped", _ => _w.Starts.Count == 1)
            .End(Last);
    }

    private void Drive(ScenarioContext ctx)
    {
        var chain = AttackWatch.Player(ctx).Motor.Chain;
        if (_w.Starts.Count == 1 && _offFrame < 0)
        {
            if (chain.Tick == ClickTick - AttackWatch.InputLatency) _w.Tap(ctx, InputActions.AttackLeft);
            if (chain.Tick == ClickTick && AttackWatch.Pi(ctx).Frame.Presses.Any(c => c.Kind == Combat.Input.CommandKind.AttackLeft))
            {
                _clickSeen = true;
                // As the system menu and the dev console do; the next tick reads no input.
                PlayerInput.SetEnabledInTree(ctx.Tree, false);
                _offFrame = ctx.Frame;
            }
        }
        if (_offFrame > 0 && ctx.Frame == _offFrame + OffFrames) PlayerInput.SetEnabledInTree(ctx.Tree, true);
    }
}
