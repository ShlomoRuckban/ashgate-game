using System;
using Ashgate.Combat.Input;
using Ashgate.UI;
using Godot;

namespace Ashgate.Controls;

/// <summary>
/// The one gate UI panels (system menu, dev console, later revive and results panels) use to take
/// gameplay input and the mouse. While any owner is open every <see cref="PlayerInput"/> reads nothing
/// (it checks <see cref="IsHeld"/>; <see cref="PlayerInput.Enabled"/> stays gameplay's own) and the
/// cursor is shown. Closing the last owner gives input back, and the camera takes the mouse again on its
/// next frame (<see cref="IMouseCapture.UiWantsCursor"/>). The last opened owner is the <see cref="Top"/>:
/// only it handles keys, and it gets keyboard focus. Panels normally derive from <see cref="GatedPanel"/>.
/// </summary>
public static class UiInputGate
{
    private static readonly InputGate Gate = new();

    /// <summary>True while any owner is open.</summary>
    public static bool IsHeld => Gate.IsHeld;

    /// <summary>True while any owner is open: the cursor stays shown and the mouse uncaptured.</summary>
    public static bool UiWantsCursor => Gate.UiWantsCursor;

    public static int OwnerCount => Gate.OwnerCount;

    /// <summary>The most recently opened owner still open, or null.</summary>
    public static Node? Top => Gate.Top as Node;

    public static bool IsOpenBy(Node owner) => Gate.IsOpenBy(owner);

    public static bool IsTop(Node owner) => Gate.IsTop(owner);

    /// <summary>Where refused calls are reported; scenarios swap it to assert the report without logging an error.</summary>
    public static Action<string> ReportRefusal { get; set; } = DefaultReport;

    public static void DefaultReport(string message) => GD.PushError(message);

    /// <summary>
    /// Holds the gate for <paramref name="owner"/>, on top of the owners already open, and gives it keyboard
    /// focus (the panel below lets go of it). Opening twice counts once and keeps its place. A node outside the tree is refused (it would
    /// never close from <c>_ExitTree</c>): reported, nothing changes, returns false. With <paramref name="takesKeys"/>
    /// false the owner goes under the open owners instead (<see cref="InputGate.OpenBelow"/>): the top and its focus stay.
    /// </summary>
    public static bool Open(Node owner, bool takesKeys = true)
    {
        if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree())
        {
            ReportRefusal($"[input gate] refused to open for '{(GodotObject.IsInstanceValid(owner) ? owner.Name : "a freed node")}': not inside the tree");
            return false;
        }
        if (Gate.IsOpenBy(owner)) return true;
        if (!takesKeys)
        {
            if (Gate.OpenBelow(owner)) Input.MouseMode = Input.MouseModeEnum.Visible;
            return true;
        }
        if (Gate.Top is GatedPanel below && GodotObject.IsInstanceValid(below)) below.ReleaseOwnFocus();
        if (Gate.Open(owner)) Input.MouseMode = Input.MouseModeEnum.Visible;
        FocusTop();
        return true;
    }

    /// <summary>
    /// Lets go for <paramref name="owner"/>; input comes back only if no other owner is open. If it was the
    /// top, keyboard focus goes to the new top.
    /// </summary>
    public static void Close(Node owner)
    {
        var wasTop = Gate.IsTop(owner);
        Gate.Close(owner);
        if (wasTop) FocusTop();
    }

    private static void FocusTop()
    {
        if (Gate.Top is GatedPanel panel && GodotObject.IsInstanceValid(panel) && panel.IsInsideTree()) panel.TakeFocus();
    }
}
