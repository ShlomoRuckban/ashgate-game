using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Players;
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

    /// <summary>Like <see cref="Add"/>, but a full body: it reads the scene's input (so it builds its motor and attacks) and has a hurtbox.</summary>
    public static PlayerController AddFull(Node parent, PlayerController like, string name, long playerId, Vector3 at)
    {
        var player = new PlayerController
        {
            Name = name, PlayerId = playerId, CollisionLayer = like.CollisionLayer, CollisionMask = like.CollisionMask,
            DodgeFrames = like.DodgeFrames, Attacks = like.Attacks, GuardFrames = like.GuardFrames, Reactions = like.Reactions,
            ReceivedFreezeBudget = like.ReceivedFreezeBudget, LifeData = like.LifeData, PlayerInputPath = like.PlayerInputPath,
        };
        player.AddChild(new CollisionShape3D { Name = "Collision", Shape = like.GetNode<CollisionShape3D>("Collision").Shape, Position = new Vector3(0, 0.9f, 0) });
        var likeHurtbox = like.GetNode<Hurtbox>("Hurtbox");
        var hurtbox = new Hurtbox { Name = "Hurtbox", CollisionLayer = likeHurtbox.CollisionLayer, CollisionMask = likeHurtbox.CollisionMask, Monitoring = false };
        hurtbox.AddChild(new CollisionShape3D { Name = "Shape", Shape = likeHurtbox.GetNode<CollisionShape3D>("Shape").Shape, Position = new Vector3(0, 0.9f, 0) });
        player.AddChild(hurtbox);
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

/// <summary><c>PlayerId</c> outside 1 to 2^62 − 1 warns once when the node is ready, and the node is no run player.</summary>
public sealed class PlayerIdWarningsScenario : Scenario
{
    private string? _seen;

    public override string Name => "player_id_warnings";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = DodgeSetup.Player(ctx);
            var high = PlayerIdBench.Add(ctx.Scene, player, "High", Combat.Damage.EntityIdAuthority.MaxPlayerId + 1, LifeBench.TestRoomSpot);
            var low = PlayerIdBench.Add(ctx.Scene, player, "Low", 0, LifeBench.TestRoomSpot + new Vector3(2, 0, 0));
            _seen = $"above {ctx.LoggedContaining("High: PlayerId 4611686018427387904 is above")}, below {ctx.LoggedContaining("Low: PlayerId 0 is below 1")}, " +
                    $"run players {Entities.IsRunPlayer(high)} {Entities.IsRunPlayer(low)} {Entities.IsRunPlayer(player)}";
            high.QueueFree();
            low.QueueFree();
        }, "add nodes with ids above and below the player range")
        .Check(1, "one warning each for the ids out of range; neither node is a run player", ctx =>
        {
            ctx.Log(_seen ?? "none");
            return _seen == "above 1, below 1, run players False False True";
        })
        .End(1);
}

/// <summary>
/// A <c>PlayerId</c> change while the node is in the tree is refused with a warning: the local player keeps id 1, a body
/// added with id 1 waits under an issued id, and an enemy hit on the local player lands on it alone.
/// </summary>
public sealed class PlayerIdChangeInTreeKeepsOneHolderScenario : Scenario
{
    private const int HitAt = 2;
    private const int Damage = 10;

    private Hitbox? _strike;
    private PlayerController? _other;
    private int _hpBefore, _otherHpBefore;
    private string? _change;

    public override string Name => "player_id_change_in_tree_keeps_one_holder";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LifeBench.Player(ctx);
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            player.PlayerId = 2;
            _change = $"id {player.PlayerId}, entity {player.EntityId}, warnings {ctx.LoggedContaining("PlayerId can't change from 1 to 2 while in the tree")}";
            _other = PlayerIdBench.Add(ctx.Scene, player, "Other", 1, LifeBench.TestRoomSpot + new Vector3(4, 0, 0));
            _strike = LifeBench.Strike(ctx, "scenario_holder_strike", Damage);
        }, "set the local player's PlayerId to 2 in the tree; add a body with id 1")
        .At(HitAt, ctx =>
        {
            var player = LifeBench.Player(ctx);
            _hpBefore = player.Life.Hp;
            _otherHpBefore = _other!.Life.Hp;
            LifeBench.HitNow(_strike!, player);
        }, "a scripted enemy hit on the local player")
        .Check(HitAt + 2, "the change was refused once, one node holds entity id 1, and the hit took HP from the local player alone", ctx =>
        {
            var player = LifeBench.Player(ctx);
            var holders = ctx.Tree.GetNodesInGroup(PlayerController.Group).OfType<PlayerController>().Count(p => p.EntityId == 1);
            ctx.Log($"{_change}; holders of 1: {holders}; local HP {_hpBefore} -> {player.Life.Hp}, other HP {_otherHpBefore} -> {_other!.Life.Hp}, other entity {_other.EntityId}");
            return _change == "id 1, entity 1, warnings 1" && holders == 1 && player.Life.Hp == _hpBefore - Damage && _other.Life.Hp == _otherHpBefore
                   && _other.EntityId >= EntityIdAuthority.FirstIssued;
        })
        .End(HitAt + 2);
}

