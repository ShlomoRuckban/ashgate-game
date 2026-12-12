namespace Ashgate.Combat.Input;

/// <summary>A button that can be a step of a skill sequence.</summary>
public enum SequenceButton
{
    Left,
    Right,
    Jump,
}

/// <summary>
/// One step: a button, and optionally the direction that must be held when it
/// is pressed. A step without a direction accepts any direction.
/// </summary>
public readonly record struct SequenceStep(SequenceButton Button, Direction? Direction = null)
{
    public bool Matches(InputCommand c) =>
        c.Kind == Button switch
        {
            SequenceButton.Left => CommandKind.AttackLeft,
            SequenceButton.Right => CommandKind.AttackRight,
            _ => CommandKind.Jump,
        }
        && (Direction is null || c.Direction == Direction);

    public override string ToString()
    {
        var button = Button switch { SequenceButton.Left => "L", SequenceButton.Right => "R", _ => "Jump" };
        return Direction switch
        {
            null => button,
            Input.Direction.Forward => "W+" + button,
            Input.Direction.Back => "S+" + button,
            Input.Direction.Left => "A+" + button,
            Input.Direction.Right => "D+" + button,
            _ => "N+" + button,
        };
    }
}

/// <summary>
/// An input sequence such as <c>S+L</c>, <c>L L R</c> or <c>Jump → L → L → S+R</c>
/// (design.md, Skills). Directions use the default-preset keys as names
/// (W forward, S back, A left, D right, N none held) and are camera-relative.
/// </summary>
public sealed class InputSequence : IEquatable<InputSequence>
{
    private readonly SequenceStep[] _steps;

    public InputSequence(IEnumerable<SequenceStep> steps)
    {
        _steps = steps.ToArray();
        if (_steps.Length == 0) throw new ArgumentException("A sequence needs at least one step.", nameof(steps));
    }

    public IReadOnlyList<SequenceStep> Steps => _steps;

    /// <summary>Number of steps that require a direction.</summary>
    public int DirectedSteps => _steps.Count(s => s.Direction is not null);

    /// <summary>
    /// Parses steps separated by spaces, commas, <c>-&gt;</c> or <c>→</c>.
    /// A step is <c>L</c>/<c>LMB</c>, <c>R</c>/<c>RMB</c> or <c>Jump</c>, with an
    /// optional <c>W+</c>, <c>A+</c>, <c>S+</c>, <c>D+</c> or <c>N+</c> prefix. Case-insensitive.
    /// </summary>
    public static InputSequence Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = text.Replace("→", " ").Replace("->", " ").Replace(",", " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) throw new FormatException($"empty sequence '{text}'");
        return new InputSequence(tokens.Select(t => ParseStep(t, text)));
    }

    private static SequenceStep ParseStep(string token, string text)
    {
        Direction? direction = null;
        var button = token;
        var plus = token.IndexOf('+');
        if (plus >= 0)
        {
            direction = token[..plus].ToUpperInvariant() switch
            {
                "W" => Direction.Forward,
                "S" => Direction.Back,
                "A" => Direction.Left,
                "D" => Direction.Right,
                "N" => Direction.None,
                _ => throw new FormatException($"unknown direction '{token[..plus]}' in '{text}'"),
            };
            button = token[(plus + 1)..];
        }
        return new SequenceStep(button.ToUpperInvariant() switch
        {
            "L" or "LMB" => SequenceButton.Left,
            "R" or "RMB" => SequenceButton.Right,
            "JUMP" => SequenceButton.Jump,
            _ => throw new FormatException($"unknown button '{button}' in '{text}'"),
        }, direction);
    }

    /// <summary>True if the newest presses of <paramref name="chain"/> (oldest first) are exactly these steps.</summary>
    public bool MatchesEndOf(IReadOnlyList<InputCommand> chain)
    {
        if (chain.Count < _steps.Length) return false;
        var offset = chain.Count - _steps.Length;
        for (var i = 0; i < _steps.Length; i++)
            if (!_steps[i].Matches(chain[offset + i])) return false;
        return true;
    }

