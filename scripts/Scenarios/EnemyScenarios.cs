using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the enemy base scenarios, in the open south-east part of the test room.</summary>
internal static class EnemySetup
{
    public const string Scene = "res://scenes/enemies/BasicEnemy.tscn";

    /// <summary>Two enemy capsule radii: the closest two enemy centres get.</summary>
    public const float ContactDistance = 0.35f + 0.35f;

    /// <summary>Open floor, clear of the dummy, the post, the pillars and the practice strip.</summary>
    public static readonly Vector3 Spot = new(3f, 0f, 4f);

    /// <summary>Spawns the basic enemy at <paramref name="position"/>; <paramref name="configure"/> sets its exports before it is ready.</summary>
    public static Enemy Spawn(ScenarioContext ctx, Vector3 position, string name, Action<Enemy>? configure = null)
    {
        if (GD.Load<PackedScene>(Scene)?.Instantiate() is not Enemy enemy) throw new ScenarioFailure($"{Scene} is not an Enemy scene");
        enemy.Name = name;
        configure?.Invoke(enemy);
        ctx.Scene.AddChild(enemy);
        enemy.Teleport(position);
        return enemy;
    }

    /// <summary>A scripted hitbox standing on <paramref name="enemy"/>; with <paramref name="byPlayer"/> its hits count as the player's (combo).</summary>
    public static Hitbox HitboxOn(ScenarioContext ctx, Enemy enemy, string attackId, int damage, bool byPlayer = false, AttackKind kind = AttackKind.Basic)
    {
        var hitbox = new Hitbox
        {
            Name = attackId, AttackId = attackId, Damage = damage, Team = Team.Players, Kind = kind,
            Position = enemy.GlobalPosition, StepsItself = true,
            Attacker = byPlayer ? DodgeSetup.Player(ctx) : null,
        };
        ctx.Scene.AddChild(hitbox);
        return hitbox;
    }

    public static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    /// <summary>Moves the player and the room's sparring post out of the way and stops the post's cycle.</summary>
    public static void ClearRoom(ScenarioContext ctx, Vector3 playerAt)
    {
        SparringSetup.Quiet(ctx);
        DodgeSetup.Place(ctx, playerAt);
        // Looking past the player's left shoulder, so screenshots show the enemy beside the player.
        PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(25), Mathf.DegToRad(-20));
    }
}

/// <summary>
/// A spawned enemy is passed over by a hitbox live through its whole spawn-in (no event), shows the spawn
/// effect for exactly its spawn-in ticks, and takes that same activation's hit on the very tick it stands.
/// A second activation hits it again. Its HP bar is hidden at full HP until the first hit, then shows the HP left.
/// </summary>
public sealed class EnemySpawnInScenario : Scenario
{
    private const int Damage = 17;
    private const int SpawnAt = 1;
    private const int ActivateAt = 5;
    private const int Second = 90;
    private const int Last = 110;

    private readonly List<HitEvent> _events = [];
    private Enemy? _enemy;
    private Hitbox? _hitbox;
    private int _ringFrames;
    private int _spawningFrames;
    private int _passedOverBefore;
    private string? _mismatch;

    public override string Name => "enemy_spawn_in";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 3f));
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "player 3 m south of the spot, facing it; listen for hit events")
            .At(SpawnAt, ctx =>
            {
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "SpawnEnemy");
                _hitbox = EnemySetup.HitboxOn(ctx, _enemy, "scenario_enemy_strike", Damage);
                _passedOverBefore = HitPipeline.Instance!.PassedOverCount;
            }, "spawn an enemy and a hitbox on it")
            .Check(SpawnAt, "it starts spawning in with the default 45 ticks, the spawn ring shown, the model under the floor and no HP bar", _ =>
                _enemy is { IsSpawning: true, SpawnInTicks: 45, SpawnEffect.Visible: true, Model.Position.Y: < -1f, HpBar.Visible: false })
            .At(ActivateAt, _ => _hitbox!.Activate(Last), "one long activation, live through the spawn-in and beyond");

        for (var f = SpawnAt + 1; f <= Second; f++)
            s.At(f, ctx =>
            {
                var e = _enemy!;
                if (e.IsSpawning) _spawningFrames++;
                if (e.SpawnEffect!.Visible) _ringFrames++;
                if (e.SpawnEffect.Visible != e.IsSpawning) _mismatch ??= $"frame {ctx.Frame}: ring {e.SpawnEffect.Visible}, spawning {e.IsSpawning}";
                if (e.IsSpawning && _events.Count > 0) _mismatch ??= $"frame {ctx.Frame}: hit while spawning";
                if (!e.IsSpawning && e.Model!.Position.Y != 0f) _mismatch ??= $"frame {ctx.Frame}: model still sunk after spawn-in";
                if (ctx.Frame == 25) ctx.Screenshot("spawning");
            }, "watch the spawn-in");

        s.Check(ActivateAt + 20, "while spawning, the live hitbox's claims are passed over: no event, no HP lost", _ =>
                _events.Count == 0 && _enemy!.Health.Hp == _enemy.MaxHp && HitPipeline.Instance!.PassedOverCount > _passedOverBefore)
            .Check(Second, "the spawn ring showed exactly while spawning, for the spawn-in ticks", ctx =>
            {
                ctx.Log($"ring frames {_ringFrames}, spawning frames {_spawningFrames}, mismatch {_mismatch ?? "none"}");
                return _mismatch is null && _ringFrames == 45 && _spawningFrames == 45;
            })
            .Check(Second, "the same activation hit it once, on the very own tick it stood", _ =>
                _events.Count == 1 && _enemy is { HitsTaken: 1, LastHitOwnTick: 45, IsDead: false } e && e.Health.Hp == e.MaxHp - Damage)
            .Check(Second, "after the first hit the HP bar shows the HP left", _ =>
                _enemy is { HpBar.Visible: true } e && Mathf.IsEqualApprox(e.HpBarFill, (e.MaxHp - Damage) / (float)e.MaxHp))
            .Screenshot(Second, "hp_bar")
            .At(Second, _ => _hitbox!.Activate(3), "a second activation")
            .Check(Second + 2, "it takes the second hit", _ => _events.Count == 2 && _enemy is { HitsTaken: 2, State.State: TargetState.Flinch })
            .At(Last, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
            .End(Last);
    }

    private void OnHit(HitEvent hit)
    {
        if (_enemy is not null && GodotObject.IsInstanceValid(_enemy) && hit.TargetId == _enemy.GetInstanceId()) _events.Add(hit);
    }
}