/// <summary>
/// Player 2's new body (with its own combo tracker) is added while the old body holds id 2, then the old one is freed: the
/// new body takes id 2 over, its three hits make combo 3, and the run's max combo for player 2 is 3.
/// </summary>
public sealed class PlayerSwapKeepsComboScenario : Scenario
{
    private const int Last = 400;

    private int _startFrame = -1;
    private PlayerController? _fresh;
    private ComboTracker? _combo;
    private string? _seen;

    public override string Name => "player_swap_keeps_combo";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            PlayerIdBench.Add(run, ResultsBench.Player(run), "Second", 2, new Vector3(0, 0, 20));
        }, "player 2's body far from the start");
        s.Press(1, InputActions.MoveForward);
        for (var f = 2; f < Last; f++) s.At(f, Step, "start the run, swap player 2's body, land three hits");
        s.Check(Last, "the new body took id 2 and kept counting: combo 3 and the run's max combo for player 2 is 3", ctx =>
            {
                ctx.Log(_seen ?? $"run started on frame {_startFrame}");
                return _seen == "entity 2, combo 3, run max 3";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_startFrame < 0)
        {
            if (!run.Flow.Started) return;
            _startFrame = ctx.Frame;
            ctx.SendNextFrame(InputActions.MoveForward, false);
            if (run.Run?.StatsOf(2) is null) ScenarioContext.Fail("setup: the run has no player 2");
            var old = run.GetNode<PlayerController>("Second");
            _fresh = PlayerIdBench.AddFull(run, ResultsBench.Player(run), "SecondNew", 2, new Vector3(0, 0, 20));
            _combo = new ComboTracker { Name = "SecondCombo", PlayerPath = _fresh.GetPath() };
            run.AddChild(_combo);
            old.QueueFree();
            return;
        }
        if (ctx.Frame == _startFrame + 2)
        {
            var target = EntityIdAuthority.FirstIssued + 1_000_000;
            for (var i = 0; i < 3; i++)
                _combo!.Counter.Register(new HitEvent(_fresh!.EntityId, target, "scenario_hit", 1, HitOutcome.Hit, WorldClock.Tick), _combo.PlayerTick);
        }
        if (ctx.Frame == _startFrame + 4)
            _seen = $"entity {_fresh!.EntityId}, combo {_combo!.Max}, run max {run.Run?.StatsOf(2)?.MaxCombo}";
    }
}

/// <summary>
/// Player 2 (one revive per run) dies, and a new body takes its place by the free-first swap: it is dead too. Revived, then
/// killed again, player 2 is out in the run.
/// </summary>
public sealed class PlayerSwapKeepsRunDeathScenario : Scenario
{
    private const int Last = 200;
    private static readonly Vector3 Spot = LifeBench.TestRoomSpot + new Vector3(5, 0, 0);

    private Hitbox? _strike;
    private PlayerController? _fresh;
    private string? _afterSwap;
    private bool _revived;
    private int _secondHitAt = -1;

