using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Input;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Rooms;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Enemies;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Shared setup for the ground drop scenarios: drop tables through the loot session's test hook, kills and R taps.</summary>
internal static class LootBench
{
    public const string Sword = "gear.worn_sword";
    public const string Boots = "gear.leather_boots";
    public const string Stone = "material.enhancement_stone";

    public static readonly string[] Kinds = ["grunt", "ranged", "heavy", "midboss", "boss"];

    public static GroundDrops Drops => GroundDrops.Current ?? throw new ScenarioFailure("the scene has no ground drops");

    public static EnemyKindData Kind(string name) => GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/{name}.tres");

    /// <summary>
    /// Every shipped enemy kind drops nothing for the session, so a scenario about something else (the results panel's timing)
    /// doesn't wait on the final room's drops. Each replaced table pushes its "drops nothing" warning.
    /// </summary>
    public static void NoDrops()
    {
        foreach (var name in Kinds) LootSession.SetDrops(Kind(name), new DropTable { Rolls = 0 });
    }

    /// <summary><paramref name="kind"/> drops <paramref name="rolls"/> of <paramref name="itemId"/>, every roll, at <paramref name="rarity"/> (gear and runes).</summary>
    public static void Always(EnemyKindData kind, string itemId, Rarity rarity, int rolls = 1)
    {
        var weights = new int[Rarities.Count];
        weights[(int)rarity] = 1;
        LootSession.SetDrops(kind, new DropTable { Rolls = rolls, Entries = [new DropEntry { ItemId = itemId, Weight = 1 }], RarityWeights = weights });
    }

    /// <summary>Spawns a grunt at <paramref name="at"/> and kills it at once (a scripted kill): its drops land on this tick.</summary>
    public static IReadOnlyList<GroundDrop> KillGruntAt(ScenarioContext ctx, Vector3 at, string name)
    {
        IReadOnlyList<GroundDrop> landed = [];
        var grunt = GruntBench.Spawn(ctx, at, name);
        void OnLanded(Enemy enemy, IReadOnlyList<GroundDrop> drops)
        {
            if (enemy == grunt) landed = drops;
        }
        Drops.Landed += OnLanded;
        var killed = grunt.Kill((long)Engine.GetPhysicsFrames());
        Drops.Landed -= OnLanded;
        if (!killed) throw new ScenarioFailure($"setup: {name} didn't die");
        return landed;
    }

    /// <summary>Gives <paramref name="player"/> swords until the inventory is full; returns how many.</summary>
    public static int FillInventory(PlayerController player)
    {
        var items = GearBench.Items(player);
        var given = 0;
        while (items.Inventory.FreeSlots > 0)
        {
            GearBench.Give(items, Sword);
            given++;
        }
        return given;
    }

    /// <summary>The drop with <paramref name="id"/> on the floor, or null.</summary>
    public static GroundDrop? Find(long id) => Drops.Floor.Drops.FirstOrDefault(d => d.Id == id);

    public static float Flat(Vector3 a, System.Numerics.Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    public static Vector3 At(GroundDrop drop) => new(drop.Place.X, 0, drop.Place.Z);

    public static string Text(GroundDrop d) => $"#{d.Id} {d.Item.DefinitionId} {d.Item.Rarity} x{d.Item.Count} at ({d.Place.X:0.00}, {d.Place.Y:0.00}, {d.Place.Z:0.00})";

    public static string Text(ClaimOutcome o) => $"{o.Result}{(o.From is { } f ? $" #{f.Id} x{o.Taken}" : "")}";
}

/// <summary>
/// A grunt with a table that always drops a Rare sword dies in the test room: one drop lands inside the room's floor rectangle,
/// within the scatter radius of the death point, on the floor, with the Rare beam's colour and height. R from 4 m away takes
/// nothing; R next to it puts that same item (same id) into the inventory, removes the drop and its view, and the HUD names it.
/// </summary>
public sealed class GroundDropPickupScenario : Scenario
{
    private static readonly Vector3 Death = new(4, 0, 2);

    private GroundDrop? _drop;
    private string? _far;
    private string? _near;
    private readonly List<string> _claims = [];

    public override string Name => "ground_drop_pickup";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = GruntBench.Player(ctx);
            player.GodMode = true;
            player.Teleport(Death + new Vector3(0, 0, 4), 0f);
            LootBench.Drops.Claimed += outcomes => _claims.Add($"{ctx.Frame}: {string.Join(", ", outcomes.Select(LootBench.Text))}");
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Sword, Rarity.Rare);
            var landed = LootBench.KillGruntAt(ctx, Death, "Grunt");
            _drop = landed.Count == 1 ? landed[0] : null;
            ctx.Log($"landed: {string.Join("; ", landed.Select(LootBench.Text))}");
        }, "the player 4 m south of a grunt; the grunt's table always drops a Rare sword; kill it")
        .Check(2, "one Rare sword landed inside the room's floor rectangle, within the scatter radius, settled on the floor", ctx =>
        {
            if (_drop is not { } d) return false;
            var floor = LootBench.Drops;
            var area = floor.Areas().AreaAt(Death.X, Death.Z, out _);
            var radius = floor.Floor.Tuning.ScatterRadius;
            ctx.Log($"drop {LootBench.Text(d)}, room {d.Room}, area {area}, {LootBench.Flat(Death, d.Place):0.00} m from the death point (radius {radius})");
            return d.Item is { DefinitionId: LootBench.Sword, Rarity: Rarity.Rare } && area is { } a && d.Room == a && a.Contains(d.Place.X, d.Place.Z)
                && LootBench.Flat(Death, d.Place) <= radius + 0.01f && Mathf.Abs(d.Place.Y) < 0.05f;
        })
        .Check(2, "its view shows the Rare beam: the data's colour and height", ctx =>
        {
            var view = LootBench.Drops.ViewOf(_drop!.Id);
            var look = LootBench.Drops.Look;
            var c = look.BeamColor(Rarity.Rare);
            ctx.Log($"view {view?.Name}: rarity {view?.Rarity}, beam {view?.BeamColor} height {view?.BeamHeight}; data ({c.R}, {c.G}, {c.B}) height {look.BeamHeight(Rarity.Rare)}");
            return view is { Rarity: Rarity.Rare, Beam: { Mesh: CylinderMesh beam } } && view.BeamColor.IsEqualApprox(new Color(c.R, c.G, c.B))
                && Mathf.IsEqualApprox(view.BeamHeight, look.BeamHeight(Rarity.Rare)) && Mathf.IsEqualApprox(beam.Height, view.BeamHeight)
                && view.GlobalPosition.DistanceTo(new Vector3(_drop.Place.X, _drop.Place.Y, _drop.Place.Z)) < 0.001f;
        })
        .Tap(3, InputActions.PickUp)
        .At(4, ctx =>
        {
            var items = GearBench.Items(GruntBench.Player(ctx));
            _far = $"claims [{string.Join(" | ", _claims)}], drop there {LootBench.Find(_drop!.Id) is not null}, inventory {items.Inventory.Slots.Count(i => i is not null)} items, HUD '{LootBench.Drops.Hud.Shown}'";
        }, "after R from 4 m")
        .At(5, ctx => GruntBench.Player(ctx).Teleport(LootBench.At(_drop!) + new Vector3(0, 0, 1.2f), 0f), "step to 1.2 m from the drop")
        .Tap(6, InputActions.PickUp)
        .At(7, ctx =>
        {
            var items = GearBench.Items(GruntBench.Player(ctx));
            var held = items.Inventory.Slots.Where(i => i is not null).Select(i => $"#{i!.Id} {i.DefinitionId} {i.Rarity}");
            _near = $"held [{string.Join(", ", held)}], drop there {LootBench.Find(_drop!.Id) is not null}, view {LootBench.Drops.ViewOf(_drop.Id) is not null}, HUD '{LootBench.Drops.Hud.Shown}'";
        }, "after R next to it")
        .Screenshot(7, "picked_up")
        .Check(8, "R from 4 m away took nothing: the drop stayed, the inventory stayed empty, no HUD line", ctx =>
        {
            ctx.Log(_far ?? "");
            return _far == "claims [3: Nothing], drop there True, inventory 0 items, HUD ''";
        })
        .Check(8, "R next to it put that item into the inventory, removed the drop and its view, and the HUD named it", ctx =>
        {
            ctx.Log(_near ?? "");
            return _near == $"held [#{_drop!.Item.Id} {LootBench.Sword} Rare], drop there False, view False, HUD 'Picked up Worn Sword (Rare)'"
                && _claims.Count == 2 && _claims[1] == $"6: Took #{_drop.Id} x1";
        })
        .End(8);
}

/// <summary>
/// A grunt with a lot of HP is launched with S+LMB in the test room and killed on its way down, more than 0.5 m up: its drops
/// land on the floor below, not at the height it died at.
/// </summary>
public sealed class GroundDropAirKillScenario : Scenario
{
    private const int Last = 300;
    private static readonly Vector3 Spot = new(4, 0, 6);

    private readonly GruntBench _b = new();
    private readonly LaunchTap _launch = new();
    private Enemy? _grunt;
    private int _launchAt = -1;
    private float _lastY;
    private float _maxY = -1f;
    private readonly List<TargetState> _states = [];
    private float _deathY = -1f;
    private bool _killed;
    private IReadOnlyList<GroundDrop> _landed = [];

