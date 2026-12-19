using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Telegraphs;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Enemies;
using Ashgate.Hits;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.Testing;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Items for the equipment scenarios: the shipped items plus test gear whose numbers make each effect easy to see, on the
/// shipped tunings with the caps opened up (the caps are the data checks' business, not these scenarios').
/// </summary>
internal static class GearBench
{
    public const string MpHelm = "gear.test_mp_helm";
    public const int MpHelmMax = 50;
    public const string DamageBlade = "gear.test_damage_blade";
    public const int BladeDamagePercent = 50;
    public const string WrathGloves = "gear.test_wrath_gloves";
    public const int GlovesWrathAdd = 1000;
    public const string Level5Helm = "gear.test_level5_helm";

    public static ItemCatalog TestCatalog()
    {
        var shipped = ItemLibrary.Current.Catalog;
        ItemData Gear(string id, string slot, ItemStats stats) => new() { Id = id, Name = id, Kind = ItemKind.Gear, Slot = slot, Stats = [stats] };
        var catalog = new ItemCatalog(
            [
                .. shipped.Items,
                Gear(MpHelm, "head", new ItemStats { MaxMp = MpHelmMax }),
                Gear(DamageBlade, "weapon", new ItemStats { SkillDamagePercent = BladeDamagePercent }),
                Gear(WrathGloves, "hands", new ItemStats { WrathRollMinAdd = GlovesWrathAdd, WrathRollMaxAdd = GlovesWrathAdd }),
                Gear(Level5Helm, "head", new ItemStats { MaxMp = 1 }) with { RequiredLevel = 5 },
            ],
            shipped.Tuning with { GearPercentCap = 100, GearMaxMpCapPercent = 100, WrathRollLowCapPercent = 50, WrathRollHighCapPercent = 60 },
            shipped.Enhancement);
        if (catalog.Problems.Count > 0) throw new ScenarioFailure($"test items: {string.Join(" | ", catalog.Problems)}");
        return catalog;
    }

    /// <summary>A fresh session on <see cref="TestCatalog"/>; the player picks it up on its next <see cref="PlayerController.SyncItems"/>.</summary>
    public static void UseTestItems() => LootSession.UseCatalog(TestCatalog());

    public static PlayerItems Items(PlayerController player) => player.Items ?? throw new ScenarioFailure($"{player.Name} holds no items");

    /// <summary>Puts a new <paramref name="id"/> into the inventory and returns it.</summary>
    public static ItemInstance Give(PlayerItems items, string id, Rarity rarity = Rarity.Common)
    {
        if (!items.Inventory.Catalog.TryGet(id, out var definition)) throw new ScenarioFailure($"no item '{id}'");
        var item = items.Inventory.Ids.Issue(definition, rarity);
        if (items.Inventory.TryAdd(item).Refusal is var refusal and not ItemRefusal.None) throw new ScenarioFailure($"give {id}: {refusal}");
        return item;
    }

    /// <summary>Wears the inventory item with <paramref name="itemId"/> and lets the player take it up at once.</summary>
    public static void Equip(PlayerController player, long itemId)
    {
        var items = Items(player);
        var slot = items.Inventory.Slots.ToList().FindIndex(i => i?.Id == itemId);
        if (slot < 0) throw new ScenarioFailure($"item {itemId} is not in the inventory");
        if (items.Equipment.TryEquip(slot) is var refusal and not ItemRefusal.None) throw new ScenarioFailure($"equip {itemId}: {refusal}");
        player.SyncItems();
    }

    public static void Unequip(PlayerController player, string slot)
    {
        if (Items(player).Equipment.TryUnequip(slot) is var refusal and not ItemRefusal.None) throw new ScenarioFailure($"unequip {slot}: {refusal}");
        player.SyncItems();
    }

    public static MpPool Mp(PlayerController player) => (player.SkillProgress ?? throw new ScenarioFailure("no skill progress")).User.Mp;
}

/// <summary>
/// An item with +50% skill damage (test data): a launcher started before it is equipped keeps its numbers (its hit on the
/// dummy deals the launcher's own damage); the next launcher, started with it on, deals that damage raised by 50% (rounded
/// once). L1 on the dummy deals the same damage with and without it (basic attacks don't take item damage).
/// </summary>
public sealed class ItemSkillDamageScenario : Scenario
{
    private const int Last = 900;
    private readonly LaunchWatch _w = new();
    private int _phase;
    private int _hitsSeen;
    private int _baseLaunch = -1;
    private int _boostedSnapshot = -1;
    private long _bladeId;
    private int _equipFrame = -1;
    private int _firstLaunchFrame = -1;
    private readonly List<(int Phase, string AttackId, int Damage, int Frame)> _hits = [];

