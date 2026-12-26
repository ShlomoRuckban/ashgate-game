namespace Ashgate.Online.Storage;

/// <summary>
/// A two-phase save across two characters, so a failed trade save can duplicate an item but never lose one
/// (<see cref="CharacterSaves.BeginTrade(Guid, Guid)"/>): each
/// side's first-phase write (both received items added, the given ones still present) was taken when the barrier began, and
/// no later write of either side (the second phase or any other change) starts until both first-phase writes settled. With
/// a <see cref="First"/> side, the other side's later writes also wait until a write of <see cref="First"/> after its first
/// phase settled (its first phase holds received items only where its record can't use them). A side that stops writing
/// before what the other waits for settled blocks the other side's later writes for good (<see cref="Blocked"/>): its
/// stored record still holds what it gave, so the items exist twice at worst, never lost.
/// </summary>
public sealed class TradeBarrier
{
    private bool _settledA;
    private bool _settledB;
    private bool _firstSecondSettled;
    private bool _wroteAfterA;
    private bool _wroteAfterB;

    internal TradeBarrier(Guid a, Guid b, Guid? first = null)
    {
        if (first is { } f && f != a && f != b) throw new ArgumentException("the first side must be one of the two", nameof(first));
        A = a;
        B = b;
        First = first;
    }

    public Guid A { get; }

    public Guid B { get; }

    /// <summary>The side whose second phase is saved before the other's, or null when their order doesn't matter.</summary>
    public Guid? First { get; }

    /// <summary>Both first-phase writes settled: the second phase may be saved (by <see cref="First"/> first, when set).</summary>
    public bool Phase1Settled => _settledA && _settledB;

    /// <summary>Nothing of either side waits on this barrier any more.</summary>
    public bool Done => Phase1Settled && (First is null || _firstSecondSettled);

    /// <summary>Both sides saved a write after their first phases, so neither stored record still holds what its side gave.</summary>
    public bool Finished => Phase1Settled && _wroteAfterA && _wroteAfterB;

    /// <summary>A side stopped writing before what the other side waits for settled; the other side's later writes never start.</summary>
    public bool Blocked { get; private set; }

    /// <summary>Whether a later write of <paramref name="side"/> may start now.</summary>
    internal bool MayStart(Guid side) => Phase1Settled && (First is not { } first || first == side || _firstSecondSettled);

    internal void SideSettled(Guid side)
    {
        if (side == A) _settledA = true;
        else if (side == B) _settledB = true;
    }

    /// <summary>A write of <paramref name="side"/> that waited on this barrier settled.</summary>
    internal void SideWroteAfter(Guid side)
    {
        if (!Phase1Settled) return;
        if (side == A) _wroteAfterA = true;
        else if (side == B) _wroteAfterB = true;
        if (side == First) _firstSecondSettled = true;
    }

    internal void SideStopped(Guid side)
    {
        if ((side == A && !_settledA) || (side == B && !_settledB) || (side == First && !_firstSecondSettled)) Blocked = true;
    }
}