    public override string Name => "ground_drop_air_kill";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _b.Start(ctx, Spot);
            GruntBench.Player(ctx).GodMode = true;
            _grunt = GruntBench.Spawn(ctx, Spot + new Vector3(0, 0, -4f), "Grunt", g => GruntBench.WithKind(g, k => k.MaxHp = 100000));
            LootBench.Always(_grunt.Kind!, LootBench.Boots, Rarity.Epic, rolls: 3);
            LootBench.Drops.Landed += (enemy, drops) =>
            {
                if (enemy == _grunt) _landed = drops;
            };
        }, "a tough grunt 4 m in front of the player (it walks in after its spawn grace); its table always drops three Epic boots");
        _b.EveryFrame(s, 1, Last, ctx =>
        {
            _launch.Observe(ctx);
            // The body is freed once its despawn ends.
            if (_grunt is not { } g || !GodotObject.IsInstanceValid(g)) return;
            // As in grunt_launch_juggle: early in its first windup, which the launcher cancels.
            if (_launchAt < 0 && !g.IsSpawning && g.SpawnGraceTicksLeft == 0 && GruntBench.AI(g).Brain?.Phase == BrainPhase.Windup)
            {
                _launchAt = ctx.Frame;
                _launch.Tap(ctx, _b.Keys);
            }
            var y = g.GlobalPosition.Y;
            if (g.State.State == TargetState.Airborne) _maxY = Mathf.Max(_maxY, y);
            if (_states.Count == 0 || _states[^1] != g.State.State) _states.Add(g.State.State);
            if (_deathY < 0 && g.State.State == TargetState.Airborne && y < _lastY && y > 0.5f)
            {
                _deathY = y;
                _killed = g.Kill((long)Engine.GetPhysicsFrames());
                ctx.Screenshot("air_kill");
            }
            _lastY = y;
        });
        s.Check(Last, "the grunt was launched and killed in the air more than 0.5 m up", ctx =>
            {
                ctx.Log($"launch tapped on frame {_launchAt}, killed at {_deathY:0.00} m (highest airborne {_maxY:0.00} m, states {string.Join(" ", _states)}), killed {_killed}, grunt hits {string.Join(", ", _b.GruntHits.Select(h => $"{h.Hit.AttackId} {h.Hit.Outcome}@{h.Frame}"))}");
                return _launchAt > 0 && _deathY > 0.5f && _killed;
            })
            .Check(Last, "its three drops landed on the floor below", ctx =>
            {
                ctx.Log($"landed: {string.Join("; ", _landed.Select(LootBench.Text))}");
                return _landed.Count == 3 && _landed.All(d => Mathf.Abs(d.Place.Y) < 0.05f && LootBench.Drops.ViewOf(d.Id) is { } v && Mathf.Abs(v.GlobalPosition.Y) < 0.05f);
            })
            .At(Last, _ => _b.Stop(), "stop listening")
            .End(Last);
    }

    /// <summary>S held with the LMB tap, released a frame later.</summary>
    private sealed class LaunchTap
    {
        private int _releaseBackAt = -1;

        public void Tap(ScenarioContext ctx, AttackWatch keys)
        {
            ctx.SendNextFrame(InputActions.MoveBack, true);
            keys.Tap(ctx, InputActions.AttackLeft);
            _releaseBackAt = ctx.Frame + 1;
        }

        public void Observe(ScenarioContext ctx)
        {
            if (ctx.Frame == _releaseBackAt) ctx.SendNextFrame(InputActions.MoveBack, false);
        }
    }
}

/// <summary>With every inventory slot taken, R on a drop in range leaves it on the floor, changes nothing held and shows "Inventory full".</summary>
public sealed class GroundDropFullInventoryScenario : Scenario
{
    private static readonly Vector3 Death = new(4, 0, 2);

    private GroundDrop? _drop;
    private int _given;
    private int _revision = -1;
    private string? _after;

    public override string Name => "ground_drop_full_inventory";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = GruntBench.Player(ctx);
            player.GodMode = true;
            _given = LootBench.FillInventory(player);
            _revision = GearBench.Items(player).Inventory.Revision;
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Boots, Rarity.Uncommon);
            var landed = LootBench.KillGruntAt(ctx, Death, "Grunt");
            _drop = landed.Count == 1 ? landed[0] : throw new ScenarioFailure($"setup: {landed.Count} drops landed");
            player.Teleport(LootBench.At(_drop) + new Vector3(0, 0, 1f), 0f);
        }, "fill the inventory; a grunt drops Uncommon boots; stand 1 m from them")
        .Tap(2, InputActions.PickUp)
        .At(3, ctx =>
        {
            var items = GearBench.Items(GruntBench.Player(ctx));
            var outcome = LootBench.Drops.LastClaims.Count == 1 ? LootBench.Text(LootBench.Drops.LastClaims[0]) : "none";
            _after = $"{outcome}, drop there {LootBench.Find(_drop!.Id) is not null}, free {items.Inventory.FreeSlots}, same revision {items.Inventory.Revision == _revision}, HUD '{LootBench.Drops.Hud.Shown}'";
        }, "after R")
        .Screenshot(3, "inventory_full")
        .Check(4, "the inventory was full before R", ctx =>
        {
            ctx.Log($"gave {_given} swords");
            return _given > 0;
        })
        .Check(4, "R left the drop, changed nothing held and showed the cue", ctx =>
        {
            ctx.Log(_after ?? "");
            return _after == $"Full, drop there True, free 0, same revision True, HUD '{LootHud.FullText}'";
        })
        .End(4);
}

/// <summary>Two drops in range: one R takes the nearer one and leaves the other.</summary>
public sealed class GroundDropNearerFirstScenario : Scenario
{
    private static readonly Vector3 Death = new(4, 0, 2);

    private GroundDrop? _near;
    private GroundDrop? _far;
    private string? _setup;
    private string? _after;

    public override string Name => "ground_drop_nearer_first";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = GruntBench.Player(ctx);
            player.GodMode = true;
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Sword, Rarity.Common, rolls: 2);
            var landed = LootBench.KillGruntAt(ctx, Death, "Grunt");
            if (landed.Count != 2) throw new ScenarioFailure($"setup: {landed.Count} drops landed");
            // The nearer one is the newer drop, so taking the oldest in range would take the wrong one.
            (_far, _near) = (landed[0], landed[1]);
            var a = LootBench.At(_near);
            var b = LootBench.At(_far);
            // 40% of the way from the first to the second: both in range when they are at most 3.3 m apart.
            var stand = a + (b - a) * 0.4f;
            player.Teleport(stand, 0f);
            var range = LootBench.Drops.Floor.Tuning.PickupRange;
            _setup = $"drops {LootBench.Text(_near)} and {LootBench.Text(_far)}, standing at {LootBench.Flat(stand, _near.Place):0.00} and {LootBench.Flat(stand, _far.Place):0.00} m (range {range})";
            if (LootBench.Flat(stand, _far.Place) > range - 0.05f || LootBench.Flat(stand, _far.Place) - LootBench.Flat(stand, _near.Place) < 0.1f)
                throw new ScenarioFailure($"setup: not both in range with a clear nearer one: {_setup}");
        }, "a grunt drops two swords; stand between them, nearer the second")
        .Tap(2, InputActions.PickUp)
        .At(3, _ =>
        {
            var outcome = LootBench.Drops.LastClaims.Count == 1 ? LootBench.Text(LootBench.Drops.LastClaims[0]) : "none";
            _after = $"{outcome}, nearer there {LootBench.Find(_near!.Id) is not null}, farther there {LootBench.Find(_far!.Id) is not null}";
        }, "after R")
        .Check(4, "R took the nearer drop and left the farther one", ctx =>
        {
            ctx.Log(_setup ?? "");
            ctx.Log(_after ?? "");
            return _after == $"Took #{_near!.Id} x1, nearer there False, farther there True";
        })
        .End(4);
}

/// <summary>
/// An L1 swung at nothing lasts the same number of frames with and without an R press on its third frame, the R press takes the
/// drop at the player's feet while the attack runs, and no other attack or dodge starts.
/// </summary>
public sealed class GroundDropPickupMidAttackScenario : Scenario
{
    private const int Last = 200;
    private const int SecondSwing = 100;
    /// <summary>Frames after the second swing was seen starting that R is tapped (gameplay sees it two ticks later).</summary>
    private const int RAfterStart = 1;

    private readonly AttackWatch _w = new();
    private readonly List<(int Start, int End)> _swings = [];
    private int _openStart = -1;
    private GroundDrop? _drop;
    private int _rFrame = -1;
    private bool _attackingAtClaim;
    private string? _claim;

    public override string Name => "ground_drop_pickup_mid_attack";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        var spot = new Vector3(4, 0, 4);
        s.At(0, ctx =>
        {
            var player = AttackWatch.Player(ctx);
            player.GodMode = true;
            // Facing +Z, away from the dummy, so neither swing lands a hit (no hit-stop to tell them apart).
            player.Teleport(spot, Mathf.Pi);
            PlayerMovementScenario.Camera(ctx).SetLook(Mathf.Pi, Mathf.DegToRad(-20));
            LootBench.Drops.Claimed += outcomes =>
            {
                _attackingAtClaim = player.Motor.Chain.IsAttacking;
                _claim = string.Join(", ", outcomes.Select(LootBench.Text));
            };
        }, "the player in the open, facing away from the dummy");
        s.Tap(2, InputActions.AttackLeft);
        AttackWatch.EveryFrame(s, _w, 1, Last, ctx =>
        {
            var chain = AttackWatch.Player(ctx).Motor.Chain;
            if (_openStart < 0 && _w.Starts.Count > _swings.Count) _openStart = ctx.Frame;
            if (_openStart >= 0 && !chain.IsAttacking)
            {
                _swings.Add((_openStart, ctx.Frame));
                _openStart = -1;
            }
            if (ctx.Frame == SecondSwing - 1)
            {
                LootBench.Always(LootBench.Kind("grunt"), LootBench.Stone, Rarity.Common);
                var landed = LootBench.KillGruntAt(ctx, AttackWatch.Player(ctx).GlobalPosition, "Grunt");
                _drop = landed.Count == 1 ? landed[0] : throw new ScenarioFailure($"setup: {landed.Count} drops landed");
            }
            if (ctx.Frame == SecondSwing) _w.Tap(ctx, InputActions.AttackLeft);
            if (_rFrame < 0 && _swings.Count == 1 && _openStart >= 0 && ctx.Frame == _openStart + RAfterStart)
            {
                _rFrame = ctx.Frame;
                _w.Tap(ctx, InputActions.PickUp);
            }
        });
        s.Check(Last, "both swings were one L1 each and lasted the same number of frames; nothing else started", ctx =>
            {
                ctx.Log($"swings {string.Join(", ", _swings.Select(w => $"{w.Start}-{w.End} ({w.End - w.Start})"))}; starts {AttackWatch.Names(_w.Starts.Select(st => st.Step))}; dodges {_w.Dodges.Count}");
                return _swings.Count == 2 && _w.Starts.Count == 2 && _w.Dodges.Count == 0 && _w.Starts.All(st => st.Previous is null)
                    && _swings[0].End - _swings[0].Start == _swings[1].End - _swings[1].Start;
            })
            .Check(Last, "R during the second swing took the drop at the player's feet while the attack ran", ctx =>
            {
                ctx.Log($"R tapped on frame {_rFrame}; claim {_claim}, attacking then {_attackingAtClaim}; drop {(_drop is null ? "none" : LootBench.Text(_drop))}");
                return _rFrame > 0 && _claim == $"Took #{_drop!.Id} x{_drop.Item.Count}" && _attackingAtClaim;
            })
            .End(Last);
    }
}