/// <summary>
/// The player's hits take an enemy's HP to 0: it dies on that tick with one <c>Died</c> event, its body and
/// hurtbox leave their collision layers at once, a later activation passes over it, the combo stops rising,
/// the player walks through where it lies, and it is removed after the despawn time, faded out.
/// </summary>
public sealed class EnemyDeathScenario : Scenario
{
    private const int MaxHp = 30;
    private const int Damage = 17;
    private const int DespawnTicks = 60;
    private const int FadeTicks = 20;
    private const int FirstHit = 10;
    private const int KillHit = 30;
    private const int AfterDeath = 36;
    private const int WalkFrom = 40;
    private const int WalkUntil = 82;
    private const int Last = KillHit + DespawnTicks + 5;

    private readonly List<HitEvent> _events = [];
    private readonly List<(Enemy Enemy, long Tick)> _deaths = [];
    private Enemy? _enemy;
    private Hitbox? _hitbox;
    private long _killTick;
    private Vector3 _bodyAt;
    private float _closest = float.MaxValue;
    private float _minPlayerZ = float.MaxValue;
    private ulong _enemyId;
    private int _removedFrame = -1;
    private bool _fadedBeforeRemoval;

    public override string Name => "enemy_death";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 2.5f));
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "DyingEnemy", e =>
                {
                    e.MaxHp = MaxHp;
                    e.SpawnInTicks = 0;
                    e.DespawnTicks = DespawnTicks;
                    e.FadeTicks = FadeTicks;
                });
                _enemyId = _enemy.GetInstanceId();
                _enemy.Died += (e, tick) => _deaths.Add((e, tick));
                _hitbox = EnemySetup.HitboxOn(ctx, _enemy, "scenario_enemy_kill", Damage, byPlayer: true);
                HitPipeline.Instance!.HitResolved += OnHit;
            }, "a 30 HP enemy with no spawn-in, the player 2.5 m south of it, a hitbox of the player's on it")
            .Check(FirstHit - 1, "it stands on the enemies layer, colliding with world, player, blockers and enemies", _ =>
                _enemy is { State.State: TargetState.Standing, CollisionLayer: Enemy.EnemiesLayer, CollisionMask: Enemy.BodyMask }
                && _enemy.Hurtbox!.CollisionLayer == HitLayers.Hurtboxes)
            .At(FirstHit, _ => _hitbox!.Activate(3), "first hit")
            .Check(FirstHit + 1, "17 damage, alive, combo 1", ctx =>
                _events.Count == 1 && _enemy is { IsDead: false, Health.Hp: MaxHp - Damage } && Combo(ctx).Count == 1 && _deaths.Count == 0)
            .At(KillHit, _ => { _killTick = (long)Engine.GetPhysicsFrames(); _hitbox!.Activate(3); }, "second hit: lethal")
            .Check(KillHit + 1, "it died on that tick with exactly one Died event carrying the enemy and the world tick", _ =>
                _deaths.Count == 1 && _deaths[0].Enemy == _enemy && _deaths[0].Tick == _killTick
                && _enemy is { IsDead: true, State.State: TargetState.Dead, Health.Hp: 0 } && _enemy.DiedAtTick == _killTick)
            .Check(KillHit + 1, "the killing hit dealt only the 13 HP left and counted for the combo", ctx =>
                _events.Count == 2 && _events[1].Damage == MaxHp - Damage && Combo(ctx).Count == 2)
            .Check(KillHit + 1, "on that tick the body left every collision layer, kept only the world in its mask, and the hurtbox left its layer", _ =>
                _enemy is { CollisionLayer: 0u, CollisionMask: Enemy.DeadBodyMask, HpBar.Visible: false } && _enemy.Hurtbox!.CollisionLayer == 0u)
            .Screenshot(KillHit + 3, "dead")
            .At(KillHit + 3, _ => _hitbox!.Activate(3), "a third activation over the body")
            .Check(AfterDeath, "the attack passed over it: no new event, no new hit, the combo didn't rise, still one Died", ctx =>
                _events.Count == 2 && _enemy is { HitsTaken: 2 } && Combo(ctx).Count == 2 && _deaths.Count == 1)
            .At(AfterDeath, _ => _bodyAt = _enemy!.GlobalPosition, "remember where the body lies")
            .Check(AfterDeath, "the body lies on the floor", _ => _enemy!.IsOnFloor() && Mathf.Abs(_bodyAt.Y) < 0.02f)
            .At(WalkFrom - 2, ctx => PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15)), "camera facing -Z, so W walks at the body")
            .Press(WalkFrom, InputActions.MoveForward);

        for (var f = WalkFrom + 1; f <= WalkUntil; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                _closest = Mathf.Min(_closest, EnemySetup.FlatDistance(p, _bodyAt));
                _minPlayerZ = Mathf.Min(_minPlayerZ, p.Z);
            }, "watch the walk");

        s.Release(WalkUntil, InputActions.MoveForward)
            .Check(WalkUntil, "the player walked straight through where it lies, and the body didn't move", _ =>
            {
                GD.Print($"[scenario] closest {_closest}, min z {_minPlayerZ}, body {_bodyAt} now {_enemy!.GlobalPosition}");
                return _closest < 0.1f && _minPlayerZ < _bodyAt.Z - 1f && _enemy.GlobalPosition.IsEqualApprox(_bodyAt);
            })
            .At(WalkUntil + 1, ctx =>
            {
                DodgeSetup.Place(ctx, _bodyAt + new Vector3(1.2f, 0f, 3f));
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-30));
            }, "player 3 m from the body, the camera looking at it past the player")
            .Check(KillHit + DespawnTicks - 6, "it is fading out", _ => _enemy!.Fade is > 0.3f and < 0.8f)
            .Screenshot(KillHit + DespawnTicks - 6, "fading");

        for (var f = WalkUntil + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                if (_removedFrame >= 0) return;
                if (!GodotObject.IsInstanceIdValid(_enemyId))
                {
                    _removedFrame = ctx.Frame;
                    return;
                }
                if (_enemy!.Fade > 0.9f) _fadedBeforeRemoval = true;
            }, "watch for the removal");

        s.Check(Last, "it faded out and was removed after the despawn time (the tick after the killing hit's own tick + 60)", ctx =>
            {
                ctx.Log($"removed seen on frame {_removedFrame}, faded {_fadedBeforeRemoval}");
                return _fadedBeforeRemoval && _removedFrame == KillHit + DespawnTicks + 1 && _deaths.Count == 1;
            })
            .At(Last, _ => HitPipeline.Instance!.HitResolved -= OnHit, "stop listening")
            .End(Last);
    }

    private static ComboTracker Combo(ScenarioContext ctx) => ctx.Get<ComboTracker>("ComboTracker");

    private void OnHit(HitEvent hit)
    {
        if (hit.TargetId == _enemyId) _events.Add(hit);
    }
}

