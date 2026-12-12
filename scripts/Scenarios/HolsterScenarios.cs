using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Over the same number of ticks from a standstill, on a long flat track:
/// running with W, W with Shift mashed every other tick (chained dodges), and
/// holstered sprinting with W. Holstered sprinting covers the most ground.
/// </summary>
public sealed class HolsterSprintDistanceScenario : Scenario
{
    private const int Ticks = 120;
    private const int RunStart = 20;
    private const int DodgeStart = 170;
    private const int SprintStart = 320;
    internal static readonly Vector3 TrackStart = new(100, 0, 25);

    private readonly float[] _distance = new float[3];
    private Vector3 _start;
    private int _dodges;

    public override string Name => "holster_sprint_distance";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => ctx.Scene.AddChild(Track()), "add a long flat track away from the room");

        Leg(s, 0, RunStart, "run");

        Leg(s, 1, DodgeStart, "chained dodges");
        for (var f = DodgeStart; f < DodgeStart + Ticks; f += 2) s.Tap(f, InputActions.Dodge);
        for (var f = DodgeStart + 1; f <= DodgeStart + Ticks; f++)
            s.At(f, ctx => { if (Player(ctx).LastEvents.HasFlag(MotorEvents.DodgeStarted)) _dodges++; }, "count dodges");
        s.Check(DodgeStart + Ticks, "the mash chained dodges back to back", ctx =>
            _dodges >= Ticks / Player(ctx).Motor.Dodge.TotalTicks);

        s.Tap(SprintStart - 10, InputActions.Holster)
            .Check(SprintStart - 8, "H holsters", ctx => Player(ctx).Motor.Holstered);
        Leg(s, 2, SprintStart, "holstered sprint");

        s.At(SprintStart + Ticks, ctx => ctx.Log(
                $"distance over {Ticks} ticks: run {_distance[0]:0.00} m, chained dodges {_distance[1]:0.00} m ({_dodges} dodges), holstered sprint {_distance[2]:0.00} m"),
                "report the distances")
            .Check(SprintStart + Ticks, "holstered sprinting covers more ground than running", _ => _distance[2] > _distance[0])
            .Check(SprintStart + Ticks, "holstered sprinting covers more ground than chained dodges", _ => _distance[2] > _distance[1])
            .Screenshot(SprintStart + Ticks / 2, "sprinting")
            .End(SprintStart + Ticks);
    }

    /// <summary>Place at the track start 20 ticks before <paramref name="start"/>, then hold W for <see cref="Ticks"/> ticks and record the ground covered.</summary>
    private void Leg(ScenarioScript s, int index, int start, string label) => s
        .At(start - 20, ctx => DodgeSetup.Place(ctx, TrackStart), $"{label}: back to the track start")
        .Check(start - 1, $"{label}: standing still on the track", ctx =>
            Player(ctx) is { Motor.State: MotorState.Grounded } p && p.Velocity.Length() < 0.01f && Mathf.Abs(p.GlobalPosition.Y) < 0.01f)
        .At(start, ctx => _start = Player(ctx).GlobalPosition, $"{label}: record the start")
        .Press(start, InputActions.MoveForward)
        .At(start + Ticks, ctx =>
        {
            var p = Player(ctx);
            if (Mathf.Abs(p.GlobalPosition.Y) > 0.05f) ScenarioContext.Fail($"{label}: left the track's floor (y {p.GlobalPosition.Y:0.00})");
            _distance[index] = new Vector2(p.GlobalPosition.X - _start.X, p.GlobalPosition.Z - _start.Z).Length();
        }, $"{label}: record the distance")
        .Release(start + Ticks, InputActions.MoveForward);

    /// <summary>A 6 x 80 m floor on the world layer, its top at y = 0, running from z = 30 to z = -50.</summary>
    internal static StaticBody3D Track()
    {
        var size = new Vector3(6, 1, 80);
        var body = new StaticBody3D { Name = "SprintTrack", Position = new Vector3(TrackStart.X, -0.5f, -10f), CollisionLayer = 1 };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        body.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = size } });
        return body;
    }

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);
}

/// <summary>
/// H stows the sword and shield on the back; LMB while holstered draws and
/// starts the first attack on the same tick, the swing taking the sockets over;
/// once the attack ends the weapons are back at rest and the player stays drawn.
/// </summary>
public sealed class HolsterDrawAttackScenario : Scenario
{
    private const int Click = 40;

    private Transform3D _swordRest;
    private Transform3D _shieldRest;

