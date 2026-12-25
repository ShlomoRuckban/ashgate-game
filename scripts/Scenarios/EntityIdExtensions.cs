using Ashgate.World;
using Godot;

namespace Ashgate.Scenarios;

/// <summary>Scenario shorthand for the entity id hit events and the run name a node by (<see cref="Entities"/>).</summary>
internal static class EntityIdExtensions
{
    public static ulong AsEntityId(this GodotObject node) => Entities.Of(node);
}
