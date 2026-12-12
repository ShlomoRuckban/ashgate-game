namespace Ashgate.Controls;

/// <summary>Who owns the mouse capture for a <see cref="PlayerInput"/> (the player camera).</summary>
public interface IMouseCapture
{
    /// <summary>False after a focus loss, until a click or <see cref="Recapture"/>.</summary>
    bool CaptureWanted { get; }

    /// <summary>
    /// True while any UI panel holds the <see cref="UiInputGate"/>: the cursor stays shown and the mouse
    /// is never captured, even after <see cref="Recapture"/>, until the last panel closes.
    /// </summary>
    bool UiWantsCursor { get; }

    void Recapture();
}
