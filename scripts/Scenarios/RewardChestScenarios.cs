using System;
using System.Collections.Generic;
using System.Linq;
using Ashgate.Characters;
using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Combat.Run;
using Ashgate.Controls;
using Ashgate.Dungeon;
using Ashgate.Items;
using Ashgate.Run;
using Ashgate.Testing;
using Ashgate.UI;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>
/// One scripted dungeon run for the reward chest scenarios: W held from the dungeon's first frame walks over the start
/// trigger, the player is put into the final room and its enemies are killed (scripted, no drops: <see cref="LootBench.NoDrops"/>).
/// With <see cref="GradeS"/> the run's combo max is set to the S limit, so with no damage, no revives and a short clear the
/// grade is S. Attach it to each dungeon scene, then call <see cref="Step"/> every frame while that scene is current.
/// </summary>
internal sealed class ChestRun
{
    public DungeonRun? Run { get; private set; }
    public int StartFrame { get; private set; } = -1;
    public int EndFrame { get; private set; } = -1;
    public long EndTick { get; private set; } = -1;
    public bool GradeS { get; init; } = true;
    private int _intoFrame = -1;

    public static long Tick => (long)Engine.GetPhysicsFrames();

    /// <summary>The current scene when it is ready, else null.</summary>
    public static Node? Scene(ScenarioContext ctx) => ctx.Tree.CurrentScene is { } scene && scene.IsNodeReady() ? scene : null;

    public static PlayerController Player(Node scene) => scene.GetNode<PlayerController>("Player");

    public static RunResultsPanel Results(Node scene) => scene.GetNode<RunResultsPanel>("RunResultsPanel");

    public static PendingChests Pending(PlayerController player) => GearBench.Items(player).PendingChests;

    /// <summary>Starts watching <paramref name="run"/> and holds W to walk over its start trigger.</summary>
    public void Attach(ScenarioContext ctx, DungeonRun run)
    {
        Run = run;
        run.RunStarted += _ => StartFrame = ctx.Frame;
        run.RunEnded += tick => (EndFrame, EndTick) = (ctx.Frame, tick);
        ResultsBench.Player(run).GodMode = true;
        ctx.SendNextFrame(InputActions.MoveForward, true);
    }

    public void Step(ScenarioContext ctx)
    {
        if (Run is not { } run || StartFrame < 0) return;
        if (ctx.Frame == StartFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
        if (ctx.Frame == StartFrame + 2)
        {
            if (GradeS)
            {
                var combo = (int)Math.Ceiling(run.Grades.MaxCombo.S);
                if (run.Run is not { } tracker || !tracker.RecordMaxCombo(ResultsBench.Player(run).GetInstanceId(), combo, Tick))
                    ScenarioContext.Fail($"setup: the run refused the scripted combo max {combo}");
            }
            ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
            _intoFrame = ctx.Frame;
        }
        if (_intoFrame > 0 && ctx.Frame > _intoFrame && EndFrame < 0) ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
    }

    /// <summary>Total count per item and rarity in <paramref name="items"/>' inventory.</summary>
    public static Dictionary<(string, Rarity), int> Held(PlayerItems items)
    {
        var held = new Dictionary<(string, Rarity), int>();
        foreach (var item in items.Inventory.Slots)
            if (item is not null) held[(item.DefinitionId, item.Rarity)] = held.GetValueOrDefault((item.DefinitionId, item.Rarity)) + item.Count;
        return held;
    }

    /// <summary>Total count per item and rarity in <paramref name="chests"/>.</summary>
    public static Dictionary<(string, Rarity), int> Contents(IEnumerable<RewardChest> chests)
    {
        var total = new Dictionary<(string, Rarity), int>();
        foreach (var drop in chests.SelectMany(c => c.Contents))
            total[(drop.DefinitionId, drop.Rarity)] = total.GetValueOrDefault((drop.DefinitionId, drop.Rarity)) + drop.Count;
        return total;
    }

    /// <summary>The difference of two totals, as text ("" when equal).</summary>
    public static string Diff(Dictionary<(string, Rarity), int> a, Dictionary<(string, Rarity), int> b) =>
        string.Join("; ", a.Keys.Union(b.Keys).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k))
            .Select(k => $"{k.Item1} {k.Item2}: {a.GetValueOrDefault(k)} vs {b.GetValueOrDefault(k)}"));

    public static string Text(IEnumerable<RewardChest> chests) =>
        string.Join(" | ", chests.Select(c => string.Join(", ", c.Contents.Select(d => $"{d.DefinitionId} {d.Rarity} x{d.Count}"))));

    /// <summary>
    /// "fits" when the results panel lies on screen, every chest row is one row height tall (its text on one line), and up to
    /// <see cref="RunResultsPanel.ChestRowsShown"/> rows show without scrolling; else what doesn't.
    /// </summary>
    public static string RowsFit(RunResultsPanel results)
    {
        if (OffScreen(results) is { } off) return off;
        var count = results.ShownChests.Count;
        if (count == 0) return "no rows";
        var tall = Enumerable.Range(0, count).Select(i => (i, h: results.ChestRowControl(i)!.Size.Y))
            .Where(r => r.h > RunResultsPanel.ChestRowHeight + 0.5f).Select(r => $"row {r.i + 1} {r.h:0} px").ToList();
        if (tall.Count > 0) return $"taller than {RunResultsPanel.ChestRowHeight} px: {string.Join(", ", tall)}";
        var list = results.ChestList.Size.Y;
        var scroll = results.ChestScroll.Size.Y;
        return count <= RunResultsPanel.ChestRowsShown && list > scroll + 0.5f ? $"list {list:0} px in a {scroll:0} px scroll" : "fits";
    }

    /// <summary>
    /// "apart" when the chest list line, the chest list, the press message and the Return button each lie inside the panel and
    /// none overlaps another; else which do.
    /// </summary>
    public static string Overlaps(RunResultsPanel results)
    {
        var parts = new (string Name, Control Node)[]
        {
            ("list line", results.ChestsLabel), ("list", results.ChestScroll), ("message", results.ChestMessage), ("Return", results.ReturnButton),
        };
        var frame = results.Frame.GetGlobalRect();
        var bad = new List<string>();
        foreach (var (name, node) in parts)
            if (node.Visible && !frame.Encloses(node.GetGlobalRect())) bad.Add($"{name} {node.GetGlobalRect()} outside the panel {frame}");
        for (var i = 0; i < parts.Length; i++)
            for (var j = i + 1; j < parts.Length; j++)
                if (parts[i].Node.Visible && parts[j].Node.Visible && parts[i].Node.GetGlobalRect().Grow(-0.5f).Intersects(parts[j].Node.GetGlobalRect().Grow(-0.5f)))
                    bad.Add($"{parts[i].Name} {parts[i].Node.GetGlobalRect()} overlaps {parts[j].Name} {parts[j].Node.GetGlobalRect()}");
        return bad.Count == 0 ? "apart" : string.Join("; ", bad);
    }

    /// <summary>How wide <paramref name="text"/> draws in <paramref name="label"/>'s font.</summary>
    public static float TextWidth(Label label, string text) =>
        label.GetThemeFont("font").GetStringSize(text, HorizontalAlignment.Left, -1, label.GetThemeFontSize("font_size")).X;

    /// <summary>"none" when every shown chest row's text fits its label's width (no ellipsis); else the rows cut and by how much.</summary>
    public static string Truncated(RunResultsPanel results)
    {
        var cut = Enumerable.Range(0, results.ShownChests.Count).Select(i => (i, label: results.ChestRowControl(i)!.GetNode<Label>("Text")))
            .Where(r => TextWidth(r.label, r.label.Text) > r.label.Size.X + 0.5f)
            .Select(r => $"row {r.i + 1} {TextWidth(r.label, r.label.Text):0} px in {r.label.Size.X:0} px").ToList();
        return cut.Count == 0 ? "none" : string.Join(", ", cut);
    }

    /// <summary>
    /// The widest row the shipped chest table can give, built from the longest names: each roll's entry as the panel writes it
    /// (gear and runes at the widest rarity name, any number of times; a material once, at its own rarity, with the most it can
    /// stack from every roll), the widest of them joined, after the widest "Chest N: " of this run.
    /// </summary>
    public static string WorstRow(DungeonRun run, RunResultsPanel results, Label label)
    {
        if (LootSession.ChestTableOf(run.ChestTable) is not { } table) return "no chest table";
        var catalog = LootSession.Current.Catalog;
        var widestRarity = Enum.GetValues<Rarity>().MaxBy(r => TextWidth(label, r.ToString()));
        var entries = new List<string>();
        foreach (var entry in table.Entries)
        {
            if (entry is not { Weight: > 0 } || !catalog.TryGet(entry.ItemId, out var item)) continue;
            var name = item.Name.Length > 0 ? item.Name : item.Id;
            if (item.Kind == ItemKind.Material) entries.Add($"{name} ({item.Rarity}) x{table.Rolls * entry.MaxCount}");
            else entries.AddRange(Enumerable.Repeat($"{name} ({widestRarity})", table.Rolls));
        }
        var picked = entries.OrderByDescending(e => TextWidth(label, e)).Take(table.Rolls);
        return $"Chest {results.ShownChests.Count}: {string.Join(", ", picked)}";
    }

    /// <summary>Null when <paramref name="panel"/>'s box lies fully inside the screen; else where it is.</summary>
    public static string? OffScreen(RunEndPanel panel)
    {
        var screen = panel.Frame.GetViewport().GetVisibleRect();
        var box = panel.Frame.GetGlobalRect();
        return screen.Encloses(box) ? null : $"panel {box} outside the screen {screen}";
    }
}

