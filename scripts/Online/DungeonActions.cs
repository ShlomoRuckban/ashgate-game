using System.Collections.Generic;
using System.Linq;
using Ashgate.Combat.Attacks;
using Ashgate.Combat.Movement;
using Ashgate.Combat.Skills;
using Ashgate.Items;
using Ashgate.Online.Motion;
using Ashgate.Skills;

namespace Ashgate.Online;

/// <summary>
/// The dungeon's action lookup (<see cref="ActionTimings"/>) from a player's attack and movement data and the session's skills, the
/// same on the dungeon server (its limits) and the client (the spacing it holds after a forced state).
/// </summary>
public static class DungeonActions
{
    public static Dictionary<string, ActionTiming> Build(AttackChainTuning attacks, MovementTuning movement) =>
        ActionTimings.Build([.. attacks.Left, .. attacks.Right, attacks.DownAttack], attacks.Slam,
            [.. SkillCatalog.Current.Skills, .. RunedSkills()], movement, aerial: attacks.Air, chain: attacks);

    // Every rune copy of a skill the session's items can make: a use resolves from one of them while its rune counts.
    private static IEnumerable<SkillData> RunedSkills()
    {
        var runes = LootSession.RuneSkills;
        foreach (var item in LootSession.Current.Catalog.Items.Where(i => i.Rune is not null))
            foreach (var rarity in System.Enum.GetValues<Ashgate.Combat.Items.Rarity>())
                if (runes.SkillAt(item.Id, rarity) is { } skill) yield return skill;
    }
}
