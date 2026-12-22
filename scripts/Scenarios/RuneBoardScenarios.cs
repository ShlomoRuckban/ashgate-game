using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Damage;
using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using Ashgate.Controls;
using Ashgate.Hits;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// Runes for the rune board scenarios: the shipped items plus test runes and a test set whose numbers make each effect easy to
/// see, on the shipped tunings and caps (gear 20%, runes and sets 15% per kind).
/// </summary>
internal static class RuneBench
{
    public const string LauncherPower = "rune.test_launcher_power";
    public const int LauncherPowerPercent = 15;
    public const string WhirlExtra = "rune.test_whirl_extra";
    public const int ExtraHitDamage = 2;
    public const string CooldownBoots = "gear.test_cooldown_boots";
    public const int BootsCooldownCut = 50;
    public const string SixSet = "set.test_six";
    public const int SixPieceCooldownCut = 30;
    public const string MpSet = "set.test_mp";
    public const int MpSetMaxMp = 3;

    /// <summary>The three base skills the max MP test set's runes upgrade (<c>rune.test_mp_1</c> to <c>_3</c>).</summary>
    public static readonly string[] MpSkills = ["warrior.launcher", KeySkills.HookId, KeySkills.LungeId];

    public static string MpRune(int i) => $"rune.test_mp_{i + 1}";

    /// <summary>The six base skills the test set's runes upgrade, one rune each (<c>rune.test_six_1</c> to <c>_6</c>).</summary>
    public static readonly string[] SixSkills =
        ["warrior.launcher", KeySkills.HookId, KeySkills.LungeId, KeySkills.WhirlId, KeySkills.RisingSlashId, "warrior.shield_blast"];

    public static string SixRune(int i) => $"rune.test_six_{i + 1}";

    /// <summary>The whirl's extra hit of the Rare test rune: the first hit's box, later in the swing, 2 damage, no hit-stop.</summary>
    public static SkillHit ExtraHit()
    {
        var whirl = SkillCatalog.Current.Skills.FirstOrDefault(k => k.Id == KeySkills.WhirlId) ?? throw new ScenarioFailure("no whirl skill");
        return whirl.Hits[0] with { Window = new(20, 21), Damage = ExtraHitDamage, HitStopTicks = 0 };
    }

    public static ItemCatalog TestCatalog()
    {
        var shipped = ItemLibrary.Current.Catalog;
        ItemData Rune(string id, string skill, string set, ItemStats common, IReadOnlyList<SkillModifier?>? changes = null) => new()
        {
            Id = id, Name = id, Kind = ItemKind.Rune,
            Rune = new RuneData { SkillId = skill, SetId = set, Stats = [common], Changes = changes ?? [] },
        };
        var catalog = new ItemCatalog(
            [
                .. shipped.Items,
                Rune(LauncherPower, "warrior.launcher", SixSet, new ItemStats { SkillDamagePercent = LauncherPowerPercent }),
                Rune(WhirlExtra, KeySkills.WhirlId, SixSet, new ItemStats { SkillDamagePercent = 1 },
                    [null, null, new SkillModifier { Id = "rune", ExtraHits = [ExtraHit()] }]),
                .. SixSkills.Select((skill, i) => Rune(SixRune(i), skill, SixSet, new ItemStats { SkillDamagePercent = 1 })),
                .. MpSkills.Select((skill, i) => Rune(MpRune(i), skill, MpSet, new ItemStats { SkillDamagePercent = 1 })),
                new ItemData { Id = CooldownBoots, Name = CooldownBoots, Kind = ItemKind.Gear, Slot = "feet", Stats = [new ItemStats { SkillCooldownCutPercent = BootsCooldownCut }] },
            ],
            shipped.Tuning,
            shipped.Enhancement);
        if (catalog.Problems.Count > 0) throw new ScenarioFailure($"test runes: {string.Join(" | ", catalog.Problems)}");
        return catalog;
    }

    /// <summary>The shipped sets plus the test set: nothing at 3, 4 and 5 pieces, a 30% cooldown cut at 6.</summary>
    public static RuneSetCatalog TestSets()
    {
        var sets = new RuneSetCatalog(
            [
                .. ItemLibrary.Current.Sets.Sets,
                new RuneSetData { Id = SixSet, Name = "Test Six", Bonuses = [null, null, null, new ItemStats { SkillCooldownCutPercent = SixPieceCooldownCut }] },
                new RuneSetData { Id = MpSet, Name = "Test MP", Bonuses = [new ItemStats { MaxMp = MpSetMaxMp }, null, null, null] },
            ]);
        if (sets.Problems.Count > 0) throw new ScenarioFailure($"test sets: {string.Join(" | ", sets.Problems)}");
        return sets;
    }

    /// <summary>A fresh session on the test runes and sets; the player picks it up on its next <see cref="PlayerController.SyncItems"/>.</summary>
    public static void UseTestRunes()
    {
        LootSession.UseCatalog(TestCatalog(), TestSets());
        if (LootSession.RuneSkills.Problems.Count > 0) throw new ScenarioFailure($"rune check: {string.Join(" | ", LootSession.RuneSkills.Problems)}");
    }

    public static RuneBoard Board(PlayerController player) => GearBench.Items(player).RuneBoard;

    /// <summary>The inventory slot of the item with <paramref name="itemId"/>, or -1.</summary>
    public static int SlotOf(PlayerController player, long itemId) => GearBench.Items(player).Inventory.Slots.ToList().FindIndex(i => i?.Id == itemId);

    /// <summary>Places the inventory item with <paramref name="itemId"/> through the board and lets the player take it up at once.</summary>
    public static void Place(PlayerController player, long itemId)
    {
        if (Board(player).TryPlace(SlotOf(player, itemId), runActive: false, out _) is var refusal and not ItemRefusal.None)
            throw new ScenarioFailure($"place {itemId}: {refusal}");
        player.SyncItems();
    }
}

/// <summary>
/// A Common test rune for the launcher (+15% skill damage), placed and removed through the skill window between launchers: the
/// launcher's hit on the dummy deals its own damage before the rune, that damage raised by 15% (rounded once) with it on the
/// board, and its own damage again once it is taken off.
/// </summary>
public sealed class RuneStatLauncherHitScenario : Scenario
{
    private const int Last = 900;
    private readonly LaunchWatch _w = new();
    private int _phase;
    private int _hitsSeen;
    private int _baseLaunch = -1;
    private long _runeId;
    private string _placed = "";
    private string _removed = "";
    private readonly List<(int Phase, string AttackId, int Damage)> _hits = [];

    public override string Name => "rune_stat_launcher_hit";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            _w.Setup(ctx);
            RuneBench.UseTestRunes();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            _runeId = GearBench.Give(GearBench.Items(player), RuneBench.LauncherPower).Id;
            _baseLaunch = SkillBench.Launcher(ctx).Hits[0].Hit.Damage;
            if (DamageBonus.Apply(_baseLaunch, RuneBench.LauncherPowerPercent) == _baseLaunch)
                throw new ScenarioFailure($"the launcher's {_baseLaunch} damage doesn't change by {RuneBench.LauncherPowerPercent}%");
        }, "the player 1 m in front of the dummy; the +15% launcher rune in the inventory, not placed");
        LaunchWatch.EveryFrame(s, _w, 1, Last, Watch);
        s.Check(Last, "three launchers hit the dummy: before the rune, with it, and after it came off", ctx =>
            {
                ctx.Log($"phase {_phase}; hits {string.Join(", ", _hits.Select(h => $"[{h.Phase}] {h.AttackId} {h.Damage}"))}; placed: {_placed}; removed: {_removed}");
                return _phase == 6 && Hit(1) is not null && Hit(3) is not null && Hit(5) is not null;
            })
            .Check(Last, "the launcher dealt its own damage before the rune", ctx =>
                Hit(1)!.Value.Damage == _baseLaunch && Hit(1)!.Value.AttackId == LaunchWatch.Player(ctx).LauncherAttackId)
            .Check(Last, "with the rune on the board, the next launcher dealt its damage raised by 15%", ctx =>
            {
                var expected = DamageBonus.Apply(_baseLaunch, RuneBench.LauncherPowerPercent);
                ctx.Log($"with the rune {Hit(3)!.Value.Damage}, expected {expected} from {_baseLaunch}");
                return Hit(3)!.Value.Damage == expected && Hit(3)!.Value.AttackId == LaunchWatch.Player(ctx).LauncherAttackId;
            })
            .Check(Last, "after the rune came off, the launcher dealt its own damage again", _ => Hit(5)!.Value.Damage == _baseLaunch)
            .End(Last);
    }

    private (int Phase, string AttackId, int Damage)? Hit(int phase) =>
        _hits.Where(h => h.Phase == phase).Select(h => ((int, string, int)?)h).FirstOrDefault();

    private void Watch(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        for (; _hitsSeen < _w.Hits.Count; _hitsSeen++)
        {
            var hit = _w.Hits[_hitsSeen].Hit;
            if (hit.Outcome == HitOutcome.Hit) _hits.Add((_phase, hit.AttackId, hit.Damage));
        }
        var idle = player.Motor.Chain.Step is null && player.Motor.Chain.Skill is null && player.Motor.LauncherCooldownLeft == 0
            && LaunchWatch.Dummy(ctx).State.State == TargetState.Standing;
        if (!idle) return;
        var window = SkillWindowBench.Window(ctx);
        switch (_phase)
        {
            case 0:
                Launch(ctx);
                break;
            case 1 when Hit(1) is not null:
                window.PlaceRune(RuneBench.SlotOf(player, _runeId));
                _placed = window.Message.Text;
                if (RuneBench.Board(player).Slots[0]?.Id != _runeId) throw new ScenarioFailure($"the rune isn't on the board: {_placed}");
                _phase = 2;
                Launch(ctx);
                break;
            case 3 when Hit(3) is not null:
                window.RemoveRune(0);
                _removed = window.Message.Text;
                if (RuneBench.SlotOf(player, _runeId) < 0) throw new ScenarioFailure($"the rune isn't back in the inventory: {_removed}");
                _phase = 4;
                Launch(ctx);
                break;
            case 5 when Hit(5) is not null:
                _phase = 6;
                break;
        }
    }

    private void Launch(ScenarioContext ctx)
    {
        LaunchWatch.Player(ctx).Teleport(LaunchWatch.Start);
        _w.TapLaunch(ctx);
        _phase++;
    }
}