/// <summary>
/// An enemy launched and killed in the air keeps the killing blow's pop, falls to the floor as a dead body
/// (it doesn't land downed) and only starts to fade once it lies there; then it is removed.
/// </summary>
public sealed class EnemyAirDeathScenario : Scenario
{
    private const int MaxHp = 30;
    private const int LaunchAt = 10;
    private const int KillAt = 22;
    private const int Last = 160;

    private Enemy? _enemy;
    private Hitbox? _launcher;
    private Hitbox? _air;
    private ulong _enemyId;
    private float _heightAtDeath = -1f;
    private int _landedFrame = -1;
    private int _firstFadeFrame = -1;
    private int _removedFrame = -1;
    private string? _problem;

    public override string Name => "enemy_air_death";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 3f));
                PlayerMovementScenario.Camera(ctx).SetLook(Mathf.DegToRad(80), Mathf.DegToRad(-10));
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "AirEnemy", e =>
                {
                    e.MaxHp = MaxHp;
                    e.SpawnInTicks = 0;
                    // The whole despawn time is fade time, so a fade that didn't wait for the floor would start in the air.
                    e.DespawnTicks = 30;
                    e.FadeTicks = 30;
                });
                _enemyId = _enemy.GetInstanceId();
                _launcher = EnemySetup.HitboxOn(ctx, _enemy, "scenario_enemy_launch", 10, kind: AttackKind.Launcher);
                _air = EnemySetup.HitboxOn(ctx, _enemy, "scenario_enemy_air_kill", 25);
            }, "a 30 HP enemy, a launcher and an air hitbox")
            .At(LaunchAt, _ => _launcher!.Activate(2), "launch")
            .Check(LaunchAt + 1, "launched", _ => _enemy is { State.State: TargetState.Airborne, IsDead: false })
            .At(KillAt, _ =>
            {
                _air!.GlobalPosition = _enemy!.GlobalPosition with { Y = _enemy.GlobalPosition.Y - 0.5f };
                _air.Activate(2);
            }, "kill it in the air")
            .Check(KillAt + 1, "it died in the air", ctx =>
            {
                _heightAtDeath = _enemy!.GlobalPosition.Y;
                ctx.Log($"height at death {_heightAtDeath}");
                return _enemy.IsDead && _heightAtDeath > 0.5f;
            })
            .Screenshot(KillAt + 2, "dead_in_air");

        for (var f = KillAt + 2; f <= Last; f++)
            s.At(f, ctx =>
            {
                if (_removedFrame >= 0) return;
                if (!GodotObject.IsInstanceIdValid(_enemyId))
                {
                    _removedFrame = ctx.Frame;
                    return;
                }
                var e = _enemy!;
                if (e.State.State != TargetState.Dead) _problem ??= $"frame {ctx.Frame}: state {e.State.State}";
                var onFloor = e.IsOnFloor() && e.GlobalPosition.Y < 0.02f;
                if (_landedFrame < 0 && onFloor) _landedFrame = ctx.Frame;
                if (_firstFadeFrame < 0 && e.Fade > 0f)
                {
                    _firstFadeFrame = ctx.Frame;
                    if (!onFloor) _problem ??= $"frame {ctx.Frame}: fading at height {e.GlobalPosition.Y}";
                }
            }, "watch the fall, the fade and the removal");

        s.Check(Last, "it fell to the floor, stayed dead, faded only once lying there, and was removed", ctx =>
            {
                ctx.Log($"landed {_landedFrame}, first fade {_firstFadeFrame}, removed {_removedFrame}, problem {_problem ?? "none"}");
                return _problem is null && _landedFrame > KillAt && _firstFadeFrame >= _landedFrame && _removedFrame > _firstFadeFrame;
            })
            .End(Last);
    }
}

