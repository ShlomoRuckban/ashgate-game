using System.Numerics;
using Ashgate.Combat.Damage;

namespace Ashgate.Combat.Attacks;

/// <summary>Where an attack is, counted in ticks from the tick it started on.</summary>
public enum AttackPhase
{
    /// <summary>Not attacking.</summary>
    None,

    /// <summary>Winding up; the hitbox is not live yet.</summary>
    Startup,

    /// <summary>The hitbox is live.</summary>
    Active,

    /// <summary>Follow-through; the hitbox is off again.</summary>
    Recovery,
}

/// <summary>What may cut an attack short inside its <see cref="AttackData.CancelWindow"/>.</summary>
[Flags]
public enum AttackCancels
{
    None = 0,
    Dodge = 1 << 0,

    /// <summary>A skill (the launcher among them) cuts the attack short. A skill's own frames leave it out: skill-to-skill cancels are its <c>CancelInto</c> list.</summary>
    Skill = 1 << 1,

    /// <summary>Holding Guard (Q) raises the guard (M3.5b).</summary>
    Guard = 1 << 2,

    /// <summary>The down attack (F) cuts the attack short.</summary>
    DownAttack = 1 << 3,

    /// <summary>The air slam cuts an aerial attack short.</summary>
    Slam = 1 << 4,

    /// <summary>Every flag defined above; sanitizing drops the others.</summary>
    Known = Dodge | Skill | Guard | DownAttack | Slam,
}

/// <summary>
/// An inclusive range of attack ticks (0 = the tick the attack started).
/// <see cref="End"/> below <see cref="Start"/> is an empty window.
/// </summary>
public readonly record struct TickWindow(int Start, int End)
{
    public static TickWindow None => new(0, -1);

    public bool IsEmpty => End < Start;

    public bool Contains(int tick) => tick >= Start && tick <= End;
}

/// <summary>
/// Frame data of one basic attack, in physics ticks (60 per second) and
/// metres. An attack started on tick 0 is in <see cref="AttackPhase.Startup"/>
/// for <see cref="StartupTicks"/>, then <see cref="AttackPhase.Active"/>, then
/// <see cref="AttackPhase.Recovery"/>; the tick after the last recovery tick the
/// character is free again. The client loads it from a data file;
/// <see cref="Sanitized"/> replaces bad values.
/// </summary>
public sealed record AttackData
{
    /// <summary>Longest lunge sanitizing allows, in metres.</summary>
    public const float MaxLungeDistance = 5f;

    /// <summary>Farthest a hitbox centre may sit from the body on any axis, in metres.</summary>
    public const float MaxHitboxReach = 5f;

    /// <summary>Longest hit-stop sanitizing allows (half a second).</summary>
    public const int MaxHitStopTicks = HitReaction.MaxHitStopTicks;

    /// <summary>Farthest knockback sanitizing allows, in metres.</summary>
    public const float MaxKnockbackDistance = HitReaction.MaxKnockbackDistance;

    /// <summary>Longest knockback sanitizing allows, in ticks.</summary>
    public const int MaxKnockbackTicks = HitReaction.MaxKnockbackTicks;

    /// <summary>Name for logs and the debug overlay, for example "L1".</summary>
    public string Id { get; init; } = "attack";

    public int StartupTicks { get; init; } = 6;
    public int ActiveTicks { get; init; } = 3;
    public int RecoveryTicks { get; init; } = 15;

    /// <summary>Ticks in which a click starts the next chain step on that tick (an earlier click waits for its first tick).</summary>
    public TickWindow ChainWindow { get; init; } = new(9, 23);

    /// <summary>
    /// Ticks in which the actions in <see cref="CancelledBy"/> (and a skill's <c>CancelInto</c> skills) cut the attack short. Like
    /// <see cref="ChainWindow"/> it opens after the active ticks at the earliest: <see cref="Sanitized"/> moves an earlier start there and reports it.
    /// </summary>
    public TickWindow CancelWindow { get; init; } = new(9, 23);

    public AttackCancels CancelledBy { get; init; } = AttackCancels.Dodge | AttackCancels.Guard;

    public int Damage { get; init; } = 10;