/// <summary>
/// A Rare test rune for the whirl whose change adds one hit, placed after the player was built: the whirl lands its own
/// hits (counted before the rune goes on) and one more under the rune's own attack id
/// (<c>warrior.whirl+rune.test_whirl_extra.rare.h1</c>), with its own damage.
/// </summary>
public sealed class RuneRareExtraHitScenario : KeySkillOnDummyScenario
{
    private string _setup = "";
    private int _baseHits = -1;

    public override string Name => "rune_rare_extra_hit";
    protected override string SkillId => KeySkills.WhirlId;
    protected override Vector3 Start => LaunchWatch.Start;

    private static string ExtraId => $"{KeySkills.WhirlId}{SkillRune.Separator}{RuneSkills.Tag(RuneBench.WhirlExtra, Rarity.Rare)}.h1";

    protected override void Prepare(ScenarioContext ctx)
    {
        RuneBench.UseTestRunes();
        var player = LaunchWatch.Player(ctx);
        player.SyncItems();
        _baseHits = KeySkills.Use(ctx, SkillId).Hits.Count;
        var rune = GearBench.Give(GearBench.Items(player), RuneBench.WhirlExtra, Rarity.Rare);
        RuneBench.Place(player, rune.Id);
        var use = KeySkills.Use(ctx, SkillId);
        _setup = $"base whirl {_baseHits} hits; runed use hits {string.Join(", ", use.Hits.Select(h => h.AttackId))}; hitbox for {ExtraId}: {player.SkillHitboxOf(ExtraId) is not null}";
    }

    protected override void CheckEffect(ScenarioScript s) => s
        .Check(Last, "the runed whirl has one more hit than the base whirl, under the rune's attack id, with a hitbox for it", ctx =>
        {
            ctx.Log(_setup);
            var use = KeySkills.Use(ctx, SkillId);
            return _baseHits > 0 && use.Hits.Count == _baseHits + 1 && use.Hits.Count(h => h.AttackId == ExtraId) == 1
                && LaunchWatch.Player(ctx).SkillHitboxOf(ExtraId) is not null;
        })
        .Check(Last, "the whirl landed the base whirl's hits plus one, the rune's with its own damage", ctx =>
        {
            var landed = Hits.Where(h => h.Outcome == HitOutcome.Hit).ToList();
            ctx.Log($"base {_baseHits}; landed {string.Join(", ", landed.Select(h => $"{h.AttackId} {h.Damage}"))}");
            return _baseHits > 0 && landed.Count == _baseHits + 1 && landed.Count(h => h.AttackId == ExtraId && h.Damage == RuneBench.ExtraHitDamage) == 1;
        });
}

/// <summary>
/// The in-game cap test (M6.5b hand-off): boots with a 50% cooldown cut (gear cap 20%) and the six runes of a test set whose
/// 6-piece bonus is a 30% cooldown cut (runes and sets cap 15%) make the whirl's cooldown exactly 65% of its own, as the
/// whirl started from key 3 shows.
/// </summary>
public sealed class RuneGearCooldownCapsScenario : KeySkillOnDummyScenario
{
    private int _baseCooldown = -1;
    private string _setup = "";

    public override string Name => "rune_gear_cooldown_caps";
    protected override string SkillId => KeySkills.WhirlId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void Prepare(ScenarioContext ctx)
    {
        RuneBench.UseTestRunes();
        var player = LaunchWatch.Player(ctx);
        player.SyncItems();
        _baseCooldown = KeySkills.Use(ctx, SkillId).CooldownTicks;
        if (_baseCooldown <= 0 || _baseCooldown * 65 % 100 != 0) throw new ScenarioFailure($"the whirl's cooldown {_baseCooldown} has no whole 65%");
        foreach (var id in RuneBench.SixSkills.Where(id => !SkillBench.Progress(ctx).Tree.IsLearned(id))) KeySkills.LearnUnbound(ctx, id);
        var items = GearBench.Items(player);
        for (var i = 0; i < RuneBench.SixSkills.Length; i++) RuneBench.Place(player, GearBench.Give(items, RuneBench.SixRune(i)).Id);
        GearBench.Equip(player, GearBench.Give(items, RuneBench.CooldownBoots).Id);
        var effects = RuneBench.Board(player).Effects(SkillBench.Progress(ctx).Tree.IsLearned);
        _setup = $"base cooldown {_baseCooldown}; set count {effects.SetCounts.GetValueOrDefault(RuneBench.SixSet)}, set bonus cut {effects.Sets.SkillCooldownCutPercent}; "
            + $"whirl's capped cut {player.ItemTotals.For(SkillId).SkillCooldownCutPercent}";
    }

    protected override void CheckEffect(ScenarioScript s) => s
        .Check(Last, "the six runes counted and the 6-piece bonus is reached", ctx =>
        {
            ctx.Log(_setup);
            var effects = RuneBench.Board(LaunchWatch.Player(ctx)).Effects(SkillBench.Progress(ctx).Tree.IsLearned);
            return effects.SetCounts.GetValueOrDefault(RuneBench.SixSet) == 6 && effects.Sets.SkillCooldownCutPercent == RuneBench.SixPieceCooldownCut;
        })
        .Check(Last, "the whirl's cooldown is exactly 65% of its own (gear 50% capped at 20%, set 30% capped at 15%)", ctx =>
        {
            var use = KeySkills.Use(ctx, SkillId);
            ctx.Log($"cooldown {use.CooldownTicks}, own {_baseCooldown}, 65% {_baseCooldown * 65 / 100}");
            return use.CooldownTicks * 100 == _baseCooldown * 65;
        });
}

/// <summary>Shared setup for the window-driven rune board scenarios.</summary>
internal static class RuneWindowBench
{
    /// <summary>Opens the skill window (as K does) on its rune board tab, failing if either step doesn't happen.</summary>
    public static SkillWindow OpenBoard(ScenarioContext ctx)
    {
        var window = SkillWindowBench.Window(ctx);
        if (!window.IsOpen) window.Open();
        if (!window.IsOpen) throw new ScenarioFailure("the skill window didn't open");
        SkillWindowBench.Press(window.RunesTabButton);
        if (!window.ShowingRunes || window.SkillsPage.Visible) throw new ScenarioFailure("the rune board tab didn't show");
        return window;
    }

    public static Button PlaceButton(SkillWindow window, PlayerController player, long itemId) =>
        window.RuneTab.PlaceButton(RuneBench.SlotOf(player, itemId)) ?? throw new ScenarioFailure($"no place button for item {itemId}");
}

/// <summary>
/// Three shipped Iron Oath runes (launcher, hook, lunge; all three skills learned) placed one by one with the window's place
/// buttons: after two, the set preview shows Iron Oath with 2 counted and no bonus reached; after the third, the 3-piece bonus
/// (3% skill damage) applies to every skill and the preview marks it reached, the other three not. Screenshot of the board.
/// </summary>
public sealed class RuneSetThreePieceScenario : Scenario
{
    private const string IronOath = "set.iron_oath";
    private static readonly string[] Runes = ["rune.launcher_lift", "rune.hook_grip", "rune.lunge_reach"];
    private readonly long[] _ids = new long[3];
    private string _two = "";
    private bool _twoOk;

