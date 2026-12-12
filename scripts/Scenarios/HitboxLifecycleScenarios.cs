using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// A hurtbox follows its body within the same physics tick: the player
/// teleported out of a hitbox on the frame it switches on isn't hit, and
/// teleported into one on that frame is.
/// </summary>
public sealed class HurtboxFollowsBodySameTickScenario : Scenario
{
    private static readonly Vector3 Spot = new(0, 0, 1);
    private static readonly Vector3 Away = new(-2.5f, 0, 4.5f);
    private Hitbox? _hitbox;

    public override string Name => "hurtbox_follows_body_same_tick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _hitbox = new Hitbox { Name = "SpotHitbox", Position = Spot, StepsItself = true, ShowVolume = true };
            ctx.Scene.AddChild(_hitbox);
            DodgeSetup.Place(ctx, Spot);
        }, "spawn a hitbox and stand the player in it")
        .Check(20, "the player stands in the spot, untouched", ctx =>
            DodgeSetup.Player(ctx) is { HitsTaken: 0, HitsAvoided: 0 } p && p.GlobalPosition.DistanceTo(Spot) < 0.01f)
        .At(20, ctx => { DodgeSetup.Place(ctx, Away); _hitbox!.Activate(1); }, "teleport the player away and switch the hitbox on, same frame")
        .Check(21, "teleported out on the activation frame: not hit", ctx =>
            DodgeSetup.Player(ctx) is { HitsTaken: 0, HitsAvoided: 0 } p && p.GlobalPosition.DistanceTo(Away) < 0.01f)
        .Check(30, "the player is still away", ctx => DodgeSetup.Player(ctx).GlobalPosition.DistanceTo(Away) < 0.01f)
        .At(30, ctx => { DodgeSetup.Place(ctx, Spot); _hitbox!.Activate(1); }, "teleport the player in and switch the hitbox on, same frame")
        .Check(31, "teleported in on the activation frame: hit once", ctx => DodgeSetup.Player(ctx).HitsTaken == 1)
        .End(32);
}

/// <summary>
/// A hitbox removed from the tree mid-swing and added back comes back off:
/// the target was hit once, nothing more, and no activation stays open.
/// </summary>
public sealed class HitboxReenterTreeScenario : Scenario
{
    private const int Start = 20;
    private Hitbox? _hitbox;

    public override string Name => "hitbox_reenter_tree";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            DodgeSetup.Place(ctx, new Vector3(-1.5f, 0, 3));
            SparringSetup.Quiet(ctx);
            _hitbox = new Hitbox { Name = "ReenterHitbox", Team = Team.Players, Position = Dummy(ctx).GlobalPosition, StepsItself = true };
            ctx.Scene.AddChild(_hitbox);
        }, "spawn a hitbox on the dummy")
        .At(Start, _ => _hitbox!.Activate(20), "swing: live for 20 ticks")
        .Check(Start + 1, "the dummy was hit once", ctx => Dummy(ctx).HitsTaken == 1)
        .At(Start + 2, ctx => ctx.Scene.RemoveChild(_hitbox), "take the hitbox out of the tree mid-swing")
        .At(Start + 4, ctx => ctx.Scene.AddChild(_hitbox), "put it back")
        .Check(Start + 5, "it came back off", _ => !_hitbox!.IsActive && !_hitbox.IsLive)
        .Check(Start + 25, "still one hit, no activation left open", ctx =>
            Dummy(ctx).HitsTaken == 1 && HitPipeline.Instance!.OpenActivations == 0)
        .End(Start + 25);

    private static TrainingDummy Dummy(ScenarioContext ctx) => ctx.Get<TrainingDummy>("TrainingDummy");
}

/// <summary>
/// An owner that steps its hitbox only while <see cref="Hitbox.IsActive"/>
/// leaves nothing behind: once the last live tick is over the shape is
/// disabled and the activation is closed.
/// </summary>
public sealed class HitboxOwnerStopsSteppingScenario : Scenario
{
    private const int Start = 20;
    private const int Live = 3;
    private Hitbox? _hitbox;

    public override string Name => "hitbox_owner_stops_stepping";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                DodgeSetup.Place(ctx, new Vector3(-1.5f, 0, 3));
                SparringSetup.Quiet(ctx);
                _hitbox = new Hitbox { Name = "OwnedHitbox", Team = Team.Players, Position = ctx.Get<TrainingDummy>("TrainingDummy").GlobalPosition };
                ctx.Scene.AddChild(_hitbox);
            }, "spawn an owner-stepped hitbox on the dummy")
            .At(Start, _ => _hitbox!.Activate(Live), "swing: live for 3 owner ticks");
        // The scenario is the owner: it steps before the hitbox's query, and only while IsActive.
        for (var f = Start; f < Start + 10; f++)
            s.At(f, _ => { if (_hitbox!.IsActive) _hitbox.Step(); }, "owner step while active");
        s.Check(Start + 1, "live and hit once", ctx => _hitbox!.IsLive && ctx.Get<TrainingDummy>("TrainingDummy").HitsTaken == 1)
            .Check(Start + Live + 1, "after the last live tick: shape disabled, activation closed", _ =>
                !_hitbox!.IsActive && !_hitbox.IsLive && _hitbox.GetNode<CollisionShape3D>("Shape").Disabled
                && HitPipeline.Instance!.OpenActivations == 0)
            .Check(Start + 10, "still one hit", ctx => ctx.Get<TrainingDummy>("TrainingDummy").HitsTaken == 1)
            .End(Start + 10);
    }
}
