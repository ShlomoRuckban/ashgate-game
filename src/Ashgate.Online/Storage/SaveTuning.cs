namespace Ashgate.Online.Storage;

/// <summary>
/// The save queue's timing, the town's wait between item id start reads and how often requests' changes are saved (the server's configuration, with these defaults). <see cref="Sanitized"/>
/// replaces a value out of range with its fallback. Ticks are the server's physics ticks, 60 per second.
/// </summary>
public sealed record SaveTuning
{
    /// <summary>1 s (estimate): the wait before the first resend; each later one doubles it.</summary>
    public const int DefaultFirstResendDelayTicks = 60;
    /// <summary>30 s (estimate): the longest wait between resends.</summary>
    public const int DefaultMaxResendDelayTicks = 30 * 60;
    /// <summary>Tries of one write (or of the read that settles it) before an alert says it is still unsettled (estimate).</summary>
    public const int DefaultAlertAfterTries = 5;
    /// <summary>30 s (estimate): how long a stopping server waits for its queues to settle.</summary>
    public const int DefaultShutdownTimeoutTicks = 30 * 60;
    /// <summary>5 s (estimate): the town's wait before the next item id start read after a failed one.</summary>
    public const int DefaultIdStartRetryTicks = 5 * 60;
    /// <summary>5 s (estimate, plan assumption 4): a character changed by requests is saved at most once per this many ticks.</summary>
    public const int DefaultChangeSaveIntervalTicks = 5 * 60;
    public const int MaxDelayTicks = 10 * 60 * 60;
    public const int MaxTries = 1000;

    public int FirstResendDelayTicks { get; init; } = DefaultFirstResendDelayTicks;

    public int MaxResendDelayTicks { get; init; } = DefaultMaxResendDelayTicks;

    public int AlertAfterTries { get; init; } = DefaultAlertAfterTries;

    public int ShutdownTimeoutTicks { get; init; } = DefaultShutdownTimeoutTicks;

    public int IdStartRetryTicks { get; init; } = DefaultIdStartRetryTicks;

    public int ChangeSaveIntervalTicks { get; init; } = DefaultChangeSaveIntervalTicks;

    public SaveTuning Sanitized()
    {
        var first = Clamp(FirstResendDelayTicks, DefaultFirstResendDelayTicks, MaxDelayTicks);
        return new()
        {
            FirstResendDelayTicks = first,
            MaxResendDelayTicks = Math.Max(first, Clamp(MaxResendDelayTicks, DefaultMaxResendDelayTicks, MaxDelayTicks)),
            AlertAfterTries = Clamp(AlertAfterTries, DefaultAlertAfterTries, MaxTries),
            ShutdownTimeoutTicks = Clamp(ShutdownTimeoutTicks, DefaultShutdownTimeoutTicks, MaxDelayTicks),
            IdStartRetryTicks = Clamp(IdStartRetryTicks, DefaultIdStartRetryTicks, MaxDelayTicks),
            ChangeSaveIntervalTicks = Clamp(ChangeSaveIntervalTicks, DefaultChangeSaveIntervalTicks, MaxDelayTicks),
        };
    }

    /// <summary>The wait before the resend after <paramref name="failedTries"/> failed tries (1: the first resend).</summary>
    public int ResendDelayTicks(int failedTries)
    {
        long delay = FirstResendDelayTicks;
        for (var i = 1; i < failedTries && delay < MaxResendDelayTicks; i++) delay *= 2;
        return (int)Math.Min(delay, MaxResendDelayTicks);
    }

    private static int Clamp(int value, int fallback, int max) => value < 1 ? fallback : Math.Min(value, max);
}
