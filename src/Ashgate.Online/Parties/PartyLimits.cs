using Ashgate.Combat.Players;

namespace Ashgate.Online.Parties;

/// <summary>Party tunables (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record PartyLimits
{
    public const int DefaultMaxMembers = 4;
    /// <summary>The wire format's member list holds at most this many.</summary>
    public const int MaxMaxMembers = 8;
    /// <summary>60 s (estimate).</summary>
    public const int DefaultInviteExpiryTicks = 60 * MpTuning.TicksPerSecond;
    public const int MaxInviteExpiryTicks = 10 * 60 * MpTuning.TicksPerSecond;
    /// <summary>10 s.</summary>
    public const int DefaultReadyCheckCooldownTicks = 10 * MpTuning.TicksPerSecond;
    public const int MaxReadyCheckCooldownTicks = 10 * 60 * MpTuning.TicksPerSecond;
    /// <summary>30 s (estimate).</summary>
    public const int DefaultReinviteCooldownTicks = 30 * MpTuning.TicksPerSecond;
    public const int MaxReinviteCooldownTicks = 10 * 60 * MpTuning.TicksPerSecond;
    public const int DefaultMaxPendingInvites = 8;
    public const int MaxMaxPendingInvites = 64;
    /// <summary>10 commands a second (estimate).</summary>
    public const int DefaultCommandBudget = 10;
    public const int MaxCommandBudget = 600;
    public const int DefaultCommandBudgetTicks = MpTuning.TicksPerSecond;
    public const int MaxCommandBudgetTicks = 60 * MpTuning.TicksPerSecond;
    /// <summary>5 s (estimate, plan assumption 6).</summary>
    public const int DefaultStartCountdownTicks = 5 * MpTuning.TicksPerSecond;
    public const int MaxStartCountdownTicks = 60 * MpTuning.TicksPerSecond;
    /// <summary>15 s (<c>SaveSettleSeconds</c>, estimate, plan assumption 6).</summary>
    public const int DefaultStartSettleTicks = 15 * MpTuning.TicksPerSecond;
    public const int MaxStartSettleTicks = 5 * 60 * MpTuning.TicksPerSecond;
    /// <summary>60 s (estimate): a dungeon process's start timeout (30 s) plus the members' last town saves (15 s), with room.</summary>
    public const int DefaultStartHandOffTicks = 60 * MpTuning.TicksPerSecond;
    public const int MaxStartHandOffTicks = 10 * 60 * MpTuning.TicksPerSecond;

    /// <summary>Members a party holds at most, the leader included; at least 2.</summary>
    public int MaxMembers { get; init; } = DefaultMaxMembers;

    /// <summary>Ticks an invite can be accepted after it reached the invited player.</summary>
    public int InviteExpiryTicks { get; init; } = DefaultInviteExpiryTicks;

    /// <summary>Ticks after a party opened a ready check before it may open the next one.</summary>
    public int ReadyCheckCooldownTicks { get; init; } = DefaultReadyCheckCooldownTicks;

    /// <summary>
    /// Ticks before the same player may invite the same player again after an invite was declined, ran out or was cancelled by
    /// the inviter (a leave, removal, disconnect, window end or joining another party), and before any member of a party may
    /// invite back a player the leader removed.
    /// </summary>
    public int ReinviteCooldownTicks { get; init; } = DefaultReinviteCooldownTicks;

    /// <summary>Invites one player may have pending at once, counted apart for those sent and those received.</summary>
    public int MaxPendingInvites { get; init; } = DefaultMaxPendingInvites;

    /// <summary>Party commands one player may send per <see cref="CommandBudgetTicks"/>; the rest are refused.</summary>
    public int CommandBudget { get; init; } = DefaultCommandBudget;

    /// <summary>The length of one command budget window.</summary>
    public int CommandBudgetTicks { get; init; } = DefaultCommandBudgetTicks;

    /// <summary>Ticks from everyone ready to the launch (the countdown the members see).</summary>
    public int StartCountdownTicks { get; init; } = DefaultStartCountdownTicks;

    /// <summary>Ticks the launch waits for every member's save to settle before it cancels the start.</summary>
    public int StartSettleTicks { get; init; } = DefaultStartSettleTicks;

    /// <summary>Ticks a start handed on to the dungeon (its saves settled) has to be handed off before it is cancelled, so nobody stays frozen.</summary>
    public int StartHandOffTicks { get; init; } = DefaultStartHandOffTicks;

    public PartyLimits Sanitized() => new()
    {
        MaxMembers = MaxMembers < 2 ? DefaultMaxMembers : Math.Min(MaxMembers, MaxMaxMembers),
        InviteExpiryTicks = Clamp(InviteExpiryTicks, DefaultInviteExpiryTicks, MaxInviteExpiryTicks),
        ReadyCheckCooldownTicks = Clamp(ReadyCheckCooldownTicks, DefaultReadyCheckCooldownTicks, MaxReadyCheckCooldownTicks),
        ReinviteCooldownTicks = Clamp(ReinviteCooldownTicks, DefaultReinviteCooldownTicks, MaxReinviteCooldownTicks),
        MaxPendingInvites = Clamp(MaxPendingInvites, DefaultMaxPendingInvites, MaxMaxPendingInvites),
        CommandBudget = Clamp(CommandBudget, DefaultCommandBudget, MaxCommandBudget),
        CommandBudgetTicks = Clamp(CommandBudgetTicks, DefaultCommandBudgetTicks, MaxCommandBudgetTicks),
        StartCountdownTicks = Clamp(StartCountdownTicks, DefaultStartCountdownTicks, MaxStartCountdownTicks),
        StartSettleTicks = Clamp(StartSettleTicks, DefaultStartSettleTicks, MaxStartSettleTicks),
        StartHandOffTicks = Clamp(StartHandOffTicks, DefaultStartHandOffTicks, MaxStartHandOffTicks),
    };

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
