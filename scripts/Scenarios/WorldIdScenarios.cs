using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.World;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// One world clock: in the test room the player throws a sword at their feet and presses R on the same tick. The drop is
/// picked up on the tick it landed: its landed tick, the claim's tick and the world tick the step saw are one number.
/// </summary>
public sealed class GroundDropLandedOnClaimTickScenario : Scenario
{
    private const int Throw = 5;

    private GroundDrop? _drop;
    private long _stepTick = -1;
    private string? _claim;

    public override string Name => "ground_drop_landed_on_claim_tick";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            player.GodMode = true;
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            GearBench.Give(GearBench.Items(player), LootBench.Sword);
            LootBench.Drops.Claimed += outcomes =>
                _claim ??= $"tick {LootBench.Drops.LastClaimTick}: {string.Join(", ", outcomes.Select(LootBench.Text))}";
        }, "the player on an open spot of the test room with one sword")
        .At(Throw, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            _stepTick = WorldClock.Tick;
            var slot = GearBench.Items(player).Inventory.Slots.ToList().FindIndex(i => i is not null);
            if (LootBench.Drops.Throw(player, slot, 1, out var drop) != ItemRefusal.None || drop is null) throw new ScenarioFailure("setup: the throw was refused");
            _drop = drop;
        }, "throw the sword at the player's feet")
        .Tap(Throw, InputActions.PickUp)
        .Check(Throw + 2, "the drop was picked up on the tick it landed: landed tick == claim tick == the step's world tick", ctx =>
        {
            ctx.Log($"step tick {_stepTick}, landed tick {_drop?.LandedTick}, first claim {_claim ?? "none"}");
            return _drop is { } d && d.LandedTick == _stepTick && _claim == $"tick {_stepTick}: Took #{d.Id} x1";
        })
        .End(Throw + 2);
}

/// <summary>
/// One player id: a dungeon run with the local player (id 1), a second player (id 2) and a third node that also says id 1.
/// The third node logs one warning, also after it leaves and enters the tree again, and is left out of the run. Right after
/// the start, player 2's node is freed and a new node with id 2 takes its place (as a new scene or a rejoin gives a player a
/// new node). The run is cleared at grade S for both players: each gets its kill and run EXP once, its grade, and its chests,
/// keyed by its player id, so player 2's new node gets what its old one earned.
/// </summary>
public sealed class RunRewardsFollowPlayerIdScenario : Scenario
{
    private const int Last = 600;
    private const string SecondName = "Second";
    private const string ShadowName = "Shadow";

    private readonly ChestRun _r = new();
    private long _exp1Before, _exp2Before;
    private string? _shadow;
    private string? _swap;
    private string? _result;
    private int _warningsAfterReentry = -1;

