namespace Ashgate.Online.Parties;

/// <summary>Party tunables (data). <see cref="Sanitized"/> replaces a value out of range with its fallback.</summary>
public sealed record PartyLimits
{
    public const int DefaultMaxMembers = 4;
    /// <summary>The wire format's member list holds at most this many.</summary>
    public const int MaxMaxMembers = 8;
    /// <summary>60 s at 60 ticks per second (estimate).</summary>
    public const int DefaultInviteExpiryTicks = 3600;
    public const int MaxInviteExpiryTicks = 60 * 60 * 10;
    /// <summary>10 s at 60 ticks per second.</summary>
    public const int DefaultReadyCheckCooldownTicks = 600;
    public const int MaxReadyCheckCooldownTicks = 60 * 60 * 10;
    /// <summary>30 s at 60 ticks per second (estimate).</summary>
    public const int DefaultReinviteCooldownTicks = 1800;
    public const int MaxReinviteCooldownTicks = 60 * 60 * 10;
    public const int DefaultMaxPendingInvites = 8;
    public const int MaxMaxPendingInvites = 64;

    /// <summary>Members a party holds at most, the leader included; at least 2.</summary>
    public int MaxMembers { get; init; } = DefaultMaxMembers;

    /// <summary>Ticks an invite can be accepted after it reached the invited player.</summary>
    public int InviteExpiryTicks { get; init; } = DefaultInviteExpiryTicks;

    /// <summary>Ticks after a party opened a ready check before it may open the next one.</summary>
    public int ReadyCheckCooldownTicks { get; init; } = DefaultReadyCheckCooldownTicks;

    /// <summary>Ticks after an invite was declined or ran out before the same player may invite the same player again.</summary>
    public int ReinviteCooldownTicks { get; init; } = DefaultReinviteCooldownTicks;

    /// <summary>Invites one player may have pending at once, counted apart for those sent and those received.</summary>
    public int MaxPendingInvites { get; init; } = DefaultMaxPendingInvites;

    public PartyLimits Sanitized() => new()
    {
        MaxMembers = MaxMembers < 2 ? DefaultMaxMembers : Math.Min(MaxMembers, MaxMaxMembers),
        InviteExpiryTicks = Clamp(InviteExpiryTicks, DefaultInviteExpiryTicks, MaxInviteExpiryTicks),
        ReadyCheckCooldownTicks = Clamp(ReadyCheckCooldownTicks, DefaultReadyCheckCooldownTicks, MaxReadyCheckCooldownTicks),
        ReinviteCooldownTicks = Clamp(ReinviteCooldownTicks, DefaultReinviteCooldownTicks, MaxReinviteCooldownTicks),
        MaxPendingInvites = Clamp(MaxPendingInvites, DefaultMaxPendingInvites, MaxMaxPendingInvites),
    };

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