/// <summary>Two enemies driven into each other stop at contact: their centres never come closer than two body radii (minus a tolerance).</summary>
public sealed class EnemiesCollideScenario : Scenario
{
    // Measured: closing at 10 m/s, the second body's move misses the first one's move of the same tick by 0.033 m; the next tick pushes them apart.
    private const float Tolerance = 0.05f;
    private const int DriveAt = 5;
    private const int Last = 80;

    private Enemy? _a;
    private Enemy? _b;
    private float _closest = float.MaxValue;
    private int _overlapRun;
    private int _longestOverlapRun;

    public override string Name => "enemies_collide";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 4f));
                _a = EnemySetup.Spawn(ctx, EnemySetup.Spot + new Vector3(-2f, 0f, 0f), "EnemyA", e => e.SpawnInTicks = 0);
                _b = EnemySetup.Spawn(ctx, EnemySetup.Spot + new Vector3(2f, 0f, 0f), "EnemyB", e => e.SpawnInTicks = 0);
            }, "two enemies 4 m apart")
            .At(DriveAt, _ =>
            {
                _a!.State.Drive(new System.Numerics.Vector3(5f, 0f, 0f), 60);
                _b!.State.Drive(new System.Numerics.Vector3(-5f, 0f, 0f), 60);
            }, "push them at each other, 5 m/s each for 60 ticks (6 m each)");

        for (var f = DriveAt + 1; f <= Last; f++)
            s.At(f, _ =>
            {
                var gap = EnemySetup.FlatDistance(_a!.GlobalPosition, _b!.GlobalPosition);
                _closest = Mathf.Min(_closest, gap);
                _overlapRun = gap < EnemySetup.ContactDistance - 0.005f ? _overlapRun + 1 : 0;
                _longestOverlapRun = Math.Max(_longestOverlapRun, _overlapRun);
            }, "watch the gap");

        s.Screenshot(DriveAt + 30, "pressed_together")
            .Check(Last, "they met and never overlapped beyond the tolerance, nor for two ticks in a row", ctx =>
            {
                ctx.Log($"closest centres {_closest}, longest overlap run {_longestOverlapRun}");
                return _closest >= EnemySetup.ContactDistance - Tolerance && _closest < EnemySetup.ContactDistance + 0.1f && _longestOverlapRun < 2;
            })
            .End(Last);
    }
}

/// <summary>
/// An enemy launched by a launcher hitbox comes down on another enemy that walked in under it, dead centre.
/// It slides off and lands on the floor beside it within <see cref="LandWithinTicks"/> of first touching the
/// head, never resting on it (still there for two ticks in a row).
/// </summary>
public abstract class EnemyLandsOnHeadScenarioBase : Scenario
{
    /// <summary>
    /// How long the top enemy may take, from first touching the head, to reach the floor beside the other:
    /// 1 s, past which a slide reads as resting on the head. A scenario value, not game data.
    /// </summary>
    public const int LandWithinTicks = 60;