    public override string Name => "run_rewards_follow_player_id";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            var player = ResultsBench.Player(run);
            var warnings = Entities.SharedPlayerIdWarnings;
            AddPlayer(run, player, SecondName, 2, new Vector3(0, 0, 20));
            AddPlayer(run, player, ShadowName, 1, new Vector3(3, 0, 20));
            _shadow = $"warnings {Entities.SharedPlayerIdWarnings - warnings}";
            _exp1Before = SkillSession.For(1).Level.TotalExp;
            _exp2Before = SkillSession.For(2).Level.TotalExp;
            _r.Attach(ctx, run);
        }, "a second player (id 2) and a shadow node (id 1 again) far from the start; W held");
        s.At(1, ctx =>
        {
            var run = DungeonBench.Run(ctx);
            var shadow = run.GetNode<PlayerController>(ShadowName);
            var warnings = Entities.SharedPlayerIdWarnings;
            run.RemoveChild(shadow);
            run.AddChild(shadow);
            _warningsAfterReentry = Entities.SharedPlayerIdWarnings - warnings;
        }, "the shadow node leaves the tree and enters it again");
        for (var f = 2; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the shadow node logged one warning, none again on entering the tree again, and was left out of the run", ctx =>
            {
                ctx.Log($"{_shadow}; again {_warningsAfterReentry}");
                return _shadow == "warnings 1, entity id issued True, in the run False, run players 1,2" && _warningsAfterReentry == 0;
            })
            .Check(Last, "player 2's new node took the old one's place in the run under id 2", ctx =>
            {
                ctx.Log(_swap ?? "no swap");
                return _swap == "new node entity id 2, in the run True";
            })
            .Check(Last, "each player got its kill and run EXP once, grade S and the S chest count, keyed by its player id", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                ctx.Log(_result ?? "no claim");
                var chests = run.Grades.RewardS.Chests;
                return _result == $"1: grade S, exp once True, chests {chests} pending {chests}; 2: grade S, exp once True, chests {chests} pending {chests}";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        if (ctx.Scene is not DungeonRun run) return;
        if (_r.StartFrame >= 0 && ctx.Frame == _r.StartFrame + 1) SwapSecond(run);
        if (_r.StartFrame >= 0 && ctx.Frame == _r.StartFrame + 2)
        {
            // Player 2's combo max at the S limit too, so both clear at grade S.
            var combo = (int)System.Math.Ceiling(run.Grades.MaxCombo.S);
            if (run.Run is not { } tracker || !tracker.RecordMaxCombo(run.GetNode<PlayerController>(SecondName).EntityId, combo, ChestRun.Tick))
                ScenarioContext.Fail($"the run refused player 2's combo max {combo}");
        }
        _r.Step(ctx);
        if (_r.StartFrame >= 0 && _shadow?.Contains("entity id") == false)
        {
            var shadow = run.GetNode<PlayerController>(ShadowName);
            var players = string.Join(",", run.Run?.Players.Select(p => p.PlayerId) ?? []);
            _shadow += $", entity id issued {!Combat.Damage.EntityIdAuthority.IsPlayer(shadow.EntityId)}, in the run {run.Run?.StatsOf(shadow.EntityId) is not null}, run players {players}";
        }
        if (_result is null && run.ChestsClaimedOnTick >= 0)
            _result = $"1: {Rewards(run, ResultsBench.Player(run), _exp1Before)}; 2: {Rewards(run, run.GetNode<PlayerController>(SecondName), _exp2Before)}";
    }

    private void SwapSecond(DungeonRun run)
    {
        var old = run.GetNode<PlayerController>(SecondName);
        var at = old.GlobalPosition;
        run.RemoveChild(old);
        old.QueueFree();
        var fresh = AddPlayer(run, ResultsBench.Player(run), SecondName, 2, at);
        _swap = $"new node entity id {fresh.EntityId}, in the run {run.Run?.StatsOf(fresh.EntityId) is not null}";
    }

    private static string Rewards(DungeonRun run, PlayerController player, long expBefore)
    {
        var kill = run.KillExpOf(player);
        var runExp = run.RunExpOf(player) ?? 0;
        var total = SkillSession.For(player.PlayerId).Level.TotalExp;
        var once = kill > 0 && runExp > 0 && total == expBefore + kill + runExp;
        var claimed = run.Chests?.ClaimedChests(player.PlayerId)?.Count ?? -1;
        var pending = GearBench.Items(player).PendingChests.Chests.Count;
        return $"grade {run.FinalGrade(player)?.Overall.ToString() ?? "none"}, exp once {once}, chests {claimed} pending {pending}";
    }

    private static PlayerController AddPlayer(DungeonRun run, PlayerController like, string name, long playerId, Vector3 at)
    {
        var player = new PlayerController
        {
            Name = name, PlayerId = playerId, CollisionLayer = like.CollisionLayer, CollisionMask = like.CollisionMask,
            DodgeFrames = like.DodgeFrames, Attacks = like.Attacks, GuardFrames = like.GuardFrames, Reactions = like.Reactions,
            ReceivedFreezeBudget = like.ReceivedFreezeBudget, LifeData = like.LifeData, GodMode = true,
        };
        player.AddChild(new CollisionShape3D { Name = "Collision", Shape = like.GetNode<CollisionShape3D>("Collision").Shape, Position = new Vector3(0, 0.9f, 0) });
        run.AddChild(player);
        player.Teleport(at);
        return player;
    }
}
