using Ashgate.Combat.Items;
using Ashgate.Combat.Loot;
using Ashgate.Online.Protocol;

namespace Ashgate.Online.Requests;

/// <summary>
/// What a request did. <see cref="Refusal"/> is <see cref="RequestRefusal.None"/> when it was done; <see cref="Changed"/> says
/// whether the player's state changed (a refused request never changes it, and some done ones don't, such as putting a skill
/// in the slot it is already in; a level the handler caught up first counts too). <see cref="Revision"/> is the player's revision after it.
/// </summary>
public sealed record RequestResult(RequestKind Kind, RequestRefusal Refusal, long Revision)
{
    public bool Done => Refusal == RequestRefusal.None;

    public bool Changed { get; init; }

    /// <summary>Why the player or the item was frozen, with <see cref="RequestRefusal.PlayerFrozen"/> or <see cref="RequestRefusal.ItemFrozen"/>.</summary>
    public FreezeReason Freeze { get; init; }

    /// <summary>A split's new bag slot, or a placed rune's board slot (0-based); -1 otherwise.</summary>
    public int Slot { get; init; } = -1;

    /// <summary>An enhancement attempt's roll (also when it failed); null for any other request or a refused attempt.</summary>
    public EnhanceOutcome? Enhance { get; init; }

    /// <summary>The items an opened chest gave, with their new ids.</summary>
    public IReadOnlyList<ItemInstance> Opened { get; init; } = [];

    /// <summary>The drop a done drop request laid on the floor (the server's glue settles and shows it).</summary>
    public GroundDrop? Dropped { get; init; }

    /// <summary>The skills a tree reset unlearned (also taken off the skillbar).</summary>
    public IReadOnlyList<string> Unlearned { get; init; } = [];

    /// <summary>The result message for the client, answering the request it sent as <paramref name="sequence"/>.</summary>
    public RequestResultMessage ToMessage(uint sequence) => new(sequence, Kind, Refusal, Freeze, Revision, Slot, Enhance, ValueList<ItemInstance>.Of(Opened));
}

/// <summary>An enhancement attempt's roll: whether it succeeded, the levels before and after and the materials it used up.</summary>
public sealed record EnhanceOutcome(bool Succeeded, int LevelBefore, int LevelAfter, int MaterialsUsed)
{
    public static EnhanceOutcome From(EnhanceResult result) => new(result.Succeeded, result.LevelBefore, result.LevelAfter, result.MaterialsUsed);
}
