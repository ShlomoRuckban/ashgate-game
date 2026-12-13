using System.Runtime.CompilerServices;
using Ashgate.Combat.Enemies;
using Godot;

namespace Ashgate.Enemies;

/// <summary>A node whose enemies share one set of attack slots (a room, M4.4b).</summary>
public interface IAttackSlotsOwner
{
    AttackSlots Slots { get; }
}

/// <summary>
/// Finds the <see cref="AttackSlots"/> an enemy shares with the others that can reach the same players: the nearest
/// ancestor that is an <see cref="IAttackSlotsOwner"/>, else one set per loaded scene (an arena or the test room).
/// </summary>
public static class EnemySlots
{
    private static readonly ConditionalWeakTable<Node, AttackSlots> PerScene = new();

    public static AttackSlots For(Node enemy)
    {
        for (var n = enemy.GetParent(); n is not null; n = n.GetParent())
            if (n is IAttackSlotsOwner owner) return owner.Slots;
        Node scene = enemy.GetTree().CurrentScene ?? enemy.GetTree().Root;
        return PerScene.GetValue(scene, _ => new AttackSlots());
    }
}
