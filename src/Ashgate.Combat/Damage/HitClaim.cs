namespace Ashgate.Combat.Damage;

/// <summary>
/// What an attack does when it lands. The resolver owns these; a claim only
/// names the attack. <see cref="GuardBreak"/> attacks go through a guard (orange warning).
/// <see cref="Reaction"/> is the hit-stop and knockback a landed hit causes.
/// <see cref="Kind"/> says how the target reacts (a launcher launches it).
/// <see cref="Source"/> is where the guard arc and the event's away direction measure from.
/// <see cref="PoiseDamage"/> is what a landed hit takes off the target's poise (null = its damage).
/// <see cref="FreezesAttacker"/> false means a landed hit never freezes the attacker (telegraph zones: not the caster's own swing).
/// <see cref="BreakDamage"/> is what a landed hit takes off a boss's break gauge (null = its damage).
/// <see cref="LaunchHeightFactor"/> scales the launch height of a launcher hit (1 = the target's own launch height).
/// </summary>
public sealed record AttackSpec(string Id, int Damage, bool GuardBreak = false, HitReaction Reaction = default, AttackKind Kind = AttackKind.Basic,
    GuardSource Source = GuardSource.Caster, int? PoiseDamage = null, bool FreezesAttacker = true, int? BreakDamage = null, float LaunchHeightFactor = 1f)
{
    /// <summary>Lowest launch height factor the resolver allows.</summary>
    public const float MinLaunchHeightFactor = 0.5f;

    /// <summary>
    /// Highest launch height factor the resolver allows; the target's <see cref="Targets.TargetTuning.MaxLaunchHeight"/> still caps the height.
    /// At the default launch height (1.4 m) it peaks at 2.52 m, inside a jumping player's air-attack reach (a data test checks it).
    /// </summary>
    public const float MaxLaunchHeightFactor = 1.8f;

    /// <summary>A launch height factor inside the limits; one that isn't finite is 1.</summary>
    public static float ClampLaunchHeightFactor(float factor) =>
        float.IsFinite(factor) ? Math.Clamp(factor, MinLaunchHeightFactor, MaxLaunchHeightFactor) : 1f;

    /// <summary>The poise a landed hit takes: <see cref="PoiseDamage"/>, or the damage when it is unset; never below 0.</summary>
    public int PoiseDamageDealt => Math.Max(0, PoiseDamage ?? Damage);

    /// <summary>The break gauge a landed hit takes: <see cref="BreakDamage"/>, or the damage when it is unset; never below 0.</summary>
    public int BreakDamageDealt => Math.Max(0, BreakDamage ?? Damage);
}

/// <summary>Where a guard has to face to block an attack, and where its knockback pushes from.</summary>
public enum GuardSource
{
    /// <summary>The attacker: melee swings and every telegraph zone, also zones placed on or around the target.</summary>
    Caster,

    /// <summary>The projectile the activation was opened with: a guard must face back along its travel, which is also the push direction.</summary>
    Projectile,
}

/// <summary>How a target reacts to an attack that lands.</summary>
public enum AttackKind
{
    /// <summary>Flinches a target on the ground; pops an airborne one a little higher (decaying per airtime).</summary>
    Basic,

    /// <summary>Launches the target to its full launch height.</summary>
    Launcher,

    /// <summary>Hits only a target lying downed; it doesn't relaunch it or extend its downed time.</summary>
    DownAttack,

    /// <summary>The air slam: drives an airborne target down (it lands downed); a target on the ground reacts as to a basic hit.</summary>
    Slam,
}

/// <summary>How a target lies, as far as hits care. Attacks pass over a target that is down, getting up, spawning or dead, except the down attack, which hits only a downed one.</summary>
public enum TargetPosture
{
    Upright,
    Downed,
    GettingUp,
    Spawning,
    Dead,

    /// <summary>A knocked-down player: every attack passes over it, the down attack included.</summary>
    Floored,
}

