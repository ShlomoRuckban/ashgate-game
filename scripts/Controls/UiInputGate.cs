using Ashgate.Combat.Input;
using Godot;

namespace Ashgate.Controls;

/// <summary>
/// The one gate UI panels (system menu, dev console, later revive and results panels) use to take
/// gameplay input and the mouse. The first open owner disables every <see cref="PlayerInput"/> and
/// shows the cursor; only closing the last open owner gives input back, and the camera then takes
/// the mouse again on its next frame (<see cref="IMouseCapture.UiWantsCursor"/>).
/// </summary>
public static class UiInputGate
{
    private static readonly InputGate Gate = new();

    /// <summary>True while any owner is open.</summary>
    public static bool IsHeld => Gate.IsHeld;

    /// <summary>True while any owner is open: the cursor stays shown and the mouse uncaptured.</summary>
    public static bool UiWantsCursor => Gate.UiWantsCursor;

    public static int OwnerCount => Gate.OwnerCount;

    public static bool IsOpenBy(Node owner) => Gate.IsOpenBy(owner);

    /// <summary>Holds the gate for <paramref name="owner"/> (a node in the tree). Opening twice counts once.</summary>
    public static void Open(Node owner)
    {
        if (!Gate.Open(owner)) return;
        PlayerInput.SetEnabledInTree(owner.GetTree(), false);
        Input.MouseMode = Input.MouseModeEnum.Visible;
    }

    /// <summary>Lets go for <paramref name="owner"/>; input comes back only if no other owner is open.</summary>
    public static void Close(Node owner)
    {
        if (!Gate.Close(owner)) return;
        PlayerInput.SetEnabledInTree(owner.GetTree(), true);
    }
}