/// <summary>
/// <c>pickup_press_keeps_sequences</c>: with S held, an R press two ticks before the LMB still fires the launcher on the dummy,
/// and the R press was decided on its own tick (one claim, before the launch).
/// </summary>
public class PickupPressKeepsSequencesScenario : Scenario
{
    private const int Last = 120;
    private const int Click = 14;

    private readonly LaunchWatch _w = new();
    private readonly List<long> _claimTicks = [];

    public override string Name => "pickup_press_keeps_sequences";
    public override string ScenePath => DungeonBench.TestRoom;

    protected virtual int PickUpFrame => Click - 2;

    /// <summary>The click is sent before the R press (only matters when both are on one frame).</summary>
    protected virtual bool ClickFirst => false;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            LootBench.Drops.Claimed += _ => _claimTicks.Add((long)Engine.GetPhysicsFrames());
        }, "the player 1 m in front of the dummy");
        s.Press(10, InputActions.MoveBack);
        if (ClickFirst) s.Tap(Click, InputActions.AttackLeft).Tap(PickUpFrame, InputActions.PickUp);
        else s.Tap(PickUpFrame, InputActions.PickUp).Tap(Click, InputActions.AttackLeft);
        s.Release(Click + 1, InputActions.MoveBack);
        LaunchWatch.EveryFrame(s, _w, 1, Last, _ => { });
        s.Check(Last, "the R press was seen once, on its own tick, before the launch", ctx =>
            {
                ctx.Log($"claims on ticks {string.Join(", ", _claimTicks)}, launch hit on tick {_w.LaunchWorldTick}");
                return _claimTicks.Count == 1 && _w.LaunchWorldTick is { } launch && _claimTicks[0] <= launch;
            })
            .Check(Last, "the launcher started once and launched the dummy", ctx =>
            {
                ctx.Log($"launches {string.Join(", ", _w.Launches.Select(l => l.Frame))}, starts {AttackWatch.Names(_w.Attacks.Starts.Select(st => st.Step))}, rose {_w.MaxRise:0.00} m");
                return _w.Launches.Count == 1 && _w.LaunchOwnTick is not null && _w.MaxRise > 0.5f;
            })
            .End(Last);
    }
}

/// <summary>The same, with the R press on the same tick as the LMB: the launcher still fires.</summary>
public sealed class PickupPressSameTickKeepsSequencesScenario : PickupPressKeepsSequencesScenario
{
    public override string Name => "pickup_press_same_tick_keeps_sequences";

    protected override int PickUpFrame => 14;

    protected override bool ClickFirst => true;
}

/// <summary>Drives a dungeon run to the final clear with the boss's table replaced, for the after-the-clear scenarios.</summary>
internal sealed class BossDropsBench
{
    public readonly ResultsBench B = new();
    public readonly List<ClaimOutcome> Claims = [];
    public long LastClaimTick = -1;
    public int OpenedWithDropsLeft;
    public int GateWithDropsLeft;
    private int _pickUpReleaseAt = -1;

    /// <summary>Called once on the frame after the run starts, before the player goes into the final room.</summary>
    public Action<ScenarioContext, DungeonRun>? BeforeFinalRoom;

    public Node? Dungeon { get; private set; }

    /// <summary>Call on frame 0: listen to the run (which sets every kind to drop nothing), then give the boss <paramref name="table"/>.</summary>
    public void Start(ScenarioContext ctx, DropTable table)
    {
        Dungeon = ctx.Scene;
        B.Listen(ctx);
        LootSession.SetDrops(LootBench.Kind("boss"), table);
        ResultsBench.Player(ctx.Scene).GodMode = true;
        LootBench.Drops.Claimed += outcomes =>
        {
            Claims.AddRange(outcomes);
            LastClaimTick = (long)Engine.GetPhysicsFrames();
        };
    }

    /// <summary>
    /// Call every frame: into the final room once the run starts, kill everything there until the run ends, then watch the results
    /// panel against the drops left in the room. False until the run has ended.
    /// </summary>
    public bool Step(ScenarioContext ctx, out DungeonRun run)
    {
        run = (DungeonRun)Dungeon!;
        if (ctx.Tree.CurrentScene != Dungeon || B.StartFrame < 0) return false;
        B.ReleaseWalkAfterStart(ctx);
        if (_pickUpReleaseAt == ctx.Frame) ctx.SendNextFrame(InputActions.PickUp, false);
        if (ctx.Frame == B.StartFrame + 1) BeforeFinalRoom?.Invoke(ctx, run);
        if (ctx.Frame == B.StartFrame + 2) ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        if (B.EndFrame < 0)
        {
            if (ctx.Frame > B.StartFrame + 2) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
            return false;
        }
        var results = ResultsBench.Results(run);
        var left = DropsLeft(run);
        if (left > 0 && results.IsOpen) OpenedWithDropsLeft++;
        if (left > 0 && UiInputGate.IsHeld) GateWithDropsLeft++;
        return true;
    }

    public static int DropsLeft(DungeonRun run) => LootBench.Drops.DropsIn(run.Rooms[ResultsBench.FinalRoom]);

    public static IReadOnlyList<GroundDrop> RoomDrops(DungeonRun run)
    {
        var room = LootBench.Drops.RoomBounds(run.Rooms[ResultsBench.FinalRoom]);
        return LootBench.Drops.Floor.Drops.Where(d => d.Room == room).ToList();
    }

    /// <summary>Stands the player on <paramref name="at"/> and presses R on the next frame (released the frame after).</summary>
    public void PickUpAt(ScenarioContext ctx, DungeonRun run, Vector3 at)
    {
        ResultsBench.Player(run).Teleport(at with { Y = 0 }, 0f);
        PressPickUp(ctx);
    }

    /// <summary>Presses R on the next frame (released the frame after), where the player stands.</summary>
    public void PressPickUp(ScenarioContext ctx)
    {
        ctx.SendNextFrame(InputActions.PickUp, true);
        _pickUpReleaseAt = ctx.Frame + 1;
    }
}

/// <summary>
/// Walks the player to a spot with real movement input: the camera turned towards it every frame and W held (movement is
/// camera-relative), let go within <see cref="Close"/> of it. Call <see cref="Step"/> every frame.
/// </summary>
internal sealed class FootWalk
{
    public const float Close = 0.5f;

    /// <summary>Frames without getting 5 cm closer before the walk counts as stuck (a setup failure).</summary>
    private const int StuckFrames = 90;

    private Vector3? _target;
    private bool _held;
    private float _best;
    private int _bestFrame;
    private int _startFrame;
    private float _from;

    /// <summary>Frames each walk so far took, and how far it started from its target.</summary>
    public List<(int Frames, float From)> Walks { get; } = [];

    public bool Walking => _target is not null;

    public void To(ScenarioContext ctx, PlayerController player, Vector3 target)
    {
        _target = target with { Y = 0 };
        _best = float.PositiveInfinity;
        _bestFrame = ctx.Frame;
        _startFrame = ctx.Frame;
        _from = Flat(player.GlobalPosition, _target.Value);
    }

    /// <summary>True on the frame the player arrived (W let go, the target cleared).</summary>
    public bool Step(ScenarioContext ctx, PlayerController player, ThirdPersonCamera camera)
    {
        if (_target is not { } target) return false;
        var p = player.GlobalPosition;
        var distance = Flat(p, target);
        if (distance <= Close)
        {
            if (_held) ctx.SendNextFrame(InputActions.MoveForward, false);
            _held = false;
            _target = null;
            Walks.Add((ctx.Frame - _startFrame, _from));
            return true;
        }
        if (distance < _best - 0.05f) (_best, _bestFrame) = (distance, ctx.Frame);
        else if (ctx.Frame - _bestFrame > StuckFrames) throw new ScenarioFailure($"setup: the walk to {target} is stuck at {p} ({distance:0.00} m)");
        // Forward is -Z turned by the yaw: (-sin yaw, -cos yaw).
        camera.SetLook(Mathf.Atan2(-(target.X - p.X), -(target.Z - p.Z)), Mathf.DegToRad(-20));
        if (!_held) ctx.SendNextFrame(InputActions.MoveForward, true);
        _held = true;
        return false;
    }

    private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();
}

/// <summary>
/// <c>boss_drops_claimable_after_clear</c>: the final boss's table always drops (the loot session's hook; every other kind drops
/// nothing). After the clear the results panel shows only its banner, without the input gate and under the revive panel, while
/// drops lie in the room; the player walks to each drop (real movement input, nearest first) and picks it up with R, one per
/// press, all into the inventory. The panel opens fully (and takes the gate) the data's delay after the last pickup, never while
/// drops are left.
/// </summary>
public sealed class BossDropsClaimableAfterClearScenario : Scenario
{
    private const int Last = 2400;
    private const int PickUpsFrom = 100;