    public override string Name => "rune_set_three_piece";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            LaunchWatch.Player(ctx).SyncItems();
            KeySkills.Learn(ctx, KeySkills.HookId, 3);
            KeySkills.Learn(ctx, KeySkills.LungeId, 4);
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            for (var i = 0; i < Runes.Length; i++) _ids[i] = GearBench.Give(items, Runes[i]).Id;
        }, "hook and lunge learned (the launcher is from the start); three Iron Oath runes in the inventory")
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .At(3, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            SkillWindowBench.Press(RuneWindowBench.PlaceButton(window, player, _ids[0]));
            SkillWindowBench.Press(RuneWindowBench.PlaceButton(window, player, _ids[1]));
            var preview = window.RuneTab.SetText(IronOath);
            _two = $"preview {preview?.Header} [{string.Join(" | ", preview?.Bonuses ?? [])}]; shared damage {player.ItemTotals.Stats.SkillDamagePercent}; message '{window.Message.Text}'";
            _twoOk = preview is { } p && p.Header.Contains("2 counted") && p.Bonuses.All(b => !b.Contains("(reached)"))
                && player.ItemTotals.Stats.SkillDamagePercent == 0;
        }, "place two of them with the place buttons")
        .Check(3, "after two, the preview shows Iron Oath with 2 counted and no bonus reached, and no set bonus applies", ctx =>
        {
            ctx.Log(_two);
            return _twoOk;
        })
        .At(4, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            SkillWindowBench.Press(RuneWindowBench.PlaceButton(window, LaunchWatch.Player(ctx), _ids[2]));
        }, "place the third")
        .Check(5, "the three runes are on the board and count, and the inventory holds none of them", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var board = RuneBench.Board(player);
            var shown = SkillWindowBench.Window(ctx).RuneTab.Shown;
            ctx.Log($"board {string.Join(", ", board.Slots.Select(i => i?.DefinitionId ?? "-"))}; slots shown {string.Join(" | ", Enumerable.Range(0, 3).Select(SkillWindowBench.Window(ctx).RuneTab.SlotText))}");
            return _ids.All(id => board.Slots.Any(i => i?.Id == id) && RuneBench.SlotOf(player, id) < 0)
                && shown is { } v && v.Slots.Take(3).All(r => r.Shown == RuneSlotShown.Counts);
        })
        .Check(5, "the 3-piece bonus applies: 3% skill damage for every skill, on top of each rune's own for its skill", ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var bonus = ItemLibrary.Current.Sets.TryGet(IronOath, out var set) ? set.BonusAt(0).SkillDamagePercent : -1;
            var tree = SkillBench.Progress(ctx).Tree;
            ctx.Log($"bonus {bonus}; shared damage {player.ItemTotals.Stats.SkillDamagePercent}; launcher {player.ItemTotals.For("warrior.launcher").SkillDamagePercent}; tree effects match {tree.Effects.SequenceEqual(player.ItemTotals.SkillEffects)}");
            return bonus > 0 && player.ItemTotals.Stats.SkillDamagePercent == bonus && tree.Effects.SequenceEqual(player.ItemTotals.SkillEffects)
                && player.ItemTotals.For("warrior.launcher").SkillDamagePercent > bonus;
        })
        .Check(5, "the preview marks the 3-piece bonus reached and the 4, 5 and 6-piece ones not", ctx =>
        {
            var preview = SkillWindowBench.Window(ctx).RuneTab.SetText(IronOath);
            ctx.Log($"{preview?.Header} [{string.Join(" | ", preview?.Bonuses ?? [])}]");
            return preview is { } p && p.Header.Contains("3 counted") && p.Bonuses.Count == 4
                && p.Bonuses[0].StartsWith("3 pieces") && p.Bonuses[0].Contains("(reached)") && p.Bonuses.Skip(1).All(b => !b.Contains("(reached)"));
        })
        .At(6, ctx =>
        {
            var page = SkillWindowBench.Window(ctx).RunesPage;
            page.ScrollVertical = (int)page.GetVScrollBar().MaxValue;
        }, "scroll the rune board to the bottom")
        .Check(7, "the set preview is fully inside the rune board's visible area", ctx =>
        {
            var page = SkillWindowBench.Window(ctx).RunesPage;
            var preview = page.FindChild("SetPreview", true, false) as Control;
            var view = page.GetGlobalRect();
            var lines = preview?.FindChildren("*", "Label", true, false).OfType<Label>().Where(l => l.IsVisibleInTree()).ToList() ?? [];
            ctx.Log($"scroll {page.ScrollVertical} of max {page.GetVScrollBar().MaxValue}; preview {preview?.GetGlobalRect()} in {view}; {lines.Count} lines, all inside {lines.All(l => view.Encloses(l.GetGlobalRect()))}");
            return preview is not null && preview.IsVisibleInTree() && view.Encloses(preview.GetGlobalRect())
                && lines.Count >= 5 && lines.All(l => view.Encloses(l.GetGlobalRect()));
        })
        .Screenshot(7, "board_set_preview")
        .At(8, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(8);
}

/// <summary>
/// Two shipped Storm Runes (both for the whirl): with one on the board, the other's place button is disabled with its reason,
/// and pressing it anyway is refused with that reason in the window's message, changing nothing.
/// </summary>
public sealed class RuneSecondForSkillRefusedScenario : Scenario
{
    private const string Storm = "rune.whirl_storm";
    private readonly long[] _ids = new long[2];
    private string _result = "";
    private bool _ok;

    public override string Name => "rune_second_for_skill_refused";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _ids[0] = GearBench.Give(items, Storm).Id;
            _ids[1] = GearBench.Give(items, Storm, Rarity.Rare).Id;
        }, "two Storm Runes (whirl) in the inventory")
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .At(3, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            SkillWindowBench.Press(RuneWindowBench.PlaceButton(window, player, _ids[0]));
            var second = RuneWindowBench.PlaceButton(window, player, _ids[1]);
            var reason = window.RuneTab.InventoryText(RuneBench.SlotOf(player, _ids[1]));
            var before = (RuneBench.Board(player).Revision, GearBench.Items(player).Inventory.Revision);
            var disabled = second.Disabled;
            var tooltip = second.TooltipText;
            SkillWindowBench.Press(second);
            var after = (RuneBench.Board(player).Revision, GearBench.Items(player).Inventory.Revision);
            var expected = RuneBoardTab.Refusal(ItemRefusal.SkillOnBoard);
            _result = $"second button disabled {disabled}, tooltip '{tooltip}', row '{reason}'; message '{window.Message.Text}'; revisions {before} -> {after}";
            _ok = disabled && tooltip == expected && window.Message.Text.Contains(expected) && before == after
                && RuneBench.Board(player).Slots.Count(i => i is not null) == 1 && RuneBench.SlotOf(player, _ids[1]) >= 0;
        }, "place the first, then press the second's place button anyway")
        .Check(3, "the second rune for the whirl is refused with its reason and nothing changes", ctx =>
        {
            ctx.Log(_result);
            return _ok;
        })
        .At(4, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// During a dungeon run the board can't change: with a rune placed before the run and another in the inventory, the window
/// disables both buttons with the run's reason as tooltip, shows one "locked" line at the top instead of a reason under each
/// row, and pressing them anyway changes nothing. After the run both work again and the line is gone.
/// </summary>
public sealed class RuneBoardLockedDuringRunScenario : Scenario
{
    private readonly long[] _ids = new long[2];
    private string _during = "";
    private bool _duringOk;
    private string _after = "";
    private bool _afterOk;

    public override string Name => "rune_board_locked_during_run";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _ids[0] = GearBench.Give(items, "rune.launcher_lift").Id;
            _ids[1] = GearBench.Give(items, "rune.whirl_storm").Id;
            RuneBench.Place(player, _ids[0]);
            RunState.Start(ResultsBench.Tick, [player.GetInstanceId()], 3);
        }, "the launcher rune placed, the whirl rune in the inventory; a run starts")
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .At(3, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            var place = RuneWindowBench.PlaceButton(window, player, _ids[1]);
            var remove = window.RuneTab.RemoveButton(0) ?? throw new ScenarioFailure("no remove button");
            var reason = RuneBoardTab.Refusal(ItemRefusal.RunActive);
            var tab = window.RuneTab;
            var lines = (Locked: tab.LockedText, Place: tab.InventoryText(RuneBench.SlotOf(player, _ids[1])), PlaceReason: tab.InventoryReason(RuneBench.SlotOf(player, _ids[1])), RemoveReason: tab.SlotReason(0));
            var states = $"place disabled {place.Disabled} '{place.TooltipText}', remove disabled {remove.Disabled} '{remove.TooltipText}'; header '{lines.Locked}', place row reason '{lines.PlaceReason}', remove row reason '{lines.RemoveReason}'";
            SkillWindowBench.Press(place);
            var placeMessage = window.Message.Text;
            SkillWindowBench.Press(remove);
            var board = RuneBench.Board(player);
            _during = $"{states}; messages '{placeMessage}', '{window.Message.Text}'; board {string.Join(", ", board.Slots.Select(i => i?.DefinitionId ?? "-"))}";
            _duringOk = place.Disabled && remove.Disabled && place.TooltipText == reason && remove.TooltipText == reason
                && lines.Locked == "The board is locked during a dungeon run." && lines.PlaceReason == "" && lines.RemoveReason == ""
                && placeMessage.Contains(reason) && window.Message.Text.Contains(reason)
                && board.Slots[0]?.Id == _ids[0] && board.Slots.Count(i => i is not null) == 1 && RuneBench.SlotOf(player, _ids[1]) >= 0;
        }, "press place and remove during the run")
        .Check(3, "during the run both buttons are disabled with the run's reason in their tooltips, one header line says the board is locked and no row repeats it, and pressing them changes nothing", ctx =>
        {
            ctx.Log(_during);
            return _duringOk;
        })
        .At(4, _ => RunState.Leave(), "the run ends")
        .At(5, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            SkillWindowBench.Press(window.RuneTab.RemoveButton(0) ?? throw new ScenarioFailure("no remove button"));
            var removed = RuneBench.SlotOf(player, _ids[0]) >= 0;
            SkillWindowBench.Press(RuneWindowBench.PlaceButton(window, player, _ids[1]));
            var board = RuneBench.Board(player);
            _after = $"removed {removed}; board {string.Join(", ", board.Slots.Select(i => i?.DefinitionId ?? "-"))}; message '{window.Message.Text}'; header '{window.RuneTab.LockedText}'";
            _afterOk = removed && board.Slots[0]?.Id == _ids[1] && window.RuneTab.LockedText == "";
        }, "remove the launcher rune and place the whirl rune after the run")
        .Check(5, "after the run both work again and the locked line is gone", ctx =>
        {
            ctx.Log(_after);
            return _afterOk;
        })
        .At(6, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(6);
}

