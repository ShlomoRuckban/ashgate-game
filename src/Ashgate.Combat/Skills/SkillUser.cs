using Ashgate.Combat.Players;

namespace Ashgate.Combat.Skills;

/// <summary>
/// Why a skill can't start now, in the order <see cref="SkillUser.CanFire"/> checks them: the first that applies wins.
/// </summary>
public enum SkillRefusal
{
    /// <summary>It can start.</summary>
    None,

    /// <summary>The player hasn't learned it.</summary>
    NotLearned,

    Cooldown,

    /// <summary>Not enough MP for its cost.</summary>
    ShortMp,

    /// <summary>An ultimate without a full Wrath gauge.</summary>
    WrathNotFull,

    /// <summary>On the ground for an air-only skill, or in the air for a ground-only one.</summary>
    WrongPlace,

    /// <summary>An air skill already started in this airtime; it may again after a landing.</summary>
    AirUsed,
}

public static class SkillRefusalExtensions
{
    /// <summary>
    /// Cooldown and short MP dim the skill's slot (and, for an ultimate, a Wrath gauge not full: <see cref="Skillbar.View"/>),
    /// and count a refused press as "not ready". Whether the input is used up is
    /// <see cref="SkillUser.UsesUpPress"/>: it also needs the place and the airtime to allow the skill.
    /// </summary>
    public static bool DimsSlot(this SkillRefusal refusal) => refusal is SkillRefusal.Cooldown or SkillRefusal.ShortMp;
}

/// <summary>
/// One player's skill resources: MP, cooldowns and the air skills used in the current airtime. <see cref="CanFire"/>
/// says whether a skill can start; <see cref="TryStart"/> starts it, paying its MP and starting its cooldown together.
/// The owner calls <see cref="Tick"/> once per gameplay tick (not while its clock is held) and <see cref="Land"/> on
/// floor contact.
/// </summary>
public sealed class SkillUser
{
    private readonly HashSet<string> _airUsed = new(StringComparer.Ordinal);

    /// <param name="mp">Sanitized by the pool; the fixes are in <see cref="MpPool.Problems"/>.</param>
    public SkillUser(MpTuning mp)
    {
        Mp = new MpPool(mp);
    }

    public MpPool Mp { get; }

    public SkillCooldowns Cooldowns { get; } = new();

    /// <summary>One gameplay tick: MP regenerates and cooldowns count down.</summary>
    public void Tick()
    {
        Mp.Tick();
        Cooldowns.Advance();
    }

    /// <summary>The feet touched the floor: every air skill may start again in the next airtime.</summary>
    public void Land() => _airUsed.Clear();

    /// <summary>True when <paramref name="skillId"/> started in the air during the current airtime.</summary>
    public bool UsedThisAirtime(string skillId) => _airUsed.Contains(skillId);

    /// <summary>
    /// Whether <paramref name="skill"/> can start now: learned (not null), off cooldown, for an ultimate a full Wrath gauge
    /// (<paramref name="wrathFull"/>, from <c>WrathGauge.IsFull</c>), its MP cost payable, allowed where the player is (<paramref name="airborne"/>), and, in the
    /// air, not yet started in this airtime. Returns the first reason in <see cref="SkillRefusal"/>'s order, so cooldown
    /// and short MP are reported whatever the player's place, and the slot dims the same on the ground and in the air;
    /// <see cref="UsesUpPress"/> decides whether the press is used up.
    /// </summary>
    public SkillRefusal CanFire(ResolvedSkill? skill, bool airborne, bool wrathFull)
    {
        if (skill is null) return SkillRefusal.NotLearned;
        if (!Cooldowns.IsReady(skill.Id)) return SkillRefusal.Cooldown;
        if (skill.Data.Role == SkillRole.Ultimate && !wrathFull) return SkillRefusal.WrathNotFull;
        if (!Mp.CanPay(skill.MpCost)) return SkillRefusal.ShortMp;
        return PlaceRefusal(skill, airborne);
    }

    /// <summary>
    /// True when a press for <paramref name="skill"/> is used up without starting anything (design.md: no fallback to basic
    /// attacks): it is refused only for its cooldown, short MP or (an ultimate) a Wrath gauge not full, and the place and the
    /// airtime would allow it, so an ultimate's press made before the gauge fills never fires it later from the buffer. A press
    /// for a skill that couldn't start here anyway (a ground skill in the air, an air skill already used this airtime) is left
    /// alone, on cooldown or not, so <c>S+LMB</c> in the air stays the slam.
    /// </summary>
    public bool UsesUpPress(ResolvedSkill? skill, bool airborne, bool wrathFull) =>
        CanFire(skill, airborne, wrathFull) is SkillRefusal.Cooldown or SkillRefusal.ShortMp or SkillRefusal.WrathNotFull
        && PlaceRefusal(skill!, airborne) == SkillRefusal.None;

    private SkillRefusal PlaceRefusal(ResolvedSkill skill, bool airborne)
    {
        var allowed = skill.Data.StartsOn switch
        {
            SkillStart.Ground => !airborne,
            SkillStart.Air => airborne,
            _ => true,
        };
        if (!allowed) return SkillRefusal.WrongPlace;
        if (airborne && _airUsed.Contains(skill.Id)) return SkillRefusal.AirUsed;
        return SkillRefusal.None;
    }

    /// <summary>
    /// Starts <paramref name="skill"/> if <see cref="CanFire"/> allows: pays its MP, starts its cooldown and, in the air,
    /// uses it up for this airtime. An ultimate costs no MP and has no cooldown (sanitizing), and the Wrath gauge empties
    /// on its first active tick, not here.
    /// </summary>
    public bool TryStart(ResolvedSkill? skill, bool airborne, bool wrathFull, out SkillRefusal refusal)
    {
        refusal = CanFire(skill, airborne, wrathFull);
        if (refusal != SkillRefusal.None) return false;
        Mp.TrySpend(skill!.MpCost);
        Cooldowns.Start(skill.Id, skill.CooldownTicks);
        if (airborne) _airUsed.Add(skill.Id);
        return true;
    }
}
