namespace Ashgate.Controls;

/// <summary>Who owns the mouse capture for a <see cref="PlayerInput"/> (the player camera).</summary>
public interface IMouseCapture
{
    /// <summary>False after a focus loss, until a click or <see cref="Recapture"/>.</summary>
    bool CaptureWanted { get; }

    void Recapture();
}