/// <summary>
/// A cleared run whose grade the scenario sets to S offers the S chest count on the results panel, each unopened with an Open
/// button. Opening each one shows its contents on its row and puts exactly the contents into the inventory (empty before), with
/// nothing on the floor and no pending chest left. With every chest opened the panel fits the screen, each row is one row height
/// (its whole line in the tooltip), all four rows show without scrolling, and the list line, list, message and Return don't
/// overlap (screenshot <c>opened_chests</c>).
/// </summary>
public sealed class RewardChestsOpenOnResultsScenario : Scenario
{
    private const int Last = 600;
    private readonly ChestRun _r = new();
    private int _shownFrame = -1;
    private string? _offered;
    private string? _opened;
    private string? _rows;
    private string? _fits = "not checked";
    private string? _openedRows;
    private string? _parts;
    private string? _truncated;
    private string? _worst;
    private string? _countLines;
    private int _done = -1;

    public override string Name => "reward_chests_open_on_results";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            if (GearBench.Items(ResultsBench.Player(run)).Inventory.FreeSlots != GearBench.Items(ResultsBench.Player(run)).Inventory.Slots.Count)
                ScenarioContext.Fail("setup: the inventory isn't empty");
            _r.Attach(ctx, run);
        }, "no kill drops, an empty inventory, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the results panel offered the S grade's chest count, every chest unopened with an enabled Open button", ctx =>
            {
                ctx.Log($"shown on frame {_shownFrame}: {_offered}");
                var run = DungeonBench.Run(ctx);
                return _shownFrame > 0 && _offered == $"grade S, chests {run.Grades.RewardS.Chests} of {run.Grades.RewardS.Chests} pending, all openable";
            })
            .Check(Last, "opening each put exactly its contents into the inventory, none on the floor, none left pending", ctx =>
            {
                ctx.Log($"opened: {_opened}");
                return _opened == "inventory = contents, floor 0, pending 0";
            })
            .Check(Last, "each opened chest's row shows its contents, the whole line in its tooltip", ctx =>
            {
                ctx.Log($"rows: {_rows}");
                return _rows == "ok";
            })
            .Check(Last, "the results panel with every chest opened fits the screen", ctx =>
            {
                ctx.Log(_fits ?? "fits");
                return _done > 0 && _fits is null;
            })
            .Check(Last, "with every chest opened, each row is one row height and the list shows all 4 without scrolling", ctx =>
            {
                ctx.Log($"opened rows: {_openedRows}");
                return _openedRows == "fits";
            })
            .Check(Last, "with every chest opened, the list line, list, message and Return lie in the panel without overlapping", ctx =>
            {
                ctx.Log($"parts: {_parts}");
                return _parts == "apart";
            })
            .Check(Last, "with every chest opened, no row is cut: each row's text fits its label's width", ctx =>
            {
                ctx.Log($"cut rows: {_truncated}");
                return _truncated == "none";
            })
            .Check(Last, "the widest row the shipped chest table can give fits a row's label on one line", ctx =>
            {
                ctx.Log($"widest row: {_worst}");
                return _worst?.StartsWith("fits", StringComparison.Ordinal) == true;
            })
            .Check(Last, "the chest count shows once: in the list line, not on the reward line", ctx =>
            {
                ctx.Log($"count lines: {_countLines}");
                return _countLines == "ok";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        _r.Step(ctx);
        if (_r.EndFrame < 0 || _done > 0) return;
        var run = _r.Run!;
        var results = ChestRun.Results(run);
        var player = ResultsBench.Player(run);
        var items = GearBench.Items(player);
        if (_shownFrame < 0)
        {
            if (!results.IsOpen) return;
            _shownFrame = ctx.Frame;
        }
        var after = ctx.Frame - _shownFrame;
        var count = run.Grades.RewardS.Chests;
        if (after == 2)
        {
            var shown = results.ShownChests;
            var pending = items.PendingChests;
            var openable = Enumerable.Range(0, shown.Count).All(i => results.ChestButton(i) is { Visible: true, Disabled: false }
                && results.ChestRowText(i) == $"Chest {i + 1}: unopened");
            var allPending = shown.All(c => pending.Chests.Contains(c));
            _offered = $"grade {results.Report?.Overall}, chests {shown.Count} of {count} {(allPending ? "pending" : "not all pending")}, "
                + (openable ? "all openable" : "not all openable");
            if (shown.Count == 0) ScenarioContext.Fail("no chest to open");
        }
        if (after >= 3 && after < 3 + results.ShownChests.Count) SkillWindowBench.Press(results.ChestButton(after - 3)!);
        if (after != 4 + results.ShownChests.Count) return;
        var chests = results.ShownChests;
        var diff = ChestRun.Diff(ChestRun.Held(items), ChestRun.Contents(chests));
        var floor = GroundDrops.Current?.Floor.Drops.Count ?? -1;
        _opened = diff.Length == 0 ? $"inventory = contents, floor {floor}, pending {items.PendingChests.Chests.Count}" : $"differs: {diff}";
        var bad = Enumerable.Range(0, chests.Count)
            .Where(i => results.ChestButton(i)!.Visible || results.ChestRowText(i) != $"Chest {i + 1}: {RunResultsPanel.ContentsText(chests[i], items.Inventory.Catalog)}"
                || results.ChestRowControl(i)!.GetNode<Label>("Text").TooltipText != results.ChestRowText(i))
            .Select(i => $"{i + 1}: '{results.ChestRowText(i)}'").ToList();
        _rows = bad.Count == 0 ? "ok" : string.Join("; ", bad);
        ctx.Log($"contents {ChestRun.Text(chests)}; message '{results.ChestMessage.Text}'");
        _fits = ChestRun.OffScreen(results);
        _openedRows = ChestRun.RowsFit(results);
        _parts = ChestRun.Overlaps(results);
        _truncated = ChestRun.Truncated(results);
        var label = results.ChestRowControl(0)!.GetNode<Label>("Text");
        var worst = ChestRun.WorstRow(run, results, label);
        var worstWidth = ChestRun.TextWidth(label, worst);
        _worst = $"{(worstWidth <= label.Size.X + 0.5f ? "fits" : "too wide")}: {worstWidth:0} px in {label.Size.X:0} px, '{worst}'";
        _countLines = results.ChestsLabel.Text == RunResultsPanel.ChestsHeaderText(chests.Count) && !results.RewardLabel.Text.Contains("chests", StringComparison.OrdinalIgnoreCase)
            ? "ok" : $"list line '{results.ChestsLabel.Text}', reward line '{results.RewardLabel.Text}'";
        ctx.Screenshot("opened_chests");
        _done = ctx.Frame;
    }
}

