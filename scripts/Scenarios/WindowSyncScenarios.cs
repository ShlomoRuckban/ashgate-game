using Ashgate.Controls;
using Ashgate.Testing;

namespace Ashgate.Scenarios;

/// <summary>
/// The inventory window and the skill window (both tabs) left open with nothing changing add no item state application
/// outside the player's own tick: their redraws read the state and never sync it. One Equip through the window adds the
/// one sync its change needs.
/// </summary>
public sealed class WindowRefreshNoSyncScenario : Scenario
{
    private int _at;
    private long _helm;

    public override string Name => "window_refresh_no_item_sync";
    public override string ScenePath => DungeonBench.TestRoom;

    private static int Syncs(ScenarioContext ctx) => LaunchWatch.Player(ctx).ItemSyncsOutsideTick;

    public override void Build(ScenarioScript s) => s
        .At(0, ctx =>
        {
            GearBench.UseTestItems();
            _helm = GearBench.Give(GearBench.Items(LaunchWatch.Player(ctx)), GearBench.MpHelm).Id;
        }, "a helm in the inventory")
        .Tap(1, InputActions.Inventory)
        .At(3, ctx => _at = Syncs(ctx), "count the syncs with the inventory window open")
        .Check(33, "30 rendered frames with the inventory window open synced nothing", ctx =>
        {
            ctx.Log($"syncs {Syncs(ctx) - _at}");
            return InventoryBench.Window(ctx).IsOpen && Syncs(ctx) == _at;
        })
        .At(34, ctx =>
        {
            InventoryBench.SelectBag(ctx, _helm);
            SkillWindowBench.Press(InventoryBench.Window(ctx).EquipButton);
        }, "select the helm and press Equip")
        .Check(35, "the equip synced once, for its change", ctx =>
        {
            ctx.Log($"syncs {Syncs(ctx) - _at}");
            return GearBench.Items(LaunchWatch.Player(ctx)).Equipment.In("head")?.Id == _helm && Syncs(ctx) == _at + 1;
        })
        .Tap(36, InputActions.Inventory)
        .Tap(38, InputActions.Skills)
        .At(40, ctx => _at = Syncs(ctx), "count the syncs with the skill window open")
        .Check(70, "30 rendered frames with the skill tree tab open synced nothing", ctx =>
        {
            ctx.Log($"syncs {Syncs(ctx) - _at}");
            return SkillWindowBench.Window(ctx).IsOpen && Syncs(ctx) == _at;
        })
        .At(71, ctx => SkillWindowBench.Window(ctx).ShowRunes(), "show the rune board tab")
        .Check(101, "30 rendered frames with the rune board tab open synced nothing", ctx =>
        {
            ctx.Log($"syncs {Syncs(ctx) - _at}");
            return SkillWindowBench.Window(ctx).ShowingRunes && Syncs(ctx) == _at;
        })
        .Tap(102, InputActions.Skills)
        .End(104);
}
