namespace Ashgate.Combat.Skills;

/// <summary>
/// One player's skill cooldowns, by skill id, counted on the owner's gameplay tick: the owner calls
/// <see cref="Advance"/> once per gameplay tick and not while its clock is held (hit-stop), so a held clock pauses
/// every cooldown. A cooldown started on tick T is ready again on tick T + its length.
/// </summary>
public sealed class SkillCooldowns
{
    private readonly Dictionary<string, (long ReadyAt, int Length)> _running = new(StringComparer.Ordinal);

    /// <summary>The owner's gameplay ticks counted so far.</summary>
    public long Now { get; private set; }

    /// <summary>One gameplay tick of the owner.</summary>
    public void Advance() => Now++;

    /// <summary>
    /// Starts <paramref name="skillId"/>'s cooldown of <paramref name="ticks"/> now, replacing a running one.
    /// 0 or less leaves it ready.
    /// </summary>
    public void Start(string skillId, int ticks)
    {
        ArgumentNullException.ThrowIfNull(skillId);
        if (ticks <= 0) _running.Remove(skillId);
        else _running[skillId] = (Now + ticks, ticks);
    }

    /// <summary>Gameplay ticks until the skill may start again; 0 when ready.</summary>
    public int TicksLeft(string skillId)
    {
        ArgumentNullException.ThrowIfNull(skillId);
        return _running.TryGetValue(skillId, out var c) ? (int)Math.Max(0, c.ReadyAt - Now) : 0;
    }

    public bool IsReady(string skillId) => TicksLeft(skillId) == 0;

    /// <summary>The share of the cooldown still to run, for the HUD: 1 on the tick it started, 0 when ready.</summary>
    public float FractionLeft(string skillId)
    {
        ArgumentNullException.ThrowIfNull(skillId);
        return _running.TryGetValue(skillId, out var c) ? (float)TicksLeft(skillId) / c.Length : 0f;
    }
}