/// <summary>
/// A failed run offers no chests: every revive used and the player out (stamped straight into the tracker a tick before), then
/// the final room's enemy dies, so the flow clears but the tracker failed. The run failed panel shows, the results panel never
/// opens, the run has no chests, and the player has no pending chest long after the grade would have been final.
/// </summary>
public sealed class RewardChestsNoneOnFailedRunScenario : Scenario
{
    private const int Last = 400;
    private readonly ChestRun _r = new() { GradeS = false };
    private int _scriptFrame = -1;
    private bool _resultsEverOpen;
    private bool _failedShown;

    public override string Name => "reward_chests_none_on_failed_run";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            _r.Attach(ctx, DungeonBench.Run(ctx));
        }, "no kill drops, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the run failed after the scripted out and the final room was cleared after it", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                ctx.Log($"scripted on frame {_scriptFrame}; tracker {run.Run?.Outcome}; flow ended {run.Flow.Ended}");
                return _scriptFrame > 0 && run.Run?.Outcome == RunOutcome.Failed && run.Flow.Ended;
            })
            .Check(Last, "the run failed panel showed and the results panel never opened", _ => _failedShown && !_resultsEverOpen)
            .Check(Last, "the run has no chests and the player no pending chest", ctx =>
            {
                var run = DungeonBench.Run(ctx);
                var pending = ChestRun.Pending(ResultsBench.Player(run));
                ctx.Log($"run chests {(run.Chests is null ? "none" : "made")}, claimed on tick {run.ChestsClaimedOnTick}, pending {pending.Chests.Count}");
                return run.Chests is null && pending.Chests.Count == 0;
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        var run = DungeonBench.Run(ctx);
        _resultsEverOpen |= ResultsBench.Results(run).IsOpen;
        _failedShown |= ResultsBench.Failed(run).IsOpen;
        if (_r.StartFrame < 0) return;
        if (ctx.Frame == _r.StartFrame + 1) ctx.SendNextFrame(InputActions.MoveForward, false);
        if (ctx.Frame == _r.StartFrame + 2) ResultsBench.IntoRoom(run, ResultsBench.FinalRoom);
        if (_scriptFrame >= 0 || ResultsBench.Standing(run.Rooms[ResultsBench.FinalRoom]) is null) return;
        var tracker = run.Run!;
        var id = ResultsBench.Player(run).GetInstanceId();
        var before = ChestRun.Tick - 1;
        for (var i = 0; i < tracker.RevivesPerRun; i++)
            if (!tracker.RecordDied(id, before) || !tracker.RecordRevive(id, before)) ScenarioContext.Fail("setup: the run refused a scripted death or revive");
        if (!tracker.RecordDied(id, before) || tracker.Outcome != RunOutcome.Failed) ScenarioContext.Fail("setup: the scripted out didn't fail the run");
        ResultsBench.KillAll(run.Rooms[ResultsBench.FinalRoom]);
        _scriptFrame = ctx.Frame;
    }
}

/// <summary>
/// With a full inventory (40 swords) an S run's chests can't open on the results panel: each row says in short that it waits,
/// the list's line says where once, the Open buttons are disabled, and pressed anyway a chest stays shut; the panel is on screen
/// and every row on one row height. Back in the test room the inventory window lists them as pending, none openable for room,
/// and fits the screen; once the oldest chest's slot count is freed, it opens there: the inventory gains exactly its contents and
/// one chest fewer is pending.
/// </summary>
public sealed class RewardChestFullInventoryPendingScenario : Scenario
{
    private const int Last = 900;
    private readonly ChestRun _r = new();
    private Node? _dungeon;
    private int _shownFrame = -1;
    private string? _onResults;
    private string? _resultsFit;
    private string? _messageAfterSpace;
    private ItemInstance? _taken;
    private bool _returned;
    private int _roomFrame = -1;
    private string? _listed;
    private string? _windowFits;
    private string? _openedThere;
    private RewardChest? _oldest;
    private Dictionary<(string, Rarity), int>? _heldBefore;

