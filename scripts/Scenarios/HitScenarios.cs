using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// A scripted hitbox on the training dummy: one activation (live for several
/// ticks over the dummy) gives exactly one resolved hit event with the
/// hitbox as attacker, the attack's damage and the activation's world tick,
/// and the dummy flinches for its flinch ticks, counted on its own clock. A
/// second activation gives a second event. The resolver forgets both
/// activations once the hitbox is off, and the shape is disabled while off.
/// </summary>
public sealed class HitDummyScenario : Scenario
{
    private const int Damage = 17;
    private const int ActiveTicks = 6;
    private const int First = 20;
    private const int Second = 80;
    private const string AttackId = "scenario_strike";

    private readonly List<HitEvent> _events = [];
    private Hitbox? _hitbox;
    private long _firstTick;
    private long _secondTick;
    private long? _flinchOwnTicks;

    public override string Name => "hit_dummy";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, new Vector3(-1.5f, 0, 3));
                SparringSetup.Quiet(ctx);
                _hitbox = new Hitbox
                {
                    Name = "ScenarioStrike", AttackId = AttackId, Damage = Damage, Team = Team.Players,
                    Position = Dummy(ctx).GlobalPosition, StepsItself = true, ShowVolume = true,
                };
                ctx.Scene.AddChild(_hitbox);
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "spawn a hitbox on the dummy, move the player away, listen for hit events")
            .Check(10, "the idle hitbox's shape is disabled", _ => Shape().Disabled && !_hitbox!.IsLive)
            .Check(10, "nothing hit yet, the dummy stands", ctx =>
                _events.Count == 0 && Dummy(ctx) is { HitsTaken: 0, State.State: TargetState.Standing, FlinchTicks: 12 })
            .At(First, _ => { _firstTick = (long)Engine.GetPhysicsFrames(); _hitbox!.Activate(ActiveTicks); }, "first activation")
            .Check(First + 1, "exactly one hit event: hitbox as attacker, the attack's damage, the activation tick", ctx =>
                _events.Count == 1 && _events[0] == Expected(ctx, _firstTick))
            .Check(First + 1, "the dummy took it and flinches", ctx =>
                Dummy(ctx) is { HitsTaken: 1, DamageTaken: Damage, State.State: TargetState.Flinch })
            .Check(First + 1, "the live hitbox's shape is enabled", _ => !Shape().Disabled && _hitbox!.IsLive)
            .Screenshot(First + 2, "dummy_hit")
            .Check(First + ActiveTicks + 2, "the hitbox stayed on the dummy for all its live ticks and hit once", _ =>
                _events.Count == 1 && !_hitbox!.IsActive && Shape().Disabled);

        for (var f = First + 1; f < Second; f++)
            s.At(f, ctx =>
            {
                if (_flinchOwnTicks is null && Dummy(ctx) is { State.State: TargetState.Standing } d)
                    _flinchOwnTicks = d.State.Tick - d.LastHitOwnTick;
            }, "watch for the flinch to end");

        s.Check(Second - 1, "the flinch lasted exactly the dummy's flinch ticks on its own clock", ctx =>
                _flinchOwnTicks == Dummy(ctx).FlinchTicks)
            .Check(Second - 1, "the resolver forgot the first activation", _ => HitPipeline.Instance!.OpenActivations == 0)
            .At(Second, _ => { _secondTick = (long)Engine.GetPhysicsFrames(); _hitbox!.Activate(ActiveTicks); }, "second activation")
            .Check(Second + 1, "a second hit event, for the second activation's tick", ctx =>
                _events.Count == 2 && _events[1] == Expected(ctx, _secondTick))
            .Check(Second + 1, "the dummy took it and flinches again", ctx =>
                Dummy(ctx) is { HitsTaken: 2, DamageTaken: 2 * Damage, State.State: TargetState.Flinch })
            .Check(Second + ActiveTicks + 2, "still two events, both activations forgotten, the player never touched", ctx =>
                _events.Count == 2 && HitPipeline.Instance!.OpenActivations == 0
                && DodgeSetup.Player(ctx) is { HitsTaken: 0, HitsAvoided: 0 })
            .At(Second + ActiveTicks + 3, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
            .End(Second + ActiveTicks + 3);
    }

    private void OnHit(HitEvent hit) => _events.Add(hit);

    private CollisionShape3D Shape() => _hitbox!.GetNode<CollisionShape3D>("Shape");

    private HitEvent Expected(ScenarioContext ctx, long tick)
    {
        var from = _hitbox!.GlobalPosition;
        var to = Dummy(ctx).GlobalPosition;
        // Away from the attacker (the hitbox itself), from the positions the resolver looks up.
        var away = GuardRules.Away(new BodyPose(new System.Numerics.Vector2(from.X, from.Z), _hitbox.GlobalRotation.Y), new System.Numerics.Vector2(to.X, to.Z));
        return new(_hitbox.GetInstanceId(), Dummy(ctx).GetInstanceId(), AttackId, Damage, HitOutcome.Hit, tick,
            new HitReaction(_hitbox.HitStopTicks, _hitbox.KnockbackDistance, _hitbox.KnockbackTicks), StopsAttacker: true, Away: away,
            PoiseDamage: Damage);
    }

    private static TrainingDummy Dummy(ScenarioContext ctx) => ctx.Get<TrainingDummy>("TrainingDummy");
}