    public bool Equals(InputSequence? other) => other is not null && _steps.SequenceEqual(other._steps);

    public override bool Equals(object? obj) => Equals(obj as InputSequence);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var s in _steps) hash.Add(s);
        return hash.ToHashCode();
    }

    public override string ToString() => string.Join(" ", _steps);
}

/// <summary>
/// Finds which equipped sequence the latest presses complete. Two entries can't
/// share a sequence (design.md, Skills). When several match, the longest wins
/// ("longer sequences hit harder"), then the one with more required
/// directions, then the one registered first.
/// </summary>
public sealed class SequenceMatcher<TId> where TId : notnull
{
    private readonly (TId Id, InputSequence Sequence)[] _entries;

    public SequenceMatcher(IEnumerable<KeyValuePair<TId, InputSequence>> entries)
    {
        _entries = entries.Select(e => (e.Key, e.Value)).ToArray();
        for (var i = 0; i < _entries.Length; i++)
            for (var j = i + 1; j < _entries.Length; j++)
            {
                if (_entries[i].Sequence.Equals(_entries[j].Sequence))
                    throw new ArgumentException($"'{_entries[i].Id}' and '{_entries[j].Id}' share the sequence '{_entries[i].Sequence}'", nameof(entries));
                if (EqualityComparer<TId>.Default.Equals(_entries[i].Id, _entries[j].Id))
                    throw new ArgumentException($"'{_entries[i].Id}' is listed twice", nameof(entries));
            }
    }

    /// <summary>The best entry completed by the end of <paramref name="chain"/>, if any.</summary>
    public bool TryMatch(IReadOnlyList<InputCommand> chain, out TId id) => TryMatch(chain, static _ => true, out id);

    /// <summary>The best entry completed by the end of <paramref name="chain"/> among those <paramref name="allowed"/> accepts.</summary>
    public bool TryMatch(IReadOnlyList<InputCommand> chain, Func<TId, bool> allowed, out TId id)
    {
        var best = BestMatch(chain, allowed);
        id = best >= 0 ? _entries[best].Id : default!;
        return best >= 0;
    }

    /// <summary>
    /// Fires the best match in the buffer's chain at <paramref name="now"/> that
    /// <paramref name="canFire"/> allows (it says no for a skill on cooldown or
    /// short of MP), then ends the chain (<see cref="InputBuffer.EndChain"/>), consuming
    /// the presses the sequence matched and every older attack click, so none of them
    /// can fire again or also count as a buffered basic attack; a buffered dodge, jump
    /// or guard survives.
    /// The chain's last press must be unconsumed: a press that already fell back to
    /// a basic attack can't fire a sequence later.
    /// If nothing can fire, the buffer is left untouched and the presses fall back
    /// to basic attacks (design.md, Skills).
    /// </summary>
    public bool TryFire(InputBuffer buffer, long now, Func<TId, bool> canFire, out TId id)
    {
        id = default!;
        if (buffer.NewestIsConsumed) return false;
        var best = BestMatch(buffer.Chain(now), canFire);
        if (best < 0) return false;
        id = _entries[best].Id;
        buffer.EndChain(_entries[best].Sequence.Steps.Count);
        return true;
    }

    private int BestMatch(IReadOnlyList<InputCommand> chain, Func<TId, bool> allowed)
    {
        var best = -1;
        for (var i = 0; i < _entries.Length; i++)
        {
            var seq = _entries[i].Sequence;
            if (!seq.MatchesEndOf(chain) || !allowed(_entries[i].Id)) continue;
            if (best < 0 || IsBetter(seq, _entries[best].Sequence)) best = i;
        }
        return best;
    }

    private static bool IsBetter(InputSequence a, InputSequence b) =>
        a.Steps.Count != b.Steps.Count ? a.Steps.Count > b.Steps.Count : a.DirectedSteps > b.DirectedSteps;
}
