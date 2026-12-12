using Ashgate.Characters;
using Ashgate.Combat.Movement;
using Ashgate.Controls;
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
    private static readonly Vector3 TrackStart = new(100, 0, 25);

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
    private static StaticBody3D Track()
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