    public override string Name => "item_skill_damage";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            GearBench.UseTestItems();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            _bladeId = GearBench.Give(GearBench.Items(player), GearBench.DamageBlade).Id;
            _baseLaunch = SkillBench.Launcher(ctx).Hits[0].Hit.Damage;
        }, "the player 1 m in front of the dummy; the +50% skill damage blade in the inventory, not worn");
        LaunchWatch.EveryFrame(s, _w, 1, Last, Watch);
        s.Check(Last, "every step ran: L1, the launcher with the blade put on during it, the launcher with the blade, L1 with the blade", ctx =>
            {
                ctx.Log($"phase {_phase}; hits {string.Join(", ", _hits.Select(h => $"[{h.Phase}] {h.AttackId} {h.Damage} @{h.Frame}"))}");
                return _phase == 8 && Hit(1) is not null && Hit(3) is not null && Hit(5) is not null && Hit(7) is not null;
            })
            .Check(Last, "the launcher started before the blade was put on kept its numbers: its hit dealt the launcher's own damage", ctx =>
            {
                var hit = Hit(3)!.Value;
                ctx.Log($"launcher started on frame {_firstLaunchFrame}, blade on at frame {_equipFrame}, its hit {hit.Damage} on frame {hit.Frame}; data {_baseLaunch}");
                return _firstLaunchFrame > 0 && _equipFrame >= _firstLaunchFrame && hit.Frame > _equipFrame
                    && hit.AttackId == LaunchWatch.Player(ctx).LauncherAttackId && hit.Damage == _baseLaunch;
            })
            .Check(Last, "the next launcher dealt the launcher's damage raised by 50%", ctx =>
            {
                var hit = Hit(5)!.Value;
                var expected = DamageBonus.Apply(_baseLaunch, GearBench.BladeDamagePercent);
                ctx.Log($"launcher with the blade {hit.Damage} (snapshot {_boostedSnapshot}), expected {expected} from {_baseLaunch}");
                return expected > _baseLaunch && hit.Damage == expected && _boostedSnapshot == expected
                    && hit.AttackId == LaunchWatch.Player(ctx).LauncherAttackId;
            })
            .Check(Last, "L1 dealt the same damage with the blade as without it", ctx =>
            {
                var before = Hit(1)!.Value;
                var after = Hit(7)!.Value;
                ctx.Log($"L1 without {before.AttackId} {before.Damage}, with {after.AttackId} {after.Damage}");
                return before.AttackId == after.AttackId && before.Damage == after.Damage && before.Damage > 0;
            })
            .End(Last);
    }

    private (int Phase, string AttackId, int Damage, int Frame)? Hit(int phase) =>
        _hits.Where(h => h.Phase == phase).Select(h => ((int, string, int, int)?)h).FirstOrDefault();

    private void Watch(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        for (; _hitsSeen < _w.Hits.Count; _hitsSeen++)
        {
            var hit = _w.Hits[_hitsSeen].Hit;
            if (hit.Outcome == HitOutcome.Hit) _hits.Add((_phase, hit.AttackId, hit.Damage, ctx.Frame));
        }
        var idle = player.Motor.Chain.Step is null && player.Motor.Chain.Skill is null && player.Motor.LauncherCooldownLeft == 0
            && LaunchWatch.Dummy(ctx).State.State == TargetState.Standing;
        switch (_phase)
        {
            case 0 when idle:
                Tap(ctx, launch: false);
                break;
            case 1 or 3 or 5 or 7 when Hit(_phase) is not null && idle:
                if (_phase == 3) _boostedSnapshot = SkillBench.Launcher(ctx).Hits[0].Hit.Damage;
                if (_phase == 7) _phase++;
                else Tap(ctx, launch: _phase is 1 or 3);
                break;
            case 2 when player.Motor.Chain.Skill is not null:
                // The launcher runs: put the blade on before its hit lands.
                _firstLaunchFrame = ctx.Frame;
                GearBench.Equip(player, _bladeId);
                _equipFrame = ctx.Frame;
                _phase = 3;
                break;
            case 4 when player.Motor.Chain.Skill is not null:
                _phase = 5;
                break;
            case 6 when player.Motor.Chain.Step is not null:
                _phase = 7;
                break;
        }
    }

    /// <summary>Back on the start spot, then L1 (to phase 6 or the first L1's 1) or S+LMB (to phase 2 or 4).</summary>
    private void Tap(ScenarioContext ctx, bool launch)
    {
        LaunchWatch.Player(ctx).Teleport(LaunchWatch.Start);
        if (launch) _w.TapLaunch(ctx);
        else _w.Attacks.Tap(ctx, InputActions.AttackLeft);
        _phase++;
    }
}

/// <summary>
/// An item's max MP (+50, test data) shows in the MP bar on the frame after it is put on, without raising current MP;
/// taking it off at 140 MP takes the 50 off the max and keeps current MP inside the new max (100 of 100).
/// </summary>
public sealed class ItemMaxMpInBarScenario : Scenario
{
    private long _helmId;
    private int _baseMax = -1;

    public override string Name => "item_max_mp_in_bar";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GearBench.UseTestItems();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            _helmId = GearBench.Give(GearBench.Items(player), GearBench.MpHelm).Id;
            _baseMax = GearBench.Mp(player).Max;
        }, "the +50 MP helm in the inventory")
        .Check(1, "full MP without the helm, and the bar shows it", ctx =>
        {
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            ctx.Log($"MP {mp.Current} / {mp.Max}, bar {LifeBench.Hud(ctx).ShownMp}");
            return mp.Current == _baseMax && mp.Max == _baseMax && LifeBench.Hud(ctx).ShownMp == (_baseMax, _baseMax);
        })
        .At(1, ctx => GearBench.Equip(LaunchWatch.Player(ctx), _helmId), "put the helm on")
        .Check(2, "the bar shows the max raised by 50 at once, current MP not raised", ctx =>
        {
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            ctx.Log($"MP {mp.Current} / {mp.Max} (item {mp.ItemMax}), bar {LifeBench.Hud(ctx).ShownMp}");
            return mp.Max == _baseMax + GearBench.MpHelmMax && mp.ItemMax == GearBench.MpHelmMax
                && LifeBench.Hud(ctx).ShownMp == (_baseMax, _baseMax + GearBench.MpHelmMax);
        })
        .At(2, ctx => GearBench.Mp(LaunchWatch.Player(ctx)).Set(140), "MP to 140")
        .At(3, ctx => GearBench.Unequip(LaunchWatch.Player(ctx), "head"), "take the helm off")
        .Check(4, "the bar shows the max back down and MP kept inside it", ctx =>
        {
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            ctx.Log($"MP {mp.Current} / {mp.Max}, bar {LifeBench.Hud(ctx).ShownMp}");
            return mp.Max == _baseMax && mp.Current == _baseMax && mp.ItemMax == 0 && LifeBench.Hud(ctx).ShownMp == (_baseMax, _baseMax);
        })
        .Screenshot(2, "mp_bar_with_item")
        .End(4);
}