    public override string Name => "reward_chest_full_inventory_pending";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            _dungeon = ctx.Scene;
            var run = DungeonBench.Run(ctx);
            var given = LootBench.FillInventory(ResultsBench.Player(run));
            if (GearBench.Items(ResultsBench.Player(run)).Inventory.FreeSlots != 0 || given == 0) ScenarioContext.Fail("setup: the inventory isn't full");
            _r.Attach(ctx, run);
        }, "no kill drops, the inventory full of swords, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "on the results panel every chest stayed shut: rows say they wait, Open disabled, a press refused", ctx =>
            {
                ctx.Log($"results: {_onResults}");
                return _onResults == "4 shut, rows say pending, buttons disabled, press refused, still 4 pending";
            })
            .Check(Last, "the refused press's message clears once the inventory changes (a slot freed)", ctx =>
            {
                ctx.Log($"message after space: {_messageAfterSpace}");
                return _messageAfterSpace == "set, then cleared";
            })
            .Check(Last, "the results panel with the 4 waiting chests lies on screen, each row on one row height, the list unscrolled", ctx =>
            {
                ctx.Log($"results fit: {_resultsFit}");
                return _resultsFit == "fits";
            })
            .Check(Last, "in the test room the inventory window lists the pending chests, the oldest refused for room", ctx =>
            {
                ctx.Log($"test room on frame {_roomFrame}: {_listed}");
                return _listed == $"'Pending chests: 4 · none can be opened: {InventoryWindow.Refusal(ItemRefusal.InventoryFull)}', open disabled True";
            })
            .Check(Last, "the inventory window with the refused oldest chest's line lies inside the screen", ctx =>
            {
                ctx.Log($"window: {_windowFits}");
                return _windowFits == "inside";
            })
            .Check(Last, "after making room the oldest chest opened from the window: exactly its contents added, 3 left pending", ctx =>
            {
                ctx.Log($"opened there: {_openedThere}");
                return _openedThere?.StartsWith("contents added, pending 3, label 'Pending chests: 3", StringComparison.Ordinal) == true;
            })
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        if (ChestRun.Scene(ctx) is not { } scene) return;
        if (scene == _dungeon)
        {
            InDungeon(ctx, (DungeonRun)scene);
            return;
        }
        if (scene.SceneFilePath != DungeonBench.TestRoom) return;
        if (_roomFrame < 0) _roomFrame = ctx.Frame;
        var items = GearBench.Items(ChestRun.Player(scene));
        var window = InventoryBench.Window(ctx);
        var after = ctx.Frame - _roomFrame;
        if (after == 1)
        {
            window.Open();
            if (!window.IsOpen) ScenarioContext.Fail("setup: the inventory window didn't open");
        }
        if (after == 2)
        {
            _listed = $"'{window.ChestsLabel.Text}', open disabled {window.OpenChestButton.Disabled}";
            var screen = window.GetViewport().GetVisibleRect();
            var panel = window.Panel.GetGlobalRect();
            _windowFits = panel.Size.X > 0 && screen.Encloses(panel) ? "inside" : $"panel {panel} outside the screen {screen}";
            SkillWindowBench.Press(window.OpenChestButton);
            if (items.PendingChests.Chests.Count != 4) _listed += " (a press opened one)";
            _oldest = items.PendingChests.Chests[0];
            // Room for the oldest chest: one slot per content row.
            for (var i = 0; i < _oldest.Contents.Count; i++)
                if (items.Inventory.TryTake(i, out _) != ItemRefusal.None) ScenarioContext.Fail($"setup: slot {i} couldn't be emptied");
            _heldBefore = ChestRun.Held(items);
        }
        if (after == 3)
        {
            if (window.OpenChestButton.Disabled) ScenarioContext.Fail($"the Open button stayed disabled after room was made: '{window.ChestsLabel.Text}'");
            SkillWindowBench.Press(window.OpenChestButton);
        }
        if (after == 4)
        {
            var expected = new Dictionary<(string, Rarity), int>(_heldBefore!);
            foreach (var (key, n) in ChestRun.Contents([_oldest!])) expected[key] = expected.GetValueOrDefault(key) + n;
            var diff = ChestRun.Diff(ChestRun.Held(items), expected);
            _openedThere = (diff.Length == 0 ? "contents added" : $"differs: {diff}")
                + $", pending {items.PendingChests.Chests.Count}, label '{window.ChestsLabel.Text}'";
            ctx.Log($"message '{window.Message.Text}'");
            window.Close();
        }
    }

    private void InDungeon(ScenarioContext ctx, DungeonRun run)
    {
        _r.Step(ctx);
        if (_r.EndFrame < 0 || _returned) return;
        var results = ChestRun.Results(run);
        var pending = ChestRun.Pending(ResultsBench.Player(run));
        if (_shownFrame < 0)
        {
            if (!results.IsOpen) return;
            _shownFrame = ctx.Frame;
        }
        var after = ctx.Frame - _shownFrame;
        if (after == 2)
        {
            var shown = results.ShownChests;
            var rows = Enumerable.Range(0, shown.Count).All(i => results.ChestRowText(i) == $"Chest {i + 1}: {RunResultsPanel.WaitsText}")
                && results.ChestsLabel.Text == RunResultsPanel.WaitsNoteText(shown.Count);
            _resultsFit = ChestRun.RowsFit(results);
            var disabled = Enumerable.Range(0, shown.Count).All(i => results.ChestButton(i) is { Visible: true, Disabled: true });
            SkillWindowBench.Press(results.ChestButton(0)!);
            var refused = results.ChestMessage.Text.StartsWith("Chest 1 stays shut", StringComparison.Ordinal);
            _onResults = $"{shown.Count} shut, rows {(rows ? "say pending" : "differ")}, buttons {(disabled ? "disabled" : "not all disabled")}, "
                + $"press {(refused ? "refused" : $"not refused ('{results.ChestMessage.Text}')")}, still {pending.Chests.Count} pending";
        }
        var items = GearBench.Items(ResultsBench.Player(run));
        if (after == 3)
        {
            _messageAfterSpace = results.ChestMessage.Text.Length > 0 ? "set" : "not set";
            if (items.Inventory.TryTake(0, out _taken) != ItemRefusal.None) ScenarioContext.Fail("setup: slot 0 couldn't be emptied");
        }
        if (after == 4)
        {
            _messageAfterSpace += results.ChestMessage.Text.Length == 0 ? ", then cleared" : $", then still '{results.ChestMessage.Text}'";
            if (_taken is null || !items.Inventory.TryAdd(_taken).Done) ScenarioContext.Fail("setup: the item didn't go back into the bag");
        }
        if (after > 4 && results.OffersReturn)
        {
            _returned = true;
            SkillWindowBench.Press(results.ReturnButton);
        }
    }
}

/// <summary>
/// Return pressed as soon as it is enabled, with no chest opened, leaves every chest of the run pending: in the test room the
/// player holds the run's chests (the same ones) unopened, the inventory is still empty, and the inventory window lists them.
/// The early variant shows the panel at once with its button enabled at once, so Return is pressed before the grade is final
/// (before the chests are rolled): leaving the dungeon still hands them over.
/// </summary>
public class RewardChestsPendingAfterQuickReturnScenario : Scenario
{
    private const int Last = 700;
    private readonly ChestRun _r = new();
    private Node? _dungeon;
    private int _pressFrame = -1;
    private string? _atPress;
    private int _roomFrame = -1;
    private string? _inRoom;

    public override string Name => "reward_chests_pending_after_quick_return";
    public override string ScenePath => DungeonRun.DungeonScene;