    private readonly BossDropsBench _b = new();
    private readonly FootWalk _walk = new();
    private readonly List<GroundDrop> _boss = [];
    private string? _atBanner;
    private int _openFrame = -1;
    private long _openTick = -1;
    private string? _held;
    private int _pressAt = -1;
    private int _nextAt = -1;

    public override string Name => "boss_drops_claimable_after_clear";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, new DropTable
            {
                Rolls = 4,
                Entries = [new DropEntry { ItemId = LootBench.Sword, Weight = 1 }, new DropEntry { ItemId = LootBench.Boots, Weight = 1 }],
                RarityWeights = [1, 1, 1, 1, 1],
            }), "the boss always drops four pieces of gear; every other kind nothing");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the run ended with the boss's four drops in the final room", ctx =>
            {
                ctx.Log($"run ended on frame {_b.B.EndFrame}; boss drops {string.Join("; ", _boss.Select(LootBench.Text))}");
                return _b.B.EndFrame > 0 && _boss.Count == 4;
            })
            .Check(Last, "after the beat only the banner showed: panel not open, no input gate, not in AnyOpen, under the revive panel", ctx =>
            {
                ctx.Log(_atBanner ?? "never looked");
                return _atBanner == $"banner True '{RunResultsPanel.BannerText}', open False, gate False, any open False, drops 4, under the revive panel True";
            })
            .Check(Last, "the player walked to each drop and R took it, one per press, each into the inventory", ctx =>
            {
                ctx.Log($"walks {string.Join(", ", _walk.Walks.Select(w => $"{w.From:0.0} m in {w.Frames} frames"))}; claims {string.Join(", ", _b.Claims.Select(LootBench.Text))}; held {_held}");
                var taken = _b.Claims.Where(c => c.Result == ClaimResult.Took).Select(c => c.From!.Item.Id).ToList();
                return _walk.Walks.Count == 4 && _b.Claims.Count == 4 && taken.Count == 4 && taken.ToHashSet().SetEquals(_boss.Select(d => d.Item.Id))
                    && _held == string.Join(",", _boss.Select(d => d.Item.Id).Order());
            })
            .Check(Last, "the panel opened the data's delay after the last pickup (within one tick), never while drops were left", ctx =>
            {
                var delay = LootBench.Drops.Look.ResultsDelayTicks;
                ctx.Log($"last claim on tick {_b.LastClaimTick}, delay {delay}; opened on frame {_openFrame} (tick {_openTick}); open with drops left {_b.OpenedWithDropsLeft} frames, gate with drops left {_b.GateWithDropsLeft}");
                return delay == 45 && _openTick - _b.LastClaimTick >= delay && _openTick - _b.LastClaimTick <= delay + 1
                    && _b.OpenedWithDropsLeft == 0 && _b.GateWithDropsLeft == 0;
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        if (!_b.Step(ctx, out var run)) return;
        var since = ctx.Frame - _b.B.EndFrame;
        var results = ResultsBench.Results(run);
        var player = ResultsBench.Player(run);
        if (since == 1) _boss.AddRange(BossDropsBench.RoomDrops(run));
        if (since == PickUpsFrom - 1)
        {
            var revive = (CanvasLayer)ctx.Tree.GetFirstNodeInGroup(RevivePanel.Group);
            _atBanner = $"banner {results.BannerShown} '{results.Banner.Text}', open {results.IsOpen}, gate {UiInputGate.IsHeld}, any open {RunEndPanel.AnyOpen}, drops {BossDropsBench.DropsLeft(run)}, under the revive panel {results.BannerLayer.Layer < revive.Layer}";
            ctx.Screenshot("banner");
        }
        if (since >= PickUpsFrom && !_walk.Walking && _pressAt < 0 && ctx.Frame >= _nextAt && BossDropsBench.RoomDrops(run) is { Count: > 0 } left)
        {
            var p = player.GlobalPosition;
            _walk.To(ctx, player, LootBench.At(left.OrderBy(d => LootBench.Flat(p, d.Place)).First()));
        }
        // Three frames to come to a stop after W is let go, then R; the next walk starts three frames after that.
        if (_walk.Step(ctx, player, ctx.Scene.GetNode<ThirdPersonCamera>("PlayerCamera"))) _pressAt = ctx.Frame + 3;
        if (ctx.Frame == _pressAt)
        {
            _b.PressPickUp(ctx);
            _pressAt = -1;
            _nextAt = ctx.Frame + 3;
        }
        if (_openFrame < 0 && results.IsOpen)
        {
            _openFrame = ctx.Frame;
            _openTick = results.ShownOnTick;
            var items = GearBench.Items(player);
            _held = string.Join(",", items.Inventory.Slots.Where(i => i is not null).Select(i => i!.Id).Order());
            ctx.Screenshot("results");
        }
    }
}

/// <summary>
/// <c>full_bag_can_still_free_a_slot_at_the_boss</c>: first the player throws 16 items in the first room (the throw cap there:
/// a 17th is refused) and fills the bag again. In the final room, with a full bag, the boss's drop can't be taken ("Inventory
/// full") and the banner stays without the input gate, so the player can still throw an item out of the bag (away from the
/// drop; the cap counts per room) and then take the boss's drop. The thrown item still lies in the room, so the banner stays
/// until it is clicked, which opens the panel at once.
/// </summary>
public sealed class FullBagCanStillFreeASlotAtTheBossScenario : Scenario
{
    private const int Last = 1400;
    private const int Act = 100;

    private readonly BossDropsBench _b = new();
    private GroundDrop? _boss;
    private string? _earlier;
    private string? _full;
    private string? _thrown;
    private string? _took;
    private string? _clicked;
    private GroundDrop? _throwDrop;