/// <summary>
/// <c>mp_item_toggle_gives_no_mp</c>: with MP regen paused (data at 0) and the +50 MP helm worn, taking it off and putting it
/// back on, on 8 consecutive ticks, never raises current MP, starting at 0 and again starting at 20 (between 0 and the
/// helm's 50): it ends where it started, with the max moving each tick.
/// </summary>
public sealed class MpItemToggleGivesNoMpScenario : Scenario
{
    private const int Toggles = 8;
    private const int FirstStart = 3;
    private const int SecondStart = FirstStart + Toggles + 3;
    private long _helmId;
    private readonly List<(int Start, int Current, int Max)> _seen = [];

    public override string Name => "mp_item_toggle_gives_no_mp";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            GearBench.UseTestItems();
            var player = LaunchWatch.Player(ctx);
            var progress = player.SkillProgress ?? throw new ScenarioFailure("no skill progress");
            SkillSession.Replace(player.PlayerId, progress.Skills, mp: SkillCatalog.Current.Mp with { RegenPerSecond = 0 });
            player.ReloadSkills();
            _helmId = GearBench.Give(GearBench.Items(player), GearBench.MpHelm).Id;
            GearBench.Equip(player, _helmId);
        }, "MP regen at 0; the +50 MP helm worn");
        Toggle(s, FirstStart, 0);
        Toggle(s, SecondStart, 20);
        s.Check(SecondStart + Toggles + 1, "the regen was 0, the helm is back on, and the max moved by 50 on every toggle", ctx =>
            {
                ctx.Log(string.Join(" ", _seen.Select(v => $"[{v.Start}] {v.Current}/{v.Max}")));
                var mp = GearBench.Mp(LaunchWatch.Player(ctx));
                var without = mp.Max - GearBench.MpHelmMax;
                return mp.Tuning.RegenPerSecond == 0 && mp.ItemMax == GearBench.MpHelmMax && _seen.Count == 2 * Toggles
                    && _seen.Select(v => v.Max).Distinct().Order().SequenceEqual([without, mp.Max]);
            })
            .Check(SecondStart + Toggles + 1, "current MP never rose above where it started, and ended there each time", ctx =>
                _seen.All(v => v.Current <= v.Start) && _seen.Where((_, i) => i % Toggles == Toggles - 1).All(v => v.Current == v.Start))
            .End(SecondStart + Toggles + 1);
    }

    private void Toggle(ScenarioScript s, int from, int start)
    {
        s.At(from - 1, ctx => GearBench.Mp(LaunchWatch.Player(ctx)).Set(start), $"MP to {start}, the helm on");
        for (var i = 0; i < Toggles; i++)
        {
            var off = i % 2 == 0;
            s.At(from + i, ctx =>
            {
                var player = LaunchWatch.Player(ctx);
                if (off) GearBench.Unequip(player, "head");
                else GearBench.Equip(player, _helmId);
                var mp = GearBench.Mp(player);
                _seen.Add((start, mp.Current, mp.Max));
            }, off ? "take the helm off" : "put the helm back on");
        }
    }
}

/// <summary>
/// The perfect-guard Wrath roll takes the items' ends. With the shipped gloves and shield at Mythic the range is the data's
/// plus their ends. With test gloves adding 1000 to each end (the caps opened to 50% and 60% of the gauge), a perfect guard
/// on the sparring post's red swing rolls inside 1800 to 2400, above the data's whole range (800 to 1400).
/// </summary>
public sealed class ItemWidensWrathRollScenario : Scenario
{
    private const int Last = 300;
    private readonly PostHitLog _log = new();
    private bool _pressed;
    private int _seenFrame = -1;
    private (int Rolls, int Roll) _atSeen;
    private (int Min, int Max) _shippedRange;
    private (int Min, int Max) _shippedExpected;