    /// <summary>True: the panel shows on the clear and Return is enabled at once, so the press comes before the claim.</summary>
    protected virtual bool Early => false;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            _dungeon = ctx.Scene;
            var run = DungeonBench.Run(ctx);
            if (Early)
            {
                ChestRun.Results(run).ShowDelayTicks = 0;
                ChestRun.Results(run).ButtonDelayFrames = 0;
            }
            _r.Attach(ctx, run);
        }, Early ? "no kill drops, W held; results at once, Return enabled at once" : "no kill drops, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, Early ? "Return was pressed before the grade was final, nothing claimed yet" : "Return was pressed on the first frame it was enabled", ctx =>
            {
                ctx.Log($"pressed on frame {_pressFrame}: {_atPress}");
                return _pressFrame > 0 && _atPress == (Early ? "before the claim" : "after the claim");
            })
            .Check(Last, "in the test room every chest of the run is pending, unopened, and the inventory window lists them", ctx =>
            {
                ctx.Log($"test room on frame {_roomFrame}: {_inRoom}");
                return _inRoom == "4 pending, the run's own, inventory empty, 'Pending chests: 4'";
            })
            .End(Last);
    }

    private IReadOnlyList<RewardChest>? _claimed;

    private void Step(ScenarioContext ctx)
    {
        if (ChestRun.Scene(ctx) is not { } scene) return;
        if (scene == _dungeon)
        {
            var run = (DungeonRun)scene;
            _r.Step(ctx);
            if (_r.EndFrame < 0 || _pressFrame >= 0) return;
            var results = ChestRun.Results(run);
            if (!results.OffersReturn) return;
            _pressFrame = ctx.Frame;
            _atPress = run.ChestsClaimedOnTick < 0 && !run.Run!.IsGradeFinal(ChestRun.Tick) ? "before the claim"
                : run.ChestsClaimedOnTick >= 0 ? "after the claim" : "grade final, not claimed";
            _run = run;
            SkillWindowBench.Press(results.ReturnButton);
            return;
        }
        if (scene.SceneFilePath != DungeonBench.TestRoom || _roomFrame >= 0) return;
        _roomFrame = ctx.Frame;
        var items = GearBench.Items(ChestRun.Player(scene));
        // The dungeon is gone, but its chests object stays readable.
        _claimed = _run?.Chests?.ClaimedChests(items.PlayerId);
        var window = InventoryBench.Window(ctx);
        window.Open();
        var pending = items.PendingChests.Chests;
        var own = _claimed is not null && _claimed.Count == pending.Count && _claimed.All(c => pending.Contains(c));
        _inRoom = $"{pending.Count} pending, {(own ? "the run's own" : "not the run's")}, inventory {(items.Inventory.FreeSlots == items.Inventory.Slots.Count ? "empty" : "not empty")}, "
            + $"'{window.ChestsLabel.Text}'";
        window.Close();
    }

    private DungeonRun? _run;
}

/// <summary>The early variant of <see cref="RewardChestsPendingAfterQuickReturnScenario"/>: Return before the chests are rolled.</summary>
public sealed class RewardChestsPendingAfterEarlyReturnScenario : RewardChestsPendingAfterQuickReturnScenario
{
    public override string Name => "reward_chests_pending_after_early_return";
    protected override bool Early => true;
}

/// <summary>
/// The results panel shown at once on the clear (before the grade is final) says the chests are rolled when the grade is final
/// and lists none; once they are rolled, two ticks after the clear, it lists the S count with Open buttons, without reopening.
/// </summary>
public sealed class RewardChestsShownOnceRolledScenario : Scenario
{
    private const int Last = 400;
    private readonly ChestRun _r = new();
    private int _shownFrame = -1;
    private string? _atShow;
    private string? _later;

    public override string Name => "reward_chests_shown_once_rolled";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            ChestRun.Results(run).ShowDelayTicks = 0;
            _r.Attach(ctx, run);
        }, "no kill drops, W held, results at once");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "the panel opened before the chests were rolled and said so, listing none", ctx =>
            {
                ctx.Log($"shown on frame {_shownFrame}: {_atShow}");
                return _atShow == "not claimed, 'Reward chests: rolled when the grade is final', 0 listed";
            })
            .Check(Last, "once rolled the open panel listed the S chest count, each with an Open button", ctx =>
            {
                ctx.Log($"later: {_later}");
                return _later == $"claimed, '{RunResultsPanel.ChestsHeaderText(DungeonBench.Run(ctx).Grades.RewardS.Chests)}', {DungeonBench.Run(ctx).Grades.RewardS.Chests} listed, buttons shown, still open";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        _r.Step(ctx);
        if (_r.EndFrame < 0 || _later is not null) return;
        var run = _r.Run!;
        var results = ChestRun.Results(run);
        if (_shownFrame < 0)
        {
            if (!results.IsOpen) return;
            _shownFrame = ctx.Frame;
            _atShow = $"{(run.ChestsClaimedOnTick < 0 ? "not claimed" : "claimed")}, '{results.ChestsLabel.Text}', {results.ShownChests.Count} listed";
            return;
        }
        if (ctx.Frame - _shownFrame < 5) return;
        var count = results.ShownChests.Count;
        var buttons = Enumerable.Range(0, count).All(i => results.ChestButton(i) is { Visible: true });
        _later = $"{(run.ChestsClaimedOnTick >= 0 ? "claimed" : "not claimed")}, '{results.ChestsLabel.Text}', {count} listed, "
            + $"buttons {(buttons ? "shown" : "missing")}, {(results.IsOpen ? "still open" : "closed")}";
    }
}

/// <summary>
/// The same seed gives the same chest contents in two runs: the seed is set through the loot session's test hook before each
/// run (<see cref="LootSession.SetSeed"/>; the global RNG is seeded once per scenario), the dungeon is cleared at S, and the
/// run's claimed chests are compared. A third run with another seed rolls other contents, so the seed is what decides them.
/// </summary>
public sealed class RewardChestsSameSeedScenario : Scenario
{
    private const int Last = 1500;
    private const ulong Seed = 20261222;
    private const ulong OtherSeed = 20261223;
    private readonly List<string> _contents = [];
    private ChestRun? _r;
    private Node? _scene;
    private bool _left;

    public override string Name => "reward_chests_same_seed";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, _ => LootBench.NoDrops(), "no kill drops");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "runs");
        s.Check(Last, "three runs cleared and claimed their chests", ctx =>
            {
                for (var i = 0; i < _contents.Count; i++) ctx.Log($"run {i + 1}: {_contents[i]}");
                return _contents.Count == 3 && _contents.All(c => c.Length > 0);
            })
            .Check(Last, "the same seed gave the same contents in runs 1 and 2", _ => _contents.Count == 3 && _contents[0] == _contents[1])
            .Check(Last, "another seed gave other contents in run 3", _ => _contents.Count == 3 && _contents[2] != _contents[0])
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        if (_contents.Count == 3 || ChestRun.Scene(ctx) is not { } scene) return;
        if (scene != _scene)
        {
            _scene = scene;
            _left = false;
            if (scene is DungeonRun fresh)
            {
                LootSession.SetSeed(_contents.Count < 2 ? Seed : OtherSeed);
                _r = new ChestRun();
                _r.Attach(ctx, fresh);
            }
            else if (scene.SceneFilePath == DungeonBench.TestRoom && SceneCache.ChangeTo(ctx.Tree, DungeonRun.DungeonScene) != Error.Ok)
                ScenarioContext.Fail("setup: the dungeon didn't load again");
            return;
        }
        if (scene is not DungeonRun run || _r is null || _left) return;
        _r.Step(ctx);
        if (run.ChestsClaimedOnTick < 0) return;
        var player = ResultsBench.Player(run);
        _contents.Add(ChestRun.Text(run.Chests?.ClaimedChests(player.PlayerId) ?? []));
        _left = true;
        run.ReturnToTestRoom();
    }
}

