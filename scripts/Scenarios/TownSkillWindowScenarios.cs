#if DEBUG
using System.Collections.Generic;
using Ashgate.Characters;
using Ashgate.Combat.Skills;
using Ashgate.Skills;
using Ashgate.Testing;
using Ashgate.UI;

namespace Ashgate.Scenarios;

/// <summary>
/// The skill window in town against the server's skill state: a level 5 character (4 points earned) stored with Rising
/// Strike at rank 2 (1 point), Lunge at rank 1 (1 point) on skillbar slot 1, and Rising Slash at rank 2, which needs level
/// 6, so the server keeps it as stored and holds its 2 points. The window shows the 0 points the server allows with the 2
/// held, Rising Slash's row says it is stored at rank 2 and waits for level 6, an affordable-looking Unlock stays disabled, the HUD shows the server's skillbar and the level's max MP, and a
/// reset in the window gives back every point but the held ones.
/// </summary>
public sealed class TownSkillWindowHeldPointsScenario : EnterWorldScenario
{
    private const string Kept = "warrior.rising_slash";
    private const string Lunge = "warrior.lunge";

    public override string Name => "town_skill_window_held_points";

    private static PlayerSkills Progress => PlayerController.Local!.SkillProgress!;

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "kim", "Keeper", 5, 0, skills: $"warrior.launcher:2,{Lunge}:1,{Kept}:2", bar: $"1:{Lunge},2:{Kept}");
        EnterTown(s, 4);
        s.Check(5, "the server kept Rising Slash as stored: not learned, its 2 points held", _ =>
                !Progress.Tree.IsLearned(Kept) && Progress.Tree.Reserved.GetValueOrDefault(Kept) == 2 && Progress.Tree.ReservedPoints == 2)
            .Check(5, "the points left are the server's: 4 earned, 2 spent, 2 held", _ =>
                Progress.Level.SkillPointsEarned == 4 && Progress.Tree.PointsSpent == 2 && Progress.Tree.AvailablePoints(4) == 0)
            .WaitUntil(5, "the skillbar HUD shows Lunge in slot 1 and slot 2 empty", ctx =>
                SkillbarBench.Hud(ctx).Shown(1)?.SkillId == Lunge && SkillbarBench.Hud(ctx).Shown(2)?.SkillId is null, NetSeconds)
            .WaitUntil(5, "the MP HUD shows the level 5 max MP", ctx =>
                ctx.Tree.Root.GetNode<HpHud>("HpHud").ShownMp is { Max: var max } && max == Progress.User.Mp.Max
                && Progress.User.Mp.MaxBonus == Progress.Level.MaxMpBonus && Progress.Level.MaxMpBonus > 0, NetSeconds)
            .At(6, ctx => SkillWindowBench.Window(ctx).Open(), "open the skill window")
            .WaitUntil(6, "the window shows 0 points with 2 held by stored skills", ctx =>
                SkillWindowBench.Window(ctx).PointsLabel.Text == SkillWindow.PointsText(5, 0, 2), NetSeconds)
            .Check(7, "Hook (level 3) can't be unlocked: the held points aren't free", ctx =>
                SkillWindowBench.Row(ctx, "warrior.hook").UnlockButton is { Disabled: true } b && b.TooltipText == SkillWindow.Refusal(SkillTreeResult.NotEnoughPoints))
            .Check(7, "Rising Slash waits for its level, so Unlock can't replace its stored rank 2", ctx =>
                SkillWindowBench.Row(ctx, Kept).UnlockButton is { Disabled: true } b && b.TooltipText == SkillWindow.Refusal(SkillTreeResult.LevelTooLow))
            .Check(7, "Rising Slash's row says it is stored at rank 2 and waits for level 6", ctx =>
                SkillWindowBench.Row(ctx, Kept).Info.Text.StartsWith(SkillWindow.StoredText(2, [SkillWindow.WaitsForLevel(6)]), System.StringComparison.Ordinal))
            .Check(7, "the points line takes the mouse, so its tooltip about the held points shows", ctx =>
                SkillWindowBench.Window(ctx).PointsLabel is { TooltipText: SkillWindow.HeldTooltip, MouseFilter: not Godot.Control.MouseFilterEnum.Ignore })
            .Screenshot(7, "skill_window_held")
            .At(8, ctx => SkillWindowBench.Press(SkillWindowBench.Window(ctx).ResetButton), "reset the skills in the window")
            .WaitUntil(9, "the server's reset gives back the 2 spent points but not the 2 held", ctx =>
                SkillWindowBench.Window(ctx).PointsLabel.Text == SkillWindow.PointsText(5, 2, 2)
                && SkillWindowBench.Window(ctx).Message.Text == "Skills reset: every point is back except the 2 held by stored skills.", NetSeconds)
            .Screenshot(10, "skill_window_after_reset")
            .At(10, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
            .End(10);
    }
}

/// <summary>
/// A prerequisite's rank-up that takes a kept row's held points says so: a level 6 character (5 points earned) stored with
/// Rising Strike at rank 1 and Rising Slash at rank 5, which needs Rising Strike at rank 2, so every point is held and none
/// is free. Ranking Rising Strike up uses Rising Slash's points, which lets that row go, and the window names it.
/// </summary>
public sealed class TownSkillWindowLetGoScenario : EnterWorldScenario
{
    private const string Kept = "warrior.rising_slash";
    private const string Launcher = "warrior.launcher";

    public override string Name => "town_skill_window_let_go";

    public override void Build(ScenarioScript s)
    {
        SetUpAndLogIn(s, "lee", "Lender", 6, 0, skills: $"{Launcher}:1,{Kept}:5");
        EnterTown(s, 4);
        s.At(5, ctx => SkillWindowBench.Window(ctx).Open(), "open the skill window")
            .WaitUntil(5, "the window shows 0 points with 5 held", ctx =>
                SkillWindowBench.Window(ctx).PointsLabel.Text == SkillWindow.PointsText(6, 0, 5), NetSeconds)
            .Check(6, "Rising Strike can still rank up, with Rising Slash's held points", ctx =>
                SkillWindowBench.Row(ctx, Launcher).RankUpButton is { Disabled: false })
            .At(6, ctx => SkillWindowBench.Press(SkillWindowBench.Row(ctx, Launcher).RankUpButton), "rank Rising Strike up")
            .WaitUntil(7, "the server's answer names Rising Slash, its stored rank 5, and 4 of its 5 points free", ctx =>
                SkillWindowBench.Window(ctx).Message.Text.Contains(SkillWindow.LetGoText(SkillCatalog.Current.NameOf(Kept), 5, 4, 5), System.StringComparison.Ordinal), NetSeconds)
            .Check(8, "4 points are free and none held", ctx =>
                SkillWindowBench.Window(ctx).PointsLabel.Text == SkillWindow.PointsText(6, 4, 0))
            .Check(8, "Rising Strike is rank 2 and Rising Slash is not learned", _ =>
                PlayerController.Local!.SkillProgress!.Tree.Find(Launcher)?.Rank == 2 && !PlayerController.Local.SkillProgress.Tree.IsLearned(Kept))
            .Screenshot(8, "skill_window_let_go")
            .At(9, ctx => SkillWindowBench.Window(ctx).Close(), "close the window")
            .End(9);
    }
}
#endif
