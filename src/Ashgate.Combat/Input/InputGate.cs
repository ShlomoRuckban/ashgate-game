using System;
using System.Collections.Generic;

namespace Ashgate.Combat.Input;

/// <summary>
/// Shared gate for gameplay input and the mouse. Every open UI panel (system menu, dev console,
/// later revive and results panels) is an owner; the gate is held while at least one owner is
/// open and releases only when the last one closes, in any order.
/// </summary>
public sealed class InputGate
{
    private readonly HashSet<object> _owners = new(ReferenceEqualityComparer.Instance);

    /// <summary>True while any owner is open: gameplay input is off.</summary>
    public bool IsHeld => _owners.Count > 0;

    /// <summary>The UI wants the cursor shown (and the mouse not captured) exactly while the gate is held.</summary>
    public bool UiWantsCursor => IsHeld;

    public int OwnerCount => _owners.Count;

    public bool IsOpenBy(object owner) => _owners.Contains(owner ?? throw new ArgumentNullException(nameof(owner)));

    /// <summary>Adds <paramref name="owner"/>; opening twice counts once. True when this took the gate from released to held.</summary>
    public bool Open(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var wasHeld = IsHeld;
        _owners.Add(owner);
        return !wasHeld;
    }

    /// <summary>Removes <paramref name="owner"/>; an owner that isn't open is ignored. True when this released the gate.</summary>
    public bool Close(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return _owners.Remove(owner) && !IsHeld;
    }
}