    /// <summary>High enough that the launched feet clear the other enemy's 1.9 m head.</summary>
    private const float TopLaunchHeight = 3f;

    private const float Apart = 2.5f;
    private const int LaunchAt = 5;
    private const int WalkUnderAt = LaunchAt + 12;
    private const int WalkTicks = 25;
    private const int Last = LaunchAt + 150;

    private Enemy? _top;
    private Enemy? _bottom;
    private Hitbox? _launcher;
    private int _onHeadRun;
    private int _longestOnHeadRun;
    private int _touchedHead = -1;
    private int _landedFrame = -1;
    private string? _problem;

    public override string ScenePath => "res://scenes/TestRoom.tscn";

    /// <summary>Whether the top enemy is told to hold still every tick (as an AI driving it would), from the launch on.</summary>
    protected abstract bool HeldStill { get; }

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 4f));
                _top = EnemySetup.Spawn(ctx, EnemySetup.Spot, "Top", e => { e.SpawnInTicks = 0; e.SpawnGraceTicks = 0; e.LaunchHeight = TopLaunchHeight; });
                _bottom = EnemySetup.Spawn(ctx, EnemySetup.Spot + new Vector3(-Apart, 0f, 0f), "Bottom", e => e.SpawnInTicks = 0);
                _launcher = EnemySetup.HitboxOn(ctx, _top, "scenario_enemy_head_launch", 1, kind: AttackKind.Launcher);
            }, "two enemies 2.5 m apart and a launcher on one of them")
            .At(LaunchAt, _ => _launcher!.Activate(2), "launch the top enemy straight up")
            .Check(LaunchAt + 1, "it is launched, the other untouched", _ =>
                _top!.State.State == TargetState.Airborne && _bottom!.HitsTaken == 0)
            .At(WalkUnderAt, _ => _bottom!.State.Drive(new System.Numerics.Vector3(Apart * 60f / WalkTicks, 0f, 0f), WalkTicks),
                "the other enemy walks in under it");

        for (var f = LaunchAt + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                if (HeldStill) _top!.State.Drive(System.Numerics.Vector3.Zero, 1);
                var top = _top!.GlobalPosition;
                var gap = EnemySetup.FlatDistance(top, _bottom!.GlobalPosition);
                var onHead = top.Y > 1f && gap < EnemySetup.ContactDistance && _top.IsOnFloor();
                if (onHead && _touchedHead < 0) _touchedHead = ctx.Frame;
                var still = new Vector2(_top.Velocity.X, _top.Velocity.Z).Length() < 0.5f;
                _onHeadRun = onHead && still ? _onHeadRun + 1 : 0;
                _longestOnHeadRun = Math.Max(_longestOnHeadRun, _onHeadRun);
                var landed = _top.IsOnFloor() && top.Y < 0.02f;
                if (landed && _landedFrame < 0 && ctx.Frame > LaunchAt + 2)
                {
                    _landedFrame = ctx.Frame;
                    if (gap < EnemySetup.ContactDistance - 0.02f) _problem ??= $"landed overlapping, gap {gap}";
                }
                if (_landedFrame >= 0 && !landed) _problem ??= $"frame {ctx.Frame}: left the floor again at {top}";
                if (_touchedHead >= 0 && ctx.Frame == _touchedHead + 2) ctx.Screenshot("on_head");
            }, "watch the top enemy");

        s.Check(Last, "it came down on the head, slid off without resting, and landed beside the other in time", ctx =>
            {
                ctx.Log($"touched head {_touchedHead}, longest still run on head {_longestOnHeadRun}, landed {_landedFrame}, problem {_problem ?? "none"}");
                return _problem is null && _touchedHead > WalkUnderAt && _longestOnHeadRun < 2
                    && _landedFrame > _touchedHead && _landedFrame - _touchedHead <= LandWithinTicks;
            })
            .Screenshot(Last, "beside")
            .End(Last);
    }
}

public sealed class EnemyLandsOnEnemyHeadScenario : EnemyLandsOnHeadScenarioBase
{
    public override string Name => "enemy_lands_on_enemy_head";
    protected override bool HeldStill => false;
}

/// <summary>The same with the top enemy given <c>Drive(0, 1)</c> every tick, as an AI holding it still would: it still slides off.</summary>
public sealed class EnemyOnHeadWhileDrivenScenario : EnemyLandsOnHeadScenarioBase
{
    public override string Name => "enemy_on_head_while_driven";
    protected override bool HeldStill => true;
}

/// <summary>
/// While spawning in, an enemy doesn't block the player: the player walks straight through it. An enemy that
/// stands up overlapping the player is pushed apart from them by the normal collision.
/// </summary>
public sealed class EnemySpawningNotSolidScenario : Scenario
{
    private const int WalkFrom = 2;
    private const int WalkUntil = 40;
    private const int SpawnOnPlayer = 50;
    private const int Last = 160;

    private Enemy? _walkedThrough;
    private Enemy? _onPlayer;
    private Vector3 _enemyAt;
    private float _closest = float.MaxValue;
    private float _minPlayerZ = float.MaxValue;
    private int _apartFrame = -1;
    private int _stoodFrame = -1;