/// <summary>
/// During a run the "locked" line stays in view however far the board tab is scrolled: with 20 runes in the inventory and the
/// tab scrolled to the bottom (the greyed Place buttons), the line is visible on screen, outside the scrolling area or inside
/// its visible part.
/// </summary>
public sealed class RuneBoardLockedLineVisibleScrolledScenario : Scenario
{
    private string _scrolled = "";
    private bool _scrolledOk;

    public override string Name => "rune_board_locked_line_visible_scrolled";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            for (var i = 0; i < 20; i++) GearBench.Give(items, "rune.launcher_lift");
            RunState.Start(ResultsBench.Tick, [player.GetInstanceId()], 3);
        }, "20 runes in the inventory; a run starts")
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .At(4, ctx =>
        {
            var page = SkillWindowBench.Window(ctx).RunesPage;
            page.ScrollVertical = (int)page.GetVScrollBar().MaxValue;
        }, "scroll the board tab to the bottom")
        .At(6, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            var page = window.RunesPage;
            var bar = page.GetVScrollBar();
            var line = window.RuneTab.LockedLine;
            var lastPlace = window.RuneTab.PlaceButton(GearBench.Items(LaunchWatch.Player(ctx)).Inventory.Slots.ToList().FindLastIndex(i => i is not null));
            var screen = window.GetViewport().GetVisibleRect();
            var under = page.IsAncestorOf(line);
            var inside = page.GetGlobalRect().Encloses(line.GetGlobalRect());
            _scrolled = $"scroll {page.ScrollVertical} of max {bar.MaxValue} (page {bar.Page}); line visible {line.IsVisibleInTree()} '{window.RuneTab.LockedText}', under the scroll {under}, "
                + $"rect {line.GetGlobalRect()} in the scroll's {page.GetGlobalRect()} {inside}, on screen {screen.Encloses(line.GetGlobalRect())}; last Place disabled {lastPlace?.Disabled}";
            _scrolledOk = page.ScrollVertical > 0 && bar.MaxValue > bar.Page && lastPlace is { Disabled: true }
                && line.IsVisibleInTree() && window.RuneTab.LockedText.Length > 0 && (!under || inside) && screen.Encloses(line.GetGlobalRect());
        }, "read the locked line's place")
        .Check(6, "scrolled to the bottom, the locked line is still visible on screen", ctx =>
        {
            ctx.Log(_scrolled);
            return _scrolledOk;
        })
        .At(7, _ => RunState.Leave(), "the run ends")
        .At(8, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(8);
}

/// <summary>
/// A board change made through <see cref="RuneBoard"/> alone (no <see cref="PlayerController.SyncItems"/> call) reaches the
/// player on the next tick: the +15% launcher rune's damage shows in the player's totals for the launcher, and is gone a tick
/// after the rune comes off.
/// </summary>
public sealed class RuneChangePickedUpByTickScenario : Scenario
{
    private long _runeId;
    private string _log = "";

    public override string Name => "rune_change_picked_up_by_tick";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static int LauncherDamage(ScenarioContext ctx) => LaunchWatch.Player(ctx).ItemTotals.For("warrior.launcher").SkillDamagePercent;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            RuneBench.UseTestRunes();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            _runeId = GearBench.Give(GearBench.Items(player), RuneBench.LauncherPower).Id;
        }, "the +15% launcher rune in the inventory")
        .At(2, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            var refusal = RuneBench.Board(player).TryPlace(RuneBench.SlotOf(player, _runeId), runActive: false, out _);
            _log = $"place {refusal}, launcher damage right after {LauncherDamage(ctx)}";
            if (refusal != ItemRefusal.None) throw new ScenarioFailure(_log);
        }, "place it through the board only")
        .Check(3, "a tick later the player's totals give the launcher the rune's 15%", ctx =>
        {
            ctx.Log($"{_log}; a tick later {LauncherDamage(ctx)}");
            return LauncherDamage(ctx) == RuneBench.LauncherPowerPercent;
        })
        .At(4, ctx =>
        {
            if (RuneBench.Board(LaunchWatch.Player(ctx)).TryRemove(0, runActive: false) is var refusal and not ItemRefusal.None)
                throw new ScenarioFailure($"remove {refusal}");
        }, "take it off through the board only")
        .Check(5, "a tick later the launcher's 15% is gone", ctx => LauncherDamage(ctx) == 0)
        .End(5);
}

/// <summary>
/// The board's set bonuses reach max MP and the perfect-guard Wrath roll: with branch A chosen, the four shipped Ember Vow
/// runes for its skills (3-piece bonus: Wrath roll +50 at both ends) move the roll range up by 50 at both ends, and the three
/// runes of a test set whose 3-piece bonus is max MP +3 raise the MP pool's max by 3 without raising current MP.
/// </summary>
public sealed class RuneSetMpAndWrathScenario : Scenario
{
    private static readonly string[] EmberRunes = ["rune.side_sweep", "rune.stomp_quake", "rune.sweep_arc", "rune.bash_quake"];
    private const int EmberWrathAdd = 50;
    private (int Min, int Max) _rangeBefore;
    private int _maxBefore = -1;
    private int _currentBefore = -1;
    private int _currentAfter = -1;

    public override string Name => "rune_set_mp_and_wrath";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            RuneBench.UseTestRunes();
            var player = LaunchWatch.Player(ctx);
            foreach (var id in new[] { "warrior.side_swing", "warrior.heaving_stomp", "warrior.shield_sweep", "warrior.bulwark_bash", KeySkills.HookId, KeySkills.LungeId })
                if (!SkillBench.Progress(ctx).Tree.IsLearned(id)) KeySkills.LearnUnbound(ctx, id);
            player.SyncPassives();
            player.SyncItems();
            var mp = GearBench.Mp(player);
            mp.Set(mp.Max / 2);
            _rangeBefore = player.PerfectGuardRange;
            _maxBefore = mp.Max;
            _currentBefore = mp.Current;
            var items = GearBench.Items(player);
            foreach (var id in EmberRunes) RuneBench.Place(player, GearBench.Give(items, id).Id);
            for (var i = 0; i < RuneBench.MpSkills.Length; i++) RuneBench.Place(player, GearBench.Give(items, RuneBench.MpRune(i)).Id);
            _currentAfter = mp.Current;
        }, "branch A and its Ember Vow skills learned, hook and lunge learned, MP at half; the four Ember Vow runes and three test MP runes placed")
        .Check(2, "both sets reached their 3-piece bonus", ctx =>
        {
            var effects = RuneBench.Board(LaunchWatch.Player(ctx)).Effects(SkillBench.Progress(ctx).Tree.IsLearned);
            ctx.Log($"set counts {string.Join(", ", effects.SetCounts.Select(p => $"{p.Key} {p.Value}"))}; set stats {effects.Sets}");
            return effects.SetCounts.GetValueOrDefault("set.ember_vow") == 4 && effects.SetCounts.GetValueOrDefault(RuneBench.MpSet) == 3;
        })
        .Check(2, "the perfect-guard roll range moved up by Ember Vow's 50 at both ends", ctx =>
        {
            var range = LaunchWatch.Player(ctx).PerfectGuardRange;
            ctx.Log($"range before {_rangeBefore}, after {range}");
            return range == (_rangeBefore.Min + EmberWrathAdd, _rangeBefore.Max + EmberWrathAdd);
        })
        .Check(2, "the MP pool's max rose by the test set's 3 and current MP did not rise with it", ctx =>
        {
            var mp = GearBench.Mp(LaunchWatch.Player(ctx));
            ctx.Log($"max {_maxBefore} -> {mp.Max}, current {_currentBefore} -> {_currentAfter} right after placing");
            return mp.Max == _maxBefore + RuneBench.MpSetMaxMp && _currentAfter == _currentBefore;
        })
        .End(2);
}

