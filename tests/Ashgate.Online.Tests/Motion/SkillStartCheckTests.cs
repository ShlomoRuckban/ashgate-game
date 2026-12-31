using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;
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
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (player, start) =>
        {
            asked.Add((player, start));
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
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, _) =>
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
        var motion = new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start) => world.Skills.CanStart(start));
        var bot = Walked(motion);
        Assert.Single(bot.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike).RefusedStarts);
        Assert.Equal(MotionLimit.Speed, bot.Step(Distance(16f, 10), MotorKind.ChargeRun, ticks: 10).Broken);

        world.Learn(SkillWorld.Strike);
        world.Skills.Mp.Set(0);
        var learned = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start) => world.Skills.CanStart(start)));
        Assert.Single(learned.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike).RefusedStarts);
        world.Skills.Mp.Refill();
        var paid = Walked(new DungeonMotion(Tuning, new DodgeTuning(), Lookup, _ => { }, (_, start) => world.Skills.CanStart(start)));
        Assert.Single(paid.Step(0, MotorKind.ChargeRun, ticks: 10, start: StartKind.Skill, actionId: SkillWorld.Strike).Starts);
    }
}
