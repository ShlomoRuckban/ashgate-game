using System.Globalization;
using Ashgate.Combat.Items;
using Ashgate.Combat.Players;
using Ashgate.Combat.Skills;
using Ashgate.Combat.Targets;
using Ashgate.Combat.Tests.Items;
using Ashgate.Combat.Tests.Skills;
using Xunit.Abstractions;

namespace Ashgate.Combat.Tests.Players;

/// <summary>
/// The Wrath feel check (estimate) on <c>config/wrath.tres</c>: in a shipped normal dungeon room the player deals the
/// room's enemy HP, loses <see cref="WrathTuning.FeelHpLostPerKiloHp"/> and catches
/// <see cref="WrathTuning.FeelPerfectGuardsPerKiloHp"/> hits with perfect guards (each at the middle of the roll range) per
/// 1000 enemy HP. Together they fill the gauge about once per <see cref="WrathTuning.RoomsPerFill"/> rooms, perfect guards
/// fill it the most, damage gives at most <see cref="WrathTuning.FeelMaxDamageShare"/> of it, and damage alone is clearly
/// slower (design.md, Combat: resources: dealing damage and taking hits fill it "only a little").
/// </summary>
public class WrathFeelDataTests(ITestOutputHelper output)
{
    /// <summary>How far "about" may stray from the target, either way (an assumption, not from design.md).</summary>
    private const double Tolerance = 0.25;

    /// <summary>The range a boss fight's fills must stay in (an assumption: at least half an ultimate, at most three).</summary>
    private const double MinBossFills = 0.5;

    private const double MaxBossFills = 3.0;

    /// <summary>With gear at its strongest, every normal room's rooms per fill stays at least this (the plan's "at most once per room").</summary>
    private const double MinRoomsPerFillWithGear = 1.0;

    private static WrathTuning Shipped()
    {
        var tuning = ShippedSkills.Wrath();
        Assert.Same(tuning, tuning.Sanitized(out var problems));
        Assert.Empty(problems);
        return tuning;
    }

    private static double Dealt(WrathTuning t, double enemyHp) => enemyHp * t.DealtPerHp;

    private static double Taken(WrathTuning t, double enemyHp) => enemyHp / 1000 * t.FeelHpLostPerKiloHp * t.TakenPerHp;

    private static double Guards(WrathTuning t, double enemyHp) => Guards(t, enemyHp, t.PerfectGuardRoll());

    private static double Guards(WrathTuning t, double enemyHp, (int Min, int Max) roll) =>
        enemyHp / 1000 * t.FeelPerfectGuardsPerKiloHp * ((roll.Min + roll.Max) / 2.0);

    private static double All(WrathTuning t, double enemyHp) => Dealt(t, enemyHp) + Taken(t, enemyHp) + Guards(t, enemyHp);

    [Fact]
    public void The_shipped_file_is_clean_and_read_whole()
    {
        var t = Shipped();
        Assert.Equal(10_000, t.Max);
        Assert.Equal((800, 1400), t.PerfectGuardRoll());
    }

    [Fact]
    public void Normal_rooms_fill_the_gauge_about_once_per_the_target_number_of_rooms()
    {
        var t = Shipped();
        var rooms = RoomEnemyHp(boss: false);
        Assert.True(rooms.Count >= 2, $"expected the shipped normal dungeon rooms, found {rooms.Count}");

        var averageHp = rooms.Values.Average();
        var roomsPerFill = t.Max / All(t, averageHp);
        var detail = string.Join(", ", rooms.Select(r => $"{r.Key} {r.Value} HP"));
        output.WriteLine($"normal rooms: {detail}; per room dealt {Dealt(t, averageHp):F0}, taken {Taken(t, averageHp):F0}, " +
            $"perfect guards {Guards(t, averageHp):F0} points; one fill per {roomsPerFill:F2} rooms (target {t.RoomsPerFill})");
        Assert.True(Math.Abs(roomsPerFill - t.RoomsPerFill) <= t.RoomsPerFill * Tolerance,
            $"the gauge fills once per {roomsPerFill:F2} rooms, target {t.RoomsPerFill} (+/- {Tolerance:P0}); rooms: {detail}");
    }

    /// <summary>The roll range with the shipped gear at its strongest and every passive at max rank, through the item caps.</summary>
    private static (int Min, int Max) GearedRoll(WrathTuning t) =>
        ShippedItems.Catalog().Tuning.PerfectGuardRoll(t, PassiveEffects.AtMaxRank(ShippedSkills.Load(out _)), ShippedItems.StrongestGear().Stats);

    /// <summary>
    /// The one-sided bound with gear (feel targets stay measured without it): with the strongest gear and passives
    /// (<see cref="GearedRoll"/>), every normal room, the one with the most enemy HP included, fills the gauge at most once.
    /// </summary>
    [Fact]
    public void With_the_strongest_gear_no_normal_room_fills_the_gauge_more_than_once()
    {
        var t = Shipped();
        var roll = GearedRoll(t);
        Assert.True(roll.Max > t.PerfectGuardRoll().Max, "the gear should raise the roll");
        foreach (var (room, hp) in RoomEnemyHp(boss: false))
        {
            var roomsPerFill = t.Max / (Dealt(t, hp) + Taken(t, hp) + Guards(t, hp, roll));
            output.WriteLine($"{room} with gear: roll {roll.Min} to {roll.Max} (without {t.PerfectGuardRoll()}); one fill per {roomsPerFill:F2} rooms");
            Assert.True(roomsPerFill >= MinRoomsPerFillWithGear, $"{room} with gear: the gauge fills once per {roomsPerFill:F2} rooms, more than once per room");
        }
    }

