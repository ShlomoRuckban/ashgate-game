using System.Collections.Generic;

namespace Ashgate.Enemies;

/// <summary>The enemy kinds a room's wave data may name, and the scene each spawns. Add a kind here when its scene exists.</summary>
public static class EnemyCatalog
{
    public static readonly IReadOnlyDictionary<string, string> Scenes = new Dictionary<string, string>
    {
        ["basic"] = "res://scenes/enemies/BasicEnemy.tscn",
        ["grunt"] = "res://scenes/enemies/Grunt.tscn",
        ["ranged"] = "res://scenes/enemies/Ranged.tscn",
        ["heavy"] = "res://scenes/enemies/Heavy.tscn",
        ["midboss"] = "res://scenes/enemies/MidBoss.tscn",
        ["boss"] = "res://scenes/enemies/Boss.tscn",
    };

    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(Scenes.Keys);
}