/// <summary>
/// The shipped Storm Rune at Mythic swaps the whirl for its variant, Storm Circle: fired at the dummy, every hit that lands
/// carries the variant's attack ids (<c>warrior.whirl+rune.whirl_storm.mythic.hN</c>), as many as the variant's use has, and
/// none of the whirl's own; the board tab names the variant.
/// </summary>
public sealed class RuneMythicVariantHitsScenario : KeySkillOnDummyScenario
{
    private static readonly string Prefix = $"{KeySkills.WhirlId}{SkillRune.Separator}{RuneSkills.Tag("rune.whirl_storm", Rarity.Mythic)}.h";
    private string _slotText = "";

    public override string Name => "rune_mythic_variant_hits";
    protected override string SkillId => KeySkills.WhirlId;
    protected override Vector3 Start => LaunchWatch.Start;

    protected override void Prepare(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        player.SyncItems();
        RuneBench.Place(player, GearBench.Give(GearBench.Items(player), "rune.whirl_storm", Rarity.Mythic).Id);
    }

    protected override void CheckEffect(ScenarioScript s) => s
        .Check(Last, "every landed hit is the variant's, as many as its use has, and none of the whirl's own", ctx =>
        {
            var use = KeySkills.Use(ctx, SkillId);
            var landed = Hits.Where(h => h.Outcome == HitOutcome.Hit).ToList();
            ctx.Log($"use {use.Hits.Count} hits ({string.Join(", ", use.Hits.Select(h => h.AttackId))}); landed {string.Join(", ", landed.Select(h => h.AttackId))}");
            return use.Hits.Count > 0 && use.Hits.All(h => h.AttackId.StartsWith(Prefix)) && landed.Count == use.Hits.Count
                && landed.All(h => h.AttackId.StartsWith(Prefix)) && !landed.Any(h => h.AttackId.StartsWith($"{KeySkills.WhirlId}.h"));
        })
        .At(Last, ctx =>
        {
            var window = RuneWindowBench.OpenBoard(ctx);
            _slotText = window.RuneTab.SlotText(0);
            window.Close();
        }, "open the board tab and read slot 1")
        .Check(Last, "the board tab names the variant", ctx =>
        {
            var name = ItemLibrary.Current.VariantTexts.GetValueOrDefault("rune.whirl_storm").Name;
            ctx.Log($"slot 1 '{_slotText}', variant '{name}'");
            return !string.IsNullOrEmpty(name) && _slotText.Contains($"becomes {name}");
        });
}

/// <summary>
/// A rune taken off while its skill runs doesn't change that use (the M5.1d snapshot rule) and its extra hit's box stays: the
/// Rare test whirl rune is removed on the whirl's first tick, and that whirl still lands its 4 hits, the extra one under the
/// rune's id; the next whirl lands the whirl's own 3.
/// </summary>
public sealed class RuneRemovedDuringSkillScenario : Scenario
{
    private const int Slot = 3;
    private const int Last = 400;
    private static readonly string ExtraId = $"{KeySkills.WhirlId}{SkillRune.Separator}{RuneSkills.Tag(RuneBench.WhirlExtra, Rarity.Rare)}.h1";
    private readonly LaunchWatch _w = new();
    private readonly List<(int Use, string AttackId)> _hits = [];
    private int _hitsSeen;
    private int _phase;
    private int _pressedAt = -1;
    private string _removed = "";

    public override string Name => "rune_removed_during_skill";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
            {
                _w.Setup(ctx, LaunchWatch.Start);
                RuneBench.UseTestRunes();
                var player = LaunchWatch.Player(ctx);
                player.SyncItems();
                KeySkills.Learn(ctx, KeySkills.WhirlId, Slot);
                RuneBench.Place(player, GearBench.Give(GearBench.Items(player), RuneBench.WhirlExtra, Rarity.Rare).Id);
            }, "the whirl on key 3 with the Rare test rune placed")
            .Tap(10, InputActions.Skill(Slot));
        LaunchWatch.EveryFrame(s, _w, 1, Last, Watch);
        s.Check(Last, "both whirls ran", ctx =>
            {
                ctx.Log($"phase {_phase}; removed: {_removed}; hits {string.Join(", ", _hits.Select(h => $"[{h.Use}] {h.AttackId}"))}");
                return _phase == 4;
            })
            .Check(Last, "the whirl the rune came off during landed 4 hits, one of them the rune's", _ =>
                _hits.Count(h => h.Use == 1) == 4 && _hits.Count(h => h.Use == 1 && h.AttackId == ExtraId) == 1)
            .Check(Last, "the next whirl landed the whirl's own 3 hits and no rune hit", _ =>
                _hits.Count(h => h.Use == 2) == 3 && !_hits.Any(h => h.Use == 2 && h.AttackId.Contains(SkillRune.Separator)))
            .End(Last);
    }

    private void Watch(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        for (; _hitsSeen < _w.Hits.Count; _hitsSeen++)
            if (_w.Hits[_hitsSeen].Hit is { Outcome: HitOutcome.Hit } hit) _hits.Add((_phase is 0 or 1 ? 1 : 2, hit.AttackId));
        var running = player.Motor.Chain.Skill?.Id == KeySkills.WhirlId;
        var idle = player.Motor.Chain.Skill is null && player.Motor.Chain.Step is null && LaunchWatch.Dummy(ctx).State.State == TargetState.Standing;
        switch (_phase)
        {
            case 0 when running:
                var window = SkillWindowBench.Window(ctx);
                window.RemoveRune(0);
                _removed = $"frame {ctx.Frame}: '{window.Message.Text}'";
                if (RuneBench.Board(player).Slots[0] is not null) throw new ScenarioFailure($"the rune is still on the board: {_removed}");
                _phase = 1;
                break;
            case 1 when idle:
                // Ready again with full MP, back on the start spot, then key 3 once more.
                SkillBench.Progress(ctx).User.Cooldowns.Start(KeySkills.WhirlId, 0);
                GearBench.Mp(player).Refill();
                player.Teleport(LaunchWatch.Start);
                ctx.SendNextFrame(InputActions.Skill(Slot), true);
                _pressedAt = ctx.Frame;
                _phase = 2;
                break;
            case 2 when ctx.Frame == _pressedAt + 1:
                ctx.SendNextFrame(InputActions.Skill(Slot), false);
                _phase = 3;
                break;
            case 3 when idle && _hits.Any(h => h.Use == 2):
                _phase = 4;
                break;
        }
    }
}

/// <summary>
/// A Mythic rune whose variant the load check refused (its id isn't the skill's) falls back to its Epic change, and the board
/// tab says so: slot 1 names the Epic change ("hitboxes x1.3"), not "becomes". On the rune tab the 1 to 9 keys do nothing (they
/// put a selected skill on the skillbar, which only the tree tab offers).
/// </summary>
public sealed class RuneRefusedVariantLineScenario : Scenario
{
    private const string BadVariant = "rune.test_bad_variant";
    private string _setup = "";
    private string _slotText = "";
    private string _message = "";