    public override string Name => "player_swap_keeps_run_death";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var player = LifeBench.Player(ctx);
                DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
                var second = PlayerIdBench.AddFull(ctx.Scene, player, "Second", 2, Spot);
                RunState.Start(WorldClock.Tick, [1, 2], 1);
                _strike = LifeBench.Strike(ctx, "scenario_swap_kill", second.Life.MaxHp * 10);
            }, "a run with players 1 and 2 and one revive each; a scripted enemy hit of ten times player 2's max HP")
            .At(2, ctx => LifeBench.HitNow(_strike!, ctx.Get<PlayerController>("Second")), "kill player 2")
            .At(3, ctx =>
            {
                var old = ctx.Get<PlayerController>("Second");
                if (RunState.Current?.StatsOf(2) is not { IsDead: true }) ScenarioContext.Fail("setup: player 2 isn't dead in the run");
                ctx.Scene.RemoveChild(old);
                old.QueueFree();
                _fresh = PlayerIdBench.AddFull(ctx.Scene, LifeBench.Player(ctx), "SecondNew", 2, Spot);
            }, "free the old body, then add player 2's new one")
            .At(5, _ =>
            {
                _afterSwap = $"entity {_fresh!.EntityId}, living {_fresh.Life.IsLiving}, can revive {_fresh.Life.CanRevive}, hp {_fresh.Life.Hp}, deaths {_fresh.Deaths}";
                _revived = _fresh.Revive();
            }, "look at the new body, then revive it");
        for (var f = 6; f < Last; f++)
            s.At(f, ctx =>
            {
                if (_secondHitAt >= 0 || _fresh is not { } p || !p.Life.IsLiving || p.Life.IsInvulnerable) return;
                _secondHitAt = ctx.Frame;
                LifeBench.HitNow(_strike!, p);
            }, "kill it again once the revive's window is over");
        s.Check(Last, "the new body was dead like player 2; after a revive and a second death player 2 is out", ctx =>
            {
                var stats = RunState.Current?.StatsOf(2);
                ctx.Log($"{_afterSwap}; revived {_revived}; second hit on frame {_secondHitAt}; state {_fresh?.Life.State}, run out {stats?.IsOut}");
                return _afterSwap == "entity 2, living False, can revive True, hp 0, deaths 1" && _revived && _secondHitAt > 0
                       && _fresh!.Life.State == LifeState.Out && stats is { IsOut: true };
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }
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

/// <summary>
/// A takeover into a player the run counts out (no revives): player 2's new body waits under an issued id while the old one
/// holds id 2, the old one is killed (out in the run), then freed, and the new body takes id 2 over. It ends out, with one
/// death and one "out" whatever it was before.
/// </summary>
public abstract class PlayerTakeoverIntoOutScenario : Scenario
{
    private const int Last = 10;
    private static readonly Vector3 OldSpot = LifeBench.TestRoomSpot + new Vector3(5, 0, 0);
    private static readonly Vector3 NewSpot = LifeBench.TestRoomSpot + new Vector3(-5, 0, 0);

    private Hitbox? _killOld, _killNew;
    private PlayerController? _fresh;
    private int _died, _wentOut;
    private string? _beforeTakeover;

    /// <summary>Whether the new body is killed (under its issued id) before it takes the id over.</summary>
    protected abstract bool NewBodyDeadFirst { get; }

    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LifeBench.Player(ctx);
            DodgeSetup.Place(ctx, LifeBench.TestRoomSpot);
            var old = PlayerIdBench.AddFull(ctx.Scene, player, "Second", 2, OldSpot);
            RunState.Start(WorldClock.Tick, [1, 2], 0);
            _fresh = PlayerIdBench.AddFull(ctx.Scene, player, "SecondNew", 2, NewSpot);
            _fresh.Died += () => _died++;
            _fresh.WentOut += () => _wentOut++;
            if (_fresh.EntityId < EntityIdAuthority.FirstIssued) ScenarioContext.Fail("setup: the new body didn't wait under an issued id");
            _killOld = LifeBench.Strike(ctx, "scenario_takeover_kill_old", old.Life.MaxHp * 10);
            _killNew = LifeBench.Strike(ctx, "scenario_takeover_kill_new", _fresh.Life.MaxHp * 10);
        }, "a run with players 1 and 2 and no revives; player 2's new body waits beside the old one")
        .At(2, _ =>
        {
            if (NewBodyDeadFirst) LifeBench.HitNow(_killNew!, _fresh!);
        }, "kill the waiting new body (it isn't in the run, so it can be revived)")
        .At(4, ctx => LifeBench.HitNow(_killOld!, ctx.Get<PlayerController>("Second")), "kill the old body: player 2 is out in the run")
        .At(6, ctx =>
        {
            var old = ctx.Get<PlayerController>("Second");
            if (RunState.Current?.StatsOf(2) is not { IsOut: true }) ScenarioContext.Fail("setup: player 2 isn't out in the run");
            _beforeTakeover = $"state {_fresh!.Life.State}, deaths {_fresh.Deaths}";
            ctx.Scene.RemoveChild(old);
            old.QueueFree();
        }, "free the old body: the new one takes id 2 over")
        .Check(Last, "the new body holds id 2 and is out, with one death and one \"out\"", ctx =>
        {
            var f = _fresh!;
            var seen = $"entity {f.EntityId}, state {f.Life.State}, deaths {f.Deaths}, died {_died}, went out {_wentOut}";
            ctx.Log($"before the takeover {_beforeTakeover}; after {seen}");
            var before = NewBodyDeadFirst ? "state Dead, deaths 1" : "state Living, deaths 0";
            return _beforeTakeover == before && seen == "entity 2, state Out, deaths 1, died 1, went out 1";
        })
        .At(Last, _ => RunState.Leave(), "leave the run")
        .End(Last);
}

/// <summary>The new body died under its issued id before the takeover: it only goes out.</summary>
public sealed class PlayerTakeoverDeadIntoOutGoesOutOnceScenario : PlayerTakeoverIntoOutScenario
{
    public override string Name => "player_takeover_dead_into_out_goes_out_once";
    protected override bool NewBodyDeadFirst => true;
}

/// <summary>The new body is living at the takeover: it dies once and goes out.</summary>
public sealed class PlayerTakeoverLivingIntoOutDiesOnceScenario : PlayerTakeoverIntoOutScenario
{
    public override string Name => "player_takeover_living_into_out_dies_once";
    protected override bool NewBodyDeadFirst => false;
}
