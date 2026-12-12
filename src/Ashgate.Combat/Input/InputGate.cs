using System;
using System.Collections.Generic;

namespace Ashgate.Combat.Input;

/// <summary>
/// Shared gate for gameplay input and the mouse. Every open UI panel (system menu, dev console,
/// later revive and results panels) is an owner; the gate is held while at least one owner is
/// open and releases only when the last one closes, in any order. Owners are kept in open order:
/// the last one opened is the <see cref="Top"/>, the panel that handles keys.
/// </summary>
public sealed class InputGate
{
    private readonly List<object> _owners = [];

    /// <summary>True while any owner is open: gameplay input is off.</summary>
    public bool IsHeld => _owners.Count > 0;

    /// <summary>The UI wants the cursor shown (and the mouse not captured) exactly while the gate is held.</summary>
    public bool UiWantsCursor => IsHeld;

    public int OwnerCount => _owners.Count;

    /// <summary>The most recently opened owner still open, or null when the gate is released.</summary>
    public object? Top => _owners.Count > 0 ? _owners[^1] : null;

    /// <summary>Open owners, oldest first.</summary>
    public IReadOnlyList<object> Owners => _owners;

    public bool IsOpenBy(object owner) => IndexOf(owner ?? throw new ArgumentNullException(nameof(owner))) >= 0;

    public bool IsTop(object owner) => ReferenceEquals(Top, owner ?? throw new ArgumentNullException(nameof(owner)));

    /// <summary>
    /// Adds <paramref name="owner"/> on top; opening an owner that is already open changes nothing (it keeps
    /// its place). True when this took the gate from released to held.
    /// </summary>
    public bool Open(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (IndexOf(owner) >= 0) return false;
        _owners.Add(owner);
        return _owners.Count == 1;
    }

    /// <summary>
    /// Adds <paramref name="owner"/> under every open owner, for a panel that takes no keys (the revive panel): it holds
    /// the gate but leaves the top, and the keys, to the panels already open. Opening an owner that is already open
    /// changes nothing. True when this took the gate from released to held.
    /// </summary>
    public bool OpenBelow(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (IndexOf(owner) >= 0) return false;
        _owners.Insert(0, owner);
        return _owners.Count == 1;
    }

    /// <summary>
    /// Removes <paramref name="owner"/> wherever it is; an owner that isn't open is ignored. The next most
    /// recent owner becomes the top. True when this released the gate.
    /// </summary>
    public bool Close(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var index = IndexOf(owner);
        if (index < 0) return false;
        _owners.RemoveAt(index);
        return _owners.Count == 0;
    }

    private int IndexOf(object owner)
    {
        for (var i = 0; i < _owners.Count; i++)
            if (ReferenceEquals(_owners[i], owner)) return i;
        return -1;
    }
}