    public override string Name => "holster_draw_attack";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DummySetup.MoveAside(ctx);
            DodgeSetup.Place(ctx, new Vector3(0, 0, 1));
            _swordRest = Sword(ctx).Transform;
            _shieldRest = Shield(ctx).Transform;
        }, "move the dummy aside, place the player, note the rest pose")
        .Check(19, "drawn and standing", ctx => Player(ctx).Motor is { Holstered: false, State: MotorState.Grounded })
        .Tap(20, InputActions.Holster)
        .Check(21, "holstered, weapons stowed on the back", ctx =>
            Player(ctx).Motor.Holstered
            && Sword(ctx).Transform.IsEqualApprox(HolsterPose.SwordStowed)
            && Shield(ctx).Transform.IsEqualApprox(HolsterPose.ShieldStowed))
        .Screenshot(25, "holstered")
        .Tap(Click, InputActions.AttackLeft)
        .Check(Click + 1, "the click drew and started L1 on the same tick", ctx =>
            Player(ctx) is { Motor: { Holstered: false, State: MotorState.Attacking, Chain.Tick: 0 } } p
            && p.LastEvents.HasFlag(MotorEvents.AttackStarted))
        .Check(Click + 1, "the swing holds the sword: already winding up, neither stowed nor at rest", ctx =>
            Sword(ctx).Transform is var t && !t.IsEqualApprox(HolsterPose.SwordStowed) && !t.IsEqualApprox(_swordRest))
        .Screenshot(Click + 6, "drawn_attack")
        .Check(Click + 90, "the attack ended: drawn, weapons at rest", ctx =>
            Player(ctx).Motor is { Holstered: false, State: MotorState.Grounded }
            && Sword(ctx).Transform.IsEqualApprox(_swordRest)
            && Shield(ctx).Transform.IsEqualApprox(_shieldRest))
        .End(Click + 90);

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);

    private static Node3D Sword(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/WeaponSocket");

    private static Node3D Shield(ScenarioContext ctx) => ctx.Get<Node3D>("Player/Character/ShieldSocket");
}

/// <summary>
/// L1 out of a 90-tick run and L1 out of a 90-tick holstered sprint, W held
/// throughout: on L1's last active tick the holstered one has travelled no
/// further from where it was clicked (within 0.05 m), so the sprint adds no reach.
/// </summary>
public sealed class HolsterDrawAttackNoExtraReachScenario : Scenario
{
    private const int RunTicks = 90;
    private const int DrawnStart = 20;
    private const int HolsteredStart = 200;

    private readonly float?[] _reach = new float?[2];
    private Vector3 _clickPosition;

    public override string Name => "holster_draw_attack_no_extra_reach";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => ctx.Scene.AddChild(HolsterSprintDistanceScenario.Track()), "add a long flat track away from the room");
        Leg(s, 0, DrawnStart, "drawn");
        s.Tap(HolsteredStart - 10, InputActions.Holster)
            .Check(HolsteredStart - 8, "H holsters", ctx => Player(ctx).Motor.Holstered);
        Leg(s, 1, HolsteredStart, "holstered");
        s.At(HolsteredStart + RunTicks + 40, ctx => ctx.Log($"L1 travel to its last active tick: drawn {_reach[0]:0.000} m, holstered {_reach[1]:0.000} m"), "report")
            .Check(HolsteredStart + RunTicks + 40, "both legs reached L1's last active tick", _ => _reach[0] is not null && _reach[1] is not null)
            .Check(HolsteredStart + RunTicks + 40, "out of the sprint L1 travels at most 0.05 m further than out of a run", _ => _reach[1] <= _reach[0] + 0.05f)
            .End(HolsteredStart + RunTicks + 40);
    }

    private void Leg(ScenarioScript s, int index, int start, string label)
    {
        var click = start + RunTicks;
        s.At(start - 20, ctx => DodgeSetup.Place(ctx, HolsterSprintDistanceScenario.TrackStart), $"{label}: back to the track start")
            .Check(start - 1, $"{label}: standing still on the track", ctx => Player(ctx) is { Motor.State: MotorState.Grounded } p && p.Velocity.Length() < 0.01f)
            .Press(start, InputActions.MoveForward)
            .At(click, ctx => _clickPosition = Player(ctx).GlobalPosition, $"{label}: note where L1 is clicked")
            .Tap(click, InputActions.AttackLeft)
            .Check(click + 1, $"{label}: L1 started on the click, drawn", ctx =>
                Player(ctx) is { Motor: { State: MotorState.Attacking, Holstered: false } } p && p.LastEvents.HasFlag(MotorEvents.AttackStarted));
        for (var f = click + 1; f < click + 40; f++)
            s.At(f, ctx =>
            {
                var chain = Player(ctx).Motor.Chain;
                if (_reach[index] is not null || chain.Attack is not { } a || chain.Tick != a.StartupTicks + a.ActiveTicks - 1) return;
                var p = Player(ctx).GlobalPosition;
                _reach[index] = new Vector2(p.X - _clickPosition.X, p.Z - _clickPosition.Z).Length();
            }, $"{label}: record the travel on L1's last active tick");
        s.Release(click + 40, InputActions.MoveForward);
    }

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);
}

