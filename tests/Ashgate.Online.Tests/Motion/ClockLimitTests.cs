using Ashgate.Combat.Movement;
using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

/// <summary>The own-tick limits, stalls and the measured round trip in <see cref="DungeonMotion"/>.</summary>
public class ClockLimitTests
{
    private static readonly MotionTuning Tuning = new();

    private readonly List<string> _log = [];

    private DungeonMotion Motion() => new(Tuning, new DodgeTuning(), _ => null, _log.Add);

    private MotionBot Walked(DungeonMotion motion, int delay = 0)
    {
        var bot = new MotionBot(motion);
        bot.Join();
        bot.Own -= delay;
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        return bot;
    }

    [Fact]
    public void A_first_report_set_further_ahead_than_the_bank_and_tolerance_breaks_the_own_tick_lead_limit()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        bot.Own += Tuning.ClockBankTicks + Tuning.OwnTickToleranceTicks + 1;
        var result = bot.Step(0.1f, ticks: 30);
        Assert.Equal(MotionLimit.OwnTickLead, result.Broken);
        Assert.Contains(_log, l => l.Contains($"{DungeonMotion.ForcedLine}: OwnTickLead"));
    }

    [Fact]
    public void A_lead_within_the_bank_is_only_clamped_and_one_past_it_breaks_even_at_an_honest_rate()
    {
        var motion = Motion();
        var bot = new MotionBot(motion);
        bot.Join();
        bot.Own += Tuning.ClockBankTicks + Tuning.OwnTickToleranceTicks;
        for (var i = 0; i < 120; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        Assert.True(motion.ClampsOf(bot.Id) > 0);
        // One own tick more than the server once: the lead it keeps from then on is past the limit.
        var over = bot.Step(0.1f, serverTicks: 0);
        Assert.Equal(MotionLimit.OwnTickLead, over.Broken);
        bot.Apply(over.Forced!);
        Assert.Equal(MotionLimit.OwnTickLead, bot.Step(0).Broken);
    }

    [Fact]
    public void A_clock_that_runs_fast_is_forced_by_the_time_its_lead_passes_the_bank()
    {
        var motion = Motion();
        var bot = Walked(motion);
        MotionResult? result = null;
        var serverTicks = 0;
        for (var i = 0; i < 6000 && result is not { Outcome: MotionOutcome.Forced }; i++)
        {
            // 21 own ticks every 20 server ticks: 5% fast, the rate limit's own figure, which the bank alone would never stop.
            var advance = i % 21 == 20 ? 0 : 1;
            serverTicks += advance;
            result = bot.Step(0.1f, serverTicks: advance);
        }
        Assert.Equal(MotionLimit.OwnTickLead, result!.Broken);
        Assert.InRange(serverTicks, 20 * (Tuning.ClockBankTicks + Tuning.OwnTickToleranceTicks), 20 * (Tuning.ClockBankTicks + Tuning.OwnTickToleranceTicks + 2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void A_30_tick_stall_recovers_within_the_stall_recovery_ticks_with_no_forced_state(int delay)
    {
        var motion = Motion();
        var bot = Walked(motion, delay);
        var held = new List<PlayerReportMessage>();
        for (var i = 0; i < 30; i++) held.Add(bot.Build(0.1f));
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        var ticks = 0;
        while (motion.LastStallRecoveryOf(bot.Id) is null && ticks++ < 60) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        Assert.Equal(1, motion.StallsOf(bot.Id));
        Assert.InRange(motion.LastStallRecoveryOf(bot.Id)!.Value, 0, Tuning.StallRecoveryTicks);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void The_clock_bank_is_the_longest_supported_stall()
    {
        var within = Motion();
        var bot = Walked(within);
        var held = new List<PlayerReportMessage>();
        for (var i = 0; i < Tuning.ClockBankTicks - 5; i++) held.Add(bot.Build(0.1f));
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);

        var past = Motion();
        var late = Walked(past);
        var longer = new List<PlayerReportMessage>();
        for (var i = 0; i < Tuning.ClockBankTicks + 15; i++) longer.Add(late.Build(0.1f));
        Assert.Equal(MotionLimit.OwnTickRate, longer.Select(late.Send).First(r => r.Outcome == MotionOutcome.Forced).Broken);
    }

    [Fact]
    public void A_server_hitch_spends_none_of_the_clock_bank_so_two_in_a_few_seconds_are_never_forced()
    {
        // The server's tick stops for the hitch; the reports that arrived meanwhile are handled on its first tick after, and the
        // ticks it missed then run back to back with nothing to handle.
        const int hitch = 45;
        var motion = Motion();
        var bot = Walked(motion);
        for (var round = 0; round < 2; round++)
        {
            var held = new List<PlayerReportMessage>();
            for (var i = 0; i < hitch; i++) held.Add(bot.Build(0.1f, serverTicks: 0));
            bot.Server++;
            bot.ServerLate(hitch - 1);
            foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
            bot.Server += hitch - 1;
            bot.ServerLate(0);
            for (var i = 0; i < 180; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        }
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void Acknowledging_a_forced_state_late_while_reporting_is_no_stall()
    {
        var motion = Motion();
        var bot = Walked(motion);
        var forced = bot.Step(20).Forced!;
        // The client keeps reporting, naming no forced state, for longer than the view-lag cap, then applies it.
        for (var i = 0; i < Tuning.ViewLagCapTicks + 20; i++) Assert.Equal(MotionOutcome.StaleForced, bot.Step(0).Outcome);
        bot.Apply(forced);
        Assert.Equal(MotionOutcome.Taken, bot.Step(0).Outcome);
        Assert.Equal(0, motion.StallsOf(bot.Id));
    }

    [Fact]
    public void The_measured_round_trip_is_twice_a_current_report_s_age_on_arrival_never_under_twice_the_least_one_way_delay()
    {
        var motion = Motion();
        var late = Walked(motion, delay: 3);
        var quick = new MotionBot(motion, id: 2);
        quick.Join();
        for (var i = 0; i < 60; i++) quick.Step(0.1f);
        Assert.Equal(6, motion.MeasuredRoundTripOf(late.Id));
        Assert.Equal(2 * Tuning.MinOneWayDelayTicks, motion.MeasuredRoundTripOf(quick.Id));
        Assert.Equal(Tuning.ViewLagCapTicks, motion.RoundTripOf(late.Id));
        motion.ApplyMeasuredRoundTrips();
        Assert.Equal(6, motion.RoundTripOf(late.Id));
        // A forced state's cancel window is that round trip.
        var forced = late.Step(20).Forced!;
        Assert.Equal(forced.ServerTick - 6, forced.CancelFromTick);
    }

    [Fact]
    public void A_client_frame_stall_s_reports_behind_the_cap_then_its_own_tick_s_catch_up_break_nothing()
    {
        var motion = Motion();
        var bot = Walked(motion);
        // The client's frame stalls for 30 ticks: it sends nothing, and its own tick comes back 30 behind the server's.
        bot.Server += 30;
        for (var i = 0; i < 4; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        Assert.Equal(1, motion.StallsOf(bot.Id));
        Assert.Null(motion.LastStallRecoveryOf(bot.Id));
        // Its resync pong came back: the own tick jumps 30 on (the client moved one tick's worth).
        Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f, ticks: 31, serverTicks: 1).Outcome);
        Assert.Equal(4, motion.LastStallRecoveryOf(bot.Id));
        for (var i = 0; i < 60; i++) Assert.Equal(MotionOutcome.Taken, bot.Step(0.1f).Outcome);
        Assert.Equal(0, motion.BreaksOf(bot.Id));
    }

    [Fact]
    public void A_stall_s_held_burst_measures_the_round_trip_by_its_newest_report_only()
    {
        var motion = Motion();
        var bot = Walked(motion, delay: 3);
        Assert.Equal(6, motion.MeasuredRoundTripOf(bot.Id));
        var held = new List<PlayerReportMessage>();
        for (var i = 0; i < 30; i++) held.Add(bot.Build(0.1f));
        foreach (var report in held) Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.Equal(1, motion.StallsOf(bot.Id));
        Assert.Equal(6, motion.MeasuredRoundTripOf(bot.Id));
    }

    [Fact]
    public void An_apply_tick_claimed_on_the_forced_state_s_send_tick_counts_from_a_tick_later()
    {
        // A modified client naming the send tick as its apply tick would keep half a round trip of starts through the correction.
        var motion = Motion();
        var bot = Walked(motion);
        var forced = bot.Step(20).Forced!;
        bot.Apply(forced);
        var report = bot.Build(0) with { AppliedTick = forced.ServerTick };
        Assert.Equal(MotionOutcome.Taken, bot.Send(report).Outcome);
        Assert.True(Tuning.MinOneWayDelayTicks >= 1);
        Assert.Equal(forced.ServerTick + 1, motion.ForcedOf(bot.Id)!.AcknowledgedTick);
    }

    [Fact]
    public void A_rejoining_client_whose_own_ticks_are_behind_the_old_one_s_starts_a_fresh_history()
    {
        var motion = Motion();
        var bot = Walked(motion);
        // Its own ticks are 12 behind the server's, within the view-lag cap, and below the old client's newest.
        var fresh = new MotionBot(motion) { Server = bot.Server + 2, Own = bot.Own - 10, X = bot.X };
        fresh.Join();
        Assert.Equal(MotionOutcome.Taken, fresh.Step(0).Outcome);
        Assert.Equal(fresh.Own, motion.HistoryOf(fresh.Id)!.Newest!.Value.OwnTick);
        Assert.Equal(1, motion.HistoryOf(fresh.Id)!.Count);
        Assert.Null(motion.HistoryOf(fresh.Id)!.ForgottenThrough);
    }
}