    public override string Name => "full_bag_can_still_free_a_slot_at_the_boss";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            var weights = new int[Rarities.Count];
            weights[(int)Rarity.Mythic] = 1;
            _b.Start(ctx, new DropTable { Rolls = 1, Entries = [new DropEntry { ItemId = LootBench.Boots, Weight = 1 }], RarityWeights = weights });
            LootBench.FillInventory(ResultsBench.Player(ctx.Scene));
            _b.BeforeFinalRoom = ThrowInTheFirstRoom;
        }, "the boss always drops Mythic boots; the inventory is full");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "16 throws in the first room were taken and a 17th refused by the cap; the bag was full again", ctx =>
            {
                ctx.Log(_earlier ?? "never thrown");
                var cap = LootBench.Drops.Floor.Tuning.MaxThrownDropsPerPlayer;
                return cap == 16 && _earlier == $"{cap} taken, then ThrowLimit, in the first room {cap}, free after refilling 0";
            })
            .Check(Last, "R on the boss's drop with a full bag: Full, the drop stayed, the cue showed, still only the banner", ctx =>
            {
                ctx.Log(_full ?? "never tried");
                return _boss is not null && _full == $"Full, drop there True, HUD '{LootHud.FullText}', banner True, open False, gate False";
            })
            .Check(Last, "a sword thrown out of the bag 5 m away landed in the room and freed a slot; still only the banner", ctx =>
            {
                ctx.Log(_thrown ?? "never thrown");
                return _thrown == "None, in the room True, free 1, banner True, open False";
            })
            .Check(Last, "R on the boss's drop then took it; the thrown sword stayed, so still only the banner", ctx =>
            {
                ctx.Log(_took ?? "never tried");
                return _took == $"Took #{_boss!.Id} x1, free 0, drops left 1, banner True, open False, gate False";
            })
            .Check(Last, "clicking the banner opened the panel fully at once, the thrown sword still on the floor", ctx =>
            {
                ctx.Log(_clicked ?? "never clicked");
                return _clicked == "open True, banner False, gate True, any open True, drops left 1";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    /// <summary>In the first room's north half (clear of its entry trigger), throws slot by slot until the cap refuses one, then refills.</summary>
    private void ThrowInTheFirstRoom(ScenarioContext ctx, DungeonRun run)
    {
        var player = ResultsBench.Player(run);
        player.Teleport(run.Rooms[0].GlobalPosition with { Y = 0 } + new Vector3(0, 0, -5), 0f);
        var taken = 0;
        var refusal = ItemRefusal.None;
        for (var slot = 0; slot < 40 && refusal == ItemRefusal.None; slot++)
        {
            refusal = LootBench.Drops.Throw(player, slot, 1, out _);
            if (refusal == ItemRefusal.None) taken++;
        }
        var room = LootBench.Drops.RoomBounds(run.Rooms[0]);
        var inRoom = LootBench.Drops.Floor.Drops.Count(d => d.ThrownBy == player.PlayerId && d.Room == room);
        LootBench.FillInventory(player);
        _earlier = $"{taken} taken, then {refusal}, in the first room {inRoom}, free after refilling {GearBench.Items(player).Inventory.FreeSlots}";
    }

    private void Step(ScenarioContext ctx)
    {
        if (!_b.Step(ctx, out var run)) return;
        var since = ctx.Frame - _b.B.EndFrame;
        var results = ResultsBench.Results(run);
        var player = ResultsBench.Player(run);
        var items = GearBench.Items(player);
        string Panel() => $"banner {results.BannerShown}, open {results.IsOpen}";
        if (since == 1)
        {
            var drops = BossDropsBench.RoomDrops(run);
            _boss = drops.Count == 1 ? drops[0] : throw new ScenarioFailure($"setup: {drops.Count} drops in the final room");
        }
        if (since == Act) _b.PickUpAt(ctx, run, LootBench.At(_boss!));
        if (since == Act + 2)
        {
            var o = LootBench.Drops.LastClaims;
            _full = $"{(o.Count == 1 ? LootBench.Text(o[0]) : "none")}, drop there {LootBench.Find(_boss!.Id) is not null}, HUD '{LootBench.Drops.Hud.Shown}', {Panel()}, gate {UiInputGate.IsHeld}";
        }
        if (since == Act + 4)
        {
            // 5 m from the drop, towards the room's middle (or past it), so the thrown sword is out of reach from the drop.
            var centre = run.Rooms[ResultsBench.FinalRoom].GlobalPosition with { Y = 0 };
            var from = LootBench.At(_boss!);
            var away = (centre - from).Length() > 0.5f ? (centre - from).Normalized() : Vector3.Right;
            player.Teleport(from + away * 5f, 0f);
        }
        if (since == Act + 6)
        {
            var refusal = LootBench.Drops.Throw(player, 0, 1, out _throwDrop);
            var room = LootBench.Drops.RoomBounds(run.Rooms[ResultsBench.FinalRoom]);
            _thrown = $"{refusal}, in the room {_throwDrop?.Room == room}, free {items.Inventory.FreeSlots}, {Panel()}";
        }
        if (since == Act + 8) _b.PickUpAt(ctx, run, LootBench.At(_boss!));
        if (since == Act + 10)
        {
            var o = LootBench.Drops.LastClaims;
            _took = $"{(o.Count == 1 ? LootBench.Text(o[0]) : "none")}, free {items.Inventory.FreeSlots}, drops left {BossDropsBench.DropsLeft(run)}, {Panel()}, gate {UiInputGate.IsHeld}";
        }
        if (since == Act + 12) results.Banner.EmitSignal(BaseButton.SignalName.Pressed);
        if (since == Act + 13)
            _clicked = $"open {results.IsOpen}, banner {results.BannerShown}, gate {UiInputGate.IsHeld}, any open {RunEndPanel.AnyOpen}, drops left {BossDropsBench.DropsLeft(run)}";
    }
}

/// <summary>
/// <c>thrown_corridor_drop_not_claimable_from_room</c>: an item thrown in the corridor north of the first room belongs to the
/// corridor. R from inside the room, within pick-up range of it, takes nothing; R from the corridor takes it.
/// </summary>
public sealed class ThrownCorridorDropScenario : Scenario
{
    private static readonly Vector3 InCorridor = new(0, 0, -11f);
    private static readonly Vector3 InRoom = new(0, 0, -9.4f);
    private static readonly Vector3 FurtherIn = new(0, 0, -11.8f);

    private GroundDrop? _drop;
    private string? _thrown;
    private string? _fromRoom;
    private string? _fromCorridor;

    public override string Name => "thrown_corridor_drop_not_claimable_from_room";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = ResultsBench.Player(ctx.Scene);
            player.GodMode = true;
            GearBench.Give(GearBench.Items(player), LootBench.Sword);
            player.Teleport(InCorridor, 0f);
        }, "a sword in the bag; stand in the corridor north of the first room")
        .At(2, ctx =>
        {
            var player = ResultsBench.Player(ctx.Scene);
            var refusal = LootBench.Drops.Throw(player, 0, 1, out _drop);
            var room = LootBench.Drops.RoomBounds(DungeonBench.Run(ctx).Rooms[0]);
            _thrown = $"{refusal} from ({player.GlobalPosition.X:0.00}, {player.GlobalPosition.Z:0.00}): {(_drop is null ? "none" : LootBench.Text(_drop))}, area {_drop?.Room}, room {room}";
            if (_drop is null) throw new ScenarioFailure($"setup: the throw failed: {_thrown}");
        }, "throw it")
        .At(3, ctx => ResultsBench.Player(ctx.Scene).Teleport(InRoom, Mathf.Pi), "step back into the room")
        .Tap(5, InputActions.PickUp)
        .At(6, ctx =>
        {
            var p = ResultsBench.Player(ctx.Scene).GlobalPosition;
            var o = LootBench.Drops.LastClaims;
            _fromRoom = $"{(o.Count == 1 ? LootBench.Text(o[0]) : "none")}, {LootBench.Flat(p, _drop!.Place):0.00} m away, in the room {LootBench.Drops.RoomBounds(DungeonBench.Run(ctx).Rooms[0]).Contains(p.X, p.Z)}, drop there {LootBench.Find(_drop.Id) is not null}";
        }, "after R from the room")
        .At(7, ctx => ResultsBench.Player(ctx.Scene).Teleport(FurtherIn, 0f), "step into the corridor")
        .Tap(9, InputActions.PickUp)
        .At(10, _ =>
        {
            var o = LootBench.Drops.LastClaims;
            _fromCorridor = $"{(o.Count == 1 ? LootBench.Text(o[0]) : "none")}, drop there {LootBench.Find(_drop!.Id) is not null}";
        }, "after R from the corridor")
        .Check(11, "the thrown sword belongs to the corridor, not the room", ctx =>
        {
            ctx.Log(_thrown ?? "");
            var room = LootBench.Drops.RoomBounds(DungeonBench.Run(ctx).Rooms[0]);
            return _drop is { } d && d.Room != room && d.Room.Contains(d.Place.X, d.Place.Z) && !room.Contains(d.Place.X, d.Place.Z);
        })
        .Check(11, "R from inside the room, within range, took nothing", ctx =>
        {
            ctx.Log(_fromRoom ?? "");
            var range = LootBench.Drops.Floor.Tuning.PickupRange;
            return _fromRoom is { } t && t.StartsWith("Nothing, ") && t.EndsWith(", in the room True, drop there True")
                && LootBench.Flat(InRoom, _drop!.Place) <= range - 0.1f;
        })
        .Check(11, "R from the corridor took it", ctx =>
        {
            ctx.Log(_fromCorridor ?? "");
            return _fromCorridor == $"Took #{_drop!.Id} x1, drop there False";
        })
        .End(11);
}

/// <summary>
/// The boss's live drop table (as the game rolls it, <see cref="LootSession.DropsOf"/>), rolled 10,000 times on a fixed seed:
/// Mythic runes drop, and are at most 1.2% of its rune drops (its rune rarity weights give 1%).
/// </summary>
public sealed class BossTableMythicRuneShareScenario : Scenario
{
    private const int Uses = 10_000;
    private const double MostMythicShare = 0.012;

    public override string Name => "boss_table_mythic_rune_share";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s) => s
        .Check(1, $"{Uses} rolls of the live boss table give Mythic runes, at most {MostMythicShare:P1} of the runes", ctx =>
        {
            var table = LootSession.DropsOf(LootBench.Kind("boss"));
            var catalog = LootSession.Current.Catalog;
            var rng = new LootRng(20261219);
            int runes = 0, mythic = 0;
            for (var i = 0; i < Uses; i++)
                foreach (var drop in table.Roll(rng, catalog))
                {
                    if (!catalog.TryGet(drop.DefinitionId, out var item) || item.Kind != ItemKind.Rune) continue;
                    runes++;
                    if (drop.Rarity == Rarity.Mythic) mythic++;
                }
            var share = runes == 0 ? 0 : (double)mythic / runes;
            ctx.Log($"{runes} runes, {mythic} Mythic ({share:P2}); weights [{string.Join(", ", table.RuneRarityWeights)}]");
            return runes > 0 && mythic > 0 && share <= MostMythicShare;
        })
        .End(2);
}

/// <summary>
/// One drop of each rarity in a row in the test room, for the rarity-beam screenshot (frame 3, "drop_beams"): each view has its
/// rarity's colour and height from the data, and the five colours differ.
/// </summary>
public sealed class GroundDropBeamsScenario : Scenario
{
    private readonly List<GroundDrop> _drops = [];

    public override string Name => "ground_drop_beams";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = GruntBench.Player(ctx);
            player.GodMode = true;
            player.Teleport(new Vector3(2, 0, 9), 0f);
            PlayerMovementScenario.Camera(ctx).SetLook(0f, Mathf.DegToRad(-12));
            var kind = LootBench.Kind("grunt");
            for (var r = 0; r < Rarities.Count; r++)
            {
                LootBench.Always(kind, LootBench.Sword, (Rarity)r);
                _drops.AddRange(LootBench.KillGruntAt(ctx, new Vector3(-2 + r * 2, 0, 2), $"Grunt{r}"));
            }
        }, "five grunts in a row, each dropping a sword of the next rarity")
        .Screenshot(3, "drop_beams")
        .Check(3, "five drops, one per rarity, each beam with its rarity's data colour and height, five different colours", ctx =>
        {
            var look = LootBench.Drops.Look;
            var views = _drops.Select(d => LootBench.Drops.ViewOf(d.Id)).ToList();
            ctx.Log(string.Join("; ", views.Select(v => $"{v?.Rarity}: {v?.BeamColor} {v?.BeamHeight}")));
            if (_drops.Count != Rarities.Count || views.Any(v => v is null)) return false;
            for (var r = 0; r < Rarities.Count; r++)
            {
                var c = look.BeamColor((Rarity)r);
                var color = new Color(c.R, c.G, c.B);
                var v = views[r]!;
                // What is drawn: the beam mesh's height and the beam and item materials' colour.
                if (v.Rarity != (Rarity)r || !v.BeamColor.IsEqualApprox(color) || !Mathf.IsEqualApprox(v.BeamHeight, look.BeamHeight((Rarity)r))
                    || v.Beam is not { Mesh: CylinderMesh beam, MaterialOverride: StandardMaterial3D beamMaterial } || !Mathf.IsEqualApprox(beam.Height, v.BeamHeight)
                    || !new Color(beamMaterial.AlbedoColor, 1f).IsEqualApprox(color)
                    || v.Item is not { MaterialOverride: StandardMaterial3D itemMaterial } || !itemMaterial.AlbedoColor.IsEqualApprox(color)) return false;
            }
            return views.Select(v => v!.BeamColor.ToHtml()).Distinct().Count() == Rarities.Count;
        })
        .End(3);
}