    public override string Name => "item_widens_wrath_roll";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                WrathBench.Branch(ctx, SkillSection.BranchA);
                var player = WrathBench.Player(ctx);
                var items = GearBench.Items(player);
                var catalog = items.Inventory.Catalog;
                var data = WrathBench.Wrath(ctx).Gauge.Tuning;
                var gloves = GearBench.Give(items, "gear.leather_gloves", Rarity.Mythic);
                var shield = GearBench.Give(items, "gear.worn_shield", Rarity.Mythic);
                GearBench.Equip(player, gloves.Id);
                GearBench.Equip(player, shield.Id);
                _shippedRange = player.PerfectGuardRange;
                var adds = new[] { gloves, shield }.Select(i => catalog.TryGet(i.DefinitionId, out var d) ? d.StatsAt(Rarity.Mythic) : ItemStats.None).ToList();
                _shippedExpected = (data.PerfectGuardRollMin + player.Passives.WrathRollMinAdd + adds.Sum(a => a.WrathRollMinAdd),
                    data.PerfectGuardRollMax + player.Passives.WrathRollMaxAdd + adds.Sum(a => a.WrathRollMaxAdd));
            }, "branch A; the shipped gloves and shield at Mythic worn")
            .Check(0, "the roll range is the data's plus the shipped items' ends", ctx =>
            {
                ctx.Log($"range {_shippedRange}, expected {_shippedExpected}");
                return _shippedRange == _shippedExpected && _shippedRange.Min > 800 && _shippedRange.Max > 1400;
            })
            .At(1, ctx =>
            {
                GearBench.UseTestItems();
                var player = WrathBench.Player(ctx);
                player.SyncItems();
                GearBench.Equip(player, GearBench.Give(GearBench.Items(player), GearBench.WrathGloves).Id);
                SparringSetup.Face(ctx);
                PostHitLog.GuardCamera(ctx);
                _log.Start(ctx);
            }, "the test gloves (+1000 to each end) worn; the player in front of the post, Q released")
            .Check(1, "the roll range is 1800 to 2400", ctx =>
            {
                ctx.Log($"range {WrathBench.Player(ctx).PerfectGuardRange}");
                return WrathBench.Player(ctx).PerfectGuardRange == (1800, 2400);
            });
        for (var f = 2; f <= Last; f++) s.At(f, Watch, "press Q 3 ticks before the red swing");
        s.Check(Last, "the swing was perfect-guarded and rolled once inside 1800 to 2400", ctx =>
            {
                var hit = _log.Hits.Count > 0 ? _log.Hits[0].Hit.Outcome.ToString() : "none";
                ctx.Log($"first hit {hit}; at the hit: rolls {_atSeen.Rolls}, roll {_atSeen.Roll}");
                return _log.Hits.Count >= 1 && _log.Hits[0].Hit.Outcome == HitOutcome.PerfectGuard && _atSeen.Rolls == 1
                    && _atSeen.Roll is >= 1800 and <= 2400;
            })
            .At(Last, _ => _log.Stop(), "stop listening")
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        _log.Seen(ctx);
        var post = SparringSetup.Post(ctx);
        if (!_pressed && post.Cycle is { Phase: SparringPhase.Warning, PhaseTicksLeft: 3 } c && c.Swing.Colour == WarningColour.Red)
        {
            _pressed = true;
            ctx.SendNextFrame(InputActions.Guard, true);
        }
        if (_seenFrame >= 0 || _log.Hits.Count == 0) return;
        _seenFrame = ctx.Frame;
        var wrath = WrathBench.Wrath(ctx);
        _atSeen = (wrath.Rolls, wrath.LastRoll);
        post.CycleEnabled = false;
    }
}

/// <summary>
/// The run's start refills MP for every player of the run, items included, and items survive the switch from the test room
/// into the dungeon. In the test room the +50 MP helm (test data) is put on at 30 MP; in the dungeon the helm and the
/// inventory are the same items (same ids) and MP is still 30 of 150. A second player node (player id 2, at 0 MP) stands in
/// the entrance hall away from the start; the first is put on the start trigger. On the run's start both are full, the
/// second without having crossed the start. A third player node (player id 3, at 0 MP) is dead at the start and stays below max.
/// </summary>
public sealed class RunStartRefillsMpScenario : Scenario
{
    private const int Last = 120;
    private const string SecondName = "SecondPlayer";
    private long _helmId;
    private long _spareId;
    private string? _inDungeon;
    private bool _itemsKept;
    private int _phase;
    private string? _atStart;
    private bool _refilled;
    private const string DeadName = "DeadPlayer";
    private string? _deadAtStart;
    private bool _deadKeptEmpty;

    public override string Name => "run_start_refills_mp";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                GearBench.UseTestItems();
                var player = LaunchWatch.Player(ctx);
                player.SyncItems();
                var items = GearBench.Items(player);
                _helmId = GearBench.Give(items, GearBench.MpHelm).Id;
                _spareId = GearBench.Give(items, "gear.worn_sword").Id;
                GearBench.Equip(player, _helmId);
                GearBench.Mp(player).Set(30);
            }, "the +50 MP helm worn, a sword in the inventory, MP 30")
            .At(1, ctx =>
            {
                if (SceneCache.ChangeTo(ctx.Tree, DungeonRun.DungeonScene) != Error.Ok) throw new ScenarioFailure("load the dungeon");
            }, "into the dungeon");
        for (var f = 2; f <= Last; f++) s.At(f, Watch, "in the dungeon: a second player, then the first onto the start");
        s.Check(Last, "in the dungeon the same helm is worn and the sword is in the inventory; MP still about 30, the helm's 50 in the max", ctx =>
            {
                ctx.Log(_inDungeon ?? "never reached the dungeon");
                return _itemsKept;
            })
            .Check(Last, "the run started with both players in it and both MP pools full, the second away from the start", ctx =>
            {
                ctx.Log(_atStart ?? "the run never started");
                return _refilled;
            })
            .Check(Last, "a dead player of the run gets no refill at its start", ctx =>
            {
                ctx.Log(_deadAtStart ?? "the run never started");
                return _deadKeptEmpty;
            })
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        if (ctx.Tree.CurrentScene is not DungeonRun run || !run.IsNodeReady()) return;
        var player = DungeonBench.PlayerIn(run)!;
        switch (_phase)
        {
            case 0:
            {
                var items = GearBench.Items(player);
                var mp = GearBench.Mp(player);
                _inDungeon = $"head {items.Equipment.In("head")?.Id}, inventory {string.Join(",", items.Inventory.Slots.Where(i => i is not null).Select(i => i!.Id))}, MP {mp.Current}/{mp.Max}";
                // MP regenerates a point every 12 ticks while the scene loads: 30 or a little more, never refilled.
                _itemsKept = items.Equipment.In("head")?.Id == _helmId && items.Inventory.Slots.Count(i => i is not null) == 1
                    && items.Inventory.Holds(_spareId) && mp.Current is >= 30 and <= 32 && mp.ItemMax == GearBench.MpHelmMax;
                AddPlayer(run, player, SecondName, 2, new Vector3(0, 0, 20));
                AddPlayer(run, player, DeadName, 3, new Vector3(3, 0, 20));
                player.GodMode = true;
                _phase = 1;
                break;
            }
            case 1:
            {
                var second = run.GetNode<PlayerController>(SecondName);
                GearBench.Mp(second).Set(0);
                var dead = run.GetNode<PlayerController>(DeadName);
                GearBench.Mp(dead).Set(0);
                dead.Life.TakeDamage(dead.Life.Hp, 0, null);
                run.RunStarted += _ => OnStarted(run);
                player.Teleport(run.GetNode<Node3D>("RunStart").GlobalPosition with { Y = 0 });
                _phase = 2;
                break;
            }
        }
    }

    private void OnStarted(DungeonRun run)
    {
        var player = DungeonBench.PlayerIn(run)!;
        var second = run.GetNode<PlayerController>(SecondName);
        var start = run.GetNode<Area3D>("RunStart");
        var (mp1, mp2) = (GearBench.Mp(player), GearBench.Mp(second));
        var tracked = run.Run is { } tracker && tracker.StatsOf(player.GetInstanceId()) is not null && tracker.StatsOf(second.GetInstanceId()) is not null;
        var crossed = start.OverlapsBody(second);
        _atStart = $"first {mp1.Current}/{mp1.Max}, second {mp2.Current}/{mp2.Max} at {second.GlobalPosition}, both tracked {tracked}, second on the start {crossed}";
        _refilled = tracked && !crossed && mp1.ItemMax == GearBench.MpHelmMax && mp1.Current == mp1.Max && mp2.Current == mp2.Max && mp2.Max > 0;
        var dead = run.GetNode<PlayerController>(DeadName);
        var mp3 = GearBench.Mp(dead);
        _deadAtStart = $"dead player living {dead.IsLiving}, tracked {run.Run?.StatsOf(dead.GetInstanceId()) is not null}, MP {mp3.Current}/{mp3.Max}";
        _deadKeptEmpty = !dead.IsLiving && run.Run?.StatsOf(dead.GetInstanceId()) is not null && mp3.Current < mp3.Max;
    }

    private static void AddPlayer(DungeonRun run, PlayerController like, string name, int playerId, Vector3 at)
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
    }
}

