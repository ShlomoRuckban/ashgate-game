namespace Ashgate.Combat.Damage;

/// <summary>
/// How long a hitbox stays on, counted in its owner's ticks: it only advances
/// when the owner calls <see cref="Step"/>. An owner that stops stepping (hit-stop)
/// keeps its hitbox on for the ticks it had left once it resumes.
/// </summary>
public sealed class HitboxLifetime
{
    /// <summary>Steps left in which the hitbox is live.</summary>
    public int TicksLeft { get; private set; }

    /// <summary>The current (or latest) activation, or -1 before the first.</summary>
    public long ActivationId { get; private set; } = -1;

    public bool IsActive => TicksLeft > 0;

    /// <summary>Starts activation <paramref name="activationId"/>, live for the next <paramref name="ticks"/> steps (at least 1).</summary>
    public void Activate(int ticks, long activationId)
    {
        TicksLeft = Math.Max(ticks, 1);
        ActivationId = activationId;
    }

    /// <summary>One owner tick. Returns true when the hitbox is live on this tick (and uses the tick up).</summary>
    public bool Step()
    {
        if (TicksLeft <= 0) return false;
        TicksLeft--;
        return true;
    }

    /// <summary>Switches the hitbox off now.</summary>
    public void Cancel() => TicksLeft = 0;
}