/// <summary>
/// A running jump, then the same jump with H pressed on its first air tick:
/// H does nothing in the air, so the second lands as far as the first (within
/// 0.05 m) and the player is still drawn.
/// </summary>
public sealed class HolsterMidairNoopScenario : Scenario
{
    private const int RunUp = 40;
    private const int PlainStart = 20;
    private const int WithHStart = 160;
    private const int Last = WithHStart + RunUp + 95;

    private readonly float?[] _distance = new float?[2];
    private Vector3 _takeoff;

    public override string Name => "holster_midair_noop";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => ctx.Scene.AddChild(HolsterSprintDistanceScenario.Track()), "add a long flat track away from the room");
        Leg(s, 0, PlainStart, "plain jump");
        Leg(s, 1, WithHStart, "jump with H in the air");
        s.Tap(WithHStart + RunUp + 1, InputActions.Holster)
            .Check(WithHStart + RunUp + 1, "H comes on the first air tick", ctx => Player(ctx).Motor.State == MotorState.Airborne)
            .At(Last, ctx => ctx.Log($"running jump: plain {_distance[0]:0.000} m, with H in the air {_distance[1]:0.000} m"), "report")
            .Check(Last, "both jumps landed", _ => _distance[0] is not null && _distance[1] is not null)
            .Check(Last, "H in the air didn't change the jump's length", _ => Mathf.Abs(_distance[1]!.Value - _distance[0]!.Value) <= 0.05f)
            .Check(Last, "still drawn", ctx => !Player(ctx).Motor.Holstered)
            .End(Last);
    }

    private void Leg(ScenarioScript s, int index, int start, string label)
    {
        var jump = start + RunUp;
        s.At(start - 20, ctx => DodgeSetup.Place(ctx, HolsterSprintDistanceScenario.TrackStart), $"{label}: back to the track start")
            .Check(start - 1, $"{label}: standing still and drawn", ctx => Player(ctx) is { Motor: { State: MotorState.Grounded, Holstered: false } })
            .Press(start, InputActions.MoveForward)
            .At(jump, ctx => _takeoff = Player(ctx).GlobalPosition, $"{label}: note the take-off point")
            .Tap(jump, InputActions.Jump, holdFrames: 20)
            .Check(jump + 1, $"{label}: jumped", ctx => Player(ctx).LastEvents.HasFlag(MotorEvents.Jumped));
        for (var f = jump + 2; f < jump + 90; f++)
            s.At(f, ctx =>
            {
                var p = Player(ctx);
                if (_distance[index] is not null || !p.LastEvents.HasFlag(MotorEvents.Landed)) return;
                _distance[index] = new Vector2(p.GlobalPosition.X - _takeoff.X, p.GlobalPosition.Z - _takeoff.Z).Length();
            }, $"{label}: record the landing");
        s.Release(jump + 90, InputActions.MoveForward);
    }

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);
}

/// <summary>
/// H pressed 3 ticks before L1 ends is kept, not eaten: the player holsters
/// within 1 tick of the attack ending, and never during it.
/// </summary>
public sealed class HolsterAfterRecoveryScenario : Scenario
{
    private const int Click = 20;

    private int _pressFrame = -1;
    private int _endedFrame = -1;
    private int _holsteredFrame = -1;
    private bool _holsteredMidAttack;