#if DEBUG
/// <summary>
/// The loot seeds: the test hook and the dev console's <c>loot_seed</c> each set the session seed, every player's
/// enhancement seed and the next run's. In the test room, with the grunt's table replaced through the hook (3 rolls,
/// always the boots), a grunt killed after setting seed 4242 rolls the same drops as one killed after setting it again,
/// and as one killed after <c>loot_seed 4242</c>; the drops are the replaced table's. Player 1's enhancement generator
/// starts over from the seed. The next run starts with 4242; the run after it draws another seed from the global RNG; seed
/// 777 set through the hook between runs is the third run's. In the first run the grunt kind, loaded again as a new
/// resource object, still rolls the table set in the test room. In the third run <c>loot_seed</c> shows the run's 777 and
/// draws nothing, and <c>loot_seed 99</c> says the run keeps 777, which it does. At each run's <c>RunState.Started</c> the
/// run's seed and ground loot generator are already in place.
/// </summary>
public sealed class LootSeedScenario : Scenario
{
    private const ulong Seed = 4242;
    private const ulong HookSeed = 777;
    private const int Last = 600;
    private const string Boots = "gear.leather_boots";
    private readonly List<IReadOnlyList<LootDrop>> _rolls = [];
    private readonly List<(ulong Seed, bool WasSet)> _runs = [];
    private readonly List<bool> _enhancementFromSeed = [];
    private bool _otherRollsDiffer;
    private int _phase;
    private DungeonRun? _lastRun;
    private string _console = "";
    private readonly List<string> _atStarted = [];
    private EnemyKindData? _gruntKind;
    private string? _overrideInDungeon;
    private bool _overrideKept;
    private string? _inRun;
    private bool _runShown;