/// <summary>
/// An R press between the two presses of a two-press sequence (a test sequence <c>L R</c> matched on the player's own input
/// buffer, as <c>input_commands</c> does) doesn't break it: the buffer's chain is still L then R, and the sequence fires. The
/// shipped sequences are one press each, so this is the case where R as a sequence link would show.
/// </summary>
public sealed class PickupPressKeepsTwoPressSequenceScenario : Scenario
{
    private string? _chain;
    private bool _fired;
    private int _claims;

    public override string Name => "pickup_press_keeps_two_press_sequence";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            AttackWatch.Player(ctx).GodMode = true;
            DodgeSetup.Place(ctx, new Vector3(4, 0, 4));
            LootBench.Drops.Claimed += _ => _claims++;
        }, "the player in the open")
        .Tap(8, InputActions.AttackLeft)
        .Tap(10, InputActions.PickUp)
        .Tap(12, InputActions.AttackRight)
        .At(13, ctx =>
        {
            var pi = AttackWatch.Pi(ctx);
            _chain = string.Join(" ", pi.Buffer.Chain(pi.Tick).Select(c => c.Kind));
            var matcher = new SequenceMatcher<string>([KeyValuePair.Create("pair", InputSequence.Parse("L R"))]);
            _fired = matcher.TryFire(pi.Buffer, pi.Tick, _ => true, out var id) && id == "pair";
        }, "match L R on the buffer")
        .Check(14, "the R press was seen (one claim) and the chain is L then R, which fires L R", ctx =>
        {
            ctx.Log($"claims {_claims}, chain [{_chain}], fired {_fired}");
            return _claims == 1 && _chain == "AttackLeft AttackRight" && _fired;
        })
        .End(14);
}

/// <summary>
/// Data check over a scene with ground drops: every world-layer box whose top is above the floor and that reaches into an area's
/// scatter rectangle (the area moved in by the drop's size) is in <see cref="GroundDrops.BlockedGroup"/> (itself or a parent),
/// so no drop scatters into or onto it; every trigger that changes the scene (the dungeon archway) is blocked too, wherever it
/// is. Non-box world shapes reaching into an area are reported as well, since the blocked footprints are boxes only.
/// </summary>
public abstract class LootAreasClearScenario : Scenario
{
    /// <summary>A box whose top is at most this high is floor.</summary>
    private const float FloorTop = 0.05f;

    /// <summary>
    /// A box whose bottom is at least this high is overhead (lintels, ceilings): bodies stand under it and a drop settles
    /// down from below it, so it can't hold a drop.
    /// </summary>
    private const float OverheadBottom = 3f;

    public override void Build(ScenarioScript s) => s
        .Check(1, "every world box above the floor inside a scatter area, and every scene-change trigger, is blocked", ctx =>
        {
            var drops = LootBench.Drops;
            var areas = drops.Areas();
            var radius = drops.Look.DropRadius;
            var scatter = areas.Rooms.Concat(areas.Others).Concat(areas.Floor is { } f ? [f] : []).Select(a => a.Inset(radius)).ToList();
            var bad = new List<string>();
            var boxes = 0;
            var overhead = 0;
            foreach (var body in Descendants<CollisionObject3D>(ctx.Scene))
            {
                var changesScene = body is DungeonArchway;
                if ((body.CollisionLayer & 1u) == 0 && !changesScene) continue;
                var blocked = InBlockedGroup(body);
                foreach (var shape in Descendants<CollisionShape3D>(body))
                {
                    if (shape.Disabled || shape.Shape is null) continue;
                    if (shape.Shape is not BoxShape3D box)
                    {
                        bad.Add($"{ctx.Scene.GetPathTo(shape)}: a {shape.Shape.GetType().Name}, not a box");
                        continue;
                    }
                    boxes++;
                    var footprint = GroundDrops.Footprint(shape.GlobalTransform, box.Size);
                    var halfHeight = box.Size.Y * shape.GlobalTransform.Basis.Scale.Y / 2f;
                    var top = shape.GlobalPosition.Y + halfHeight;
                    var bottom = shape.GlobalPosition.Y - halfHeight;
                    var inArea = scatter.Any(a => Overlaps(a, footprint));
                    if (changesScene && !blocked) bad.Add($"{ctx.Scene.GetPathTo(shape)}: changes the scene and isn't blocked");
                    else if (inArea && top > FloorTop && bottom < OverheadBottom && !blocked)
                        bad.Add($"{ctx.Scene.GetPathTo(shape)}: {bottom:0.00} to {top:0.00} m, footprint {footprint}");
                    else if (inArea && bottom >= OverheadBottom) overhead++;
                }
            }
            ctx.Log($"{boxes} world boxes ({overhead} overhead), {scatter.Count} scatter areas; not blocked: {(bad.Count == 0 ? "none" : string.Join("; ", bad))}");
            return boxes > 0 && scatter.Count > 0 && bad.Count == 0;
        })
        .End(2);

    private static bool InBlockedGroup(Node node)
    {
        for (Node? n = node; n is not null; n = n.GetParent())
            if (n.IsInGroup(GroundDrops.BlockedGroup)) return true;
        return false;
    }

    /// <summary>Overlap with some area: touching edges don't count (a wall against the room's edge).</summary>
    private static bool Overlaps(GroundBounds a, GroundBounds b) => a.MinX < b.MaxX && b.MinX < a.MaxX && a.MinZ < b.MaxZ && b.MinZ < a.MaxZ;

    private static IEnumerable<T> Descendants<T>(Node root) where T : Node
    {
        foreach (var child in root.GetChildren())
        {
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }
}

public sealed class TestRoomLootAreasClearScenario : LootAreasClearScenario
{
    public override string Name => "test_room_loot_areas_clear";
    public override string ScenePath => DungeonBench.TestRoom;
}

public sealed class DungeonLootAreasClearScenario : LootAreasClearScenario
{
    public override string Name => "dungeon_loot_areas_clear";
    public override string ScenePath => DungeonRun.DungeonScene;
}

/// <summary>
/// <c>boss_drops_wait_with_zero_beat</c>: with the results panel's beat at 0 and a boss table that always drops, the panel is due
/// on the boss's killing tick, while its drops are still being made. On the frame after the kill the drops lie in the final room
/// and only the banner shows: the panel isn't open and the input gate isn't held.
/// </summary>
public sealed class BossDropsWaitWithZeroBeatScenario : Scenario
{
    private const int Last = 2400;

    private readonly BossDropsBench _b = new();
    private string? _after;

    public override string Name => "boss_drops_wait_with_zero_beat";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _b.Start(ctx, new DropTable
                {
                    Rolls = 3,
                    Entries = [new DropEntry { ItemId = LootBench.Sword, Weight = 1 }],
                    RarityWeights = [1, 1, 1, 1, 1],
                });
                ResultsBench.Results(ctx.Scene).ShowDelayTicks = 0;
            }, "the boss always drops three swords; the results panel's beat is 0");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the run ended", _ => _b.B.EndFrame > 0);
        s.Check(Last, "on the frame after the kill the drops lay in the final room and only the banner showed", ctx =>
            {
                ctx.Log($"run ended on frame {_b.B.EndFrame}; the frame after: {_after ?? "never looked"}");
                return _after == "drops 3, banner True, open False, gate False, any open False";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        if (!_b.Step(ctx, out var run) || _after is not null) return;
        if (ctx.Frame != _b.B.EndFrame + 1) return;
        var results = ResultsBench.Results(run);
        _after = $"drops {BossDropsBench.DropsLeft(run)}, banner {results.BannerShown}, open {results.IsOpen}, gate {UiInputGate.IsHeld}, any open {RunEndPanel.AnyOpen}";
    }
}

/// <summary>
/// Two grunts with a table that always drops three swords die at the same point on the same tick in the test room: all six drops
/// keep the data's minimum gap from each other, so no beam hides inside another kill's.
/// </summary>
public sealed class GroundDropTwoKillsKeepGapScenario : Scenario
{
    private static readonly Vector3 Death = new(4, 0, 2);

    private readonly List<GroundDrop> _landed = [];
    private long _firstTick = -1, _secondTick = -1;

    public override string Name => "ground_drop_two_kills_keep_gap";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GruntBench.Player(ctx).GodMode = true;
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Sword, Rarity.Common, rolls: 3);
            _firstTick = (long)Engine.GetPhysicsFrames();
            _landed.AddRange(LootBench.KillGruntAt(ctx, Death, "GruntA"));
            _secondTick = (long)Engine.GetPhysicsFrames();
            _landed.AddRange(LootBench.KillGruntAt(ctx, Death, "GruntB"));
        }, "two grunts that always drop three swords die at the same point on the same tick")
        .Check(1, "six drops landed, every pair at least the minimum gap apart", ctx =>
        {
            var gap = LootBench.Drops.Floor.Tuning.MinDropGap;
            var closest = float.PositiveInfinity;
            for (var i = 0; i < _landed.Count; i++)
                for (var j = i + 1; j < _landed.Count; j++)
                    closest = Mathf.Min(closest, new Vector2(_landed[i].Place.X - _landed[j].Place.X, _landed[i].Place.Z - _landed[j].Place.Z).Length());
            ctx.Log($"ticks {_firstTick} and {_secondTick}; gap {gap}; closest pair {closest:0.000} m; {string.Join("; ", _landed.Select(LootBench.Text))}");
            return _firstTick == _secondTick && gap > 0 && _landed.Count == 6 && closest >= gap - 1e-3f;
        })
        .End(1);
}

