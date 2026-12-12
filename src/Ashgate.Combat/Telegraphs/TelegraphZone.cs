using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;

namespace Ashgate.Combat.Telegraphs;

/// <summary>
/// One red or orange floor zone, as data: its shape, its colour, the warning it shows
/// (<see cref="LeadTicks"/>) before its first active tick, and how long it hits (<see cref="ActiveTicks"/>).
/// Orange zones break guards; the colour is the only source of that (<see cref="HitSpec"/>).
/// A <see cref="WarningOnly"/> zone draws but never hits (a projectile's line, where the projectile hits).
/// An <see cref="OpenEnded"/> zone stays active until it is told to end (<see cref="TelegraphRun.End"/>),
/// and its <see cref="ActiveTicks"/> are ignored. <see cref="Sanitized"/> raises leads below their colour's minimum.
/// </summary>
public sealed record TelegraphZone(ZoneShape Shape, WarningColour Colour, int LeadTicks, int ActiveTicks)
{
    /// <summary>The shortest red warning: the 0.4 s floor at the 60 Hz physics tick.</summary>
    public const int MinRedLeadTicks = SparringTuning.MinLeadTicksFloor;

    /// <summary>The shortest orange warning (0.6 s): an orange zone can't be guarded, so it gets longer to read.</summary>
    public const int MinOrangeLeadTicks = 36;

    /// <summary>The longest lead or active time data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = 3600;

    public bool WarningOnly { get; init; }

    public bool OpenEnded { get; init; }

    /// <summary>
    /// While active, a new activation every this many world ticks, so a target still inside is hit again (a pool
    /// that stays up). 0: one activation for the whole active time, so each target is hit at most once.
    /// </summary>
    public int RehitTicks { get; init; }

    /// <summary>Orange zones go through a guard.</summary>
    public bool GuardBreak => Colour == WarningColour.Orange;

    /// <summary>The shortest lead allowed for <paramref name="colour"/>.</summary>
    public static int MinLeadTicks(WarningColour colour) => colour == WarningColour.Orange ? MinOrangeLeadTicks : MinRedLeadTicks;

    /// <summary>
    /// The attack spec this zone hits with: <paramref name="spec"/> with its guard break taken from the zone's
    /// colour and its guard source set to the caster, so an orange zone always breaks guards and a red one never
    /// does. Each of those it had to change adds a problem line. It also never freezes the caster
    /// (<see cref="AttackSpec.FreezesAttacker"/> false, without a problem line): a zone isn't the caster's swing.
    /// </summary>
    public AttackSpec HitSpec(AttackSpec spec, out List<string> problems)
    {
        problems = [];
        if (spec.GuardBreak != GuardBreak)
            problems.Add($"attack {spec.Id} {nameof(AttackSpec.GuardBreak)} {spec.GuardBreak} disagrees with its {Colour} zone; using {GuardBreak}");
        if (spec.Source != GuardSource.Caster)
            problems.Add($"attack {spec.Id} {nameof(AttackSpec.Source)} {spec.Source} on a zone; zones measure from the caster");
        return spec with { GuardBreak = GuardBreak, Source = GuardSource.Caster, FreezesAttacker = false };
    }

    /// <summary>
    /// A copy with bad values fixed, one problem line each: the shape's (<see cref="ZoneShape.Sanitized"/>; a
    /// missing shape becomes an empty circle), an unknown colour (orange, the safer failure: it can't be guarded and
    /// warns longer), a lead below its colour's minimum (raised to it), and a lead or active time outside its range (up to <see cref="MaxTicks"/>; at least 1 active tick).
    /// </summary>
    public TelegraphZone Sanitized(out List<string> problems)
    {
        var shape = (Shape ?? ZoneShape.Circle(0f)).Sanitized(out problems);
        if (Shape is null) problems.Add($"{nameof(Shape)} is missing; using an empty circle");
        var colour = Colour;
        if (!Enum.IsDefined(colour))
        {
            problems.Add($"{nameof(Colour)} {(int)colour} is unknown; using {WarningColour.Orange}");
            colour = WarningColour.Orange;
        }
        var minLead = MinLeadTicks(colour);
        var lead = LeadTicks;
        if (lead < minLead)
        {
            problems.Add($"{colour} zone lead {lead} ticks is below the minimum {minLead}; raised to {minLead}");
            lead = minLead;
        }
        else if (lead > MaxTicks)
        {
            problems.Add($"{colour} zone lead {lead} ticks is above the maximum {MaxTicks}; using {MaxTicks}");
            lead = MaxTicks;
        }
        var active = ActiveTicks;
        if (active < 1 || active > MaxTicks)
        {
            var fixedActive = Math.Clamp(active, 1, MaxTicks);
            problems.Add($"{nameof(ActiveTicks)} {active} must be 1 to {MaxTicks}; using {fixedActive}");
            active = fixedActive;
        }
        var rehit = RehitTicks;
        if (rehit < 0 || rehit > MaxTicks)
        {
            var fixedRehit = Math.Clamp(rehit, 0, MaxTicks);
            problems.Add($"{nameof(RehitTicks)} {rehit} must be 0 to {MaxTicks}; using {fixedRehit}");
            rehit = fixedRehit;
        }
        return this with { Shape = shape, Colour = colour, LeadTicks = lead, ActiveTicks = active, RehitTicks = rehit };
    }
}

