using Ashgate.Online.Motion;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Motion;

public class MotionTuningTests
{
    [Fact]
    public void The_defaults_are_the_plan_numbers_and_need_no_fix()
    {
        var t = new MotionTuning();
        Assert.Equal(t, t.Sanitized(out var problems));
        Assert.Empty(problems);
        Assert.Equal(17, t.ViewLagCapTicks);
        Assert.Equal(2, t.OwnTickToleranceTicks);
        Assert.Equal(4, t.RedundantInputFrames);
        Assert.Equal(t.ViewLagCapTicks + 2, t.ForcedAckLimitTicks);
        Assert.Equal(5, t.ForcedResendCap);
        // The history covers the hold (the view-lag cap) for every reader.
        Assert.True(t.HistoryTicks > t.ViewLagCapTicks);
        // A 30-tick stall's held reports fit in the clock bank.
        Assert.True(t.ClockBankTicks >= 30 * t.ClockRateLimit);
    }

    [Fact]
    public void Values_out_of_range_go_back_to_their_defaults_one_line_each()
    {
        var d = new MotionTuning();
        var bad = new MotionTuning
        {
            ViewLagCapTicks = 0,
            RedundantInputFrames = PlayerReportMessage.MaxFrames + 1,
            ClockSmoothing = 0,
            ClockRateLimit = 3,
            SprintSpeedCap = float.NaN,
            SpeedSlack = 0.5f,
            ForcedResendCap = -1,
            HistoryTicks = 0,
        };
        var fixedUp = bad.Sanitized(out var problems);
        Assert.Equal(8, problems.Count);
        Assert.Equal(d, fixedUp);
    }

    [Fact]
    public void The_acknowledgement_limit_and_the_history_follow_a_longer_view_lag_cap()
    {
        var fixedUp = new MotionTuning { ViewLagCapTicks = 30, ForcedAckLimitTicks = 19, HistoryTicks = 25 }.Sanitized(out var problems);
        Assert.Equal(32, fixedUp.ForcedAckLimitTicks);
        Assert.Equal(30, fixedUp.HistoryTicks);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.StartsWith(nameof(MotionTuning.ForcedAckLimitTicks), StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith(nameof(MotionTuning.HistoryTicks), StringComparison.Ordinal));
        // At or above them, nothing changes.
        var fine = new MotionTuning { ViewLagCapTicks = 30, ForcedAckLimitTicks = 40, HistoryTicks = 30 };
        Assert.Equal(fine, fine.Sanitized(out var none));
        Assert.Empty(none);
    }

    [Fact]
    public void Each_motor_state_has_its_own_cap()
    {
        var t = new MotionTuning();
        Assert.Equal(t.WalkSpeedCap, t.CapOf(MotorKind.Walk));
        Assert.Equal(t.SprintSpeedCap, t.CapOf(MotorKind.Sprint));
        Assert.Equal(t.AirSpeedCap, t.CapOf(MotorKind.Air));
        Assert.Equal(t.DodgeSpeedCap, t.CapOf(MotorKind.Dodge));
        Assert.Equal(t.AttackSpeedCap, t.CapOf(MotorKind.Attack));
        Assert.Equal(t.ChargeRunSpeedCap, t.CapOf(MotorKind.ChargeRun));
        Assert.Equal(t.LaunchSpeedCap, t.CapOf(MotorKind.Launch));
        Assert.Equal(t.HoverSpeedCap, t.CapOf(MotorKind.Hover));
        Assert.Equal(t.KnockbackSpeedCap, t.CapOf(MotorKind.Knockback));
        Assert.Equal(t.OtherSpeedCap, t.CapOf(MotorKind.Other));
    }
}