/// <summary>
/// <c>loot_rolls_ignore_floor_state</c>: with the session seed fixed and grunt A always dropping two swords, what grunt C drops
/// doesn't depend on whether A's drops were picked up first. Path 2 (no R): seed, kill A, B and C at one point. Path 1, far
/// away: the same seed, kill A, take both drops with R, then kill B and C. B's drops land elsewhere in the two paths (its scatter
/// was redrawn around A's drops in path 2), and C's items and rarities are the same.
/// </summary>
public sealed class LootRollsIgnoreFloorStateScenario : Scenario
{
    private const ulong Seed = 20261224;
    private static readonly Vector3 WithDrops = new(-4, 0, 2);
    private static readonly Vector3 PickedUp = new(4, 0, 2);

    private IReadOnlyList<GroundDrop> _a = [];
    private IReadOnlyList<GroundDrop> _bKept = [], _cKept = [], _bTaken = [], _cTaken = [];
    private string? _taken;

    public override string Name => "loot_rolls_ignore_floor_state";
    public override string ScenePath => DungeonBench.TestRoom;

    private static void Mixed() => LootSession.SetDrops(LootBench.Kind("grunt"), new DropTable
    {
        Rolls = 4,
        Entries = [new DropEntry { ItemId = LootBench.Sword, Weight = 1 }, new DropEntry { ItemId = LootBench.Boots, Weight = 1 }],
        RarityWeights = [1, 1, 1, 1, 1],
    });

    private static string Items(IEnumerable<GroundDrop> drops) => string.Join(", ", drops.Select(d => $"{d.Item.DefinitionId} {d.Item.Rarity} x{d.Item.Count}"));

    private static string Offsets(IEnumerable<GroundDrop> drops, Vector3 death) =>
        string.Join(", ", drops.Select(d => $"({d.Place.X - death.X:0.00}, {d.Place.Z - death.Z:0.00})"));

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GruntBench.Player(ctx).GodMode = true;
            LootSession.SetSeed(Seed);
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Sword, Rarity.Common, rolls: 2);
            LootBench.KillGruntAt(ctx, WithDrops, "KeptA");
            Mixed();
            _bKept = LootBench.KillGruntAt(ctx, WithDrops, "KeptB");
            _cKept = LootBench.KillGruntAt(ctx, WithDrops, "KeptC");
            LootSession.SetSeed(Seed);
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Sword, Rarity.Common, rolls: 2);
            _a = LootBench.KillGruntAt(ctx, PickedUp, "TakenA");
            if (_a.Count != 2) throw new ScenarioFailure($"setup: A dropped {_a.Count}");
            GruntBench.Player(ctx).Teleport(LootBench.At(_a[0]), 0f);
        }, "path 2: seed, A, B and C, no R; path 1: the same seed, A; stand on A's first drop")
        .Tap(2, InputActions.PickUp)
        .At(4, ctx => GruntBench.Player(ctx).Teleport(LootBench.At(_a[1]), 0f), "stand on A's second drop")
        .Tap(5, InputActions.PickUp)
        .At(7, ctx =>
        {
            _taken = $"A's drops there {LootBench.Find(_a[0].Id) is not null} {LootBench.Find(_a[1].Id) is not null}";
            Mixed();
            _bTaken = LootBench.KillGruntAt(ctx, PickedUp, "TakenB");
            _cTaken = LootBench.KillGruntAt(ctx, PickedUp, "TakenC");
        }, "path 1: after taking A's drops, B and C")
        .Check(8, "R took both of A's drops in path 1", ctx =>
        {
            ctx.Log(_taken ?? "");
            return _taken == "A's drops there False False";
        })
        .Check(8, "B's scatter was redrawn around A's drops: B landed elsewhere in the two paths, with the same items", ctx =>
        {
            ctx.Log($"B kept: {Items(_bKept)} at {Offsets(_bKept, WithDrops)}; B taken: {Items(_bTaken)} at {Offsets(_bTaken, PickedUp)}");
            return _bKept.Count == 4 && Items(_bKept) == Items(_bTaken) && Offsets(_bKept, WithDrops) != Offsets(_bTaken, PickedUp);
        })
        .Check(8, "C dropped the same items and rarities in both paths", ctx =>
        {
            ctx.Log($"C kept: {Items(_cKept)}; C taken: {Items(_cTaken)}");
            return _cKept.Count == 4 && Items(_cKept) == Items(_cTaken);
        })
        .End(8);
}

/// <summary>
/// <c>corner_kills_keep_gap</c>: ten grunts, each always dropping one sword, die 0.3 m from a corner of the test room's floor
/// rectangle: every pair of the ten drops is at least the data's minimum gap apart, all inside the floor's scatter area.
/// </summary>
public sealed class CornerKillsKeepGapScenario : Scenario
{
    private readonly List<GroundDrop> _landed = [];
    private Vector3 _death;
    private string? _timing;

    public override string Name => "corner_kills_keep_gap";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GruntBench.Player(ctx).GodMode = true;
            if (LootBench.Drops.Areas().AreaAt(0, 0, out _) is not { } floor) throw new ScenarioFailure("setup: no floor rectangle");
            _death = new Vector3(floor.MaxX - 0.3f, 0, floor.MaxZ - 0.3f);
            LootBench.Always(LootBench.Kind("grunt"), LootBench.Sword, Rarity.Common);
            var slowest = 0.0;
            for (var i = 0; i < 10; i++)
            {
                // Wall-clock time for the log only (the kill, scatter, settle and view); nothing in the game reads it.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                _landed.AddRange(LootBench.KillGruntAt(ctx, _death, $"Grunt{i}"));
                slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
            }
            _timing = $"slowest kill {slowest:0.00} ms";
        }, "ten grunts that always drop one sword die 0.3 m from the floor's south-east corner")
        .Check(1, "ten drops landed, every pair at least the minimum gap apart, all inside the floor's area", ctx =>
        {
            var gap = LootBench.Drops.Floor.Tuning.MinDropGap;
            var closest = float.PositiveInfinity;
            var farthest = 0f;
            for (var i = 0; i < _landed.Count; i++)
            {
                farthest = Mathf.Max(farthest, LootBench.Flat(_death, _landed[i].Place));
                for (var j = i + 1; j < _landed.Count; j++)
                    closest = Mathf.Min(closest, new Vector2(_landed[i].Place.X - _landed[j].Place.X, _landed[i].Place.Z - _landed[j].Place.Z).Length());
            }
            var room = _landed.Count > 0 ? _landed[0].Room : default;
            ctx.Log($"death {_death}; gap {gap}; closest pair {closest:0.000} m; farthest {farthest:0.00} m; {_timing}; {string.Join("; ", _landed.Select(LootBench.Text))}");
            return gap > 0 && _landed.Count == 10 && closest >= gap - 1e-3f && _landed.All(d => d.Room == room && room.Contains(d.Place.X, d.Place.Z));
        })
        .End(1);
}

/// <summary>
/// <c>pickup_blocked_while_the_gate_is_held</c>: after the final clear, with one of the boss's drops left, the banner is clicked,
/// so the results panel opens and holds the input gate. R pressed while standing on the drop takes nothing: the drop stays, the
/// inventory doesn't change and no claim is made.
/// </summary>
public sealed class PickupBlockedWhileTheGateIsHeldScenario : Scenario
{
    private const int Last = 2400;
    private const int Act = 100;

    private readonly BossDropsBench _b = new();
    private GroundDrop? _drop;
    private string? _opened;
    private string? _pressed;
    private string? _after;
    private int _heldBefore = -1;

    public override string Name => "pickup_blocked_while_the_gate_is_held";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx => _b.Start(ctx, new DropTable
            {
                Rolls = 1,
                Entries = [new DropEntry { ItemId = LootBench.Sword, Weight = 1 }],
                RarityWeights = [1, 1, 1, 1, 1],
            }), "the boss always drops one sword; every other kind nothing");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "after a banner click the panel was open and held the gate, with the drop left", ctx =>
            {
                ctx.Log($"run ended on frame {_b.B.EndFrame}; {_opened ?? "never clicked"}");
                return _opened == "open True, gate True, drops left 1, standing on it True";
            })
            .Check(Last, "R was pressed then", ctx =>
            {
                ctx.Log(_pressed ?? "never pressed");
                return _pressed == "R pressed True, gate True";
            })
            .Check(Last, "R under the gate took nothing: the drop stayed, the inventory didn't change, no claim", ctx =>
            {
                ctx.Log(_after ?? "never looked");
                return _after == $"drop there True, held {_heldBefore}, claims 0";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        if (!_b.Step(ctx, out var run)) return;
        var since = ctx.Frame - _b.B.EndFrame;
        var results = ResultsBench.Results(run);
        var player = ResultsBench.Player(run);
        var items = GearBench.Items(player);
        if (since == Act && BossDropsBench.RoomDrops(run) is { Count: 1 } left)
        {
            _drop = left[0];
            player.Teleport(LootBench.At(_drop), 0f);
            _heldBefore = items.Inventory.Slots.Count(i => i is not null);
            results.Banner.EmitSignal(BaseButton.SignalName.Pressed);
        }
        if (since == Act + 2 && _drop is not null)
        {
            _opened = $"open {results.IsOpen}, gate {UiInputGate.IsHeld}, drops left {BossDropsBench.DropsLeft(run)}, standing on it {LootBench.Flat(player.GlobalPosition, _drop.Place) < 0.3f}";
            _b.PressPickUp(ctx);
        }
        if (since == Act + 3 && _drop is not null) _pressed = $"R pressed {Input.IsActionPressed(InputActions.PickUp)}, gate {UiInputGate.IsHeld}";
        if (since == Act + 6 && _drop is not null)
            _after = $"drop there {LootBench.Find(_drop.Id) is not null}, held {items.Inventory.Slots.Count(i => i is not null)}, claims {_b.Claims.Count}";
    }
}

