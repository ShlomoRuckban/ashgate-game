using Ashgate.Combat.Damage;
using Ashgate.Combat.Sparring;
using Ashgate.Combat.Telegraphs;

namespace Ashgate.Combat.Enemies;

/// <summary>What a zone of an enemy attack is placed from when the windup starts.</summary>
public enum ZoneAnchor
{
    /// <summary>The caster: where it stands, turned to the attack's locked facing.</summary>
    Caster,

    /// <summary>The target's spot when the windup starts, turned to the caster's locked facing.</summary>
    Target,
}

/// <summary>
/// One telegraph zone of an enemy attack: its shape, what it is placed from, and how many ticks after the attack's
/// first active tick it hits (<paramref name="DelayTicks"/>, 0 = with the others), for zones that hit in sequence.
/// Every zone shows from the windup's start, so a delayed zone warns that much longer.
/// </summary>
public sealed record EnemyAttackZone(ZoneShape Shape, ZoneAnchor Anchor = ZoneAnchor.Caster, int DelayTicks = 0);

/// <summary>
/// One enemy attack, as data. The windup shows every zone for <see cref="WindupTicks"/> (the zones' lead), then
/// they hit for <see cref="ActiveTicks"/> (a zone with a <see cref="EnemyAttackZone.DelayTicks"/> that much later, so the
/// attack's active part lasts <see cref="ActiveSpanTicks"/>), then the enemy recovers for <see cref="RecoveryTicks"/>. After the
/// recovery the attack can't start again for <see cref="CooldownTicks"/>. It starts only on a target within
/// <see cref="Range"/> metres. <see cref="GuardBreak"/> picks the zones' colour (orange, which breaks guards, or red).
/// <see cref="PoiseDamage"/> null means the damage. <see cref="Reaction"/> carries hit-stop, knockback and the
/// <see cref="HitReaction.KnocksDown"/> flag. Ticks count the enemy's own clock, except the active ticks, which the
/// zones count on the world tick (<see cref="TelegraphRun"/>). With a <see cref="Projectile"/> the attack fires it on its first
/// active tick instead, and its only zone is the projectile's warning-only line (<see cref="ProjectileSpec.LineZone"/>).
/// Sanitize with <see cref="Sanitized"/>.
/// </summary>
public sealed record EnemyAttack
{
    /// <summary>The longest recovery or cooldown data may set (a minute at 60 ticks).</summary>
    public const int MaxTicks = TelegraphZone.MaxTicks;

    /// <summary>The farthest reach data may set, in metres.</summary>
    public const float MaxRange = 50f;

    /// <summary>The reach a missing or bad range falls back to, in metres.</summary>
    public const float DefaultRange = 2f;

    public string Id { get; init; } = "";

    public IReadOnlyList<EnemyAttackZone> Zones { get; init; } = [];

    public int WindupTicks { get; init; } = TelegraphZone.MinRedLeadTicks;

    public int ActiveTicks { get; init; } = 4;

    public int RecoveryTicks { get; init; } = 20;

    public int Damage { get; init; } = 10;

    public int? PoiseDamage { get; init; }

    public HitReaction Reaction { get; init; }

    public bool GuardBreak { get; init; }

    public float Range { get; init; } = DefaultRange;

    public int CooldownTicks { get; init; } = 60;

    /// <summary>The shot it fires, or null for an attack whose zones hit.</summary>
    public ProjectileSpec? Projectile { get; init; }

    /// <summary>The zones' colour: orange breaks guards, red can be blocked.</summary>
    public WarningColour Colour => GuardBreak ? WarningColour.Orange : WarningColour.Red;

    /// <summary>The latest zone delay (0 when every zone hits together).</summary>
    public int MaxZoneDelay
    {
        get
        {
            var max = 0;
            foreach (var zone in Zones ?? [])
                if (zone is not null) max = Math.Max(max, zone.DelayTicks);
            return max;
        }
    }

