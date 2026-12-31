using Ashgate.Combat.Players;
using Ashgate.Online.Parties;

namespace Ashgate.Online.SkillChecks;

/// <summary>
/// The dungeon server's own skill numbers, past the skill, MP and Wrath data solo already has: the Wrath fill multiplier by the
/// number of connected party members (default 1 for every size until a playtest sets it), and the hit-stop slack. It has no data file yet;
/// <see cref="Sanitized"/> replaces bad or missing values.
/// </summary>
public sealed record ServerSkillTuning
{
    /// <summary>The multipliers a party size can have: 1 up to the most members a party may ever hold.</summary>
    public const int MaxSizes = PartyLimits.MaxMaxMembers;

    /// <summary>
    /// Entry i multiplies every Wrath fill (dealt, taken, perfect-guard rolls) of a player whose party has i + 1 connected members.
    /// A size past the list uses the last entry; an empty list is 1 for every size.
    /// </summary>
    public IReadOnlyList<double> WrathFillByPartySize { get; init; } = [1.0, 1.0, 1.0, 1.0];

    /// <summary>The most <see cref="HitStopSlackTicks"/> may be.</summary>
    public const int MaxHitStopSlackTicks = 60;

    /// <summary>
    /// Own ticks of hit-stop a player's reports may claim ahead of the hit-stop the server granted from resolved hits
    /// (<see cref="ServerSkills.GrantHitStop"/>): a hit's freeze is reported before its claim resolves. Later grants pay them back.
    /// </summary>
    public int HitStopSlackTicks { get; init; } = 4;

    /// <summary>The fill multiplier for <paramref name="connected"/> connected members (at least 1).</summary>
    public double WrathFillFor(int connected)
    {
        var list = WrathFillByPartySize ?? [];
        if (list.Count == 0) return 1.0;
        var index = Math.Clamp(connected, 1, list.Count) - 1;
        var value = list[index];
        return double.IsFinite(value) && value >= 0 && value <= WrathGauge.MaxFillScale ? value : 1.0;
    }

    /// <summary>A copy where every invalid value is replaced, with one line per fix.</summary>
    public ServerSkillTuning Sanitized(out List<string> problems)
    {
        var found = new List<string>();
        var slack = HitStopSlackTicks;
        if (slack is < 0 or > MaxHitStopSlackTicks)
        {
            slack = new ServerSkillTuning().HitStopSlackTicks;
            found.Add($"{nameof(HitStopSlackTicks)} {HitStopSlackTicks} must be 0 to {MaxHitStopSlackTicks}; using {slack}");
        }
        var list = WrathFillByPartySize;
        if (list is null)
        {
            found.Add($"{nameof(WrathFillByPartySize)} is missing; using 1 for every size");
            problems = found;
            return this with { WrathFillByPartySize = new ServerSkillTuning().WrathFillByPartySize, HitStopSlackTicks = slack };
        }
        var fixedList = new List<double>();
        for (var i = 0; i < list.Count && i < MaxSizes; i++)
        {
            var value = list[i];
            if (double.IsFinite(value) && value >= 0 && value <= WrathGauge.MaxFillScale) fixedList.Add(value);
            else
            {
                found.Add($"{nameof(WrathFillByPartySize)}[{i}] {value} must be 0 to {WrathGauge.MaxFillScale}; using 1");
                fixedList.Add(1.0);
            }
        }
        if (list.Count > MaxSizes) found.Add($"{nameof(WrathFillByPartySize)} has {list.Count} entries, more than {MaxSizes}; the rest are ignored");
        problems = found;
        return found.Count == 0 ? this : this with { WrathFillByPartySize = fixedList, HitStopSlackTicks = slack };
    }
}