/// <summary>
/// The inventory window's count box follows the selected stack when a chest opened from the window adds to it: 7 stones
/// selected (count 7, the whole stack), a pending chest of 5 stones opened, and the box's range and count are 12. A count typed
/// but not committed (5, no Enter) stays when a second chest of 3 stones grows the stack to 15; only the range follows.
/// </summary>
public sealed class InventoryCountFollowsChestStackScenario : Scenario
{
    private long _stackId = -1;
    private string? _before;
    private string? _after;
    private string? _typed;

    public override string Name => "inventory_count_follows_chest_stack";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) ScenarioContext.Fail("setup: no stone item");
            var stack = items.Inventory.Ids.Issue(stone!, stone!.Rarity, 7);
            if (!items.Inventory.TryAdd(stack).Done) ScenarioContext.Fail("setup: the stones weren't added");
            _stackId = stack.Id;
            if (items.PendingChests.Add([new RewardChest([new LootDrop(LootBench.Stone, stone.Rarity, 5)])]) != 1
                || items.PendingChests.Add([new RewardChest([new LootDrop(LootBench.Stone, stone.Rarity, 3)])]) != 1)
                ScenarioContext.Fail("setup: the chests weren't added");
            InventoryBench.Window(ctx).Open();
        }, "7 stones in the bag, a pending chest of 5 stones, the window open")
        .At(1, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            InventoryBench.SelectBag(ctx, _stackId);
            _before = $"max {w.CountBox.MaxValue}, count {w.CountBox.Value}";
        }, "select the stones")
        .At(2, ctx => SkillWindowBench.Press(InventoryBench.Window(ctx).OpenChestButton), "open the chest from the window")
        .At(3, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var slot = InventoryBench.SlotOf(items, _stackId);
            _after = $"stack {(slot >= 0 ? items.Inventory.Slots[slot]!.Count : -1)}, selected {w.SelectedId == _stackId}, max {w.CountBox.MaxValue}, count {w.CountBox.Value}, "
                + $"text '{w.CountBox.GetLineEdit().Text}'";
        }, "read the count box")
        .At(4, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            w.CountBox.GetLineEdit().Text = "5";
            SkillWindowBench.Press(w.OpenChestButton);
        }, "type 5 without Enter, then open the second chest")
        .At(5, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var slot = InventoryBench.SlotOf(items, _stackId);
            _typed = $"stack {(slot >= 0 ? items.Inventory.Slots[slot]!.Count : -1)}, max {w.CountBox.MaxValue}, text '{w.CountBox.GetLineEdit().Text}'";
        }, "read the count box again")
        .Check(6, "a typed count stays when the stack grows; only the range follows", ctx =>
        {
            ctx.Log($"typed: {_typed}");
            return _typed == "stack 15, max 15, text '5'";
        })
        .Check(6, "before: the box offered the whole stack of 7", ctx =>
        {
            ctx.Log($"before: {_before}");
            return _before == "max 7, count 7";
        })
        .Check(6, "after the chest: the stack is 12 and the box's range and count followed it", ctx =>
        {
            ctx.Log($"after: {_after}");
            return _after == "stack 12, selected True, max 12, count 12, text '12'";
        })
        .At(6, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(7);
}

/// <summary>
/// The inventory window's Open opens the oldest pending chest that fits, not only the oldest: with one free slot and a stone
/// stack in the bag, chest A (3 swords, needs 3 slots) waits, chest B (two stone rows that merge into the stack) fits. The
/// button is enabled, and one press opens B: only A stays pending and the stack grows by B's stones.
/// </summary>
public sealed class PendingChestSkipsUnfittableOldestScenario : Scenario
{
    private long _stackId = -1;
    private RewardChest? _a;
    private string? _before;
    private string? _after;

    public override string Name => "pending_chest_skips_unfittable_oldest";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            if (!items.Inventory.Catalog.TryGet(LootBench.Stone, out var stone)) throw new ScenarioFailure("setup: no stone item");
            var stack = items.Inventory.Ids.Issue(stone, stone.Rarity, 7);
            if (!items.Inventory.TryAdd(stack).Done) throw new ScenarioFailure("setup: the stones weren't added");
            _stackId = stack.Id;
            LootBench.FillInventory(player);
            var last = items.Inventory.Slots.Count - 1;
            if (InventoryBench.SlotOf(items, _stackId) == last || items.Inventory.TryTake(last, out _) != ItemRefusal.None)
                throw new ScenarioFailure("setup: the last slot couldn't be emptied");
            if (items.Inventory.FreeSlots != 1) throw new ScenarioFailure($"setup: {items.Inventory.FreeSlots} free slots, not 1");
            _a = new RewardChest([new LootDrop(LootBench.Sword, Rarity.Common, 1), new LootDrop(LootBench.Sword, Rarity.Common, 1),
                new LootDrop(LootBench.Sword, Rarity.Common, 1)]);
            var b = new RewardChest([new LootDrop(LootBench.Stone, stone.Rarity, 3), new LootDrop(LootBench.Stone, stone.Rarity, 4)]);
            if (items.PendingChests.Add([_a]) != 1 || items.PendingChests.Add([b]) != 1) throw new ScenarioFailure("setup: the chests weren't added");
            if (items.PendingChests.CanOpen(0, items.Inventory) != ItemRefusal.InventoryFull || items.PendingChests.CanOpen(1, items.Inventory) != ItemRefusal.None)
                throw new ScenarioFailure("setup: chest A should wait for room and chest B fit");
            InventoryBench.Window(ctx).Open();
        }, "7 stones and swords in the bag, 1 slot free; pending chest A (3 swords), then B (3 + 4 stones); the window open")
        .At(1, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            _before = $"open enabled {!w.OpenChestButton.Disabled}, label '{w.ChestsLabel.Text}'";
            SkillWindowBench.Press(w.OpenChestButton);
        }, "press Open once")
        .At(2, ctx =>
        {
            var items = GearBench.Items(LaunchWatch.Player(ctx));
            var slot = InventoryBench.SlotOf(items, _stackId);
            var pending = items.PendingChests.Chests;
            _after = $"pending {pending.Count}{(pending.Count == 1 && ReferenceEquals(pending[0], _a) ? " (A)" : "")}, "
                + $"stack {(slot >= 0 ? items.Inventory.Slots[slot]!.Count : -1)}, free {items.Inventory.FreeSlots}";
            ctx.Log($"message '{InventoryBench.Window(ctx).Message.Text}'");
        }, "read the chests and the stack")
        .Check(3, "before the press: Open enabled, since chest B fits", ctx =>
        {
            ctx.Log($"before: {_before}");
            return _before == "open enabled True, label 'Pending chests: 2'";
        })
        .Check(3, "one press opened B: only A pending, the stack grew by 7", ctx =>
        {
            ctx.Log($"after: {_after}");
            return _after == "pending 1 (A), stack 14, free 1";
        })
        .At(3, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(4);
}

/// <summary>
/// When no pending chest can open, the inventory window names the reason worth acting on: the oldest chest holds an item the
/// catalog doesn't know, the newer one only needs room, and the bag is full, so the line says the inventory is full.
/// </summary>
public sealed class PendingChestsReasonPrefersRoomScenario : Scenario
{
    private string? _listed;

