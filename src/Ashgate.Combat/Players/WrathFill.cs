using Ashgate.Combat.Skills;

namespace Ashgate.Combat.Players;

/// <summary>Which of a player's hits fill the Wrath gauge (design.md, Combat: resources).</summary>
public static class WrathFill
{
    /// <summary>
    /// The attack ids among <paramref name="skills"/> whose hits never fill Wrath: every hit an ultimate defines (the ultimate
    /// fills nothing), and every movement skill's run blast (the run is free and has no time limit, so it would fill the
    /// gauge for nothing). Every other hit fills by the HP it removes.
    /// </summary>
    public static IReadOnlySet<string> NonFillingAttackIds(IEnumerable<SkillData> skills)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in skills ?? [])
        {
            if (skill is null) continue;
            if (skill.Role == SkillRole.Ultimate)
                foreach (var hit in skill.HitDefinitions())
                    ids.Add(hit.AttackId);
            if (skill.HasRun) ids.Add(skill.RunBlastId);
        }
        return ids;
    }
}
