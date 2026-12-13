using System.Globalization;
using Ashgate.Combat.Players;
using Ashgate.Combat.Targets;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Players;

/// <summary>
/// The Wrath feel check (estimate): at the default rates, the enemy HP of the shipped normal dungeon rooms fills the
/// gauge about once per <see cref="WrathTuning.RoomsPerFill"/> rooms. It counts dealt damage only; HP the player
/// loses and perfect guards fill it a little faster in play.
/// </summary>
public class WrathFeelDataTests(ITestOutputHelper output)
{
    /// <summary>How far "about" may stray from the target, either way (an assumption, not from design.md).</summary>
    private const double Tolerance = 0.25;

    /// <summary>The range a boss fight's fills must stay in (an assumption: at least half an ultimate, at most three).</summary>
    private const double MinBossFills = 0.5;

    private const double MaxBossFills = 3.0;

    [Fact]
    public void Normal_rooms_fill_the_gauge_about_once_per_the_target_number_of_rooms()
    {
        var tuning = new WrathTuning();
        var rooms = RoomEnemyHp(boss: false);
        Assert.True(rooms.Count >= 2, $"expected the shipped normal dungeon rooms, found {rooms.Count}");

        var averageHp = rooms.Values.Average();
        var roomsPerFill = tuning.Max / (averageHp * tuning.DealtPerHp);
        var detail = string.Join(", ", rooms.Select(r => $"{r.Key} {r.Value} HP"));
        output.WriteLine($"normal rooms: {detail}; the gauge fills once per {roomsPerFill:F2} rooms (target {tuning.RoomsPerFill})");
        Assert.True(Math.Abs(roomsPerFill - tuning.RoomsPerFill) <= tuning.RoomsPerFill * Tolerance,
            $"the gauge fills once per {roomsPerFill:F2} rooms, target {tuning.RoomsPerFill} (+/- {Tolerance:P0}); rooms: {detail}");
    }

    [Fact]
    public void Each_boss_fight_fills_the_gauge_a_bounded_number_of_times()
    {
        var tuning = new WrathTuning();
        var rooms = RoomEnemyHp(boss: true);
        Assert.True(rooms.Count >= 2, $"expected the shipped boss rooms, found {rooms.Count}");
        foreach (var (room, hp) in rooms)
        {
            var fills = (double)hp * tuning.DealtPerHp / tuning.Max;
            output.WriteLine($"{room}: {hp} enemy HP fills the gauge {fills:F2} times from dealt damage");
            Assert.True(fills >= MinBossFills && fills <= MaxBossFills,
                $"{room}: {hp} enemy HP fills the gauge {fills:F2} times, outside {MinBossFills} to {MaxBossFills}");
        }
    }

    [Fact]
    public void The_reader_sees_the_known_rooms()
    {
        var rooms = RoomEnemyHp(boss: false);
        // dungeon_1_grunts: five grunts of 100 HP. Boss rooms are not normal rooms.
        Assert.Equal(500, rooms["dungeon_1_grunts"]);
        Assert.DoesNotContain("dungeon_3_midboss", rooms.Keys);
        Assert.DoesNotContain("dungeon_5_boss", rooms.Keys);
        var bosses = RoomEnemyHp(boss: true);
        Assert.Equal(1200, bosses["dungeon_3_midboss"]);
        Assert.Equal(2400, bosses["dungeon_5_boss"]);
    }

    /// <summary>
    /// The total enemy max HP of each <c>config/rooms/dungeon_*.tres</c>: the rooms that spawn a boss kind when
    /// <paramref name="boss"/>, otherwise the normal rooms (no boss kind).
    /// </summary>
    private static Dictionary<string, int> RoomEnemyHp(bool boss)
    {
        var config = Path.Combine(RepoRoot(), "config");
        var result = new Dictionary<string, int>();
        foreach (var path in Directory.GetFiles(Path.Combine(config, "rooms"), "dungeon_*.tres").Order())
        {
            var kinds = File.ReadAllLines(path).Select(l => l.Trim())
                .Where(l => l.StartsWith("Kind = ", StringComparison.Ordinal))
                .Select(l => l["Kind = ".Length..].Trim('"'))
                .ToList();
            if (kinds.Count == 0 || kinds.Any(k => IsBoss(config, k)) != boss) continue;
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