/// <summary>
/// How a landed hit moves the fight: attacker and target freeze for
/// <see cref="HitStopTicks"/> world ticks, then the target is pushed
/// <see cref="KnockbackDistance"/> metres away from the attacker over
/// <see cref="KnockbackTicks"/> ticks of its own clock. Zero or less means none.
/// <see cref="KnocksDown"/> floors a player it lands on instead of flinching them.
/// <see cref="Mode"/> says which way the knockback goes (<see cref="KnockbackRules"/>): away from the attacker,
/// pulled in to <see cref="PullStopDistance"/> metres from it, or aside off its line of travel.
/// </summary>
public readonly record struct HitReaction(int HitStopTicks, float KnockbackDistance, int KnockbackTicks, bool KnocksDown = false,
    KnockbackMode Mode = KnockbackMode.Away, float PullStopDistance = 0f)
{
    /// <summary>Farthest from the attacker a pull-in may stop, in metres.</summary>
    public const float MaxPullStopDistance = 3f;

    /// <summary>Nearest to the attacker a pull-in may stop, in metres: about a player's and an enemy's body radius together.</summary>
    public const float MinPullStopDistance = 1f;

    /// <summary>Longest hit-stop allowed (half a second at 60 ticks).</summary>
    public const int MaxHitStopTicks = 30;

    /// <summary>Farthest knockback allowed, in metres.</summary>
    public const float MaxKnockbackDistance = 5f;

    /// <summary>Longest knockback allowed, in ticks.</summary>
    public const int MaxKnockbackTicks = 60;

    /// <summary>Knockback ticks when the data gives none.</summary>
    public const int DefaultKnockbackTicks = 8;

    public bool HasKnockback => KnockbackTicks > 0 && float.IsFinite(KnockbackDistance) && KnockbackDistance > 0f;

    /// <summary>
    /// A copy inside the limits: hit-stop 0 to <see cref="MaxHitStopTicks"/>, knockback 0 to
    /// <see cref="MaxKnockbackDistance"/> (not finite = 0), knockback ticks 0 (none) to <see cref="MaxKnockbackTicks"/>,
    /// an unknown mode is <see cref="KnockbackMode.Away"/>, the pull stop 0 to <see cref="MaxPullStopDistance"/> (not finite = 0),
    /// and at least <see cref="MinPullStopDistance"/> for a pull-in.
    /// </summary>
    public HitReaction Clamped()
    {
        var mode = Enum.IsDefined(Mode) ? Mode : KnockbackMode.Away;
        var minStop = mode == KnockbackMode.PullIn ? MinPullStopDistance : 0f;
        return new(
            Math.Clamp(HitStopTicks, 0, MaxHitStopTicks),
            float.IsFinite(KnockbackDistance) ? Math.Clamp(KnockbackDistance, 0f, MaxKnockbackDistance) : 0f,
            Math.Clamp(KnockbackTicks, 0, MaxKnockbackTicks),
            KnocksDown,
            mode,
            float.IsFinite(PullStopDistance) ? Math.Clamp(PullStopDistance, minStop, MaxPullStopDistance) : minStop);
    }
}

/// <summary>Who fights whom. Attacks never hit their own team (no friendly fire).</summary>
public enum Team
{
    Players,
    Enemies,
}

/// <summary>
/// The parts of a target's state that decide a hit's outcome. <see cref="Guard"/>
/// is the raised guard, or null when the target isn't guarding. <see cref="HpLeft"/> is the
/// HP of a target that can die, or null for one that never dies (the training dummy).
/// <see cref="SuperArmor"/> is the damage resistance in percent (0 to 100) while the target's super armor window is open on
/// that tick, or null without super armor. <see cref="DamageResistance"/> is the target's lasting damage resistance in percent
/// (a player's learned passives), taken off every landed hit; it multiplies with the super armor's and with <see cref="BuffResistance"/>,
/// a running buff's resistance in percent (an ultimate's). <see cref="DamageCarry"/> is
/// the millionths of a point the resistance share (lasting resistance, super armor or a buff, or several) left over from earlier hits
/// (<see cref="DamageBonus.Resisted(int, int, int, int, out int, int)"/>); only the authority needs it, so a claim's seen state isn't
/// compared on it.
/// </summary>
public readonly record struct TargetSnapshot(bool Invulnerable, bool GodMode, Team Team, TargetPosture Posture = TargetPosture.Upright, GuardSnapshot? Guard = null, int? HpLeft = null,
    int? SuperArmor = null, int DamageResistance = 0, int DamageCarry = 0, int BuffResistance = 0);

/// <summary>
/// A client's report that a hitbox touched a target: the attacker, the target,
/// the attack and its activation (one swing), the world tick of the overlap,
/// and the target's state as the client saw it. A claim decides nothing; the
/// <see cref="HitResolver"/> does.
/// </summary>
public readonly record struct HitClaim(
    ulong AttackerId,
    ulong TargetId,
    string AttackId,
    long ActivationId,
    long Tick,
    TargetSnapshot SeenState);