    public override string Name => "pending_chests_reason_prefers_room";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            LootBench.FillInventory(player);
            var unknown = new RewardChest([new LootDrop("gear.not_in_the_catalog", Rarity.Common, 1)]);
            var sword = new RewardChest([new LootDrop(LootBench.Sword, Rarity.Common, 1)]);
            if (items.PendingChests.Add([unknown]) != 1 || items.PendingChests.Add([sword]) != 1) throw new ScenarioFailure("setup: the chests weren't added");
            var a = items.PendingChests.CanOpen(0, items.Inventory);
            var b = items.PendingChests.CanOpen(1, items.Inventory);
            if (a is ItemRefusal.None or ItemRefusal.InventoryFull || b != ItemRefusal.InventoryFull)
                throw new ScenarioFailure($"setup: the oldest chest should be refused for its item and the newer for room ({a}, {b})");
            InventoryBench.Window(ctx).Open();
        }, "a full bag; pending: a chest with an unknown item, then a chest of one sword; the window open")
        .At(1, ctx =>
        {
            var w = InventoryBench.Window(ctx);
            _listed = $"'{w.ChestsLabel.Text}', open disabled {w.OpenChestButton.Disabled}, tooltip '{w.OpenChestButton.TooltipText}'";
        }, "read the chests line")
        .Check(2, "the line and the tooltip name the full inventory, not the oldest chest's own reason", ctx =>
        {
            ctx.Log($"listed: {_listed}");
            var full = InventoryWindow.Refusal(ItemRefusal.InventoryFull);
            return _listed == $"'Pending chests: 2 · none can be opened: {full}', open disabled True, tooltip '{full}'";
        })
        .At(2, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(3);
}

/// <summary>
/// The results panel's press message doesn't outlive a chest opened elsewhere: chest 1 opened on the panel sets the message;
/// the inventory window, opened over the panel, then opens chest 2, and the panel's message is cleared while chest 2's row
/// shows its contents.
/// </summary>
public sealed class ResultsChestMessageClearsAfterWindowOpenScenario : Scenario
{
    private const int Last = 500;
    private readonly ChestRun _r = new();
    private int _shownFrame = -1;
    private string? _afterPanel;
    private string? _afterWindow;
    private bool _done;

    public override string Name => "results_chest_message_clears_after_window_open";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            _r.Attach(ctx, DungeonBench.Run(ctx));
        }, "no kill drops, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "chest 1 opened on the panel set the message", ctx =>
            {
                ctx.Log($"after the panel: {_afterPanel}");
                return _afterPanel == "message set";
            })
            .Check(Last, "chest 2 opened from the inventory window cleared the panel's message, and its row shows its contents", ctx =>
            {
                ctx.Log($"after the window: {_afterWindow}");
                return _afterWindow == "message '', row 2 opened";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        _r.Step(ctx);
        if (_r.EndFrame < 0 || _done) return;
        var run = _r.Run!;
        var results = ChestRun.Results(run);
        if (_shownFrame < 0)
        {
            if (!results.IsOpen) return;
            _shownFrame = ctx.Frame;
        }
        var after = ctx.Frame - _shownFrame;
        var window = InventoryBench.Window(ctx);
        var items = GearBench.Items(ResultsBench.Player(run));
        if (after == 2)
        {
            if (results.ShownChests.Count < 2) ScenarioContext.Fail($"setup: {results.ShownChests.Count} chests shown, 2 or more needed");
            SkillWindowBench.Press(results.ChestButton(0)!);
        }
        if (after == 3)
        {
            _afterPanel = results.ChestMessage.Text.StartsWith("Chest 1: ", StringComparison.Ordinal) ? "message set" : $"message '{results.ChestMessage.Text}'";
            window.Open();
            if (!window.IsOpen) ScenarioContext.Fail("setup: the inventory window didn't open over the results panel");
        }
        if (after == 4) SkillWindowBench.Press(window.OpenChestButton);
        if (after == 6)
        {
            var row2 = results.ChestRowText(1) == $"Chest 2: {RunResultsPanel.ContentsText(results.ShownChests[1], items.Inventory.Catalog)}";
            _afterWindow = $"message '{results.ChestMessage.Text}', row 2 {(row2 ? "opened" : $"'{results.ChestRowText(1)}'")}";
            window.Close();
            _done = true;
        }
    }
}

/// <summary>
/// A dungeon with no chest table gives no chests, and the results panel says so once: the chest line reads "none in this
/// dungeon" and the reward line names no chest count that would contradict it.
/// </summary>
public sealed class RewardChestsNoTableOnResultsScenario : Scenario
{
    private const int Last = 400;
    private readonly ChestRun _r = new();
    private int _shownFrame = -1;
    private string? _seen;

    public override string Name => "reward_chests_no_table_on_results";
    public override string ScenePath => DungeonRun.DungeonScene;

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            var run = DungeonBench.Run(ctx);
            run.ChestTable = null;
            if (LootSession.ChestTableOf(run.ChestTable) is not null) ScenarioContext.Fail("setup: a chest table is still in use");
            _r.Attach(ctx, run);
        }, "no kill drops, no chest table, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "no chests, and the panel names no chest count beside 'none in this dungeon'", ctx =>
            {
                ctx.Log($"seen: {_seen}");
                return _seen == "chests null, line 'Reward chests: none in this dungeon', reward line without chests, 0 rows";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        _r.Step(ctx);
        if (_r.EndFrame < 0 || _seen is not null) return;
        var run = _r.Run!;
        var results = ChestRun.Results(run);
        if (_shownFrame < 0)
        {
            if (!results.IsOpen) return;
            _shownFrame = ctx.Frame;
        }
        if (ctx.Frame - _shownFrame != 3) return;
        var reward = results.RewardLabel.Text;
        _seen = $"chests {(run.Chests is null ? "null" : "made")}, line '{results.ChestsLabel.Text}', "
            + $"reward line {(reward.Contains("chest", StringComparison.OrdinalIgnoreCase) ? $"'{reward}'" : "without chests")}, {results.ShownChests.Count} rows";
    }
}

/// <summary>
/// The results panel in the mixed state: chests of three gear items each (a session chest table), a bag full but for exactly
/// the slots chest 1 needs, chest 1 opened from its row, so the rest wait for room. The chest line stays on one line, every row
/// is one row height and the list doesn't scroll, the list line, list, message and Return don't overlap, and the panel is on
/// screen. Run with the S grade's 4 chests and with <see cref="RunResultsPanel.ChestRowsShown"/> chests.
/// </summary>
public class RewardChestsMixedFitOnResultsScenario : Scenario
{
    private const int Last = 500;
    private readonly ChestRun _r = new();
    private int _shownFrame = -1;
    private string? _state;
    private string? _layout;

    /// <summary>The S grade's chest count for this run; null keeps the dungeon's.</summary>
    protected virtual int? Chests => null;

    public override string Name => "reward_chests_mixed_fit_on_results";
    public override string ScenePath => DungeonRun.DungeonScene;

    private static readonly string[] Gear =
        ["gear.worn_sword", "gear.worn_shield", "gear.worn_helm", "gear.padded_coat", "gear.leather_gloves", "gear.leather_boots"];