    public override string Name => "enemy_spawning_not_solid";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 2f));
                PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-15));
                _walkedThrough = EnemySetup.Spawn(ctx, EnemySetup.Spot, "SpawningEnemy");
                _enemyAt = _walkedThrough.GlobalPosition;
            }, "an enemy starts spawning in 2 m ahead of the player")
            .Check(1, "it is on the spawning layer, without players in its mask", _ =>
                _walkedThrough is { IsSpawning: true, CollisionLayer: Enemy.SpawningLayer } e && (e.CollisionMask & Enemy.PlayerLayer) == 0)
            .Press(WalkFrom, InputActions.MoveForward);

        for (var f = WalkFrom + 1; f <= WalkUntil; f++)
            s.At(f, ctx =>
            {
                var p = DodgeSetup.Player(ctx).GlobalPosition;
                if (_walkedThrough!.IsSpawning) _closest = Mathf.Min(_closest, EnemySetup.FlatDistance(p, _enemyAt));
                _minPlayerZ = Mathf.Min(_minPlayerZ, p.Z);
            }, "watch the walk");

        s.Release(WalkUntil, InputActions.MoveForward)
            .Check(WalkUntil, "the player walked straight through it while it was spawning in, and it didn't move", _ =>
            {
                GD.Print($"[scenario] closest {_closest}, min z {_minPlayerZ}");
                return _closest < 0.1f && _minPlayerZ < _enemyAt.Z - 1f && _walkedThrough!.GlobalPosition.IsEqualApprox(_enemyAt);
            })
            .Check(Last - 1, "once standing it is solid: on the enemies layer, with players in its mask", _ =>
                _walkedThrough is { IsSpawning: false, CollisionLayer: Enemy.EnemiesLayer, CollisionMask: Enemy.BodyMask })
            .At(SpawnOnPlayer, ctx =>
            {
                var at = DodgeSetup.Player(ctx).GlobalPosition with { Y = 0f };
                _onPlayer = EnemySetup.Spawn(ctx, at, "OnPlayerEnemy");
            }, "spawn an enemy right where the player stands");

        for (var f = SpawnOnPlayer + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                if (_stoodFrame < 0 && !_onPlayer!.IsSpawning) _stoodFrame = ctx.Frame;
                var gap = EnemySetup.FlatDistance(DodgeSetup.Player(ctx).GlobalPosition, _onPlayer!.GlobalPosition);
                if (_stoodFrame >= 0 && _apartFrame < 0 && gap >= EnemySetup.ContactDistance - 0.02f) _apartFrame = ctx.Frame;
            }, "watch the overlap");

        s.Check(Last, "after it stood up overlapping the player, they were pushed apart", ctx =>
            {
                var gap = EnemySetup.FlatDistance(DodgeSetup.Player(ctx).GlobalPosition, _onPlayer!.GlobalPosition);
                ctx.Log($"stood {_stoodFrame}, apart {_apartFrame}, gap now {gap}");
                return _stoodFrame > SpawnOnPlayer && _apartFrame >= _stoodFrame && gap >= EnemySetup.ContactDistance - 0.02f;
            })
            .End(Last);
    }
}

/// <summary>A dead body that never comes to rest on the floor still fades and is removed, <c>WedgedFadeAfterTicks</c> after its despawn time.</summary>
public sealed class EnemyWedgedBodyFadesScenario : Scenario
{
    private const int DespawnTicks = 20;
    private const int WedgedAfter = 30;
    private const int FadeTicks = 10;
    private const int LaunchAt = 5;
    private const int KillAt = 10;
    private const int Last = 120;

    private Enemy? _enemy;
    private Hitbox? _launcher;
    private ulong _enemyId;
    private int _firstFadeFrame = -1;
    private int _removedFrame = -1;
    private bool _airborneAtFade;

    public override string Name => "enemy_wedged_body_fades";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 3f));
                // Gravity 1 m/s²: a launched body stays in the air for seconds, standing in for a body wedged off the floor.
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "WedgedEnemy", e =>
                {
                    e.SpawnInTicks = 0;
                    e.SpawnGraceTicks = 0;
                    e.Gravity = 1f;
                    e.DespawnTicks = DespawnTicks;
                    e.WedgedFadeAfterTicks = WedgedAfter;
                    e.FadeTicks = FadeTicks;
                });
                _enemyId = _enemy.GetInstanceId();
                _launcher = EnemySetup.HitboxOn(ctx, _enemy, "scenario_enemy_wedge_launch", 1, kind: AttackKind.Launcher);
            }, "a low-gravity enemy and a launcher")
            .At(LaunchAt, _ => _launcher!.Activate(2), "launch it")
            .Check(KillAt, "it is in the air", _ => _enemy!.State.State == TargetState.Airborne && !_enemy.IsOnFloor())
            .Check(KillAt, "a scripted kill kills it, firing Died", _ =>
            {
                var died = 0;
                _enemy!.Died += (_, _) => died++;
                return _enemy.Kill((long)Engine.GetPhysicsFrames()) && died == 1 && !_enemy.Kill(0) && died == 1;
            });

        for (var f = KillAt + 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                if (_removedFrame >= 0) return;
                if (!GodotObject.IsInstanceIdValid(_enemyId))
                {
                    _removedFrame = ctx.Frame;
                    return;
                }
                if (_firstFadeFrame < 0 && _enemy!.Fade > 0f)
                {
                    _firstFadeFrame = ctx.Frame;
                    _airborneAtFade = !_enemy.IsOnFloor();
                }
            }, "watch the fade");

        s.Check(Last, "still in the air, it started fading after despawn + the wedged cap and was removed when the fade ended", ctx =>
            {
                ctx.Log($"first fade {_firstFadeFrame}, removed {_removedFrame}, airborne at fade {_airborneAtFade}");
                // Killed from a step, before frame KillAt's tick: on frame KillAt + n the body has been dead n + 1 own ticks.
                return _airborneAtFade && _firstFadeFrame == KillAt + DespawnTicks + WedgedAfter + 1
                    && _removedFrame == KillAt + DespawnTicks + WedgedAfter + FadeTicks;
            })
            .End(Last);
    }
}