    public override string Name => "rune_refused_variant_line";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var lunge = SkillCatalog.Current.Skills.First(k => k.Id == KeySkills.LungeId);
            var shipped = ItemLibrary.Current.Catalog;
            var rune = new ItemData
            {
                Id = BadVariant, Name = "Bad Variant Rune", Kind = ItemKind.Rune,
                Rune = new RuneData
                {
                    SkillId = KeySkills.LungeId, SetId = "set.iron_oath", Stats = [new ItemStats { SkillDamagePercent = 1 }],
                    Changes = [null, null, null, new SkillModifier { Id = "rune", HitboxScale = 1.3f }],
                    Variant = lunge with { Id = "warrior.lunge_other" },
                },
            };
            var catalog = new ItemCatalog([.. shipped.Items, rune], shipped.Tuning, shipped.Enhancement);
            LootSession.UseCatalog(catalog);
            var refused = LootSession.RuneSkills.Problems.Where(p => p.StartsWith(BadVariant)).ToList();
            var resolved = LootSession.RuneSkills.SkillAt(BadVariant, Rarity.Mythic)?.Rune;
            _setup = $"catalog problems [{string.Join(" | ", catalog.Problems)}]; rune check [{string.Join(" | ", refused)}]; Mythic resolves to change {resolved?.Change?.HitboxScale}";
            if (catalog.Problems.Count > 0 || refused.Count == 0 || resolved?.Change is null) throw new ScenarioFailure(_setup);
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            if (!SkillBench.Progress(ctx).Tree.IsLearned(KeySkills.LungeId)) KeySkills.LearnUnbound(ctx, KeySkills.LungeId);
            RuneBench.Place(player, GearBench.Give(GearBench.Items(player), BadVariant, Rarity.Mythic).Id);
        }, "a Mythic lunge rune whose variant is refused at the rune check, placed with the lunge learned")
        .At(2, ctx =>
        {
            var window = RuneWindowBench.OpenBoard(ctx);
            _slotText = window.RuneTab.SlotText(0);
            _message = window.Message.Text;
        }, "open the board tab")
        .Tap(3, InputActions.Skill(1))
        .Check(3, "slot 1 names the Epic change it fell back to, not a variant", ctx =>
        {
            ctx.Log($"{_setup}; slot 1 '{_slotText}'");
            return _slotText.Contains("hitboxes x1.3") && !_slotText.Contains("becomes");
        })
        .Check(4, "key 1 on the rune tab left the window's message as it was", ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            ctx.Log($"message before '{_message}', after '{window.Message.Text}'");
            return window.IsOpen && window.ShowingRunes && window.Message.Text == _message;
        })
        .At(5, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(5);
}

/// <summary>
/// Runes that need the level just reached (test runes: every shipped rune needs level 1), with the board tab open at level 4.
/// A level-up to 5 followed at once by a redraw of the tab shows the level-5 rune's place button enabled; a level-up to 6
/// followed at once by placing the level-6 rune through the window puts it on the board. Both happen in one step, before the
/// player's tick takes the new level up.
/// </summary>
public sealed class RunePlaceRightAfterLevelUpScenario : Scenario
{
    private const string Level5Rune = "rune.test_level5_launcher";
    private const string Level6Rune = "rune.test_level6_hook";
    private long _id5;
    private long _id6;
    private string _setup = "";
    private bool _setupOk;
    private string _shown = "";
    private bool _shownOk;
    private string _placed = "";
    private bool _placedOk;

    public override string Name => "rune_place_right_after_level_up";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    private static int LevelUp(ScenarioContext ctx)
    {
        var level = SkillBench.Progress(ctx).Level;
        if (level.AddExp(level.ExpToNext) != 1) throw new ScenarioFailure($"the level-up didn't gain one level (now {level.Level})");
        return level.Level;
    }

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var shipped = ItemLibrary.Current.Catalog;
            ItemData Rune(string id, string skill, int level) => new()
            {
                Id = id, Name = id, Kind = ItemKind.Rune, RequiredLevel = level,
                Rune = new RuneData { SkillId = skill, SetId = "set.iron_oath", Stats = [new ItemStats { SkillDamagePercent = 1 }] },
            };
            var catalog = new ItemCatalog(
                [.. shipped.Items, Rune(Level5Rune, "warrior.launcher", 5), Rune(Level6Rune, KeySkills.HookId, 6)], shipped.Tuning, shipped.Enhancement);
            if (catalog.Problems.Count > 0) throw new ScenarioFailure($"test runes: {string.Join(" | ", catalog.Problems)}");
            LootSession.UseCatalog(catalog);
            SkillBench.Progress(ctx).Level.SetLevel(4, 0);
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            _id5 = GearBench.Give(items, Level5Rune).Id;
            _id6 = GearBench.Give(items, Level6Rune).Id;
            _setup = $"level {SkillBench.Progress(ctx).Level.Level}, board level {items.RuneBoard.Level}";
            _setupOk = SkillBench.Progress(ctx).Level.Level == 4 && items.RuneBoard.Level == 4;
        }, "a level-5 and a level-6 test rune in the inventory; the player at level 4")
        .Check(1, "the player and the board are at level 4", ctx =>
        {
            ctx.Log(_setup);
            return _setupOk;
        })
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .Check(3, "at level 4 the level-5 rune's place button is disabled", ctx =>
        {
            var button = RuneWindowBench.PlaceButton(SkillWindowBench.Window(ctx), LaunchWatch.Player(ctx), _id5);
            ctx.Log($"disabled {button.Disabled}, tooltip '{button.TooltipText}'");
            return button.Disabled && button.TooltipText == RuneBoardTab.Refusal(ItemRefusal.LevelTooLow);
        })
        .At(3, ctx =>
        {
            var level = LevelUp(ctx);
            var window = SkillWindowBench.Window(ctx);
            window.ShowRunes();
            var button = RuneWindowBench.PlaceButton(window, LaunchWatch.Player(ctx), _id5);
            _shown = $"level {level}; level-5 rune's button disabled {button.Disabled}, tooltip '{button.TooltipText}'";
            _shownOk = level == 5 && !button.Disabled;
        }, "level up to 5, then redraw the board tab in the same step")
        .Check(3, "the redraw right after the level-up shows the level-5 rune's place button enabled", ctx =>
        {
            ctx.Log(_shown);
            return _shownOk;
        })
        .At(4, ctx =>
        {
            var level = LevelUp(ctx);
            var window = SkillWindowBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            window.PlaceRune(RuneBench.SlotOf(player, _id6));
            var board = RuneBench.Board(player);
            _placed = $"level {level}; message '{window.Message.Text}'; board {string.Join(", ", board.Slots.Select(i => i?.DefinitionId ?? "-"))}";
            _placedOk = level == 6 && board.Slots.Any(i => i?.Id == _id6) && RuneBench.SlotOf(player, _id6) < 0;
        }, "level up to 6, then place the level-6 rune through the window in the same step")
        .Check(4, "the level-6 rune placed right after the level-up is on the board", ctx =>
        {
            ctx.Log(_placed);
            return _placedOk;
        })
        .At(5, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(5);
}

/// <summary>
/// A placed rune keeps working on the player the next scene builds: the shipped Mythic Storm Rune is placed in the test room,
/// the test room is loaded again, and the new player has a hitbox for the variant's first hit and, firing the whirl from key 3
/// at the dummy, lands only the variant's hits, as many as its use has.
/// </summary>
public sealed class RuneSurvivesSceneChangeScenario : Scenario
{
    private const int Slot = 3;
    private const int ChangeFrame = 2;
    private const int SetupFrame = 6;
    private const int Press = 10;
    private const int Last = 150;
    private static readonly string Prefix = $"{KeySkills.WhirlId}{SkillRune.Separator}{RuneSkills.Tag("rune.whirl_storm", Rarity.Mythic)}.h";
    private readonly LaunchWatch _watch = new();
    private PlayerController? _oldPlayer;
    private ScenarioContext? _fresh;
    private string _setup = "";
    private bool _setupOk;

    public override string Name => "rune_survives_scene_change";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            _oldPlayer = LaunchWatch.Player(ctx);
            _oldPlayer.SyncItems();
            KeySkills.Learn(ctx, KeySkills.WhirlId, Slot);
            RuneBench.Place(_oldPlayer, GearBench.Give(GearBench.Items(_oldPlayer), "rune.whirl_storm", Rarity.Mythic).Id);
        }, "the whirl on key 3 and the Mythic Storm Rune placed")
        .At(ChangeFrame, ctx =>
        {
            if (SceneCache.ChangeTo(ctx.Tree, "res://scenes/TestRoom.tscn") != Error.Ok) ScenarioContext.Fail("scene change failed");
        }, "load the test room again")
        .At(SetupFrame, ctx =>
        {
            var scene = ctx.Tree.CurrentScene;
            if (scene is null || scene == ctx.Scene) ScenarioContext.Fail("the new scene isn't in yet");
            _fresh = new ScenarioContext(ctx.Tree, scene);
            var player = LaunchWatch.Player(_fresh);
            _watch.Setup(_fresh, LaunchWatch.Start);
            var box = player.SkillHitboxOf($"{Prefix}1");
            _setup = $"new player {player != _oldPlayer}; hitbox for {Prefix}1: {box is not null}; board {string.Join(", ", RuneBench.Board(player).Slots.Select(i => i?.DefinitionId ?? "-").Take(2))}";
            _setupOk = player != _oldPlayer && box is not null;
        }, "in the new scene: watch the new player's hits on the dummy")
        .Check(SetupFrame, "the new player has a hitbox for the variant's first hit", ctx =>
        {
            ctx.Log(_setup);
            return _setupOk;
        })
        .Tap(Press, InputActions.Skill(Slot))
        .Check(Last, "the new player's whirl landed only the variant's hits, as many as its use has", ctx =>
        {
            var use = KeySkills.Use(_fresh!, KeySkills.WhirlId);
            var landed = _watch.Hits.Select(h => h.Hit).Where(h => h.Outcome == HitOutcome.Hit).ToList();
            ctx.Log($"use {use.Hits.Count} hits ({string.Join(", ", use.Hits.Select(h => h.AttackId))}); landed {string.Join(", ", landed.Select(h => h.AttackId))}");
            return use.Hits.Count > 0 && landed.Count == use.Hits.Count && landed.All(h => h.AttackId.StartsWith(Prefix));
        })
        .End(Last);
}

