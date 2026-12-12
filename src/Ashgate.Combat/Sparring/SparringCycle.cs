namespace Ashgate.Combat.Sparring;

/// <summary>An enemy attack's warning colour. Orange attacks break guards; red ones can be guarded.</summary>
public enum WarningColour
{
    Red,
    Orange,
}

/// <summary>
/// One swing of the sparring post: its marker shows <see cref="LeadTicks"/>
/// before the first active tick and stays up through the <see cref="ActiveTicks"/>.
/// </summary>
public sealed record SparringSwing(WarningColour Colour, int LeadTicks, int ActiveTicks, int RecoveryTicks)
{
    /// <summary>Orange swings go through a guard.</summary>
    public bool GuardBreak => Colour == WarningColour.Orange;
}

/// <summary>Tunable numbers for a <see cref="SparringCycle"/>. <see cref="Sanitized"/> replaces bad values.</summary>
public sealed record SparringTuning
{
    /// <summary>The lowest minimum lead time data may set: 0.4 s at the 60 Hz physics tick.</summary>
    public const int MinLeadTicksFloor = 24;

    /// <summary>The data minimum: no swing's marker shows for fewer ticks before its active frames.</summary>
    public int MinLeadTicks { get; init; } = MinLeadTicksFloor;

    /// <summary>Ticks without a marker before each swing's warning starts.</summary>
    public int RestTicks { get; init; } = 60;

    /// <summary>Swung in order, then repeated.</summary>
    public IReadOnlyList<SparringSwing> Swings { get; init; } =
    [
        new(WarningColour.Red, 36, 6, 30),
        new(WarningColour.Orange, 48, 6, 30),
    ];

    /// <summary>
    /// Raises a minimum lead below <see cref="MinLeadTicksFloor"/> and any
    /// swing's lead below the minimum, and fixes other bad values, with one problem line each.
    /// </summary>
    public SparringTuning Sanitized(out List<string> problems)
    {
        problems = [];
        var defaults = new SparringTuning();
        var minLead = MinLeadTicks;
        if (minLead < MinLeadTicksFloor)
        {
            problems.Add($"{nameof(MinLeadTicks)} {minLead} is below the floor of {MinLeadTicksFloor} ticks; using {MinLeadTicksFloor}");
            minLead = MinLeadTicksFloor;
        }
        var rest = RestTicks;
        if (rest < 0)
        {
            problems.Add($"{nameof(RestTicks)} {rest} must be 0 or more; using 0");
            rest = 0;
        }
        var source = Swings is { Count: > 0 } ? Swings : defaults.Swings;
        if (Swings is not { Count: > 0 }) problems.Add($"{nameof(Swings)} is empty; using the default swings");
        var swings = new List<SparringSwing>(source.Count);
        for (var i = 0; i < source.Count; i++)
        {
            var swing = source[i];
            if (swing.LeadTicks < minLead)
            {
                problems.Add($"swing {i} ({swing.Colour}) lead {swing.LeadTicks} ticks is below the minimum {minLead}; raised to {minLead}");
                swing = swing with { LeadTicks = minLead };
            }
            if (swing.ActiveTicks < 1)
            {
                problems.Add($"swing {i} ({swing.Colour}) active ticks {swing.ActiveTicks} must be 1 or more; using 1");
                swing = swing with { ActiveTicks = 1 };
            }
            if (swing.RecoveryTicks < 0)
            {
                problems.Add($"swing {i} ({swing.Colour}) recovery ticks {swing.RecoveryTicks} must be 0 or more; using 0");
                swing = swing with { RecoveryTicks = 0 };
            }
            swings.Add(swing);
        }
        return this with { MinLeadTicks = minLead, RestTicks = rest, Swings = swings };
    }
}

public enum SparringPhase
{
    /// <summary>No marker; waiting for the next swing's warning.</summary>
    Rest,

    /// <summary>The marker is up; the swing hasn't started.</summary>
    Warning,

    /// <summary>The swing's active ticks; the marker stays up.</summary>
    Active,

    /// <summary>After the active ticks; no marker.</summary>
    Recovery,
}

/// <summary>
/// The sparring post's swing cycle, engine-free: rest, warning (marker up),
/// active, recovery, then the next swing in <see cref="SparringTuning.Swings"/>.
/// Stepped once per tick of the post's own clock. Give it sanitized tuning.
/// </summary>
public sealed class SparringCycle
{
    public SparringCycle(SparringTuning tuning)
    {
        Tuning = tuning;
        PhaseTicksLeft = tuning.RestTicks;
    }

    public SparringTuning Tuning { get; }

    public SparringPhase Phase { get; private set; } = SparringPhase.Rest;

    /// <summary>Steps left in the current phase.</summary>
    public int PhaseTicksLeft { get; private set; }

    /// <summary>Index into <see cref="SparringTuning.Swings"/> of the swing being warned, swung or recovered from, or coming next.</summary>
    public int SwingIndex { get; private set; }

    public SparringSwing Swing => Tuning.Swings[SwingIndex];

    /// <summary>The marker is up (warning and active phases).</summary>
    public bool MarkerShown => Phase is SparringPhase.Warning or SparringPhase.Active;

    /// <summary>
    /// One tick of the post's clock. Returns true on the tick the swing's
    /// active frames start, when the owner activates its hitbox for
    /// <see cref="SparringSwing.ActiveTicks"/>.
    /// </summary>
    public bool Step()
    {
        if (PhaseTicksLeft > 0) PhaseTicksLeft--;
        while (PhaseTicksLeft == 0)
        {
            switch (Phase)
            {
                case SparringPhase.Rest:
                    Enter(SparringPhase.Warning, Swing.LeadTicks);
                    break;
                case SparringPhase.Warning:
                    Enter(SparringPhase.Active, Swing.ActiveTicks);
                    return true;
                case SparringPhase.Active:
                    Enter(SparringPhase.Recovery, Swing.RecoveryTicks);
                    break;
                case SparringPhase.Recovery:
                    SwingIndex = (SwingIndex + 1) % Tuning.Swings.Count;
                    Enter(SparringPhase.Rest, Tuning.RestTicks);
                    break;
            }
        }
        return false;
    }

    /// <summary>
    /// Drops the next swing (or the one being warned or swung) and starts a
    /// fresh rest before the one after it. Called when the post is staggered.
    /// </summary>
    public void SkipSwing()
    {
        var skip = Phase == SparringPhase.Recovery ? 2 : 1;
        SwingIndex = (SwingIndex + skip) % Tuning.Swings.Count;
        Enter(SparringPhase.Rest, Tuning.RestTicks);
    }

    /// <summary>
    /// Starts over with a full rest before the swing that hasn't finished
    /// (warned or swung ones are swung again, with their full lead). Called when
    /// the cycle is switched off or on, so a marker never comes back mid-warning.
    /// </summary>
    public void Restart()
    {
        if (Phase == SparringPhase.Recovery) SwingIndex = (SwingIndex + 1) % Tuning.Swings.Count;
        Enter(SparringPhase.Rest, Tuning.RestTicks);
    }

    private void Enter(SparringPhase phase, int ticks)
    {
        Phase = phase;
        PhaseTicksLeft = ticks;
    }
}