/// <summary>
/// <c>dungeon_room_clear_shipped_drops</c>: the run's first combat room is cleared by killing its enemies, with every kind's
/// shipped drop table (no session override) and the run's loot seed pinned, so the shipped tables give at least 3 drops there (a
/// seed whose kills drop fewer is a setup error). Each drop lies inside that room's scatter area and is owned by the room, and no
/// engine error is logged (the runner fails the scenario on any). Its settle and gap checks only confirm that the shipped data
/// runs cleanly through a real room; those rules are owned by <c>ground_drop_two_kills_keep_gap</c>, <c>corner_kills_keep_gap</c>
/// and the settle scenarios (<c>ground_drop_pickup</c>, <c>ground_drop_air_kill</c>).
/// </summary>
public sealed class DungeonRoomClearShippedDropsScenario : Scenario
{
    private const int Last = 600;
    private const int FirstRoom = 0;
    private const ulong RunSeed = 4;
    private const int LeastDrops = 3;

    private readonly List<GroundDrop> _landed = [];
    private int _startFrame = -1;
    private int _clearedFrame = -1;
    private int _kills;

    public override string Name => "dungeon_room_clear_shipped_drops";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                var run = DungeonBench.Run(ctx);
                ResultsBench.Player(run).GodMode = true;
                LootSession.SetSeed(RunSeed);
                run.RunStarted += _ => _startFrame = ctx.Frame;
                run.Rooms[FirstRoom].FlowEvent += e =>
                {
                    if (e.Kind == RoomEventKind.Cleared && _clearedFrame < 0) _clearedFrame = ctx.Frame;
                };
                LootBench.Drops.Landed += (_, drops) => _landed.AddRange(drops);
            }, "keep every shipped drop table (the runner starts a new loot session, and nothing here sets a table); pin the run's loot seed; watch the first room and the drops");
        s.Press(1, InputActions.MoveForward);
        for (var f = 1; f <= Last; f++) s.At(f, Step, "into the first room, kill its enemies until it clears");
        s.Check(Last, "the run started and the first room cleared after its enemies were killed", ctx =>
            {
                ctx.Log($"run started on frame {_startFrame}, room cleared on frame {_clearedFrame}, {_kills} killed");
                return _startFrame > 0 && _clearedFrame > _startFrame && _kills > 0;
            })
            .At(Last, ctx =>
            {
                ctx.Log($"seed {RunSeed}: {_landed.Count} drops from {_kills} kills");
                if (_landed.Count < LeastDrops) throw new ScenarioFailure($"setup: seed {RunSeed} gave {_landed.Count} drops, fewer than {LeastDrops}; pick another seed");
            }, "the pinned seed gave enough drops to check")
            .Check(Last, "each drop lies inside the room's scatter area, owned by the room, settled on the floor, the gap from the others", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var room = LootBench.Drops.RoomBounds(run.Rooms[FirstRoom]);
                var area = room.Inset(LootBench.Drops.Look.DropRadius);
                var floorY = run.Rooms[FirstRoom].GlobalPosition.Y;
                var gap = LootBench.Drops.Floor.Tuning.MinDropGap;
                var closest = float.PositiveInfinity;
                for (var i = 0; i < _landed.Count; i++)
                    for (var j = i + 1; j < _landed.Count; j++)
                        closest = Mathf.Min(closest, new Vector2(_landed[i].Place.X - _landed[j].Place.X, _landed[i].Place.Z - _landed[j].Place.Z).Length());
                ctx.Log($"room {room}, floor at {floorY}; closest pair {closest:0.000} m (gap {gap}); {string.Join("; ", _landed.Select(d => LootBench.Text(LootBench.Find(d.Id) ?? d)))}");
                return _landed.All(d => LootBench.Find(d.Id) is { } now && now.Room == room && area.Contains(now.Place.X, now.Place.Z)
                    && LootBench.Drops.Areas().AreaAt(now.Place.X, now.Place.Z, out _) == room && Mathf.Abs(now.Place.Y - floorY) < 0.05f)
                    && closest >= gap - 1e-3f;
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        if (_startFrame < 0) return;
        if (ctx.Frame == _startFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
        if (ctx.Frame == _startFrame + 2) ResultsBench.IntoRoom(run, FirstRoom);
        if (ctx.Frame > _startFrame + 2 && _clearedFrame < 0) _kills += ResultsBench.KillAll(run.Rooms[FirstRoom]);
    }
}

/// <summary>
/// Working assumption 4: R does nothing for a player who is knocked down (<see cref="PickupRefusedWhileFlooredScenario"/>) or dead
/// (<see cref="PickupRefusedWhileDeadScenario"/>), with a drop at their feet. A second player, added far away, becomes the local
/// one and shares the scene's input, so the first player hears every R press without the revive panel holding the input gate
/// over them. First, as a control, R takes a drop at the first player's feet. Then a second drop lands at their feet, they are
/// floored or killed there, and R takes nothing: the drop stays and their inventory doesn't change.
/// </summary>
public abstract class PickupRefusedScenario : Scenario
{
    private const int Press = 12;

    private readonly List<string> _claims = [];
    private GroundDrop? _control, _drop;
    private string? _afterControl, _atPress, _after;
    private Hitbox? _strike;
    private int _heldBefore;

    /// <summary>True: the first player is killed; false: knocked down.</summary>
    protected abstract bool Dead { get; }

    public override string ScenePath => DungeonBench.TestRoom;

    private static GroundDrop ThrowAtFeet(PlayerController player)
    {
        var items = GearBench.Items(player);
        var slot = items.Inventory.Slots.ToList().FindIndex(i => i is not null);
        if (LootBench.Drops.Throw(player, slot, 1, out var drop) != ItemRefusal.None || drop is null) throw new ScenarioFailure("setup: the throw was refused");
        return drop;
    }

    private static int Held(PlayerController player) => GearBench.Items(player).Inventory.Slots.Count(i => i is not null);

    private static bool InRange(PlayerController player, GroundDrop drop)
    {
        var p = player.GlobalPosition;
        return LootBench.Drops.Floor.InRange(new System.Numerics.Vector3(p.X, p.Y, p.Z), drop);
    }

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var first = DodgeSetup.Player(ctx);
            DodgeSetup.Place(ctx, ReactionSetup.OpenSpot);
            var other = new PlayerController
            {
                Name = "OtherPlayer", PlayerId = 2, CollisionLayer = first.CollisionLayer, CollisionMask = first.CollisionMask,
                DodgeFrames = first.DodgeFrames, Attacks = first.Attacks, GuardFrames = first.GuardFrames, Reactions = first.Reactions,
                ReceivedFreezeBudget = first.ReceivedFreezeBudget, LifeData = first.LifeData, GodMode = true,
            };
            other.AddChild(new CollisionShape3D { Name = "Collision", Shape = first.GetNode<CollisionShape3D>("Collision").Shape, Position = new Vector3(0, 0.9f, 0) });
            ctx.Scene.AddChild(other);
            other.Teleport(ReactionSetup.OpenSpot + new Vector3(0, 0, 8));
            if (PlayerController.Local != other) throw new ScenarioFailure("setup: the second player isn't the local one");
            LootBench.Drops.Claimed += outcomes => _claims.Add($"{ctx.Frame}: {string.Join(", ", outcomes.Select(LootBench.Text))}");
            var items = GearBench.Items(first);
            for (var i = 0; i < 3; i++) GearBench.Give(items, LootBench.Sword);
            _control = ThrowAtFeet(first);
        }, "a second player 8 m away becomes the local one; the first throws a sword at their feet")
        .Tap(2, InputActions.PickUp)
        .At(4, ctx =>
        {
            var first = DodgeSetup.Player(ctx);
            _afterControl = $"control taken {LootBench.Find(_control!.Id) is null}";
            _drop = ThrowAtFeet(first);
            _heldBefore = Held(first);
            if (!Dead) _strike = ReactionSetup.EnemyStrike(ctx, "scenario_pickup_knockdown", ReactionSetup.OpenSpot, new Vector3(0, 0, -1f), hitStop: 0, knocksDown: true);
        }, "after the control R: a second sword at the first player's feet")
        .At(6, ctx =>
        {
            if (Dead) DodgeSetup.Player(ctx).Life.TakeDamage(DodgeSetup.Player(ctx).Life.Hp, 0, null);
            else _strike!.Activate(1);
        }, "the first player is killed, or floored by a knocks-down hit")
        .At(Press, ctx =>
        {
            var first = DodgeSetup.Player(ctx);
            var state = Dead ? $"dead {!first.IsLiving}" : $"floored {first.Motor.State == MotorState.KnockedDown}";
            _atPress = $"{state}, in range {InRange(first, _drop!)}, gate {UiInputGate.IsHeld}";
        }, "the first player lies next to the drop, the gate free")
        .Tap(Press, InputActions.PickUp)
        .At(Press + 2, ctx => _after = $"drop there {LootBench.Find(_drop!.Id) is not null}, held {Held(DodgeSetup.Player(ctx))}", "after R")
        .Check(Press + 3, "control: R took the drop at the first player's feet", ctx =>
        {
            ctx.Log($"{_afterControl}; claims [{string.Join(" | ", _claims)}]");
            return _afterControl == "control taken True";
        })
        .Check(Press + 3, "R with the drop in range and the gate free took nothing: the drop stayed, the inventory didn't change", ctx =>
        {
            ctx.Log($"at the press: {_atPress}; after: {_after}");
            return _atPress == $"{(Dead ? "dead" : "floored")} True, in range True, gate False" && _after == $"drop there True, held {_heldBefore}";
        })
        .End(Press + 3);
}

/// <summary><c>pickup_refused_while_floored</c>: see <see cref="PickupRefusedScenario"/>.</summary>
public sealed class PickupRefusedWhileFlooredScenario : PickupRefusedScenario
{
    public override string Name => "pickup_refused_while_floored";
    protected override bool Dead => false;
}

/// <summary><c>pickup_refused_while_dead</c>: see <see cref="PickupRefusedScenario"/>.</summary>
public sealed class PickupRefusedWhileDeadScenario : PickupRefusedScenario
{
    public override string Name => "pickup_refused_while_dead";
    protected override bool Dead => true;
}