    /// <summary>Hitbox centre in body space: X right, Y up, -Z forward (the facing).</summary>
    public Vector3 HitboxOffset { get; init; } = new(0f, 1f, -1.1f);

    /// <summary>Hitbox box size in body space (full extents).</summary>
    public Vector3 HitboxSize { get; init; } = new(1.6f, 1.2f, 1.4f);

    /// <summary>Forward distance the attack moves the body, spread evenly over the startup and active ticks.</summary>
    public float LungeDistance { get; init; } = 0.5f;

    /// <summary>Share of the run speed the move input still gives while attacking (0 = rooted, 1 = full).</summary>
    public float MoveSpeedFactor { get; init; }

    /// <summary>Share of the turn speed the move input still gives while attacking (0 = facing locked).</summary>
    public float TurnSpeedFactor { get; init; }

    /// <summary>World ticks a landed hit freezes the attacker and the target (0 = none).</summary>
    public int HitStopTicks { get; init; }

    /// <summary>How far a landed hit pushes the target away from the attacker, in metres (0 = none).</summary>
    public float KnockbackDistance { get; init; }

    /// <summary>Ticks of the target's clock the push takes, after the hit-stop.</summary>
    public int KnockbackTicks { get; init; } = HitReaction.DefaultKnockbackTicks;

    /// <summary>The hit-stop and knockback this attack's landed hits cause.</summary>
    public HitReaction Reaction => new(HitStopTicks, KnockbackDistance, KnockbackTicks);

    public int TotalTicks => StartupTicks + ActiveTicks + RecoveryTicks;

    /// <summary>The phase on tick <paramref name="tick"/> of the attack (0 = the tick it started).</summary>
    public AttackPhase PhaseAt(int tick)
    {
        if (tick < 0 || tick >= TotalTicks) return AttackPhase.None;
        if (tick < StartupTicks) return AttackPhase.Startup;
        return tick < StartupTicks + ActiveTicks ? AttackPhase.Active : AttackPhase.Recovery;
    }

    public bool InChainWindow(int tick) => PhaseAt(tick) != AttackPhase.None && ChainWindow.Contains(tick);

    /// <summary>True when <paramref name="cancel"/> may cut the attack short on tick <paramref name="tick"/>.</summary>
    public bool CanCancel(int tick, AttackCancels cancel) =>
        cancel != AttackCancels.None && (CancelledBy & cancel) == cancel
        && PhaseAt(tick) != AttackPhase.None && CancelWindow.Contains(tick);

    /// <summary>Lunge distance covered on each startup and active tick.</summary>
    public float LungePerTick => LungeDistance / (StartupTicks + ActiveTicks);

    /// <summary>
    /// A copy where every invalid value is back at its default, with one line per fix.
    /// Windows are clipped to open no earlier than the end of the active ticks and close
    /// by the last tick; the lunge and hitbox offset are capped.
    /// </summary>
    public AttackData Sanitized(out List<string> problems)
    {
        var d = new AttackData();
        var found = new List<string>();

        int Ticks(int value, int min, int fallback, string name)
        {
            if (value >= min) return value;
            found.Add($"{Id} {name} {value} must be {min} or more; using {fallback}");
            return fallback;
        }

        float NonNegative(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= 0) return value;
            found.Add($"{Id} {name} {value} must be 0 or more; using {fallback}");
            return fallback;
        }

        float Factor(float value, float fallback, string name)
        {
            if (float.IsFinite(value) && value >= 0 && value <= 1) return value;
            found.Add($"{Id} {name} {value} must be from 0 to 1; using {fallback}");
            return fallback;
        }

        var startup = Ticks(StartupTicks, 0, d.StartupTicks, nameof(StartupTicks));
        // The hitbox needs at least one live tick.
        var active = Ticks(ActiveTicks, 1, d.ActiveTicks, nameof(ActiveTicks));
        var recovery = Ticks(RecoveryTicks, 0, d.RecoveryTicks, nameof(RecoveryTicks));
        var last = startup + active + recovery - 1;
        var firstOpen = startup + active;