/// <summary>
/// Rapid Cuts (branch B) on key 3 with the shipped Flurry Rune placed at a rarity whose change adds a cut (Epic; Mythic, which
/// has no variant, keeps Epic's change): it lands its own cuts (counted before the rune goes on) plus exactly one more under the
/// rune's attack id, with that hit's data damage.
/// </summary>
public abstract class RapidCutsRuneExtraCutScenario : SwordOnlyBranchSkillScenario
{
    private const string Flurry = "rune.cuts_flurry";
    private int _baseHits = -1;
    private string _setup = "";

    protected abstract Rarity RuneRarity { get; }
    protected override string SkillId => BranchBSkills.RapidCutsId;
    protected override Vector3 Start => LaunchWatch.Start;

    private string ExtraId => $"{BranchBSkills.RapidCutsId}{SkillRune.Separator}{RuneSkills.Tag(Flurry, RuneRarity)}.h1";

    protected override void Prepare(ScenarioContext ctx)
    {
        var player = LaunchWatch.Player(ctx);
        player.SyncItems();
        _baseHits = KeySkills.Use(ctx, SkillId).Hits.Count;
        RuneBench.Place(player, GearBench.Give(GearBench.Items(player), Flurry, RuneRarity).Id);
        var use = KeySkills.Use(ctx, SkillId);
        _setup = $"base {_baseHits} cuts; runed use {string.Join(", ", use.Hits.Select(h => $"{h.AttackId} {h.Hit.Damage}"))}; hitbox for {ExtraId}: {player.SkillHitboxOf(ExtraId) is not null}";
    }

    protected override void CheckSkillEffect(ScenarioScript s) => s.Check(Last, "its own cuts plus exactly one under the rune's id, with that hit's data damage", ctx =>
    {
        ctx.Log(_setup);
        var extra = KeySkills.Use(ctx, SkillId).Hits.Where(h => h.AttackId == ExtraId).ToList();
        var landed = Hits.Where(h => h.Outcome == HitOutcome.Hit).ToList();
        ctx.Log($"landed {string.Join(", ", landed.Select(h => $"{h.AttackId} {h.Damage}"))}");
        return _baseHits > 0 && extra.Count == 1 && landed.Count == _baseHits + 1
            && landed.Count(h => h.AttackId == ExtraId && h.Damage == extra[0].Hit.Damage) == 1;
    });
}

public sealed class RapidCutsMythicRuneExtraCutScenario : RapidCutsRuneExtraCutScenario
{
    public override string Name => "rune_rapid_cuts_mythic_extra_cut";
    protected override Rarity RuneRarity => Rarity.Mythic;
}

public sealed class RapidCutsEpicRuneExtraCutScenario : RapidCutsRuneExtraCutScenario
{
    public override string Name => "rune_rapid_cuts_epic_extra_cut";
    protected override Rarity RuneRarity => Rarity.Epic;
}

/// <summary>
/// The board tab shows each runed skill's total after the caps: with base and branch A skills learned, six Iron Oath runes
/// (the launcher's at Mythic) and three Ember Vow runes, the launcher's skill damage adds up past the rune and set cap, and its
/// totals line shows the capped value marked "(capped)", never the sum.
/// </summary>
public sealed class RuneBoardCappedTotalsScenario : Scenario
{
    private static readonly (string Rune, string Skill)[] IronOath =
    [
        ("rune.launcher_lift", "warrior.launcher"), ("rune.hook_grip", KeySkills.HookId), ("rune.lunge_reach", KeySkills.LungeId),
        ("rune.rising_arc", KeySkills.RisingSlashId), ("rune.blast_ring", "warrior.shield_blast"), ("rune.whirl_storm", KeySkills.WhirlId),
    ];

    private static readonly (string Rune, string Skill)[] EmberVow =
        [("rune.sweep_arc", "warrior.shield_sweep"), ("rune.stomp_quake", "warrior.heaving_stomp"), ("rune.bash_quake", "warrior.bulwark_bash")];

    private int _sum = -1;
    private string _setup = "";

    public override string Name => "rune_board_capped_totals";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var tree = SkillBench.Progress(ctx).Tree;
            foreach (var (_, skill) in IronOath.Concat(EmberVow).Where(r => !tree.IsLearned(r.Skill))) KeySkills.LearnUnbound(ctx, skill);
            var items = GearBench.Items(player);
            foreach (var (rune, skill) in IronOath.Concat(EmberVow))
                RuneBench.Place(player, GearBench.Give(items, rune, skill == "warrior.launcher" ? Rarity.Mythic : Rarity.Common).Id);
            var effects = RuneBench.Board(player).Effects(tree.IsLearned);
            _sum = effects.Sets.SkillDamagePercent + (effects.Runes.GetValueOrDefault("warrior.launcher")?.Stats.SkillDamagePercent ?? 0);
            _setup = $"counted {effects.Runes.Count}, sets {string.Join(", ", effects.SetCounts.Select(p => $"{p.Key} {p.Value}"))}; set damage {effects.Sets.SkillDamagePercent}; "
                + $"launcher sum {_sum}, capped {player.ItemTotals.For("warrior.launcher").SkillDamagePercent}, cap {ItemLibrary.Current.Catalog.Tuning.RunePercentCap}";
        }, "base and branch A learned; six Iron Oath runes (launcher's Mythic) and three Ember Vow runes placed")
        .Check(1, "all nine count and the launcher's damage adds up past the cap", ctx =>
        {
            ctx.Log(_setup);
            var cap = ItemLibrary.Current.Catalog.Tuning.RunePercentCap;
            var player = LaunchWatch.Player(ctx);
            return RuneBench.Board(player).Effects(SkillBench.Progress(ctx).Tree.IsLearned).Runes.Count == 9 && _sum > cap
                && player.ItemTotals.For("warrior.launcher").SkillDamagePercent == cap;
        })
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .Check(3, "the launcher's totals line shows the capped damage, with the (capped) mark on the damage part only, not the sum", ctx =>
        {
            var tab = SkillWindowBench.Window(ctx).RuneTab;
            var cap = ItemLibrary.Current.Catalog.Tuning.RunePercentCap;
            var line = tab.TotalText("warrior.launcher");
            ctx.Log($"launcher '{line}'; {tab.ShownTotals.Count} lines: {string.Join(" | ", tab.ShownTotals.Select(t => tab.TotalText(t.SkillId)))}");
            return tab.ShownTotals.Count == 9 && line.Contains($"damage +{cap}% (capped)") && line.Split("(capped)").Length == 2 && !line.Contains($"+{_sum}%");
        })
        .Check(3, "a skill whose total no cap cut has no (capped) mark", ctx =>
        {
            var tab = SkillWindowBench.Window(ctx).RuneTab;
            var uncut = tab.ShownTotals.Where(t => !t.AnyCapped).ToList();
            ctx.Log($"uncut: {string.Join(" | ", uncut.Select(t => tab.TotalText(t.SkillId)))}");
            return uncut.Count > 0 && uncut.All(t => !tab.TotalText(t.SkillId).Contains("(capped)"));
        })
        .At(4, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// The "(capped)" mark is for the rune and set cap only: test boots cut cooldowns 50%, past the 20% gear cap, with a Common
/// Reach Rune on the lunge and no set bonus reached. The gear cap cuts the lunge's total, but its totals line has no mark.
/// </summary>
public sealed class RuneTotalsGearCapNotRuneCapScenario : Scenario
{
    private string _setup = "";
    private bool _setupOk;

    public override string Name => "rune_totals_gear_cap_not_rune_cap";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            RuneBench.UseTestRunes();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            if (!SkillBench.Progress(ctx).Tree.IsLearned(KeySkills.LungeId)) KeySkills.LearnUnbound(ctx, KeySkills.LungeId);
            var items = GearBench.Items(player);
            GearBench.Equip(player, GearBench.Give(items, RuneBench.CooldownBoots).Id);
            RuneBench.Place(player, GearBench.Give(items, "rune.lunge_reach").Id);
            var effects = RuneBench.Board(player).Effects(SkillBench.Progress(ctx).Tree.IsLearned);
            var tuning = LootSession.Current.Catalog.Tuning;
            var runeAndSets = effects.Sets.Plus(effects.Runes.GetValueOrDefault(KeySkills.LungeId)?.Stats ?? ItemStats.None);
            _setup = $"gear cooldown {items.Equipment.Effects.SkillCooldownCutPercent} (cap {tuning.GearPercentCap}); shared cooldown {player.ItemTotals.Stats.SkillCooldownCutPercent}; "
                + $"sets {effects.Sets}; rune and sets damage {runeAndSets.SkillDamagePercent}, MP {runeAndSets.SkillMpCostCutPercent}, cooldown {runeAndSets.SkillCooldownCutPercent} (cap {tuning.RunePercentCap})";
            _setupOk = items.Equipment.Effects.SkillCooldownCutPercent > tuning.GearPercentCap && player.ItemTotals.Stats.SkillCooldownCutPercent == tuning.GearPercentCap
                && effects.Runes.ContainsKey(KeySkills.LungeId) && effects.Sets == ItemStats.None
                && runeAndSets.SkillDamagePercent <= tuning.RunePercentCap && runeAndSets.SkillMpCostCutPercent <= tuning.RunePercentCap
                && runeAndSets.SkillCooldownCutPercent <= tuning.RunePercentCap;
        }, "test boots (cooldown 50%) worn, the lunge learned and a Common Reach Rune placed")
        .Check(1, "the gear cap cuts the boots and no set bonus is reached", ctx =>
        {
            ctx.Log(_setup);
            return _setupOk;
        })
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .Check(3, "the lunge's totals line shows the gear-capped cooldown with no (capped) mark", ctx =>
        {
            var line = SkillWindowBench.Window(ctx).RuneTab.TotalText(KeySkills.LungeId);
            var cooldown = LaunchWatch.Player(ctx).ItemTotals.For(KeySkills.LungeId).SkillCooldownCutPercent;
            ctx.Log($"lunge '{line}', its cooldown total {cooldown}");
            return line.Contains($"cooldown -{cooldown}%") && !line.Contains("(capped)");
        })
        .At(4, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// The board tab redraws its totals after a gear change alone: with the whirl learned, a Common Storm Rune placed and the tab
/// open, equipping test boots (no board, tree or level change by hand) changes the whirl's line to include the boots' cooldown.
/// </summary>
public sealed class RuneTotalsRedrawOnEquipScenario : Scenario
{
    private string _before = "";
    private long _boots;

    public override string Name => "rune_totals_redraw_on_equip";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            RuneBench.UseTestRunes();
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            if (!SkillBench.Progress(ctx).Tree.IsLearned(KeySkills.WhirlId)) KeySkills.LearnUnbound(ctx, KeySkills.WhirlId);
            var items = GearBench.Items(player);
            RuneBench.Place(player, GearBench.Give(items, "rune.whirl_storm").Id);
            _boots = GearBench.Give(items, RuneBench.CooldownBoots).Id;
        }, "the whirl learned, a Common Storm Rune placed, test boots in the inventory")
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .At(3, ctx =>
        {
            _before = SkillWindowBench.Window(ctx).RuneTab.TotalText(KeySkills.WhirlId);
            if (_before.Length == 0) ScenarioContext.Fail("no totals line for the whirl");
            GearBench.Equip(LaunchWatch.Player(ctx), _boots);
        }, "read the whirl's line, then equip the boots")
        .Check(5, "the whirl's line changed and shows the cooldown with the boots", ctx =>
        {
            var after = SkillWindowBench.Window(ctx).RuneTab.TotalText(KeySkills.WhirlId);
            var cooldown = LaunchWatch.Player(ctx).ItemTotals.For(KeySkills.WhirlId).SkillCooldownCutPercent;
            ctx.Log($"before '{_before}'; after '{after}'; whirl cooldown total {cooldown}");
            return after != _before && cooldown > 0 && after.Contains($"cooldown -{cooldown}%");
        })
        .At(6, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(6);
}