    [Fact]
    public void With_the_strongest_gear_each_boss_fight_fills_the_gauge_at_most_the_bound()
    {
        var t = Shipped();
        var roll = GearedRoll(t);
        foreach (var (room, hp) in RoomEnemyHp(boss: true))
        {
            var fills = (Dealt(t, hp) + Taken(t, hp) + Guards(t, hp, roll)) / t.Max;
            output.WriteLine($"{room} with gear: {hp} enemy HP fills the gauge {fills:F2} times");
            Assert.True(fills <= MaxBossFills, $"{room} with gear: {hp} enemy HP fills the gauge {fills:F2} times, over {MaxBossFills}");
        }
    }

    /// <summary>
    /// The roll with gear, runes and sets at the items' caps: every source's ends far past what any item gives, cut by the caps.
    /// Shipped sets do raise the roll (one set bonus adds to both ends), so the caps are what bound it.
    /// </summary>
    private static (int Min, int Max) CappedRoll(WrathTuning t, ItemTuning items) =>
        items.PerfectGuardRoll(t, PassiveEffects.AtMaxRank(ShippedSkills.Load(out _)), new ItemStats { WrathRollMinAdd = t.Max, WrathRollMaxAdd = t.Max });

    [Fact]
    public void With_runes_sets_and_gear_at_the_caps_no_normal_room_fills_the_gauge_more_than_once_and_bosses_stay_bounded()
    {
        var t = Shipped();
        Assert.Equal((1000, 1800), CappedRoll(t, ShippedItems.Catalog().Tuning));
        Assert.Contains(ShippedItems.Sets().Sets, s => s.BonusFor(RuneSetData.Pieces[^1]).WrathRollMaxAdd > 0);
        foreach (var line in CapProblems(t, ShippedItems.Catalog().Tuning, output.WriteLine)) Assert.Fail(line);
    }

    [Fact]
    public void A_high_end_cap_of_a_quarter_gauge_fails_the_caps_check()
    {
        var items = ShippedItems.Catalog().Tuning with { WrathRollHighCapPercent = 25 };
        Assert.NotEmpty(CapProblems(Shipped(), items, output.WriteLine));
    }

    private static List<string> CapProblems(WrathTuning t, ItemTuning items, Action<string> log)
    {
        var roll = CappedRoll(t, items);
        var problems = new List<string>();
        foreach (var (room, hp) in RoomEnemyHp(boss: false))
        {
            var roomsPerFill = t.Max / (Dealt(t, hp) + Taken(t, hp) + Guards(t, hp, roll));
            log($"{room} at the caps: roll {roll.Min} to {roll.Max}; one fill per {roomsPerFill:F2} rooms");
            if (roomsPerFill < MinRoomsPerFillWithGear) problems.Add($"{room} at the caps: the gauge fills once per {roomsPerFill:F2} rooms, more than once per room");
        }
        foreach (var (room, hp) in RoomEnemyHp(boss: true))
        {
            var fills = (Dealt(t, hp) + Taken(t, hp) + Guards(t, hp, roll)) / t.Max;
            log($"{room} at the caps: {hp} enemy HP fills the gauge {fills:F2} times");
            if (fills > MaxBossFills) problems.Add($"{room} at the caps: {hp} enemy HP fills the gauge {fills:F2} times, over {MaxBossFills}");
        }
        return problems;
    }

    [Fact]
    public void Perfect_guards_fill_it_the_most()
    {
        var t = Shipped();
        var averageHp = RoomEnemyHp(boss: false).Values.Average();
        Assert.True(Guards(t, averageHp) > Dealt(t, averageHp) + Taken(t, averageHp),
            $"perfect guards {Guards(t, averageHp):F0} points a room, damage {Dealt(t, averageHp) + Taken(t, averageHp):F0}");
    }

    [Fact]
    public void Dealt_and_taken_damage_give_only_a_small_share_of_a_rooms_fill()
    {
        var t = Shipped();
        var averageHp = RoomEnemyHp(boss: false).Values.Average();
        var share = (Dealt(t, averageHp) + Taken(t, averageHp)) / All(t, averageHp);
        output.WriteLine($"damage gives {share:P1} of a room's fill (dealt {Dealt(t, averageHp) / All(t, averageHp):P1}), ceiling {t.FeelMaxDamageShare:P0}");
        Assert.True(share <= t.FeelMaxDamageShare, $"damage gives {share:P1} of a room's fill, ceiling {t.FeelMaxDamageShare:P0}");
    }

    [Fact]
    public void Damage_alone_fills_it_only_slowly()
    {
        var t = Shipped();
        var averageHp = RoomEnemyHp(boss: false).Values.Average();
        var roomsPerFill = t.Max / (Dealt(t, averageHp) + Taken(t, averageHp));
        output.WriteLine($"dealt and taken damage alone fill it once per {roomsPerFill:F2} rooms");
        Assert.True(roomsPerFill >= t.DamageOnlyMinRoomsPerFill,
            $"damage alone fills it once per {roomsPerFill:F2} rooms, floor {t.DamageOnlyMinRoomsPerFill}");
    }

    [Fact]
    public void Each_boss_fight_fills_the_gauge_a_bounded_number_of_times()
    {
        var t = Shipped();
        var rooms = RoomEnemyHp(boss: true);
        Assert.True(rooms.Count >= 2, $"expected the shipped boss rooms, found {rooms.Count}");
        foreach (var (room, hp) in rooms)
        {
            var fills = All(t, hp) / t.Max;
            output.WriteLine($"{room}: {hp} enemy HP fills the gauge {fills:F2} times");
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
        var config = ShippedSkills.ConfigDir;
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
}