/// <summary>
/// Spawn camping: a launcher hitting every tick through the spawn-in and the spawn grace deals damage but never
/// launches or flinches the enemy. The first launcher hit after the grace ends launches it.
/// </summary>
public sealed class SpawnCampLaunchScenario : Scenario
{
    private const int Last = 120;

    private Enemy? _enemy;
    private Hitbox? _launcher;
    private int _stoodFrame = -1;
    private int _graceEndFrame = -1;
    private int _launchedFrame = -1;
    private int _hitsInGrace;
    private string? _problem;

    public override string Name => "spawn_camp_launch";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 3f));
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "CampedEnemy");
                _launcher = EnemySetup.HitboxOn(ctx, _enemy, "scenario_enemy_camp_launch", 5, kind: AttackKind.Launcher);
            }, "an enemy spawning in with a launcher on it")
            .Check(0, "default spawn-in 45 ticks and spawn grace 20 ticks", _ => _enemy is { SpawnInTicks: 45, SpawnGraceTicks: 20 });

        for (var f = 1; f <= Last; f++)
            s.At(f, ctx =>
            {
                var e = _enemy!;
                if (_stoodFrame < 0 && !e.IsSpawning) _stoodFrame = ctx.Frame;
                var graced = e.IsSpawning || e.SpawnGraceTicksLeft > 0;
                if (_stoodFrame >= 0 && _graceEndFrame < 0 && !graced) _graceEndFrame = ctx.Frame;
                if (graced && e.State.State is TargetState.Airborne or TargetState.Flinch)
                    _problem ??= $"frame {ctx.Frame}: {e.State.State} during spawn-in or grace";
                if (graced && !e.IsSpawning) _hitsInGrace = e.HitsTaken;
                if (_graceEndFrame >= 0 && _launchedFrame < 0 && e.State.State == TargetState.Airborne) _launchedFrame = ctx.Frame;
                // A fresh one-tick activation every tick until it is launched: one activation hits a target once.
                if (_launchedFrame < 0) _launcher!.Activate(1);
            }, "launch it every tick and watch");

        s.Check(Last, "camped hits dealt damage but never launched or flinched it; the first hit after the grace launched it", ctx =>
            {
                ctx.Log($"stood {_stoodFrame}, grace ended {_graceEndFrame}, hits in grace {_hitsInGrace}, launched {_launchedFrame}, problem {_problem ?? "none"}");
                return _problem is null && _graceEndFrame - _stoodFrame == 20 && _hitsInGrace >= 20
                    && _enemy!.Health.Hp < _enemy.MaxHp && _launchedFrame >= _graceEndFrame && _launchedFrame <= _graceEndFrame + 1;
            })
            .End(Last);
    }
}

/// <summary>A hitbox under an enemy, live when the enemy dies, is cancelled on that tick: its remaining active ticks hit nothing.</summary>
public sealed class EnemyDiesMidSwingScenario : Scenario
{
    private const int SwingAt = 10;
    private const int KillAt = 14;
    private const int StepInAt = 18;
    private const int Last = 40;

    private Enemy? _enemy;
    private Hitbox? _swing;
    private int _openBefore;