/// <summary>
/// A resolved hit. Presentation reacts only to these. <see cref="Damage"/> is the
/// damage dealt (0 when avoided or guarded), and <see cref="Reaction"/> the hit-stop and
/// knockback it causes on the target (none unless it lands). <see cref="StopsAttacker"/> is
/// true only on the first landed hit of an activation: one swing freezes its attacker once.
/// <see cref="Kind"/> is the attack's kind from its spec. <see cref="Away"/> is the ground
/// direction (X, Z) from the attacker to the target, unit length, from the resolver's own
/// positions (zero when it has none); a block pushes the target along it and a knockback drives it.
/// <see cref="PoiseDamage"/> is what it takes off the target's poise (0 unless it lands).
/// <see cref="BreakDamage"/> is what a landed hit takes off a boss's break gauge; null when the attack sets none, which
/// means the hit's damage (<see cref="BreakDamageDealt"/>).
/// <see cref="PushDirection"/> is a landed pull-in or knock-aside hit's knockback direction, null when the knockback goes along
/// <see cref="Away"/>; drive the knockback along <see cref="Push"/>. <see cref="LaunchHeightFactor"/> is the attack's for a landed hit, else 1.
/// <see cref="SuperArmored"/>: the hit landed on the target's super armor, so its damage is already reduced and it has no
/// effect on the target (no received hit-stop, knockback, knockdown, launch or pull); <see cref="Reaction"/> keeps only the
/// hit-stop, which the attacker's own freeze uses.
/// </summary>
public readonly record struct HitEvent(
    ulong AttackerId,
    ulong TargetId,
    string AttackId,
    int Damage,
    HitOutcome Outcome,
    long Tick,
    HitReaction Reaction = default,
    bool StopsAttacker = false,
    AttackKind Kind = AttackKind.Basic,
    System.Numerics.Vector2 Away = default,
    int PoiseDamage = 0,
    int? BreakDamage = null,
    System.Numerics.Vector2? PushDirection = null,
    float LaunchHeightFactor = 1f,
    bool SuperArmored = false)
{
    /// <summary>The ground direction a landed hit's knockback drives the target: <see cref="PushDirection"/>, else <see cref="Away"/>.</summary>
    public System.Numerics.Vector2 Push => PushDirection ?? Away;

    /// <summary>
    /// The target's <see cref="TargetSnapshot.DamageCarry"/> after this hit, for the target to keep; null when the hit didn't
    /// go through the resistance share (lasting resistance or super armor), so the carry stays as it was.
    /// </summary>
    public int? DamageCarry { get; init; }

    /// <summary>
    /// A landed hit found its target with no HP to lose (the emptied, refilling dummy), so it shows no damage number; set by
    /// the authority after applying the hit. A boss held at a phase floor still has HP: false, and its 0 shows.
    /// </summary>
    public bool TargetHadNoHp { get; init; }

    /// <summary>The break gauge this hit takes: 0 unless it lands, else <see cref="BreakDamage"/> or the damage.</summary>
    public int BreakDamageDealt => !Outcome.Lands() ? 0 : Math.Max(0, BreakDamage ?? Damage);
}

public enum ClaimProblemKind
{
    /// <summary>The claim names an activation the authority never opened, or one already ended. Dropped.</summary>
    UnknownActivation,

    /// <summary>The claim's attack id differs from the attack its activation was opened with. Dropped.</summary>
    AttackMismatch,

    /// <summary>The attacker claims to hit itself. Dropped.</summary>
    SelfHit,

    /// <summary>The target no longer exists in the resolver's simulation. Dropped.</summary>
    UnknownTarget,

    /// <summary>The claim's copy of the target's state differs from the resolver's. Resolved with the resolver's state.</summary>
    StateMismatch,

    /// <summary>The target is on the attacker's team. Dropped; expected (an enemy's swing over another enemy), not an error.</summary>
    SameTeam,

    /// <summary>
    /// The attack can't hit the target's posture: a target down, getting up, spawning or dead for most attacks, any target not downed for the down attack.
    /// Also a target that an earlier claim in the same <see cref="HitResolver.Resolve"/> already took to 0 HP.
    /// Dropped without using the target up; expected, not an error.
    /// </summary>
    PassedOver,
}

/// <summary>Something wrong with a claim, reported so the caller can log it.</summary>
public readonly record struct ClaimProblem(HitClaim Claim, ClaimProblemKind Kind, TargetSnapshot? ActualState);
