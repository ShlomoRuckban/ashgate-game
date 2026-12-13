using System.Globalization;
using Ashgate.Combat.Players;
using Ashgate.Combat.Targets;

namespace Ashgate.Combat.Tests.Players;

/// <summary>
/// The Wrath feel check (estimate): at the default rates, the enemy HP of the shipped normal dungeon rooms fills the
/// gauge about once per <see cref="WrathTuning.RoomsPerFill"/> rooms. It counts dealt damage only; HP the player
/// loses and perfect guards fill it a little faster in play.
/// </summary>
public class WrathFeelDataTests
{
    /// <summary>How far "about" may stray from the target, either way (an assumption, not from design.md).</summary>
    private const double Tolerance = 0.25;

    [Fact]
    public void Normal_rooms_fill_the_gauge_about_once_per_the_target_number_of_rooms()
    {
        var tuning = new WrathTuning();
        var rooms = NormalRoomEnemyHp();
        Assert.True(rooms.Count >= 2, $"expected the shipped normal dungeon rooms, found {rooms.Count}");

        var averageHp = rooms.Values.Average();
        var roomsPerFill = tuning.Max / (averageHp * tuning.DealtPerHp);
        var detail = string.Join(", ", rooms.Select(r => $"{r.Key} {r.Value} HP"));
        Assert.True(Math.Abs(roomsPerFill - tuning.RoomsPerFill) <= tuning.RoomsPerFill * Tolerance,
            $"the gauge fills once per {roomsPerFill:F2} rooms, target {tuning.RoomsPerFill} (+/- {Tolerance:P0}); rooms: {detail}");
    }

    [Fact]
    public void The_reader_sees_the_known_rooms()
    {
        var rooms = NormalRoomEnemyHp();
        // dungeon_1_grunts: five grunts of 100 HP. Boss rooms are not normal rooms.
        Assert.Equal(500, rooms["dungeon_1_grunts"]);
        Assert.DoesNotContain("dungeon_3_midboss", rooms.Keys);
        Assert.DoesNotContain("dungeon_5_boss", rooms.Keys);
    }

    /// <summary>The total enemy max HP of each <c>config/rooms/dungeon_*.tres</c> that spawns no boss kind.</summary>
    private static Dictionary<string, int> NormalRoomEnemyHp()
    {
        var config = Path.Combine(RepoRoot(), "config");
        var result = new Dictionary<string, int>();
        foreach (var path in Directory.GetFiles(Path.Combine(config, "rooms"), "dungeon_*.tres").Order())
        {
            var kinds = File.ReadAllLines(path).Select(l => l.Trim())
                .Where(l => l.StartsWith("Kind = ", StringComparison.Ordinal))
                .Select(l => l["Kind = ".Length..].Trim('"'))
                .ToList();
            if (kinds.Count == 0 || kinds.Any(k => IsBoss(config, k))) continue;
            result[Path.GetFileNameWithoutExtension(path)] = kinds.Sum(k => MaxHp(config, k));
        }
        return result;
    }

    private static bool IsBoss(string config, string kind) =>
        File.ReadAllText(EnemyFile(config, kind)).Contains("BossKindData.cs", StringComparison.Ordinal);

    /// <summary>The kind's <c>MaxHp</c> from its main resource, or the export default when the file leaves it out.</summary>
    private static int MaxHp(string config, string kind)
    {
        var inMain = false;
        foreach (var raw in File.ReadAllLines(EnemyFile(config, kind)))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) inMain = line.StartsWith("[resource]", StringComparison.Ordinal);
            else if (inMain && line.StartsWith("MaxHp = ", StringComparison.Ordinal))
                return int.Parse(line["MaxHp = ".Length..], CultureInfo.InvariantCulture);
        }
        return new EnemyTuning().MaxHp;
    }

    private static string EnemyFile(string config, string kind) => Path.Combine(config, "enemies", kind + ".tres");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Ashgate.sln"))) return dir.FullName;
        throw new InvalidOperationException("Ashgate.sln not found above the test assembly");
    }
}