    public override string Name => "enemy_dies_mid_swing";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                EnemySetup.ClearRoom(ctx, EnemySetup.Spot + new Vector3(0f, 0f, 5f));
                _enemy = EnemySetup.Spawn(ctx, EnemySetup.Spot, "SwingingEnemy", e => e.SpawnInTicks = 0);
                // A stand-in swing 2 m in front of the enemy (its -Z), clear of the player for now.
                _swing = new Hitbox { Name = "StandInSwing", AttackId = "scenario_enemy_swing", Damage = 10, StepsItself = true, Position = new Vector3(0f, 0f, -2f) };
                _swing.Attacker = _enemy;
                _enemy.AddChild(_swing);
            }, "an enemy with a stand-in swing hitbox, the player away from it")
            .At(SwingAt, _ => { _openBefore = HitPipeline.Instance!.OpenActivations; _swing!.Activate(30); }, "the swing goes live for 30 ticks")
            .Check(SwingAt + 1, "the swing is live", _ => _swing!.IsActive && HitPipeline.Instance!.OpenActivations == _openBefore + 1)
            .At(KillAt, _ => _enemy!.Kill((long)Engine.GetPhysicsFrames()), "kill the enemy mid-swing")
            .Check(KillAt + 1, "its swing was cancelled on the death tick and the activation closed", _ =>
                _enemy!.IsDead && !_swing!.IsActive && !_swing.IsLive && HitPipeline.Instance!.OpenActivations == _openBefore)
            .At(StepInAt, ctx => DodgeSetup.Place(ctx, EnemySetup.Spot + new Vector3(0f, 0f, -2f)), "put the player inside the swing's volume")
            .Check(Last, "the player was never hit", ctx => DodgeSetup.Player(ctx) is { HitsTaken: 0, HitsAvoided: 0 })
            .End(Last);
    }
}


#if DEBUG
/// <summary>
/// <c>spawn_enemy</c> spawns the basic enemy 3 m in front of the player or at a position, with or without
/// a kind, spawning in on the enemies layer; an unknown kind or a bad argument count is an error.
/// Debug builds only, like the console.
/// </summary>
public sealed class SpawnEnemyConsoleScenario : Scenario
{
    public override string Name => "spawn_enemy_console";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx => EnemySetup.ClearRoom(ctx, EnemySetup.Spot), "player on the open spot, facing -Z")
        .Check(2, "spawn_enemy with no argument puts a basic enemy 3 m in front of the player", ctx =>
            Ok(ctx, "spawn_enemy") && Enemies(ctx).Count(e => e.GlobalPosition.IsEqualApprox(EnemySetup.Spot + new Vector3(0, 0, -Dev.DevCheats.DummyDistance))) == 1)
        .Check(2, "spawn_enemy basic puts another one there", ctx => Ok(ctx, "spawn_enemy basic") && Enemies(ctx).Count == 2)
        .Check(2, "spawn_enemy at a position, with and without the kind", ctx =>
            Ok(ctx, "spawn_enemy 1 0 2") && Ok(ctx, "spawn_enemy BASIC -1 0 2")
            && Enemies(ctx).Any(e => e.GlobalPosition.IsEqualApprox(new Vector3(1, 0, 2)))
            && Enemies(ctx).Any(e => e.GlobalPosition.IsEqualApprox(new Vector3(-1, 0, 2))))
        .Check(2, "an unknown kind and bad argument counts are errors and spawn nothing", ctx =>
            Fails(ctx, "spawn_enemy dragon") && Fails(ctx, "spawn_enemy 1 2") && Fails(ctx, "spawn_enemy basic 1 2 3 4")
            && Fails(ctx, "spawn_enemy basic 1 0") && Enemies(ctx).Count == 4)
        .Check(2, "every spawned enemy is spawning in, on the spawning layer", ctx =>
            Enemies(ctx).All(e => e is { IsSpawning: true, CollisionLayer: Enemy.SpawningLayer }))
        .Check(90, "they stood up on the floor (not on each other) after their spawn-in", ctx =>
        {
            foreach (var e in Enemies(ctx))
                ctx.Log($"{e.Name}: {e.State.State} at {e.GlobalPosition}, on floor {e.IsOnFloor()}, stands {Characters.BodyContacts.StandsOnFloor(e, Enemy.NotFloor)}");
            return Enemies(ctx).All(e => e is { IsSpawning: false, IsDead: false } && Characters.BodyContacts.StandsOnFloor(e, Enemy.NotFloor)
                && Mathf.Abs(e.GlobalPosition.Y) < 0.02f);
        })
        .Check(90, "the two spawned on the same spot were pushed apart", ctx =>
        {
            var both = Enemies(ctx).Take(2).ToList();
            var gap = EnemySetup.FlatDistance(both[0].GlobalPosition, both[1].GlobalPosition);
            ctx.Log($"gap between the first two {gap}");
            return gap >= EnemySetup.ContactDistance - 0.02f;
        })
        .End(90);

    private static bool Ok(ScenarioContext ctx, string line) => Result(ctx, line).Ok;

    private static bool Fails(ScenarioContext ctx, string line) => !Result(ctx, line).Ok;

    private static Combat.Commands.CommandResult Result(ScenarioContext ctx, string line)
    {
        var console = ctx.Tree.Root.GetNodeOrNull<Dev.DevConsole>("DevTools/DevConsole") ?? throw new ScenarioFailure("no DevTools/DevConsole under the root");
        var result = console.Submit(line);
        ctx.Log($"'{line}' -> {(result.Ok ? "ok" : "error")}: {result.Message}");
        return result;
    }

    private static List<Enemy> Enemies(ScenarioContext ctx) =>
        ctx.Scene.GetChildren().OfType<Enemy>().Where(e => e.Name.ToString().StartsWith("DevEnemy")).ToList();
}
#endif