/// <summary>
/// With every board slot and every inventory slot full, a board rune's Remove button is disabled, the row shows the
/// inventory-full reason under it, and pressing it anyway changes nothing.
/// </summary>
public sealed class RuneRemoveRefusedInventoryFullScenario : Scenario
{
    private static readonly string[] Runes =
    [
        "rune.launcher_lift", "rune.hook_grip", "rune.lunge_reach", "rune.rising_arc", "rune.blast_ring", "rune.whirl_storm",
        "rune.side_sweep", "rune.sweep_arc", "rune.stomp_quake",
    ];

    private string _setup = "";
    private bool _setupOk;
    private string _result = "";
    private bool _ok;

    public override string Name => "rune_remove_refused_inventory_full";
    public override string ScenePath => "res://scenes/TestRoom.tscn";

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            foreach (var rune in Runes) RuneBench.Place(player, GearBench.Give(items, rune).Id);
            while (items.Inventory.FreeSlots > 0) GearBench.Give(items, "gear.worn_sword");
            var board = RuneBench.Board(player);
            _setup = $"board {board.Slots.Count(i => i is not null)} of {board.Slots.Count}; inventory {items.Inventory.Slots.Count(i => i is not null)} of {items.Inventory.Slots.Count}";
            _setupOk = board.Slots.Count == 9 && board.Slots.All(i => i is not null) && items.Inventory.Slots.Count == 40 && items.Inventory.FreeSlots == 0;
        }, "nine runes on the board and the 40 inventory slots full")
        .Check(1, "the board and the inventory are full", ctx =>
        {
            ctx.Log(_setup);
            return _setupOk;
        })
        .At(2, ctx => RuneWindowBench.OpenBoard(ctx), "open the skill window on its rune board tab")
        .At(3, ctx =>
        {
            var window = SkillWindowBench.Window(ctx);
            var player = LaunchWatch.Player(ctx);
            var board = RuneBench.Board(player);
            var button = window.RuneTab.RemoveButton(0) ?? throw new ScenarioFailure("no remove button for slot 1");
            var disabled = button.Disabled;
            var reason = window.RuneTab.SlotReason(0);
            var first = board.Slots[0];
            var before = (board.Revision, GearBench.Items(player).Inventory.Revision);
            SkillWindowBench.Press(button);
            var after = (board.Revision, GearBench.Items(player).Inventory.Revision);
            var expected = RuneBoardTab.Refusal(ItemRefusal.InventoryFull);
            _result = $"disabled {disabled}; reason '{reason}'; message '{window.Message.Text}'; revisions {before} -> {after}";
            _ok = disabled && reason.Contains(expected) && window.Message.Text.Contains(expected) && before == after && ReferenceEquals(board.Slots[0], first);
        }, "read slot 1's Remove button and reason line, then press it anyway")
        .Check(3, "Remove is disabled, the row says the inventory is full, and pressing it changes nothing", ctx =>
        {
            ctx.Log(_result);
            return _ok;
        })
        .At(4, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
        .End(4);
}

#if DEBUG
/// <summary>
/// The dev console's <c>rune</c> gives a rune at a rarity (names only; gear is refused) and <c>board</c> lists the board: each
/// placed rune, whether it counts, and the sets with the bonuses they reach.
/// </summary>
public sealed class ConsoleRuneBoardScenario : Scenario
{
    private string _log = "";
    private bool _ok;

    public override string Name => "console_rune_board";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(1, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var console = LevelConsoleScenario.Console(ctx);
            var items = GearBench.Items(player);
            var gear = console.Submit("rune gear.worn_sword");
            var number = console.Submit("rune rune.launcher_lift 3");
            var given = console.Submit("rune rune.launcher_lift rare");
            var lift = items.Inventory.Slots.FirstOrDefault(i => i?.DefinitionId == "rune.launcher_lift");
            var hook = console.Submit("rune rune.hook_grip");
            if (lift is not null) RuneBench.Place(player, lift.Id);
            var hookItem = items.Inventory.Slots.FirstOrDefault(i => i?.DefinitionId == "rune.hook_grip");
            if (hookItem is not null) RuneBench.Place(player, hookItem.Id);
            var board = console.Submit("board");
            _log = $"gear: {gear.Ok} ({gear.Message}); '3': {number.Ok}; rare: {given.Ok} ({given.Message}); hook: {hook.Ok}; board: {board.Ok} ({board.Message})";
            _ok = !gear.Ok && !number.Ok && given.Ok && hook.Ok && lift?.Rarity == Rarity.Rare && board.Ok
                && board.Message.Contains("rune.launcher_lift (rare") && board.Message.Contains("counts")
                && board.Message.Contains("(skill warrior.hook not learned)") && board.Message.Contains("set.iron_oath 1 counted, no bonus reached");
        }, "rune with gear, a number and a name; place the launcher rune and the hook rune (hook not learned); board")
        .Check(2, "rune takes only runes and rarity names, and board lists each slot and the set", ctx =>
        {
            ctx.Log(_log);
            return _ok;
        })
        .End(2);
}
#endif
