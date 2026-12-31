using Ashgate.Combat.Input;
using Ashgate.Combat.Movement;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Guards;

/// <summary>
/// One player's fresh-press budget on the dungeon server (ADR 0004, skill guards): the Guard (Q) and every perfect-guard skill
/// share it. A Q press is fresh when Q was released for <see cref="GuardTuning.FreshPressTicks"/> ticks before it; a perfect-guard
/// skill's start gets its perfect-guard window when Q was released for that many ticks up to and including its start, and the start
/// counts as a Q press. Built from the owner's input frames at their own ticks (the clamped ticks <c>DungeonMotion</c> takes), as the
/// solo motor counts them (<c>CharacterMotor.TrackGuardInput</c>, then the skill's start on the same tick). Ticks between two frames
/// keep the earlier frame's state, so missing frames after a held Q never count as released. Questions may come in any order of
/// ticks; frames come oldest first. Cost: a scan of the held spans of the last few hundred ticks per question (estimate, unmeasured).
/// </summary>
public sealed class FreshPressBudget
{
    /// <summary>Ticks kept past the fresh-press span: questions reach back at most the view-lag cap plus a stall (well under this).</summary>
    public const int KeptTicks = 512;

    // Held (or pressed) spans of own ticks, oldest first, never overlapping or touching.
    private readonly List<(long From, long To)> _held = [];
    private long? _lastFrameTick;
    private bool _lastFrameHeld;

    // Own ticks of the fresh Q presses taken, oldest first, pruned with the held spans.
    private readonly List<long> _fresh = [];

    /// <param name="guard">Sanitized here: its <see cref="GuardTuning.FreshPressTicks"/> sizes the budget.</param>
    public FreshPressBudget(GuardTuning guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        FreshPressTicks = guard.Sanitized(out _).FreshPressTicks;
    }

    public int FreshPressTicks { get; }

    /// <summary>The own tick of the latest fresh Q press taken (<see cref="Frame"/>), or null.</summary>
    public long? LastFreshPressTick { get; private set; }

    /// <summary>
    /// The own tick of the latest fresh Q press at or before own tick <paramref name="tick"/>, or null: a held hit judged at a tick
    /// on the player's own timeline reads the press the player had made by then, not one it made later.
    /// </summary>
    public long? FreshPressAtOrBefore(long tick)
    {
        for (var i = _fresh.Count - 1; i >= 0; i--)
            if (_fresh[i] <= tick) return _fresh[i];
        return null;
    }

    /// <summary>
    /// One input frame at own tick <paramref name="tick"/>: Q held, or pressed on it. Returns true for a fresh Q press. A frame older
    /// than the newest taken is ignored; one on the same tick adds its held state.
    /// </summary>
    public bool Frame(long tick, bool guardHeld, bool guardPressed)
    {
        if (_lastFrameTick is { } last && tick < last) return false;
        if (_lastFrameHeld && _lastFrameTick is { } previous && tick > previous + 1) Hold(previous + 1, tick - 1);
        var fresh = guardPressed && ReleasedThrough(tick - 1);
        var held = guardHeld || guardPressed;
        if (held) Hold(tick, tick);
        _lastFrameHeld = _lastFrameTick == tick ? _lastFrameHeld || held : held;
        _lastFrameTick = tick;
        if (fresh)
        {
            LastFreshPressTick = tick;
            _fresh.Add(tick);
        }
        Prune(tick);
        return fresh;
    }

    /// <summary>Every frame of <paramref name="frames"/> (oldest first), as <see cref="Frame"/>. Returns the own ticks of the fresh Q presses.</summary>
    public IReadOnlyList<long> Frames(IEnumerable<ReportedInput> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        List<long>? fresh = null;
        foreach (var f in frames)
        {
            var pressed = f.Presses.Any(p => p.Kind == CommandKind.Guard);
            if (Frame(f.Tick, (f.Held & HeldButtons.Guard) != 0, pressed)) (fresh ??= []).Add(f.Tick);
        }
        return fresh ?? [];
    }

    /// <summary>
    /// A perfect-guard skill started on own tick <paramref name="tick"/>: true when Q was released for the fresh-press ticks up to and
    /// including it (the use gets its perfect-guard window). Either way the start counts as a Q press.
    /// </summary>
    public bool SkillStart(long tick)
    {
        var fresh = ReleasedThrough(tick);
        Hold(tick, tick);
        Prune(tick);
        return fresh;
    }

    /// <summary>A fresh client (a join or a reconnect): its motor starts with Q long released, so nothing held before counts.</summary>
    public void Reset()
    {
        _held.Clear();
        _lastFrameTick = null;
        _lastFrameHeld = false;
        LastFreshPressTick = null;
        _fresh.Clear();
    }

    // Released for the fresh-press ticks ending at `end`.
    private bool ReleasedThrough(long end)
    {
        var from = end - FreshPressTicks + 1;
        if (from > end) return true;
        foreach (var (f, t) in _held)
            if (f <= end && t >= from) return false;
        return true;
    }

    private void Hold(long from, long to)
    {
        var i = 0;
        while (i < _held.Count && _held[i].To < from - 1) i++;
        while (i < _held.Count && _held[i].From <= to + 1)
        {
            from = Math.Min(from, _held[i].From);
            to = Math.Max(to, _held[i].To);
            _held.RemoveAt(i);
        }
        _held.Insert(i, (from, to));
    }

    private void Prune(long newest)
    {
        var oldest = newest - FreshPressTicks - KeptTicks;
        _held.RemoveAll(h => h.To < oldest);
        _fresh.RemoveAll(t => t < oldest);
    }
}