    public override string Name => "loot_seed";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                LaunchWatch.Player(ctx).GodMode = true;
                var grunt = GruntBench.Spawn(ctx, new Vector3(6, 0, 8), "Grunt1");
                _gruntKind = grunt.Kind!;
                LootSession.SetDrops(grunt.Kind!, new DropTable
                {
                    Rolls = 3,
                    Entries = [new DropEntry { ItemId = Boots, Weight = 1 }],
                    RarityWeights = [20, 20, 20, 20, 20],
                });
                LootSession.SetSeed(Seed);
                _enhancementFromSeed.Add(SameStream(LootSession.Current.EnhancementOf(1), Enhancement.NewGenerator(Seed, 1)));
                KillAndRoll(grunt);
            }, "replace the grunt's table; seed 4242 through the hook; kill a grunt")
            .At(1, ctx =>
            {
                LootSession.SetSeed(Seed + 1);
                KillAndRoll(GruntBench.Spawn(ctx, new Vector3(6, 0, 8), "Grunt2"));
                LootSession.SetSeed(Seed);
                KillAndRoll(GruntBench.Spawn(ctx, new Vector3(6, 0, 9), "Grunt3"));
            }, "another seed, a grunt; seed 4242 again, a grunt")
            .At(2, ctx =>
            {
                LootSession.SetSeed(Seed + 7);
                var result = LevelConsoleScenario.Console(ctx).Submit($"loot_seed {Seed}");
                _console = $"{result.Ok}: {result.Message}";
                _enhancementFromSeed.Add(SameStream(LootSession.Current.EnhancementOf(1), Enhancement.NewGenerator(Seed, 1)));
                KillAndRoll(GruntBench.Spawn(ctx, new Vector3(6, 0, 10), "Grunt4"));
            }, "another seed, then loot_seed 4242 in the console; a grunt")
            .At(3, ctx =>
            {
                RunState.Started += OnRunStateStarted;
                if (SceneCache.ChangeTo(ctx.Tree, DungeonRun.DungeonScene) != Error.Ok) throw new ScenarioFailure("load the dungeon");
            }, "watch the run state's start; into the dungeon");
        for (var f = 4; f <= Last; f++) s.At(f, Watch, "start a run, go back, start another");
        s.At(Last, _ => RunState.Started -= OnRunStateStarted, "stop watching the run state's start");
        // First of the end checks, so a hook that sets nothing fails here (the scenario stops at its first failed check).
        s.Check(Last, "seed 777 set through the hook between runs is the third run's", ctx =>
            {
                ctx.Log(string.Join(", ", _runs.Select(r => $"{r.Seed} (set {r.WasSet})")));
                return _runs.Count == 3 && _runs[2] == (HookSeed, true);
            })
            .Check(Last, "when the run state's Started fires, the run's seed and ground loot generator are already in place", ctx =>
            {
                ctx.Log(string.Join("; ", _atStarted));
                return _atStarted.Count == 3 && _atStarted.All(a => a.StartsWith("ok"));
            })
            .Check(Last, "in the dungeon the grunt kind, loaded as a new object, still rolls the table set in the test room", ctx =>
            {
                ctx.Log(_overrideInDungeon ?? "the first run never started");
                return _overrideKept;
            })
            .Check(Last, "during the third run loot_seed shows its seed and draws nothing; loot_seed 99 says the run keeps 777", ctx =>
            {
                ctx.Log(_inRun ?? "the third run never started");
                return _runShown;
            })
            .Check(Last, "loot_seed answered ok", ctx =>
            {
                ctx.Log(_console);
                return _console.StartsWith("True");
            })
            .Check(Last, "the drops after seed 4242 (hook, hook again, console) are the same, and the replaced table's", ctx =>
            {
                ctx.Log(string.Join(" | ", _rolls.Select(r => string.Join(", ", r.Select(d => $"{d.DefinitionId} {d.Rarity} x{d.Count}")))));
                return _rolls.Count == 4 && _rolls[0].Count == 3 && _rolls.All(r => r.All(d => d.DefinitionId == Boots && d.Count == 1))
                    && _rolls[0].SequenceEqual(_rolls[2]) && _rolls[0].SequenceEqual(_rolls[3]) && _otherRollsDiffer;
            })
            .Check(Last, "the hook and the console each started player 1's enhancement rolls over from the seed", ctx =>
                _enhancementFromSeed.Count == 2 && _enhancementFromSeed.All(b => b))
            .Check(Last, "the next run took seed 4242; the run after it drew another one", ctx =>
            {
                ctx.Log(string.Join(", ", _runs.Select(r => $"{r.Seed} (set {r.WasSet})")));
                return _runs.Count == 3 && _runs[0] == (Seed, true) && !_runs[1].WasSet && _runs[1].Seed != Seed;
            })
            .End(Last);
    }

    /// <summary>Whether <paramref name="session"/> continues as <paramref name="fresh"/> does (checked on a copy, so the session's generator doesn't move).</summary>
    private static bool SameStream(LootRng session, LootRng fresh)
    {
        var copy = session.Copy();
        return Enumerable.Range(0, 4).All(_ => copy.NextUInt64() == fresh.NextUInt64());
    }

    private void OnRunStateStarted(Ashgate.Combat.Run.RunTracker _)
    {
        var session = LootSession.Current;
        var ok = session.RunSeed is not null && session.RunLoot is { } loot && ReferenceEquals(session.GroundLoot, loot);
        _atStarted.Add($"{(ok ? "ok" : "missing")}: run seed {session.RunSeed?.ToString() ?? "none"}, run generator {(session.RunLoot is null ? "none" : "set")}");
    }

    private void CheckOverrideKept()
    {
        var path = _gruntKind?.ResourcePath ?? "";
        var fresh = ResourceLoader.Load<EnemyKindData>(path, null, ResourceLoader.CacheMode.Ignore);
        var table = LootSession.DropsOf(fresh);
        _overrideInDungeon = $"kind {path}, new object {!ReferenceEquals(fresh, _gruntKind)} (path '{fresh?.ResourcePath}'), {table.Rolls} rolls of "
            + string.Join(", ", table.Entries.Select(e => e?.ItemId));
        _overrideKept = path.Length > 0 && fresh is not null && !ReferenceEquals(fresh, _gruntKind) && ReferenceEquals(table, LootSession.DropsOf(_gruntKind))
            && table.Rolls == 3 && table.Entries.All(e => e?.ItemId == Boots);
    }

    private void ShowDuringRun(ScenarioContext ctx, DungeonRun run)
    {
        var session = LootSession.Current;
        var before = (session.SessionSeedIfSet, session.NextRunSeed);
        var shown = LevelConsoleScenario.Console(ctx).Submit("loot_seed");
        var shownDrewNothing = (session.SessionSeedIfSet, session.NextRunSeed) == before;
        var set = LevelConsoleScenario.Console(ctx).Submit("loot_seed 99");
        _inRun = $"shown \"{shown.Message}\" (drew nothing {shownDrewNothing}); set \"{set.Message}\"; run seed then {session.RunSeed}, the run's {run.LootSeed}";
        _runShown = shown.Ok && shown.Message.Contains($"run {HookSeed}") && shownDrewNothing
            && set.Ok && set.Message.Contains($"this run keeps {HookSeed}") && session.RunSeed == HookSeed && run.LootSeed == HookSeed && session.NextRunSeed == 99;
    }

    private void KillAndRoll(Enemy grunt)
    {
        grunt.Died += (enemy, _) =>
        {
            _rolls.Add(LootSession.RollDrops(enemy.Kind));
            if (_rolls.Count == 2) _otherRollsDiffer = !_rolls[0].SequenceEqual(_rolls[1]);
        };
        if (!grunt.Kill((long)Engine.GetPhysicsFrames())) throw new ScenarioFailure($"kill {grunt.Name}");
    }

    private void Watch(ScenarioContext ctx)
    {
        var scene = ctx.Tree.CurrentScene;
        if (scene is null || !scene.IsNodeReady()) return;
        if (scene is DungeonRun run)
        {
            if (run == _lastRun) return;
            if (run.LootSeed is { } seed)
            {
                _runs.Add((seed, LootSession.Current.RunSeedWasSet));
                _lastRun = run;
                if (_runs.Count == 1) CheckOverrideKept();
                if (_runs.Count == 3) ShowDuringRun(ctx, run);
                if (_runs.Count < 3) run.ReturnToTestRoom();
                return;
            }
            var player = DungeonBench.PlayerIn(run)!;
            player.GodMode = true;
            player.Teleport(run.GetNode<Node3D>("RunStart").GlobalPosition with { Y = 0 });
            return;
        }
        if (_runs.Count == _phase + 1 && _phase < 2 && scene.SceneFilePath == DungeonBench.TestRoom && scene != ctx.Scene)
        {
            _phase++;
            if (_phase == 2) LootSession.SetSeed(HookSeed);
            if (SceneCache.ChangeTo(ctx.Tree, DungeonRun.DungeonScene) != Error.Ok) ScenarioContext.Fail("load the dungeon again");
        }
    }
}

