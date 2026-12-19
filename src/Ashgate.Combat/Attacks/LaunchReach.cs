namespace Ashgate.Combat.Attacks;

/// <summary>
/// Data check: a launched target at the top of its launch is still within
/// reach of the ground basic attacks, so a juggle can go on from the ground.
/// A target's hurtbox starts at its feet, so a hitbox reaches it when the
/// hitbox's top is above the feet by at least <see cref="MinOverlap"/>.
/// </summary>
public static class LaunchReach
{
    /// <summary>Least height the hitbox must overlap the target's feet at the peak, metres.</summary>
    public const float MinOverlap = 0.1f;

    /// <summary>Top of an attack's hitbox above the attacker's feet, metres.</summary>
    public static float HitboxTop(AttackData a) => a.HitboxOffset.Y + a.HitboxSize.Y / 2f;

    /// <summary>One line per attack in <paramref name="groundAttacks"/> whose hitbox misses a target whose feet are <paramref name="launchHeight"/> up.</summary>
    public static List<string> Problems(float launchHeight, IEnumerable<AttackData> groundAttacks)
    {
        var problems = new List<string>();
        foreach (var a in groundAttacks)
        {
            var top = HitboxTop(a);
            if (top < launchHeight + MinOverlap)
                problems.Add($"{a.Id} hitbox top {top:0.###} m is below the launch height {launchHeight:0.###} m plus {MinOverlap} m");
        }
        return problems;
    }

    /// <summary>
    /// One line per hit of <paramref name="skills"/> (each use: a rank and picks) whose hitbox misses a target whose feet are
    /// <paramref name="launchHeight"/> up, measured like <see cref="Problems(float, IEnumerable{AttackData})"/>.
    /// </summary>
    public static List<string> SkillProblems(float launchHeight, IEnumerable<Skills.ResolvedSkill> skills)
    {
        var problems = new List<string>();
        foreach (var skill in skills)
            foreach (var h in skill.Hits)
            {
                var top = h.Hit.HitboxOffset.Y + h.Hit.HitboxSize.Y / 2f;
                if (top < launchHeight + MinOverlap)
                    problems.Add($"{skill.Name} {h.AttackId} hitbox top {top:0.###} m is below the launch height {launchHeight:0.###} m plus {MinOverlap} m");
            }
        return problems;
    }
}