    /// <summary>Ticks from the first zone's first active tick to the last zone's last: the active ticks plus the latest delay.</summary>
    public int ActiveSpanTicks => MaxZoneDelay + ActiveTicks;

    /// <summary>
    /// The zone data for <paramref name="zone"/>: its shape, the attack's colour, the windup plus the zone's delay as its lead, and the active ticks.
    /// A projectile attack's zone only warns and stays up for the projectile's whole flight: the firing tick plus its flight
    /// ticks, so it is still shown on the tick of the last step (the projectile ends it sooner when it stops).
    /// </summary>
    public TelegraphZone ZoneData(EnemyAttackZone zone) => Projectile is { } shot
        ? new(zone.Shape, Colour, WindupTicks + Math.Max(0, zone.DelayTicks), Math.Clamp(shot.FlightTicks + 1, 1, TelegraphZone.MaxTicks)) { WarningOnly = true }
        : new(zone.Shape, Colour, WindupTicks + Math.Max(0, zone.DelayTicks), ActiveTicks);

    /// <summary>
    /// The attack spec the authority registers for this attack's zones: damage, poise damage, reaction and the
    /// colour's guard break, measured from the caster, never freezing it (<see cref="TelegraphZone.HitSpec"/>).
    /// </summary>
    public AttackSpec HitSpec() =>
        new(Id, Damage, GuardBreak, Reaction, AttackKind.Basic, GuardSource.Caster, PoiseDamage, FreezesAttacker: false);

    /// <summary>The spec a projectile of this attack registers: <see cref="HitSpec"/> measured from the projectile instead of the caster.</summary>
    public AttackSpec ProjectileHitSpec() => HitSpec() with { Source = GuardSource.Projectile };

