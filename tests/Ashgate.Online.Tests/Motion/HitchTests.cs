using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>
/// A server hitch (the dungeon's tick runs late, then catches up back to back) and the hitch credit it gives (<see cref="DungeonMotion.ServerClock"/>,
/// measured by <see cref="HitchMeter"/>): honest dodge and attack chains through it, the ticks the engine drops, and what the credit
/// must not let through without a measured hitch (forward-dated bursts, backdated starts).
/// </summary>
public class HitchTests
{
    private static readonly MotionTuning Tuning = new();
    private static readonly DodgeTuning Dodge = new();
    private const double TickUsec = 1_000_000.0 / 60;

    // A millisecond past tick t's time, tick 0 at 0.
    private static long At(int t) => (long)(t * TickUsec) + 1000;

    private readonly List<string> _log = [];

    /// <summary>An L1 chain's attack: spaced 12, lasting 20, moving 1 m, committed for 9.</summary>
    private static ActionTiming? Actions(string id) => id switch
    {
        "l1" => new ActionTiming(12, 20, 1f, CommitTicks: 9),
        "a" => new ActionTiming(31, 31, 0, CommitTicks: 22),
        _ => null,
    };

    private DungeonMotion Motion() => new(Tuning, Dodge, Actions, _log.Add);

    /// <summary>What one own tick of a scripted client reports.</summary>
    private readonly record struct Tick(MotorKind Motor, float Dx, CommandKind[]? Presses = null, StartKind? Start = null, string Id = "");

    private static Tick Walk => new(MotorKind.Walk, 0.1f);