        TickWindow Window(TickWindow w, string name)
        {
            if (w.IsEmpty) return TickWindow.None;
            var clipped = new TickWindow(Math.Max(w.Start, firstOpen), Math.Min(w.End, last));
            if (clipped == w) return w;
            var result = clipped.IsEmpty ? TickWindow.None : clipped;
            var shown = result.IsEmpty ? "none" : $"{result.Start}-{result.End}";
            found.Add($"{Id} {name} {w.Start}-{w.End} must lie within ticks {firstOpen}-{last} (after the active ticks); using {shown}");
            return result;
        }

        var size = HitboxSize;
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || !float.IsFinite(size.Z) || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
        {
            found.Add($"{Id} {nameof(HitboxSize)} {size} must be above 0 on every axis; using {d.HitboxSize}");
            size = d.HitboxSize;
        }

        var offset = HitboxOffset;
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z))
        {
            found.Add($"{Id} {nameof(HitboxOffset)} {offset} must be finite; using {d.HitboxOffset}");
            offset = d.HitboxOffset;
        }
        else
        {
            var capped = Vector3.Clamp(offset, new Vector3(-MaxHitboxReach), new Vector3(MaxHitboxReach));
            if (capped != offset) found.Add($"{Id} {nameof(HitboxOffset)} {offset} must be within {MaxHitboxReach} on every axis; using {capped}");
            offset = capped;
        }

        var lunge = NonNegative(LungeDistance, d.LungeDistance, nameof(LungeDistance));
        if (lunge > MaxLungeDistance)
        {
            found.Add($"{Id} {nameof(LungeDistance)} {lunge} must be at most {MaxLungeDistance}; using {MaxLungeDistance}");
            lunge = MaxLungeDistance;
        }

        var hitStop = Ticks(HitStopTicks, 0, d.HitStopTicks, nameof(HitStopTicks));
        if (hitStop > MaxHitStopTicks)
        {
            found.Add($"{Id} {nameof(HitStopTicks)} {hitStop} must be at most {MaxHitStopTicks}; using {MaxHitStopTicks}");
            hitStop = MaxHitStopTicks;
        }
        var knockback = NonNegative(KnockbackDistance, d.KnockbackDistance, nameof(KnockbackDistance));
        if (knockback > MaxKnockbackDistance)
        {
            found.Add($"{Id} {nameof(KnockbackDistance)} {knockback} must be at most {MaxKnockbackDistance}; using {MaxKnockbackDistance}");
            knockback = MaxKnockbackDistance;
        }
        var knockbackTicks = Ticks(KnockbackTicks, 1, d.KnockbackTicks, nameof(KnockbackTicks));
        if (knockbackTicks > MaxKnockbackTicks)
        {
            found.Add($"{Id} {nameof(KnockbackTicks)} {knockbackTicks} must be at most {MaxKnockbackTicks}; using {MaxKnockbackTicks}");
            knockbackTicks = MaxKnockbackTicks;
        }

        var cancels = CancelledBy & AttackCancels.Known;
        if (cancels != CancelledBy) found.Add($"{Id} {nameof(CancelledBy)} {(int)CancelledBy} has unknown flags; using {cancels}");

        var result = new AttackData
        {
            Id = string.IsNullOrWhiteSpace(Id) ? d.Id : Id,
            StartupTicks = startup,
            ActiveTicks = active,
            RecoveryTicks = recovery,
            ChainWindow = Window(ChainWindow, nameof(ChainWindow)),
            CancelWindow = Window(CancelWindow, nameof(CancelWindow)),
            CancelledBy = cancels,
            Damage = Ticks(Damage, 0, d.Damage, nameof(Damage)),
            HitboxOffset = offset,
            HitboxSize = size,
            LungeDistance = lunge,
            MoveSpeedFactor = Factor(MoveSpeedFactor, d.MoveSpeedFactor, nameof(MoveSpeedFactor)),
            TurnSpeedFactor = Factor(TurnSpeedFactor, d.TurnSpeedFactor, nameof(TurnSpeedFactor)),
            HitStopTicks = hitStop,
            KnockbackDistance = knockback,
            KnockbackTicks = knockbackTicks,
        };
        problems = found;
        return result;
    }
}
