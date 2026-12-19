namespace Ashgate.Hits;

/// <summary>
/// An attacker with lasting damage effects (a player's learned passives). The hit pipeline reads them when it opens a
/// basic attack's activation (<see cref="Ashgate.Combat.Damage.HitResolver"/>); a skill's use snapshot already has them.
/// </summary>
public interface IDamageDealer
{
    /// <summary>Percent added to the damage of the attacks this attacker opens without a use snapshot; 0 for none.</summary>
    int DamagePercent { get; }
}
