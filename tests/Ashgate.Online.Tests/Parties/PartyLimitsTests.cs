using Ashgate.Online.Parties;

namespace Ashgate.Online.Tests.Parties;

public class PartyLimitsTests
{
    [Fact]
    public void The_defaults_are_four_members_60_s_invites_a_10_s_check_cooldown_and_a_30_s_reinvite_cooldown()
    {
        var limits = new PartyLimits().Sanitized();
        Assert.Equal(4, limits.MaxMembers);
        Assert.Equal(60 * 60, limits.InviteExpiryTicks);
        Assert.Equal(10 * 60, limits.ReadyCheckCooldownTicks);
        Assert.Equal(30 * 60, limits.ReinviteCooldownTicks);
        Assert.Equal(8, limits.MaxPendingInvites);
        Assert.Equal(10, limits.CommandBudget);
        Assert.Equal(60, limits.CommandBudgetTicks);
    }

    [Fact]
    public void Values_out_of_range_fall_back_or_are_capped()
    {
        var low = new PartyLimits { MaxMembers = 1, InviteExpiryTicks = 0, ReadyCheckCooldownTicks = -5, ReinviteCooldownTicks = 0, MaxPendingInvites = 0, CommandBudget = 0, CommandBudgetTicks = -1 }.Sanitized();
        Assert.Equal(new PartyLimits(), low);

        var high = new PartyLimits { MaxMembers = 99, InviteExpiryTicks = int.MaxValue, ReadyCheckCooldownTicks = int.MaxValue, ReinviteCooldownTicks = int.MaxValue, MaxPendingInvites = 1000, CommandBudget = int.MaxValue, CommandBudgetTicks = int.MaxValue }.Sanitized();
        Assert.Equal(PartyLimits.MaxMaxMembers, high.MaxMembers);
        Assert.Equal(PartyLimits.MaxInviteExpiryTicks, high.InviteExpiryTicks);
        Assert.Equal(PartyLimits.MaxReadyCheckCooldownTicks, high.ReadyCheckCooldownTicks);
        Assert.Equal(PartyLimits.MaxReinviteCooldownTicks, high.ReinviteCooldownTicks);
        Assert.Equal(PartyLimits.MaxMaxPendingInvites, high.MaxPendingInvites);
        Assert.Equal(PartyLimits.MaxCommandBudget, high.CommandBudget);
        Assert.Equal(PartyLimits.MaxCommandBudgetTicks, high.CommandBudgetTicks);

        Assert.Equal(2, new PartyLimits { MaxMembers = 2 }.Sanitized().MaxMembers);
    }

    [Fact]
    public void The_registry_uses_sanitized_limits()
    {
        var parties = new PartyRegistry(new PartyLimits { MaxMembers = 0 });
        Assert.Equal(PartyLimits.DefaultMaxMembers, parties.Limits.MaxMembers);
    }
}