    public override string Name => "holster_after_recovery";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => { DummySetup.MoveAside(ctx); DodgeSetup.Place(ctx, new Vector3(0, 0, 1)); }, "move the dummy aside, place the player")
            .Check(Click - 1, "drawn and standing", ctx => Player(ctx).Motor is { Holstered: false, State: MotorState.Grounded })
            .Tap(Click, InputActions.AttackLeft)
            .Check(Click + 1, "L1 started", ctx => Player(ctx).LastEvents.HasFlag(MotorEvents.AttackStarted));
        for (var f = Click + 1; f < Click + 60; f++)
            s.At(f, ctx =>
            {
                var m = Player(ctx).Motor;
                // Seen after the previous tick: 5 ticks left means the press lands with 3 ticks to go.
                if (_pressFrame < 0 && m.Chain.Attack is { } a && m.Chain.Tick == a.TotalTicks - 5)
                {
                    _pressFrame = ctx.Frame + 1;
                    ctx.SendNextFrame(InputActions.Holster, true);
                }
                else if (_pressFrame >= 0 && ctx.Frame == _pressFrame + 1)
                {
                    ctx.SendNextFrame(InputActions.Holster, false);
                }
                if (m.State == MotorState.Attacking && m.Holstered) _holsteredMidAttack = true;
                if (_endedFrame < 0 && Player(ctx).LastEvents.HasFlag(MotorEvents.AttackEnded)) _endedFrame = ctx.Frame;
                if (_holsteredFrame < 0 && m.Holstered) _holsteredFrame = ctx.Frame;
            }, "press H late in L1, watch the end and the holster");
        s.Check(Click + 60, "H was pressed and the attack ended", _ => _pressFrame > 0 && _endedFrame > _pressFrame)
            .Check(Click + 60, "never holstered during the attack", _ => !_holsteredMidAttack)
            .Check(Click + 60, "holstered within 1 tick of the attack ending", _ => _holsteredFrame >= _endedFrame && _holsteredFrame - _endedFrame <= 1)
            .Check(Click + 60, "the weapons show stowed", ctx =>
                Player(ctx).Motor.Holstered
                && ctx.Get<Node3D>("Player/Character/WeaponSocket").Transform.IsEqualApprox(HolsterPose.SwordStowed)
                && ctx.Get<Node3D>("Player/Character/ShieldSocket").Transform.IsEqualApprox(HolsterPose.ShieldStowed))
            .End(Click + 60);
    }

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);
}

/// <summary>
/// H pressed 3 ticks before L1 ends, then the menu or console takes input away
/// on the next tick: the buffered H never fires, not behind the menu, not once it closes.
/// </summary>
public sealed class HolsterDroppedWhenInputOffScenario : Scenario
{
    private const int Click = 20;
    private const int OffFrames = 40;

    private int _pressFrame = -1;
    private bool _pressSeen;
    private bool _everHolstered;

    public override string Name => "holster_dropped_when_input_off";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => { DummySetup.MoveAside(ctx); DodgeSetup.Place(ctx, new Vector3(0, 0, 1)); }, "move the dummy aside, place the player")
            .Check(Click - 1, "drawn and standing", ctx => Player(ctx).Motor is { Holstered: false, State: MotorState.Grounded })
            .Tap(Click, InputActions.AttackLeft);
        for (var f = Click + 1; f < Click + 90; f++)
            s.At(f, ctx =>
            {
                var m = Player(ctx).Motor;
                if (_pressFrame < 0 && m.Chain.Attack is { } a && m.Chain.Tick == a.TotalTicks - 5)
                {
                    _pressFrame = ctx.Frame + 1;
                    ctx.SendNextFrame(InputActions.Holster, true);
                }
                else if (_pressFrame >= 0 && ctx.Frame == _pressFrame + 1)
                {
                    _pressSeen = Pi(ctx).Frame.Presses.Any(c => c.Kind == CommandKind.Holster);
                    ctx.SendNextFrame(InputActions.Holster, false);
                    // As the system menu and the dev console do; the next tick reads no input.
                    PlayerInput.SetEnabledInTree(ctx.Tree, false);
                }
                else if (_pressFrame >= 0 && ctx.Frame == _pressFrame + 1 + OffFrames)
                {
                    PlayerInput.SetEnabledInTree(ctx.Tree, true);
                }
                _everHolstered |= m.Holstered;
            }, "press H late in L1, then switch input off and back on");
        s.Check(Click + 90, "H reached gameplay, input went off and came back", ctx => _pressSeen && Pi(ctx).Enabled)
            .Check(Click + 90, "the attack ended", ctx => Player(ctx).Motor.State == MotorState.Grounded)
            .Check(Click + 90, "the buffered H was dropped: never holstered", _ => !_everHolstered)
            .End(Click + 90);
    }

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);

    private static PlayerInput Pi(ScenarioContext ctx) => ctx.Get<PlayerInput>("PlayerInput");
}

/// <summary>
/// Hit-stop while holstered: sprinting with W, an enemy hit freezes the player in place,
/// then flinches them, and after that the player is still holstered and back at the sprint speed.
/// A second hit, with H tapped late in its flinch: the press waits through the flinch
/// and draws on the first free tick after it, not before.
/// </summary>
public sealed class HolsterThroughHitStopScenario : Scenario
{
    private const int HitStop = 10;
    private const int FirstHit = 60;
    private const int SecondHit = 140;
    private const int Last = 200;