public enum TelegraphPhase
{
    /// <summary>The zone shows and fills; it doesn't hit yet.</summary>
    Lead,

    /// <summary>The zone hits whoever it contains (unless it is warning-only).</summary>
    Active,

    /// <summary>Over: the zone is gone.</summary>
    Done,
}

/// <summary>
/// One zone from the start of its warning to its end, engine-free. The run is created on the lead's first
/// tick, which counts as a lead tick: the zone shows from that tick, and its first active tick comes
/// <see cref="TelegraphZone.LeadTicks"/> steps later, so the warning shows for at least the colour's minimum.
/// The anchor, the zone and the caster's pose lock on creation: <see cref="Zone"/> never moves, and the zone's
/// hits measure the guard and the push from <see cref="CasterPose"/>, wherever the caster goes afterwards.
/// The lead and the fill count the caster's clock (hit-stop on the caster stretches them); the active ticks count
/// the world tick, so hit-stop can't stretch the danger. The data is sanitized here (<see cref="Problems"/>).
/// </summary>
public sealed class TelegraphRun
{
    private long _activeSince = -1;

    /// <param name="data">The zone; sanitized here.</param>
    /// <param name="caster">The caster's pose on the lead's first tick.</param>
    /// <param name="anchor">What the zone is placed from, when it isn't the caster (a world point the caster chose).</param>
    /// <param name="floorY">The height of the zone's floor.</param>
    public TelegraphRun(TelegraphZone data, BodyPose caster, BodyPose? anchor = null, float floorY = 0f)
    {
        Data = data.Sanitized(out var problems);
        Problems = problems;
        CasterPose = caster;
        Zone = PlacedZone.At(Data.Shape, anchor ?? caster, floorY);
    }

    public TelegraphZone Data { get; }

    /// <summary>What sanitizing fixed in the data given, one line each.</summary>
    public IReadOnlyList<string> Problems { get; }

    public PlacedZone Zone { get; }

    /// <summary>The caster's pose when the lead started: the zone's guard source (<see cref="HitResolver.BeginActivation"/>'s fixed source).</summary>
    public BodyPose CasterPose { get; }

    /// <summary>Lead ticks counted so far on the caster's clock, the creating tick included.</summary>
    public int LeadElapsed { get; private set; } = 1;

    public TelegraphPhase Phase { get; private set; } = TelegraphPhase.Lead;

    public bool IsActive => Phase == TelegraphPhase.Active;

    /// <summary>The zone hits on this tick: active and not warning-only.</summary>
    public bool Hits => IsActive && !Data.WarningOnly;

    /// <summary>
    /// The authority opens a new activation on this tick (ending the one before): set by <see cref="Step"/> on the
    /// first active tick of a zone that hits, and every <see cref="TelegraphZone.RehitTicks"/> world ticks after it while it stays active.
    /// </summary>
    public bool ActivationDue { get; private set; }

    /// <summary>How far the fill has grown toward the zone's edge: above 0 on the creating tick, 1 from the first active tick.</summary>
    public float Fill => Phase == TelegraphPhase.Lead ? (float)LeadElapsed / (Data.LeadTicks + 1) : 1f;

    /// <summary>
    /// One world tick after the creating one. <paramref name="casterTicked"/> says whether the caster's clock
    /// advanced on it (false while the caster is in hit-stop). Returns true on the zone's first active tick.
    /// </summary>
    public bool Step(long worldTick, bool casterTicked = true)
    {
        ActivationDue = false;
        switch (Phase)
        {
            case TelegraphPhase.Lead:
                if (!casterTicked) return false;
                LeadElapsed++;
                if (LeadElapsed <= Data.LeadTicks) return false;
                Phase = TelegraphPhase.Active;
                _activeSince = worldTick;
                ActivationDue = Hits;
                return true;
            case TelegraphPhase.Active:
                var since = worldTick - _activeSince;
                if (!Data.OpenEnded && since >= Data.ActiveTicks) Phase = TelegraphPhase.Done;
                else ActivationDue = Hits && Data.RehitTicks > 0 && since % Data.RehitTicks == 0;
                return false;
            default:
                return false;
        }
    }

    /// <summary>Ends the zone now, in any phase (an open-ended zone's end, a freed node).</summary>
    public void End()
    {
        Phase = TelegraphPhase.Done;
        ActivationDue = false;
    }

    /// <summary>
    /// The caster died or was interrupted: a zone still in its lead ends (no hit ever comes), and one already
    /// active runs its active ticks out. Returns true if it ended the zone.
    /// </summary>
    public bool CancelLead()
    {
        if (Phase != TelegraphPhase.Lead) return false;
        End();
        return true;
    }
}
