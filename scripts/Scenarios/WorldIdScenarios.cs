using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Hits;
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

    private static PlayerController AddPlayer(DungeonRun run, PlayerController like, string name, long playerId, Vector3 at) =>
        PlayerIdBench.Add(run, like, name, playerId, at);
}

internal static class PlayerIdBench
{
    /// <summary>A body-only player node (no input) with <paramref name="like"/>'s data, added under <paramref name="parent"/> at <paramref name="at"/>.</summary>
    public static PlayerController Add(Node parent, PlayerController like, string name, long playerId, Vector3 at)
    {
        var player = new PlayerController
        {
            Name = name, PlayerId = playerId, CollisionLayer = like.CollisionLayer, CollisionMask = like.CollisionMask,
            DodgeFrames = like.DodgeFrames, Attacks = like.Attacks, GuardFrames = like.GuardFrames, Reactions = like.Reactions,
            ReceivedFreezeBudget = like.ReceivedFreezeBudget, LifeData = like.LifeData, GodMode = true,
        };
        player.AddChild(new CollisionShape3D { Name = "Collision", Shape = like.GetNode<CollisionShape3D>("Collision").Shape, Position = new Vector3(0, 0.9f, 0) });
        parent.AddChild(player);
        player.Teleport(at);
        return player;
    }

    public static string Ids(PlayerController p) => $"{p.Name}: entity {p.EntityId}, life {p.Life.PlayerId}";
}

/// <summary>
/// One id per node: the local player leaves the tree and enters it again, once on its own and once while another node took
/// its <c>PlayerId</c> (it gets an issued id, then takes id 1 back when that node leaves). Its life carries its entity id
/// after every entry, and a death after that counts in the run under that id.
/// </summary>
public sealed class PlayerReentryKeepsOneIdScenario : Scenario
{
    private const int KillAt = 4;
    private const int Last = 8;

    private readonly LifeBench _b = new();
    private Hitbox? _kill;
    private readonly List<string> _entries = [];

