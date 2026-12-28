using Ashgate.Controls;
using Godot;

namespace Ashgate.UI;

/// <summary>
/// Base for UI panels that take gameplay input and the cursor while open (system menu, dev console, later
/// revive and results panels). <see cref="Open"/> and <see cref="Close"/> hold and release the
/// <see cref="UiInputGate"/>; leaving the tree lets go of it, and coming back while still open takes it again,
/// so a freed or moved panel never leaves the gate stuck. Subclasses that override <c>_EnterTree</c> or
/// <c>_ExitTree</c> must call the base.
/// </summary>
public partial class GatedPanel : CanvasLayer
{
    public bool IsOpen { get; private set; }

    /// <summary>True when this panel is the top open owner of the gate: the one that handles keys.</summary>
    public bool IsTop => UiInputGate.IsTop(this);

    public void Open()
    {
        if (IsOpen || !CanOpen()) return;
        // Shown before taking the gate, which gives it focus: a hidden control can't take focus.
        IsOpen = true;
        ShowPanel(true);
        if (UiInputGate.Open(this, TakesKeys)) return;
        IsOpen = false;
        ShowPanel(false);
    }

    public void Close()
    {
        if (!IsOpen) return;
        ReleaseOwnFocus();
        IsOpen = false;
        ShowPanel(false);
        UiInputGate.Close(this);
        OnClosed();
    }

    /// <summary>Called by the gate when this panel becomes the top: give the panel's main control keyboard focus.</summary>
    public virtual void TakeFocus()
    {
    }

    /// <summary>Releases keyboard focus if one of this panel's controls has it (a panel opened over this one).</summary>
    public void ReleaseOwnFocus()
    {
        if (IsInsideTree() && GetViewport().GuiGetFocusOwner() is { } focus && IsAncestorOf(focus)) focus.ReleaseFocus();
    }

    /// <summary>
    /// False for a panel that handles no keys (the revive panel): it opens under the panels already open, so it never
    /// takes the keys or the focus from them.
    /// </summary>
    protected virtual bool TakesKeys => true;

    /// <summary>Whether this panel takes the keys while open (<see cref="TakesKeys"/>).</summary>
    public bool HandlesKeys => TakesKeys;

    /// <summary>False refuses an <see cref="Open"/> (for example, the console doesn't open over the menu).</summary>
    protected virtual bool CanOpen() => true;

    /// <summary>Shows or hides the panel's controls.</summary>
    protected virtual void ShowPanel(bool shown)
    {
    }

    /// <summary>Runs after the panel has closed and let go of the gate.</summary>
    protected virtual void OnClosed()
    {
    }

    public override void _EnterTree()
    {
        if (IsOpen) UiInputGate.Open(this, TakesKeys);
    }

    public override void _ExitTree() => UiInputGate.Close(this);
}