/// <summary>
/// <c>loot_seed</c> with no argument only shows the seeds: at the start of a session it says the session seed is not drawn
/// yet and draws none, so the next run still draws its own; after seed 5 is set it shows 5 and changes neither seed.
/// </summary>
public sealed class LootSeedShowScenario : Scenario
{
    private string _first = "";
    private bool _firstDrewNothing;
    private string _second = "";
    private bool _secondKept;

    public override string Name => "loot_seed_show_draws_nothing";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var before = LootSession.Current.SessionSeedIfSet is null && LootSession.Current.NextRunSeed is null;
            var result = LevelConsoleScenario.Console(ctx).Submit("loot_seed");
            _first = $"{result.Ok}: {result.Message}";
            _firstDrewNothing = before && result.Ok && LootSession.Current.SessionSeedIfSet is null && LootSession.Current.NextRunSeed is null;
        }, "loot_seed with no argument at the start of the session")
        .At(1, ctx =>
        {
            LootSession.SetSeed(5);
            var result = LevelConsoleScenario.Console(ctx).Submit("loot_seed");
            _second = $"{result.Ok}: {result.Message}";
            _secondKept = result.Ok && LootSession.Current.SessionSeedIfSet == 5 && LootSession.Current.NextRunSeed == 5;
        }, "seed 5 through the hook, then loot_seed with no argument")
        .Check(2, "showing at the start drew no seed", ctx =>
        {
            ctx.Log(_first);
            return _firstDrewNothing;
        })
        .Check(2, "showing after seed 5 kept 5 as the session and next run seed", ctx =>
        {
            ctx.Log(_second);
            return _secondKept;
        })
        .End(2);
}

/// <summary>
/// The console's <c>give</c> and <c>equip</c>: <c>give</c> takes only the five rarity names (a number or a comma list is
/// refused); at level 1, <c>level 10</c>, <c>give</c> of a level-5 helm (test data) and <c>equip</c> in one step wear the
/// helm, since <c>equip</c> checks the level set that same tick.
/// </summary>
public sealed class ConsoleGiveEquipScenario : Scenario
{
    private string _setup = "";
    private bool _setupOk;
    private string _rarities = "";
    private bool _raritiesOk;
    private string _equip = "";
    private bool _equipped;

    public override string Name => "console_give_equip";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GearBench.UseTestItems();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _setup = $"level {player.SkillProgress?.Level.Level}, equipment level {items.Equipment.Level}";
            _setupOk = player.SkillProgress?.Level.Level == 1 && items.Equipment.Level == 1;
        }, "test items; the player at level 1")
        .At(1, ctx =>
        {
            if (!_setupOk) throw new ScenarioFailure($"setup: {_setup}");
            var console = LevelConsoleScenario.Console(ctx);
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var number = console.Submit("give gear.worn_sword 1");
            var list = console.Submit("give gear.worn_sword 1,2");
            var named = console.Submit("give gear.worn_sword Epic");
            var swords = items.Inventory.Slots.Where(i => i?.DefinitionId == "gear.worn_sword").Select(i => i!.Rarity).ToList();
            _rarities = $"'1': {number.Ok}; '1,2': {list.Ok}; 'Epic': {named.Ok} ({named.Message}); swords [{string.Join(", ", swords)}]";
            _raritiesOk = !number.Ok && !list.Ok && named.Ok && swords.SequenceEqual([Rarity.Epic]);
            var level = console.Submit("level 10");
            var give = console.Submit($"give {GearBench.Level5Helm}");
            var equip = console.Submit($"equip {GearBench.Level5Helm}");
            _equip = $"level: {level.Ok}; give: {give.Ok}; equip: {equip.Ok} ({equip.Message})";
            _equipped = level.Ok && give.Ok && equip.Ok && items.Equipment.In("head")?.DefinitionId == GearBench.Level5Helm;
        }, "give with a number, a list and a name; then level 10, give and equip the level-5 helm in one step")
        .Check(2, "give takes only rarity names", ctx =>
        {
            ctx.Log(_rarities);
            return _raritiesOk;
        })
        .Check(2, "the level-5 helm is worn right after level 10 in the same step", ctx =>
        {
            ctx.Log(_equip);
            return _equipped;
        })
        .End(2);
}
#endif

/// <summary>
/// The session's chest table hook: while a table is set through <see cref="LootSession.SetChestTable"/>, the dungeon's chest
/// table is that one (checked as a chest table; here only the boots); null gives no chest table; <see cref="LootSession.Reset"/>
/// brings back the loaded one, and so does a new item list (<see cref="LootSession.UseCatalog"/>), which clears drop overrides too.
/// </summary>
public sealed class ChestTableOverrideScenario : Scenario
{
    private const string Boots = "gear.leather_boots";