    /// <summary>
    /// A copy with bad values fixed, one problem line each, or null when the attack can't be used (no id, or no
    /// zone with an area left): the windup is raised to its colour's minimum lead and capped at
    /// <see cref="TelegraphZone.MaxTicks"/>, active ticks are 1 to that, recovery and cooldown 0 to <see cref="MaxTicks"/>,
    /// damage at least 0, a negative poise damage becomes the damage, the reaction is clamped
    /// (<see cref="HitReaction.Clamped"/>), and the range must be above 0 and at most <see cref="MaxRange"/>
    /// (else <see cref="DefaultRange"/>). Zone shapes are sanitized; missing or empty zones and unknown anchors are dropped.
    /// A zone delay is 0 to what the windup leaves of <see cref="TelegraphZone.MaxTicks"/>.
    /// A projectile attack's spec is sanitized (<see cref="ProjectileSpec.Sanitized"/>), its zones are replaced by the
    /// projectile's line (data zones are reported and ignored), and its range is at most the projectile's.
    /// </summary>
    public EnemyAttack? Sanitized(out List<string> problems)
    {
        problems = [];
        var name = string.IsNullOrWhiteSpace(Id) ? "attack" : $"attack {Id}";
        if (string.IsNullOrWhiteSpace(Id))
        {
            problems.Add($"{name}: {nameof(Id)} is missing; dropped");
            return null;
        }

        var zones = new List<EnemyAttackZone>();
        var source = Zones ?? [];
        var shot = Projectile;
        if (shot is not null)
        {
            shot = shot.Sanitized(out var shotProblems);
            foreach (var p in shotProblems) problems.Add($"{name}: {p}");
            var line = new EnemyAttackZone(shot.LineZone);
            // Sanitizing again finds the line it put there, which isn't a problem.
            if (source.Count > 0 && !(source.Count == 1 && line.Equals(source[0])))
                problems.Add($"{name}: fires a projectile, so its {source.Count} data zone(s) are ignored; its zone is the line of fire");
            source = [line];
        }
        else if (Zones is null) problems.Add($"{name}: {nameof(Zones)} is missing");
        for (var i = 0; i < source.Count; i++)
        {
            var zone = source[i];
            if (zone?.Shape is null)
            {
                problems.Add($"{name}: zone {i} is missing; dropped");
                continue;
            }
            if (!Enum.IsDefined(zone.Anchor))
            {
                problems.Add($"{name}: zone {i} anchor {(int)zone.Anchor} is unknown; dropped");
                continue;
            }
            var shape = zone.Shape.Sanitized(out var shapeProblems);
            foreach (var p in shapeProblems) problems.Add($"{name}: zone {i}: {p}");
            if (shape.IsEmpty)
            {
                problems.Add($"{name}: zone {i} has no area; dropped");
                continue;
            }
            zones.Add(zone with { Shape = shape });
        }
        if (zones.Count == 0)
        {
            problems.Add($"{name} has no zone that can hit; dropped");
            return null;
        }

        var minLead = TelegraphZone.MinLeadTicks(Colour);
        var windup = WindupTicks;
        if (windup < minLead)
        {
            problems.Add($"{name}: {Colour} {nameof(WindupTicks)} {windup} is below the minimum {minLead}; raised to {minLead}");
            windup = minLead;
        }
        else if (windup > TelegraphZone.MaxTicks)
        {
            problems.Add($"{name}: {nameof(WindupTicks)} {windup} is above {TelegraphZone.MaxTicks}; using {TelegraphZone.MaxTicks}");
            windup = TelegraphZone.MaxTicks;
        }

        // A zone's lead is the windup plus its delay, so the delay may only use what the windup leaves.
        var maxDelay = TelegraphZone.MaxTicks - windup;
        for (var i = 0; i < zones.Count; i++)
        {
            var delay = zones[i].DelayTicks;
            if (delay >= 0 && delay <= maxDelay) continue;
            var fixedDelay = Math.Clamp(delay, 0, maxDelay);
            problems.Add($"{name}: zone {i} {nameof(EnemyAttackZone.DelayTicks)} {delay} must be 0 to {maxDelay}; using {fixedDelay}");
            zones[i] = zones[i] with { DelayTicks = fixedDelay };
        }

        var found = problems;
        int Ticks(int value, int min, int max, string field)
        {
            if (value >= min && value <= max) return value;
            var clamped = Math.Clamp(value, min, max);
            found.Add($"{name}: {field} {value} must be {min} to {max}; using {clamped}");
            return clamped;
        }
        var active = Ticks(ActiveTicks, 1, TelegraphZone.MaxTicks, nameof(ActiveTicks));
        var recovery = Ticks(RecoveryTicks, 0, MaxTicks, nameof(RecoveryTicks));
        var cooldown = Ticks(CooldownTicks, 0, MaxTicks, nameof(CooldownTicks));

        var damage = Damage;
        if (damage < 0)
        {
            problems.Add($"{name}: {nameof(Damage)} {damage} is below 0; using 0");
            damage = 0;
        }
        var poise = PoiseDamage;
        if (poise < 0)
        {
            problems.Add($"{name}: {nameof(PoiseDamage)} {poise} is below 0; using the damage");
            poise = null;
        }
        var reaction = Reaction.Clamped();
        if (reaction != Reaction) problems.Add($"{name}: {nameof(Reaction)} {Reaction} is outside the limits; using {reaction}");
        var range = Range;
        if (!(range > 0f && range <= MaxRange))
        {
            problems.Add($"{name}: {nameof(Range)} {range} must be above 0 and at most {MaxRange}; using {DefaultRange}");
            range = DefaultRange;
        }
        if (shot is not null && range > shot.Range)
        {
            problems.Add($"{name}: {nameof(Range)} {range} is beyond its projectile's range {shot.Range}; using {shot.Range}");
            range = shot.Range;
        }

        return this with
        {
            Zones = zones,
            WindupTicks = windup,
            ActiveTicks = active,
            RecoveryTicks = recovery,
            CooldownTicks = cooldown,
            Damage = damage,
            PoiseDamage = poise,
            Reaction = reaction,
            Range = range,
            Projectile = shot,
        };
    }
}
