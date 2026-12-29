using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Online.Requests;

namespace Ashgate.UI;

/// <summary>
/// The windows' text for a refused request (placeholder text, PROVENANCE.md): the server's own reasons here, a rule's reason
/// in the text each window already had for that rule (<see cref="RefusalMap"/> gives the rule's value back).
/// </summary>
public static class RequestText
{
    /// <summary>Why nothing drops in town (placeholder text).</summary>
    public const string DropInTownText = "nothing can be dropped in town";

    /// <summary>Why nothing drops once the floor is about to go: leaving the dungeon clears the floor (placeholder text).</summary>
    public const string FloorClearsText = "the floor clears when you leave";

    /// <summary>Why a split or a chest opening is refused while the server has too few item ids left (placeholder text).</summary>
    public const string NoItemIdsText = "no new item can be made right now, try again shortly";

    /// <summary>Why nothing drops in a networked dungeon yet (placeholder text).</summary>
    public const string DropInDungeonText = "nothing can be dropped in a dungeon yet";

    /// <summary>Shown while a request waits for the town's answer, also when another press is ignored meanwhile (placeholder text).</summary>
    public const string WaitingText = "Waiting for the town...";

    /// <summary>A request that couldn't be sent: no connection to the town (placeholder text).</summary>
    public const string NotSentText = "Not sent: there is no connection to the town.";

    /// <summary>The text for a reason the server gives itself (not a rule's), or null for a rule's reason.</summary>
    public static string? Server(RequestRefusal refusal, FreezeReason freeze) => refusal switch
    {
        RequestRefusal.RateLimited => "too many requests at once, try again in a moment",
        RequestRefusal.PlayerFrozen => $"your character can't change right now ({Frozen(freeze)})",
        RequestRefusal.ItemFrozen => $"it is held ({Frozen(freeze)})",
        RequestRefusal.ItemNotHeld => "you no longer hold it",
        RequestRefusal.WrongPlace => "it is no longer where it was",
        RequestRefusal.DropInTown => DropInTownText,
        RequestRefusal.FloorClosing => FloorClearsText,
        RequestRefusal.NoItemIds => NoItemIdsText,
        RequestRefusal.DropInDungeon => DropInDungeonText,
        RequestRefusal.Unusable => "it is a stored item the current game data can't use",
        RequestRefusal.ChestCap => "you hold the most unopened chests already",
        RequestRefusal.Unmapped => "the server refused it",
        _ => null,
    };

    /// <summary>Why the server froze the player or the item (placeholder text).</summary>
    public static string Frozen(FreezeReason reason) => reason switch
    {
        FreezeReason.Trade => "offered in a trade",
        FreezeReason.ThrownDrop => "it lies on the floor",
        FreezeReason.DungeonStart => "the dungeon is starting",
        FreezeReason.Leaving => "leaving the town",
        _ => "frozen",
    };

    /// <summary>An item or rune board request's refusal, in the inventory window's or rune board's words.</summary>
    public static string Item(RequestRefusal refusal, FreezeReason freeze, System.Func<ItemRefusal, string> rule) =>
        Server(refusal, freeze) ?? (RefusalMap.ToItem(refusal) is { } item ? rule(item) : refusal.ToString());

    /// <summary>Why an unoffered item's enhancement is refused while the material is offered (placeholder text).</summary>
    public const string MaterialOfferedText = "the enhancement material is offered in a trade";

    /// <summary>Why a chest stays shut while a stack it would add to is offered (placeholder text).</summary>
    public const string ChestStackOfferedText = "a stack it would add to is offered in a trade";

    /// <summary>
    /// An enhancement request's refusal, in the inventory window's words. <paramref name="itemOffered"/>: the item itself is in
    /// the player's trade offer, so a trade freeze that isn't its own is the material's.
    /// </summary>
    public static string Enhance(RequestRefusal refusal, FreezeReason freeze, bool itemOffered = true) =>
        refusal == RequestRefusal.ItemFrozen && freeze == FreezeReason.Trade && !itemOffered ? MaterialOfferedText
        : Server(refusal, freeze) ?? (RefusalMap.ToEnhance(refusal) is { } e ? InventoryWindow.EnhanceRefusalText(e) : refusal.ToString());

    /// <summary>A skill tree request's refusal, in the skill window's words.</summary>
    public static string Tree(RequestRefusal refusal, FreezeReason freeze) =>
        Server(refusal, freeze) ?? (RefusalMap.ToTree(refusal) is { } t ? SkillWindow.Refusal(t) : refusal.ToString());

    /// <summary>The skillbar rule's result a refusal maps back to, or null for the server's own reasons.</summary>
    public static SkillbarResult? Skillbar(RequestRefusal refusal) => RefusalMap.ToSkillbar(refusal);
}
