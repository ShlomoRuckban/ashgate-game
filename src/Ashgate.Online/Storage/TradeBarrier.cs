namespace Ashgate.Online.Storage;

/// <summary>
/// A two-phase save across two characters (plan assumption 11; <see cref="CharacterSaves.BeginTrade"/>): each side's
/// first-phase write (both received items added, the given ones still present) was taken when the barrier began, and no
/// later write of either side (the second phase or any other change) starts until both first-phase writes settled. A side
/// that stops writing before its first phase settled blocks the other side's later writes for good (<see cref="Blocked"/>):
/// its stored record still holds what it gave, so the items exist twice at worst, never lost.
/// </summary>
public sealed class TradeBarrier
{
    private bool _settledA;
    private bool _settledB;

    internal TradeBarrier(Guid a, Guid b)
    {
        A = a;
        B = b;
    }

    public Guid A { get; }

    public Guid B { get; }

    /// <summary>Both first-phase writes settled: the second phase may be saved.</summary>
    public bool Phase1Settled => _settledA && _settledB;

    /// <summary>A side stopped writing before its first-phase write settled; the other side's later writes never start.</summary>
    public bool Blocked { get; private set; }

    internal void SideSettled(Guid side)
    {
        if (side == A) _settledA = true;
        else if (side == B) _settledB = true;
    }

    internal void SideStopped(Guid side)
    {
        if ((side == A && !_settledA) || (side == B && !_settledB)) Blocked = true;
    }
}
