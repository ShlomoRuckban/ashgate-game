using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;

namespace Ashgate.Combat.Telegraphs;

/// <summary>
/// One red or orange floor zone, as data: its shape, its colour, the warning it shows
/// (<see cref="LeadTicks"/>) before its first active tick, and how long it hits (<see cref="ActiveTicks"/>).
/// Orange zones break guards. <see cref="Sanitized"/> raises leads below their colour's minimum.
/// </summary>
public sealed record TelegraphZone(ZoneShape Shape, WarningColour Colour, int LeadTicks, int ActiveTicks)
{
    /// <summary>The shortest red warning: the 0.4 s floor at the 60 Hz physics tick.</summary>
    public const int MinRedLeadTicks = SparringTuning.MinLeadTicksFloor;

    /// <summary>The shortest orange warning (0.6 s): an orange zone can't be guarded, so it gets longer to read.</summary>
    public const int MinOrangeLeadTicks = 36;

    /// <summary>Orange zones go through a guard.</summary>
    public bool GuardBreak => Colour == WarningColour.Orange;

    /// <summary>The shortest lead allowed for <paramref name="colour"/>.</summary>
    public static int MinLeadTicks(WarningColour colour) => colour == WarningColour.Orange ? MinOrangeLeadTicks : MinRedLeadTicks;

    /// <summary>
    /// A copy with bad values fixed, one problem line each: the shape's (<see cref="ZoneShape.Sanitized"/>),
    /// an unknown colour (red), a lead below its colour's minimum (raised to it), and fewer than 1 active tick (1).
    /// </summary>
    public TelegraphZone Sanitized(out List<string> problems)
    {
        var shape = (Shape ?? ZoneShape.Circle(0f)).Sanitized(out problems);
        if (Shape is null) problems.Add($"{nameof(Shape)} is missing; using a circle of radius 0");
        var colour = Colour;
        if (!Enum.IsDefined(colour))
        {
            problems.Add($"{nameof(Colour)} {(int)colour} is unknown; using {WarningColour.Red}");
            colour = WarningColour.Red;
        }
        var minLead = MinLeadTicks(colour);
        var lead = LeadTicks;
        if (lead < minLead)
        {
            problems.Add($"{colour} zone lead {lead} ticks is below the minimum {minLead}; raised to {minLead}");
            lead = minLead;
        }
        var active = ActiveTicks;
        if (active < 1)
        {
            problems.Add($"{nameof(ActiveTicks)} {active} must be 1 or more; using 1");
            active = 1;
        }
        return this with { Shape = shape, Colour = colour, LeadTicks = lead, ActiveTicks = active };
    }
}

public enum TelegraphPhase
{
    /// <summary>The zone shows and fills; it doesn't hit yet.</summary>
    Lead,

    /// <summary>The zone hits whoever it contains.</summary>
    Active,

    /// <summary>Over: the zone is gone.</summary>
    Done,
}

/// <summary>
/// One zone from the start of its warning to its end, engine-free. The anchor and the zone lock when it
/// is created (the lead's first tick): <see cref="Zone"/> never moves afterwards, whatever the anchor does.
/// Stepped once per tick of the caster's clock. Give it a sanitized <see cref="TelegraphZone"/>.
/// </summary>
public sealed class TelegraphRun
{
    public TelegraphRun(TelegraphZone data, BodyPose anchor)
    {
        Data = data;
        Zone = PlacedZone.At(data.Shape, anchor);
    }

    public TelegraphZone Data { get; }

    public PlacedZone Zone { get; }

    /// <summary>Steps taken since the lead started.</summary>
    public int Elapsed { get; private set; }

    public TelegraphPhase Phase =>
        Elapsed < Data.LeadTicks ? TelegraphPhase.Lead
        : Elapsed < Data.LeadTicks + Data.ActiveTicks ? TelegraphPhase.Active
        : TelegraphPhase.Done;

    public bool IsActive => Phase == TelegraphPhase.Active;

    /// <summary>How far the fill has grown toward the zone's edge: 0 when the lead starts, 1 from the first active tick.</summary>
    public float Fill => Data.LeadTicks <= 0 ? 1f : MathF.Min((float)Elapsed / Data.LeadTicks, 1f);

    /// <summary>One tick of the caster's clock. Returns true on the zone's first active tick.</summary>
    public bool Step()
    {
        if (Phase == TelegraphPhase.Done) return false;
        Elapsed++;
        return Elapsed == Data.LeadTicks;
    }
}