    /// <summary>
    /// An honest client `delay` ticks behind the server's tick, walking a second, then reporting `script` one own tick each. Each hitch
    /// (End, Ticks) holds the reports of the `Ticks` own ticks up to script tick End: the server handles them on one tick, which runs late
    /// by their span (told to the motion unless `measured` is false), then catches up. Returns the first limit broken and the starts refused.
    /// </summary>
    private (MotionLimit Broken, int Refused) Run(Func<int, Tick> script, int length, IReadOnlyList<(int End, int Ticks)> hitches, int delay = 0, bool measured = true)
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        bot.Own -= delay;
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        var broken = MotionLimit.None;
        var refused = 0;
        void Take(MotionResult r)
        {
            if (broken == MotionLimit.None) broken = r.Broken;
            refused += r.RefusedStarts.Count;
            if (r.Forced is { } f) bot.Apply(f);
        }
        var held = new List<PlayerReportMessage>();
        for (var i = 0; i < length; i++)
        {
            var t = script(i);
            var hitch = hitches.FirstOrDefault(h => i > h.End - h.Ticks && i <= h.End);
            if (hitch.Ticks == 0)
            {
                Take(bot.Step(t.Dx, t.Motor, presses: t.Presses, start: t.Start, actionId: t.Id));
                continue;
            }
            held.Add(bot.Build(t.Dx, t.Motor, serverTicks: 0, presses: t.Presses, start: t.Start, actionId: t.Id));
            if (i != hitch.End) continue;
            bot.Server += 1;
            if (measured) bot.ServerLate(held.Count - 1);
            foreach (var r in held) Take(bot.Send(r));
            bot.Server += held.Count - 1;
            bot.ServerLate(0);
            held.Clear();
        }
        return (broken, refused);
    }

    // A dodge at script tick `first` and one chained 24 ticks later (its press 4 ticks before, buffered), walking after.
    private static Tick Chain(int i, int first = 0)
    {
        var k = i - first;
        var total = Dodge.TotalTicks;
        if (k < 0 || k >= 2 * total) return Walk;
        return new Tick(MotorKind.Dodge, 0.15f, k == 0 || k == total - 4 ? [CommandKind.Dodge] : null, k == 0 || k == total ? StartKind.Dodge : null);
    }

    // A lone dodge at script tick 0, walking after.
    private static Tick Lone(int i) =>
        i < Dodge.TotalTicks ? new Tick(MotorKind.Dodge, 0.15f, i == 0 ? [CommandKind.Dodge] : null, i == 0 ? StartKind.Dodge : null) : Walk;

    [Theory]
    [InlineData(0, 3)]
    [InlineData(0, 5)]
    [InlineData(0, 6)]
    [InlineData(1, 6)]
    [InlineData(3, 6)]
    [InlineData(3, 8)]
    public void A_server_hitch_over_a_dodge_chains_second_start_breaks_nothing_and_keeps_its_i_frames(int delay, int hitch)
    {
        // The hitch ends on the second start, so it reaches the server in the held reports, ahead of the server's tick.
        var honest = Run(i => Chain(i), 60, [(Dodge.TotalTicks, hitch)], delay);
        Assert.Equal((MotionLimit.None, 0), honest);
        // Unmeasured, the same reports read as a client running ahead: past the clock's tolerance the chained start bunches at its lead.
        var unmeasured = Run(i => Chain(i), 60, [(Dodge.TotalTicks, hitch)], delay, measured: false);
        if (hitch - 1 - delay > Tuning.OwnTickToleranceTicks) Assert.NotEqual((MotionLimit.None, 0), unmeasured);
        else Assert.Equal((MotionLimit.None, 0), unmeasured);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(0, 8)]
    [InlineData(3, 8)]
    public void A_server_hitch_over_a_lone_dodges_end_breaks_nothing(int delay, int hitch)
    {
        // Over its end, and over its start (the start then leads the server's tick).
        Assert.Equal((MotionLimit.None, 0), Run(Lone, 40, [(Dodge.TotalTicks + 1, hitch)], delay));
        Assert.Equal((MotionLimit.None, 0), Run(Lone, 40, [(3, hitch)], delay));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(0, 6)]
    [InlineData(3, 8)]
    public void A_server_hitch_over_an_l1_chains_second_start_breaks_nothing(int delay, int hitch)
    {
        static Tick L1(int i) => i < 36
            ? new Tick(MotorKind.Attack, 0.02f, i % 12 == 0 ? [CommandKind.AttackLeft] : null, i % 12 == 0 ? StartKind.Attack : null, i % 12 == 0 ? "l1" : "")
            : Walk;
        Assert.Equal((MotionLimit.None, 0), Run(L1, 50, [(12, hitch)], delay));
        Assert.NotEqual((MotionLimit.None, 0), Run(L1, 50, [(12, hitch)], delay, measured: false));
    }

    [Fact]
    public void A_hitch_repeated_twice_within_ten_seconds_over_dodge_chains_breaks_nothing()
    {
        // Two chains 4 s apart, each with a 6-tick hitch over its second start; then a third hitch while walking.
        Tick Twice(int i) => i < 240 ? Chain(i) : Chain(i, 240);
        Assert.Equal((MotionLimit.None, 0), Run(Twice, 400, [(Dodge.TotalTicks, 6), (240 + Dodge.TotalTicks, 6), (360, 8)]));
    }

    [Fact]
    public void A_forward_dated_burst_in_one_server_tick_breaks_by_its_second_report_without_a_measured_hitch()
    {
        // After honest walking and sprinting, six reports in one server tick: the first 2 ahead of the server, then + 10 each, at the sprint's speed.
        var perTick = Tuning.SprintSpeedCap / 60f;
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(perTick, MotorKind.Sprint).Outcome);
        // The first puts its own tick at the clock's tolerance ahead of the server's; the second is clamped there too.
        Assert.Equal(MotionOutcome.Taken, bot.Step(3 * perTick, MotorKind.Sprint, ticks: 3, serverTicks: 1).Outcome);
        Assert.Equal(MotionLimit.Speed, bot.Step(10 * perTick, MotorKind.Sprint, ticks: 10, serverTicks: 0).Broken);

        // The same burst during a measured hitch of that length is an honest catch-up.
        var hitched = new MotionBot(Motion());
        hitched.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, hitched.Step(0.1f).Outcome);
        for (var i = 0; i < 10; i++) Assert.Equal(MotionOutcome.Taken, hitched.Step(perTick, MotorKind.Sprint).Outcome);
        hitched.Server += 1;
        hitched.ServerLate(52);
        Assert.Equal(MotionOutcome.Taken, hitched.Step(3 * perTick, MotorKind.Sprint, ticks: 3, serverTicks: 0).Outcome);
        for (var i = 0; i < 5; i++) Assert.Equal(MotionOutcome.Taken, hitched.Step(10 * perTick, MotorKind.Sprint, ticks: 10, serverTicks: 0).Outcome);
    }

    [Fact]
    public void Ticks_the_engine_dropped_let_an_honest_clock_slew_back_without_a_forced_state_but_not_stay_ahead()
    {
        // The server loses 100 ticks; the client's own tick is 100 ahead and holds one tick in four (its slew) until it is back.
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        bot.Own += 100;
        bot.Server += 1;
        bot.ServerLate(0, lost: 100);
        var lead = 100;
        for (var i = 0; i < 600; i++)
        {
            var hold = lead > 0 && i % Tuning.ClockSlewIntervalTicks == 0;
            var result = bot.Step(0.1f, ticks: hold ? 0 : 1, serverTicks: 1);
            bot.ServerLate(0);
            Assert.Equal(MotionOutcome.Taken, result.Outcome);
            if (hold) lead--;
        }
        Assert.Equal(0, motion.BreaksOf(bot.Id));

        // A client that stays ahead breaks the lead limit once the credit faded below its lead.
        var stays = new MotionBot(Motion());
        stays.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, stays.Step(0.1f).Outcome);
        stays.Own += 100;
        stays.Server += 1;
        stays.ServerLate(0, lost: 100);
        MotionResult? broke = null;
        var at = 0;
        for (; at < 600 && broke is null; at++)
        {
            var r = stays.Step(0.1f);
            stays.ServerLate(0);
            if (r.Outcome == MotionOutcome.Forced) broke = r;
        }
        Assert.Equal(MotionLimit.OwnTickLead, broke?.Broken);
        // The credit fades one tick per slew interval from 100: the lead passes the limit (62) once it is under 38, after about 4 x 63 ticks.
        Assert.InRange(at, 240, 270);
    }

    [Fact]
    public void A_backdated_attack_start_counts_its_commitment_and_spacing_from_the_last_report_taken()
    {
        // After walking, an attack start dated 16 ticks back, then a dodge press and start 6 ticks later: committed for 22.
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        var report = bot.Build(0, MotorKind.Attack);
        report = report with { Starts = new ValueList<ReportedStart>([new ReportedStart(bot.Own - 16, StartKind.Attack, "a")]) };
        Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        for (var i = 0; i < 4; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0, MotorKind.Attack, presses: i == 3 ? [CommandKind.Dodge] : null).Outcome);
        Assert.Equal(MotionLimit.Committed, bot.Step(0.2f, MotorKind.Dodge, start: StartKind.Dodge).Broken);

        // The next attack 16 ticks after the backdated start's report is inside its 31-tick spacing.
        var spaced = new MotionBot(Motion(), id: 2);
        spaced.Join();
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, spaced.Step(0.1f).Outcome);
        var first = spaced.Build(0, MotorKind.Attack);
        first = first with { Starts = new ValueList<ReportedStart>([new ReportedStart(spaced.Own - 16, StartKind.Attack, "a")]) };
        Assert.Equal(MotionOutcome.Taken, spaced.Send(first).Outcome);
        for (var i = 0; i < 15; i++) Assert.Equal(MotionOutcome.Taken, spaced.Step(0, MotorKind.Attack).Outcome);
        var second = spaced.Step(0, MotorKind.Attack, start: StartKind.Attack, actionId: "a");
        Assert.True(second.Broken == MotionLimit.AttackTooSoon || second.RefusedStarts.Count == 1, $"second attack: {second.Outcome} {second.Broken}");
    }

    [Fact]
    public void The_meter_reads_a_long_frame_as_ticks_behind_then_counts_them_down_as_they_catch_up()
    {
        var meter = new HitchMeter(maxCatchUpTicks: 120);
        Assert.Equal(default, meter.Tick(0, 0));
        for (var t = 1; t < 10; t++) Assert.Equal(default, meter.Tick(t, At(t)));
        // Tick 10 comes 100 ms late: 6 ticks, caught up back to back at the same moment.
        for (var t = 10; t <= 16; t++) Assert.Equal(new ServerLag(16 - t, 0), meter.Tick(t, At(16)));
        Assert.Equal(new ServerLag(0, 0), meter.Tick(17, At(17)));
        Assert.Equal(0, meter.LostTotal);
    }

    [Fact]
    public void The_meter_counts_ticks_past_the_catch_up_as_lost_once_and_a_jitter_tick_as_nothing()
    {
        var meter = new HitchMeter(maxCatchUpTicks: 8);
        Assert.Equal(default, meter.Tick(0, 0));
        // One second late: the engine runs 8 ticks (this one and 7 more) and drops 53.
        var late = At(61);
        Assert.Equal(new ServerLag(7, 53), meter.Tick(1, late));
        for (var t = 2; t <= 8; t++) Assert.Equal(new ServerLag(8 - t, 0), meter.Tick(t, late));
        Assert.Equal(53, meter.LostTotal);
        // A tick run just before its time (the engine's jitter fix) is no hitch and moves nothing.
        var next = late + (long)TickUsec - 500;
        Assert.Equal(new ServerLag(0, 0), meter.Tick(9, next));
        Assert.Equal(new ServerLag(0, 0), meter.Tick(10, next + (long)TickUsec + 600));
    }
}
