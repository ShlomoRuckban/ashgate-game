using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
using Ashgate.Online.Requests;
using Ashgate.Online.Tests.SkillChecks;

namespace Ashgate.Online.Tests.Motion;

/// <summary>The skill check <see cref="DungeonMotion"/> asks before a skill start raises a cap.</summary>
public class SkillStartCheckTests
{
    private const string Charge = "warrior.shield_charge";
    private static readonly MotionTuning Tuning = new();

    private static ActionTiming? Lookup(string id) =>
        id is Charge or SkillWorld.Strike ? new ActionTiming(10, 60, 100, 0, ActionMotors.ChargeRun) : null;

    private static MotionBot Walked(DungeonMotion motion)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        return bot;
    }

    private static float Distance(float speed, int ticks) => speed * ticks / 60f;

    [Fact]
    public void A_skill_start_the_record_refuses_raises_no_cap_and_is_reported_refused()
    {
        var asked = new List<(long Player, ReportedStart Start)>();
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (player, start, _) =>
        {
            asked.Add((player, start.Start));
            return false;
        });
        var bot = Walked(motion);
        var start = bot.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: Charge);
        Assert.Equal(MotionOutcome.Taken, start.Outcome);
        Assert.Empty(start.Starts);
        Assert.Equal([Charge], start.RefusedStarts.Select(s => s.ActionId));
        Assert.Equal((bot.Id, Charge), (asked.Single().Player, asked.Single().Start.ActionId));
        var run = bot.Step(Distance(16f, 10), MotorKind.ChargeRun, ticks: 10);
        Assert.Equal(MotionOutcome.Forced, run.Outcome);
        Assert.Equal(MotionLimit.Speed, run.Broken);
    }

    [Fact]
    public void A_skill_start_the_record_allows_raises_its_cap_and_attack_starts_are_not_asked()
    {
        var asked = 0;
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, _, _) =>
        {
            asked++;
            return true;
        });
        var bot = Walked(motion);
        var start = bot.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: Charge);
        Assert.Single(start.Starts);
        Assert.Equal(1, asked);
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(16f, 10), MotorKind.ChargeRun, ticks: 10).Outcome);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Walk, ticks: 60).Outcome);
        Assert.Single(bot.Step(0, MotorKind.Attack, ticks: 10, start: StartKind.Attack, actionId: "warrior.l1").Starts);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void With_the_servers_skills_a_skill_not_learned_or_short_of_mp_raises_no_cap()
    {
        var world = new SkillWorld();
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start, earlier) => world.Skills.CanStart(start, earlier));
        var bot = Walked(motion);
        Assert.Single(bot.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike).RefusedStarts);
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(16f, 10), MotorKind.ChargeRun, ticks: 10).Broken);

        world.Learn(SkillWorld.Strike);
        world.Skills.Mp.Set(0);
        var learned = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start, earlier) => world.Skills.CanStart(start, earlier)));
        Assert.Single(learned.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike).RefusedStarts);
        world.Skills.Mp.Refill();
        var paid = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start, earlier) => world.Skills.CanStart(start, earlier)));
        Assert.Single(paid.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike).Starts);
    }

    [Fact]
    public void A_skill_start_paid_by_a_level_up_since_the_last_sync_is_taken_and_raises_its_cap()
    {
        var world = new SkillWorld();
        world.Learn(SkillWorld.Strike);
        world.Skills.Sync();
        var bot = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start, earlier) => world.Skills.CanStart(start, earlier)));
        world.Skills.Mp.Set(19);
        Assert.True(world.Player.SetLevel(11, 0));
        var result = bot.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike);
        Assert.Empty(result.RefusedStarts);
        var start = Assert.Single(result.Starts);
        Assert.Equal(SkillWorld.Strike, start.ActionId);
        Assert.Equal(SkillWorld.Strike, Assert.Single(result.SentStarts).ActionId);
        Assert.Single(result.StartGapTicks);
        Assert.Equal(MotionOutcome.Taken, bot.Step(Distance(16f, 10), MotorKind.ChargeRun, ticks: 10).Outcome);
    }

    [Fact]
    public void A_second_skill_start_in_one_report_that_the_first_put_on_cooldown_is_refused_and_raises_no_cap()
    {
        var world = new SkillWorld();
        world.Learn(SkillWorld.Strike);
        var asked = new List<int>();
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start, earlier) =>
        {
            asked.Add(earlier.Count);
            return world.Skills.CanStart(start, earlier);
        });
        var bot = Walked(motion);
        var report = bot.Build(0, MotorKind.ChargeRun, ticks: 12);
        var first = new ReportedStart(bot.Own - 11, StartKind.Skill, SkillWorld.Strike);
        var second = new ReportedStart(bot.Own, StartKind.Skill, SkillWorld.Strike);
        var result = bot.Send(report with { Starts = new ValueList<ReportedStart>([first, second]) });
        Assert.Equal(MotionOutcome.Taken, result.Outcome);
        Assert.Equal([first], result.Starts);
        Assert.Equal([second], result.RefusedStarts);
        Assert.Equal([0, 1], asked);
        // The server's record takes the same starts in the same order.
        Assert.Equal([true], result.JudgedStarts.Select(s => world.Skills.Start(s, RequestGate.Accept, out _) is not null));
    }

    [Fact]
    public void After_a_stall_a_start_keeps_its_tick_as_sent_for_its_gaps_while_its_own_tick_is_clamped()
    {
        var bot = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, _, _) => true));
        var result = bot.Step(0, MotorKind.ChargeRun, ticks: 1, serverTicks: 61, start: StartKind.Skill, actionId: Charge);
        var judged = Assert.Single(result.JudgedStarts);
        Assert.Equal(bot.Own, judged.GapTick);
        Assert.Equal(bot.Server - Tuning.ViewLagCapTicks, judged.Start.OwnTick);
    }

    [Fact]
    public void A_start_stamped_before_the_last_report_taken_counts_its_gaps_from_that_report()
    {
        var bot = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, _, _) => true));
        var lastTaken = bot.Own;
        var report = bot.Build(0, MotorKind.ChargeRun, ticks: 1);
        var stamped = new ReportedStart(lastTaken - 15, StartKind.Skill, Charge);
        var result = bot.Send(report with { Starts = new ValueList<ReportedStart>([stamped]) });
        var judged = Assert.Single(result.JudgedStarts);
        Assert.Equal(lastTaken - 15, judged.Start.OwnTick);
        Assert.Equal(lastTaken, judged.GapTick);
    }
}