    public override string Name => "chest_table_override";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s) => s
        .Check(1, "set, cleared and reset, the dungeon's chest table follows the hook", ctx =>
        {
            if (ctx.Scene is not DungeonRun { ChestTable: { } data } || ItemLibrary.Current.ChestTableOf(data) is not { } loaded)
                throw new ScenarioFailure("the dungeon has no loaded chest table");
            LootSession.SetChestTable(loaded with { Entries = [new DropEntry { ItemId = Boots, Weight = 1 }] });
            var set = LootSession.ChestTableOf(data);
            LootSession.SetChestTable(null);
            var cleared = LootSession.ChestTableOf(data);
            LootSession.Reset();
            var reset = LootSession.ChestTableOf(data);
            ctx.Log($"set: {(set is null ? "none" : string.Join(", ", set.Entries.Select(e => e?.ItemId)))}; cleared: {(cleared is null ? "none" : "a table")}; "
                + $"reset is the loaded one {ReferenceEquals(reset, loaded)}");
            return set is { NothingWeight: 0 } && !ReferenceEquals(set, loaded) && set.Entries.Count == 1 && set.Entries[0]?.ItemId == Boots
                && cleared is null && ReferenceEquals(reset, loaded);
        })
        .Check(1, "a new item list (UseCatalog) clears the chest and drop overrides checked against the old one", ctx =>
        {
            if (ctx.Scene is not DungeonRun { ChestTable: { } data } || ItemLibrary.Current.ChestTableOf(data) is not { } loaded)
                throw new ScenarioFailure("the dungeon has no loaded chest table");
            var grunt = GD.Load<EnemyKindData>($"{ItemLibrary.EnemiesDir}/grunt.tres");
            var only = new[] { new DropEntry { ItemId = Boots, Weight = 1 } };
            LootSession.SetChestTable(loaded with { Entries = only });
            LootSession.SetDrops(grunt, new DropTable { Rolls = 1, Entries = only, RarityWeights = [20, 20, 20, 20, 20] });
            var overridden = !ReferenceEquals(LootSession.ChestTableOf(data), loaded) && !ReferenceEquals(LootSession.DropsOf(grunt), ItemLibrary.Current.DropsOf(grunt));
            LootSession.UseCatalog(GearBench.TestCatalog());
            var chestBack = ReferenceEquals(LootSession.ChestTableOf(data), loaded);
            var dropsBack = ReferenceEquals(LootSession.DropsOf(grunt), ItemLibrary.Current.DropsOf(grunt));
            ctx.Log($"overridden {overridden}; after UseCatalog chest table loaded {chestBack}, grunt drops loaded {dropsBack}");
            return overridden && chestBack && dropsBack;
        });
}

/// <summary>
/// A gear change made without calling <see cref="PlayerController.SyncItems"/> (as a pickup or the inventory window may)
/// reaches the player on the next tick by itself: with MP regen at 0 and MP at 30, the +50 MP helm (test data) put on
/// through <see cref="Equipment.TryEquip"/> alone shows in the MP item max one tick later with MP still 30, and taken off
/// through <see cref="Equipment.TryUnequip"/> alone leaves the item max at 0 one tick later.
/// </summary>
public sealed class ItemChangePickedUpByTickScenario : Scenario
{
    private const int StartMp = 30;
    private long _helmId;

    public override string Name => "item_change_picked_up_by_tick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GearBench.UseTestItems();
            var player = LaunchWatch.Player(ctx);
            var progress = player.SkillProgress ?? throw new ScenarioFailure("no skill progress");
            SkillSession.Replace(player.PlayerId, progress.Skills, mp: SkillCatalog.Current.Mp with { RegenPerSecond = 0 });
            player.ReloadSkills();
            player.SyncItems();
            _helmId = GearBench.Give(GearBench.Items(player), GearBench.MpHelm).Id;
            GearBench.Mp(player).Set(StartMp);
        }, "MP regen at 0, MP 30; the +50 MP helm in the inventory")
        .At(1, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var mp = GearBench.Mp(player);
            if (mp.ItemMax != 0 || mp.Current != StartMp || mp.Tuning.RegenPerSecond != 0)
                throw new ScenarioFailure($"setup: item max {mp.ItemMax}, MP {mp.Current}, regen {mp.Tuning.RegenPerSecond}");
            var items = GearBench.Items(player);
            var slot = items.Inventory.Slots.ToList().FindIndex(i => i?.Id == _helmId);
            if (items.Equipment.TryEquip(slot) is var refusal and not ItemRefusal.None) throw new ScenarioFailure($"equip: {refusal}");
        }, "put the helm on through the equipment only")
        .Check(2, "one tick later the helm's 50 is in the MP item max and MP is still 30", ctx =>
        {
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            ctx.Log($"item max {mp.ItemMax}, MP {mp.Current}/{mp.Max}");
            return mp.ItemMax == GearBench.MpHelmMax && mp.Current == StartMp;
        })
        .At(2, ctx =>
        {
            if (GearBench.Items(LaunchWatch.Player(ctx)).Equipment.TryUnequip("head") is var refusal and not ItemRefusal.None)
                throw new ScenarioFailure($"unequip: {refusal}");
        }, "take the helm off through the equipment only")
        .Check(3, "one tick later the MP item max is 0 again and MP is still 30", ctx =>
        {
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            ctx.Log($"item max {mp.ItemMax}, MP {mp.Current}/{mp.Max}");
            return mp.ItemMax == 0 && mp.Current == StartMp;
        })
        .End(3);
}