    public override void Build(ScenarioScript s)
    {
        s.At(0, ctx =>
        {
            LootBench.NoDrops();
            LootSession.SetChestTable(new DropTable
            {
                Rolls = 3, NothingWeight = 0, Entries = Gear.Select(id => new DropEntry { ItemId = id, Weight = 1 }).ToList(),
                RarityWeights = [1, 1, 1, 1, 1],
            });
            if (LootSession.ChestTableOf(null) is null) ScenarioContext.Fail("setup: the gear chest table was refused");
            var run = DungeonBench.Run(ctx);
            if (Chests is { } n) run.UseGrades(run.Grades with { RewardS = run.Grades.RewardS with { Chests = n } });
            LootBench.FillInventory(ResultsBench.Player(run));
            _r.Attach(ctx, run);
        }, "no kill drops, chests of three gear items, a full bag, W held");
        for (var f = 1; f <= Last; f++) s.At(f, Step, "run");
        s.Check(Last, "chest 1 opened and every other chest waits for room", ctx =>
            {
                ctx.Log($"state: {_state}");
                var n = Chests ?? DungeonBench.Run(ctx).Grades.RewardS.Chests;
                return _state == $"{n} chests, row 1 opened, {n - 1} wait";
            })
            .Check(Last, "the chest line on one line, rows one height and unscrolled, no overlap, the panel on screen", ctx =>
            {
                ctx.Log($"layout: {_layout}");
                return _layout == "line one line; rows fits; parts apart; on screen";
            })
            .At(Last, _ => RunState.Leave(), "leave the run")
            .End(Last);
    }

    private void Step(ScenarioContext ctx)
    {
        _r.Step(ctx);
        if (_r.EndFrame < 0 || _layout is not null) return;
        var run = _r.Run!;
        var results = ChestRun.Results(run);
        var items = GearBench.Items(ResultsBench.Player(run));
        if (_shownFrame < 0)
        {
            if (!results.IsOpen) return;
            _shownFrame = ctx.Frame;
        }
        var after = ctx.Frame - _shownFrame;
        if (after == 2)
        {
            if (results.ShownChests.Count < 2) ScenarioContext.Fail($"setup: {results.ShownChests.Count} chests shown");
            var need = results.ShownChests[0].Contents.Count;
            for (var i = 0; i < need; i++)
                if (items.Inventory.TryTake(i, out _) != ItemRefusal.None) ScenarioContext.Fail($"setup: slot {i} couldn't be emptied");
        }
        if (after == 3) SkillWindowBench.Press(results.ChestButton(0)!);
        if (after != 6) return;
        var shown = results.ShownChests;
        var waiting = Enumerable.Range(1, shown.Count - 1).Count(i => results.ChestRowText(i) == $"Chest {i + 1}: {RunResultsPanel.WaitsText}");
        var opened = results.ChestRowText(0) == $"Chest 1: {RunResultsPanel.ContentsText(shown[0], items.Inventory.Catalog)}";
        _state = $"{shown.Count} chests, row 1 {(opened ? "opened" : $"'{results.ChestRowText(0)}'")}, {waiting} wait";
        var line = results.ChestsLabel;
        var lineWidth = ChestRun.TextWidth(line, line.Text);
        _layout = $"line {(lineWidth <= line.Size.X + 0.5f ? "one line" : $"'{line.Text}' {lineWidth:0} px in {line.Size.X:0} px")}; "
            + $"rows {ChestRun.RowsFit(results)}; parts {ChestRun.Overlaps(results)}; {ChestRun.OffScreen(results) ?? "on screen"}";
        ctx.Log($"message '{results.ChestMessage.Text}'");
        ctx.Screenshot("mixed_fit");
    }
}

/// <summary>The mixed state with as many chests as show before the list scrolls.</summary>
public sealed class RewardChestsMixedFitFiveOnResultsScenario : RewardChestsMixedFitOnResultsScenario
{
    protected override int? Chests => RunResultsPanel.ChestRowsShown;
    public override string Name => "reward_chests_mixed_fit_five_on_results";
}

/// <summary>
/// A waiting chest of three gear items with one free slot: Open is disabled and the line says no waiting chest has room, not
/// that the inventory is full; with a second slot free it is still disabled; with a third free it is enabled.
/// </summary>
public sealed class PendingChestNeedsMoreRoomTextScenario : Scenario
{
    private string? _oneFree;
    private string? _twoFree;
    private string? _threeFree;

    public override string Name => "pending_chest_needs_more_room_text";
    public override string ScenePath => DungeonBench.TestRoom;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            var player = LaunchWatch.Player(ctx);
            player.SyncItems();
            var items = GearBench.Items(player);
            LootBench.FillInventory(player);
            if (items.Inventory.TryTake(0, out _) != ItemRefusal.None || items.Inventory.FreeSlots != 1)
                throw new ScenarioFailure($"setup: {items.Inventory.FreeSlots} free slots, not 1");
            var chest = new RewardChest([new LootDrop("gear.worn_helm", Rarity.Common, 1), new LootDrop("gear.padded_coat", Rarity.Common, 1),
                new LootDrop("gear.leather_boots", Rarity.Common, 1)]);
            if (items.PendingChests.Add([chest]) != 1) throw new ScenarioFailure("setup: the chest wasn't added");
            InventoryBench.Window(ctx).Open();
        }, "the bag at 39 of 40, a pending chest of three gear items, the window open")
        .At(1, ctx =>
        {
            _oneFree = Read(ctx);
            if (GearBench.Items(LaunchWatch.Player(ctx)).Inventory.TryTake(1, out _) != ItemRefusal.None) ScenarioContext.Fail("setup: slot 1 couldn't be emptied");
        }, "read with 1 free slot, then free a second")
        .At(2, ctx =>
        {
            _twoFree = Read(ctx);
            if (GearBench.Items(LaunchWatch.Player(ctx)).Inventory.TryTake(2, out _) != ItemRefusal.None) ScenarioContext.Fail("setup: slot 2 couldn't be emptied");
        }, "read with 2 free slots, then free a third")
        .At(3, ctx => _threeFree = Read(ctx), "read with 3 free slots")
        .Check(4, "one free slot: disabled, and the line names missing room, not a full inventory", ctx =>
        {
            ctx.Log($"one free: {_oneFree}");
            return _oneFree == $"disabled True, '{Line(InventoryWindow.NoRoomForChestText)}', tooltip '{InventoryWindow.NoRoomForChestText}'";
        })
        .Check(4, "two free slots, still one short: disabled with the same line", ctx =>
        {
            ctx.Log($"two free: {_twoFree}");
            return _twoFree == $"disabled True, '{Line(InventoryWindow.NoRoomForChestText)}', tooltip '{InventoryWindow.NoRoomForChestText}'";
        })
        .Check(4, "with room for all three items: enabled", ctx =>
        {
            ctx.Log($"enough: {_threeFree}");
            return _threeFree == $"disabled False, 'Pending chests: 1', tooltip '{InventoryWindow.OpenChestTip}'";
        })
        .At(4, ctx => InventoryBench.Window(ctx).Close(), "close the window")
        .End(5);

    private static string Line(string reason) => $"Pending chests: 1 · none can be opened: {reason}";

    private static string Read(ScenarioContext ctx)
    {
        var w = InventoryBench.Window(ctx);
        return $"disabled {w.OpenChestButton.Disabled}, '{w.ChestsLabel.Text}', tooltip '{w.OpenChestButton.TooltipText}'";
    }
}