    private Hitbox? _enemy;
    private readonly int[] _hitFrame = [-1, -1];
    private readonly int[] _freeFrame = [-1, -1];
    private Vector3 _frozenAt;
    private bool _movedWhileFrozen;
    private bool _holsteredAfterFirst;
    private float _speedAfterFirst;
    private bool _flinchedAfterFirst;
    private int _holsterTapFrame = -1;
    private bool _drawnOnFreeTick;
    private bool _drawnBeforeFreeTick;

    public override string Name => "holster_through_hit_stop";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => { ctx.Scene.AddChild(HolsterSprintDistanceScenario.Track()); DodgeSetup.Place(ctx, HolsterSprintDistanceScenario.TrackStart); },
                "add a long flat track, place the player on it")
            .Tap(10, InputActions.Holster)
            .Check(12, "holstered", ctx => Player(ctx).Motor.Holstered)
            .Press(20, InputActions.MoveForward);
        Hit(s, 0, FirstHit);
        Hit(s, 1, SecondHit);
        for (var f = FirstHit + 1; f <= Last; f++) s.At(f, Watch, "watch the freezes");
        s.Check(Last, "both hits froze the player for the hit-stop", _ =>
                _freeFrame[0] - _hitFrame[0] == HitStop && _freeFrame[1] - _hitFrame[1] == HitStop)
            .Check(Last, "the player didn't move while frozen", _ => !_movedWhileFrozen)
            .Check(Last, "after the first freeze: flinched, then still holstered and back at the sprint speed", ctx =>
                _flinchedAfterFirst && _holsteredAfterFirst && Mathf.Abs(_speedAfterFirst - Player(ctx).SprintSpeed) < 0.01f)
            .Check(Last, "H tapped late in the second flinch drew on its first free tick, not before", _ =>
                _holsterTapFrame > 0 && _drawnOnFreeTick && !_drawnBeforeFreeTick)
            .Release(Last, InputActions.MoveForward)
            .End(Last);
    }

    private void Hit(ScenarioScript s, int index, int frame) => s.At(frame, ctx =>
    {
        var p = Player(ctx).GlobalPosition;
        _enemy?.QueueFree();
        _enemy = HitStopSetup.Strike(ctx, $"scenario_enemy_strike_{index}", HitStopSetup.Flat(p), new Vector3(0, 0, -1f), hitStop: HitStop, team: Team.Enemies);
        _enemy.Activate(1);
    }, $"an enemy hit with hit-stop lands on the sprinting player ({index + 1})");

    private void Watch(ScenarioContext ctx)
    {
        var player = Player(ctx);
        var i = ctx.Frame > SecondHit ? 1 : 0;
        if (_hitFrame[i] < 0)
        {
            if (!player.InHitStop) return;
            _hitFrame[i] = ctx.Frame;
            _frozenAt = player.GlobalPosition;
            return;
        }
        if (_freeFrame[i] < 0)
        {
            if (player.InHitStop)
            {
                _movedWhileFrozen |= !player.GlobalPosition.IsEqualApprox(_frozenAt);
                return;
            }
            _freeFrame[i] = ctx.Frame;
            if (i == 0) _flinchedAfterFirst = player.Motor.State == MotorState.Flinching;
            return;
        }
        if (i == 1)
        {
            var motor = player.Motor;
            if (_holsterTapFrame < 0 && motor.State == MotorState.Flinching && motor.ReactionTick == motor.Reactions.FlinchTicks - 4)
            {
                _holsterTapFrame = ctx.Frame;
                ctx.SendNextFrame(InputActions.Holster, true);
            }
            else if (_holsterTapFrame > 0 && ctx.Frame == _holsterTapFrame + 1)
            {
                ctx.SendNextFrame(InputActions.Holster, false);
            }
            if (_holsterTapFrame > 0 && motor.State == MotorState.Flinching) _drawnBeforeFreeTick |= !motor.Holstered;
            if (_holsterTapFrame > 0 && player.LastEvents.HasFlag(MotorEvents.ReactionEnded)) _drawnOnFreeTick = !motor.Holstered;
        }
        if (i == 0 && ctx.Frame == _freeFrame[i] + 30)
        {
            _holsteredAfterFirst = player.Motor.Holstered;
            _speedAfterFirst = new Vector2(player.Velocity.X, player.Velocity.Z).Length();
        }
    }

    private static PlayerController Player(ScenarioContext ctx) => PlayerMovementScenario.Player(ctx);
}