    public override string Name => "player_reentry_keeps_one_id";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var player = LifeBench.Player(ctx);
                DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
                _b.Listen(ctx);
                if (RunState.Start(ctx.Tree, WorldClock.Tick) is null) throw new ScenarioFailure("setup: no run started");
                _kill = LifeBench.Strike(ctx, "scenario_reentry_kill", player.Life.MaxHp * 10);
            }, "a run with the local player; a scripted enemy hit of ten times its max HP")
            .At(1, ctx =>
            {
                var player = LifeBench.Player(ctx);
                var parent = player.GetParent();
                parent.RemoveChild(player);
                parent.AddChild(player);
                _entries.Add(PlayerIdBench.Ids(player));
            }, "the player leaves the tree and enters it again")
            .At(2, ctx =>
            {
                var player = LifeBench.Player(ctx);
                var parent = player.GetParent();
                parent.RemoveChild(player);
                var other = PlayerIdBench.Add(parent, player, "Other", 1, LifeBench.TestRoomSpot + new Vector3(4, 0, 0));
                parent.AddChild(player);
                _entries.Add(PlayerIdBench.Ids(player));
                parent.RemoveChild(other);
                other.QueueFree();
                _entries.Add(PlayerIdBench.Ids(player));
            }, "it enters again while another node holds id 1, then that node leaves")
            .At(KillAt, ctx =>
            {
                _b.Observe(ctx);
                LifeBench.HitNow(_kill!, LifeBench.Player(ctx));
            }, "the killing hit")
            .Check(Last, "its life carried its entity id after every entry: 1, issued, 1 again", ctx =>
            {
                ctx.Log(string.Join("; ", _entries));
                var name = LifeBench.Player(ctx).Name;
                return _entries.Count == 3 && _entries[0] == $"{name}: entity 1, life 1" && _entries[2] == $"{name}: entity 1, life 1"
                       && _entries[1].EndsWith(Issued(_entries[1]), System.StringComparison.Ordinal);
            })
            .Check(Last, "the death after the entries counts in the run under the player's entity id", ctx =>
            {
                var player = LifeBench.Player(ctx);
                var stats = RunState.Current?.StatsOf(player.EntityId);
                ctx.Log($"died on frames {string.Join(",", _b.DiedFrames)}, entity {player.EntityId}, run dead {stats?.IsDead}");
                return _b.DiedFrames.Count == 1 && _b.FirstDied == KillAt && stats is { IsDead: true };
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    // "<name>: entity <id>, life <id>" with one issued id in both places.
    private static string Issued(string entry)
    {
        var id = entry.Split("entity ")[1].Split(',')[0];
        return ulong.TryParse(id, out var e) && e >= Combat.Damage.EntityIdAuthority.FirstIssued ? $"entity {id}, life {id}" : "(not an issued id)";
    }
}

/// <summary>
/// A new body added before the old one is freed: player 2's new node enters while the old one still holds id 2 (an issued id
/// for now), and takes id 2 over when the old one leaves, so it is in the run as player 2.
/// </summary>
public sealed class PlayerSwapQueueFreeOrderScenario : Scenario
{
    private PlayerController? _fresh;

    public override string Name => "player_swap_queue_free_order";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            PlayerIdBench.Add(ctx.Scene, player, "Second", 2, LifeBench.TestRoomSpot);
            if (RunState.Start(ctx.Tree, WorldClock.Tick) is not { } run || run.StatsOf(2) is null) throw new ScenarioFailure("setup: no run with player 2");
        }, "a run with the local player and player 2")
        .At(1, ctx =>
        {
            var old = ctx.Get<PlayerController>("Second");
            _fresh = PlayerIdBench.Add(ctx.Scene, DodgeSetup.Player(ctx), "SecondNew", 2, LifeBench.TestRoomSpot);
            old.QueueFree();
        }, "add player 2's new body, then free the old one on the same frame")
        .Check(3, "the new body took id 2: its life, the lookup and the run name it", ctx =>
        {
            var f = _fresh!;
            ctx.Log($"{PlayerIdBench.Ids(f)}, found {Entities.Find(2) == f}, run player {Entities.IsRunPlayer(f)}, in the run {RunState.Current?.StatsOf(f.EntityId) is not null}");
            return f.EntityId == 2 && f.Life.PlayerId == 2 && Entities.Find(2) == f && Entities.IsRunPlayer(f) && RunState.Current?.StatsOf(2) is not null;
        })
        .At(3, _ => RunState.Leave(), "leave the run")
        .End(3);
}

/// <summary>
/// <c>PlayerId</c> outside 1 to 2^62 − 1 warns when the node is ready, and changing it while the node is in the tree warns each
/// time it changes (join code must set it before adding the node).
/// </summary>
public sealed class PlayerIdWarningsScenario : Scenario
{
    private string? _seen;

    public override string Name => "player_id_warnings";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            int Changed() => ctx.WarningsContaining("while in the tree");
            var before = Changed();
            player.PlayerId = 1;
            var same = Changed() - before;
            player.PlayerId = 7;
            player.PlayerId = 1;
            var changed = Changed() - before - same;
            var high = PlayerIdBench.Add(ctx.Scene, player, "High", Combat.Damage.EntityIdAuthority.MaxPlayerId + 1, LifeBench.TestRoomSpot);
            var low = PlayerIdBench.Add(ctx.Scene, player, "Low", 0, LifeBench.TestRoomSpot + new Vector3(2, 0, 0));
            _seen = $"same {same}, changed {changed}, set before entering {Changed() - before - same - changed}, " +
                    $"above {ctx.WarningsContaining("High: PlayerId 4611686018427387904 is above")}, below {ctx.WarningsContaining("Low: PlayerId 0 is below 1")}, " +
                    $"run players {Entities.IsRunPlayer(high)} {Entities.IsRunPlayer(low)} {Entities.IsRunPlayer(player)}";
            high.QueueFree();
            low.QueueFree();
        }, "set the local player's id while in the tree; add nodes with ids above and below the player range")
        .Check(1, "two warnings for the two changes in the tree, none for an unchanged or early id; one each for the ids out of range", ctx =>
        {
            ctx.Log(_seen ?? "none");
            return _seen == "same 0, changed 2, set before entering 0, above 1, below 1, run players False False True";
        })
        .End(1);
}

/// <summary>The boss check's first player leaves out a node that hasn't entered the tree yet (entity id 0).</summary>
public sealed class FirstPlayerSkipsUnenteredScenario : Scenario
{
    private string? _picked;

    public override string Name => "first_player_skips_unentered";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            var unentered = new PlayerController { Name = "Unentered", PlayerId = 1 };
            _picked = $"{Enemy.FirstPlayer([unentered, player])?.Name}, unentered id {unentered.EntityId}";
            unentered.Free();
        }, "pick the first of a node never added (id 0) and the local player")
        .Check(1, "the local player was picked", ctx =>
        {
            ctx.Log(_picked ?? "none");
            return _picked == $"{DodgeSetup.Player(ctx).Name}, unentered id 0";
        })
        .End(1);
}

/// <summary>
/// One world clock on the kill path: a 1 HP grunt whose table always drops a sword is killed by a scripted player hit in the
/// test room. Its drop's landed tick is the killing hit's tick, which is the world tick the hit resolved and landed on.
/// </summary>
public sealed class KillDropLandedOnHitTickScenario : Scenario
{
    private const int Last = 120;
    private static readonly Vector3 Spot = new(4, 0, 6);

    private Enemy? _grunt;
    private Hitbox? _hit;
    private bool _struck;
    private long _hitTick = -1, _clockAtHit = -1, _clockAtLanding = -1;
    private IReadOnlyList<GroundDrop> _landed = [];
    private System.Action<Combat.Damage.HitEvent>? _listener;

    public override string Name => "kill_drop_landed_on_hit_tick";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            player.GodMode = true;
            DodgeSetup.Place(ctx, Spot);
            _grunt = GruntBench.Spawn(ctx, Spot + new Vector3(0, 0, -4f), "Grunt", g => GruntBench.WithKind(g, k => k.MaxHp = 1));
            LootBench.Always(_grunt.Kind!, LootBench.Sword, Rarity.Rare);
            LootBench.Drops.Landed += (enemy, drops) =>
            {
                if (enemy != _grunt) return;
                _landed = drops;
                _clockAtLanding = WorldClock.Tick;
            };
            _listener = hit =>
            {
                if (Entities.Find(hit.TargetId) != _grunt || !hit.Outcome.Lands() || _hitTick >= 0) return;
                _hitTick = hit.Tick;
                _clockAtHit = WorldClock.Tick;
            };
            HitPipeline.Instance!.HitResolved += _listener;
        }, "a 1 HP grunt 4 m away whose table always drops a Rare sword");
        s.At(1, ctx => _hit = GruntBench.ScriptedHitbox(ctx, "scenario_kill_drop", 50), "a scripted player hitbox");
        for (var f = 2; f < Last; f++)
            s.At(f, _ =>
            {
                if (_struck || _grunt is not { } g || g.IsSpawning || g.SpawnGraceTicksLeft > 0) return;
                _struck = true;
                GruntBench.HitNow(_hit!, g);
            }, "hit the grunt once it has spawned");
        s.Check(Last, "the drop landed on the killing hit's tick, the world tick of the hit and of the landing", ctx =>
            {
                ctx.Log($"hit tick {_hitTick}, world tick at the hit {_clockAtHit}, at the landing {_clockAtLanding}, landed {string.Join("; ", _landed.Select(d => $"{LootBench.Text(d)} on {d.LandedTick}"))}");
                return _hitTick >= 0 && _landed.Count == 1 && _landed[0].LandedTick == _hitTick && _clockAtHit == _hitTick && _clockAtLanding == _hitTick;
            })
            .At(Last, _ =>
            {
                if (_listener is not null && HitPipeline.Instance is { } pipeline) pipeline.HitResolved -= _listener;
            }, "stop listening")
            .End(Last);
    }
}
