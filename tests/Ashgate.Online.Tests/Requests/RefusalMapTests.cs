using Ashgate.Combat.Items;
using Ashgate.Combat.Skills;
using Ashgate.Online.Requests;

namespace Ashgate.Online.Tests.Requests;

/// <summary>Every refusal reason the rules have comes back to the client as its own value.</summary>
public class RefusalMapTests
{
    private static void EveryReasonHasItsOwnValue<T>(Func<T, RequestRefusal> map, T done) where T : struct, Enum
    {
        var seen = new Dictionary<RequestRefusal, T>();
        foreach (var value in Enum.GetValues<T>())
        {
            var mapped = map(value);
            Assert.True(Enum.IsDefined(mapped), $"{typeof(T).Name}.{value}");
            Assert.NotEqual(RequestRefusal.Unmapped, mapped);
            Assert.Equal(EqualityComparer<T>.Default.Equals(value, done), mapped == RequestRefusal.None);
            Assert.True(seen.TryAdd(mapped, value), $"{typeof(T).Name}.{value} and .{(seen.TryGetValue(mapped, out var other) ? other : default)} both map to {mapped}");
        }
    }

    [Fact]
    public void Item_refusals() => EveryReasonHasItsOwnValue<ItemRefusal>(RefusalMap.From, ItemRefusal.None);

    [Fact]
    public void Enhancement_refusals() => EveryReasonHasItsOwnValue<EnhanceRefusal>(RefusalMap.From, EnhanceRefusal.None);

    [Fact]
    public void Skill_tree_refusals() => EveryReasonHasItsOwnValue<SkillTreeResult>(RefusalMap.From, SkillTreeResult.Done);

    [Fact]
    public void Skillbar_refusals() => EveryReasonHasItsOwnValue<SkillbarResult>(RefusalMap.From, SkillbarResult.Done);

    [Fact]
    public void A_shared_meaning_shares_one_value()
    {
        Assert.Equal(RefusalMap.From(ItemRefusal.RunActive), RefusalMap.From(EnhanceRefusal.DuringRun));
        Assert.Equal(RefusalMap.From(ItemRefusal.RunActive), RefusalMap.From(SkillTreeResult.RunActive));
        Assert.Equal(RefusalMap.From(ItemRefusal.LevelTooLow), RefusalMap.From(SkillTreeResult.LevelTooLow));
        Assert.Equal(RefusalMap.From(SkillTreeResult.NotLearned), RefusalMap.From(SkillbarResult.NotLearned));
        Assert.Equal(RefusalMap.From(ItemRefusal.Unusable), RefusalMap.From(EnhanceRefusal.Unusable));
    }

    [Fact]
    public void The_refusal_numbers_never_change()
    {
        Assert.Equal(0, (byte)RequestRefusal.None);
        Assert.Equal(1, (byte)RequestRefusal.RateLimited);
        Assert.Equal(3, (byte)RequestRefusal.ItemFrozen);
        Assert.Equal(35, (byte)RequestRefusal.RunActive);
        Assert.Equal(40, (byte)RequestRefusal.ChestCap);
        Assert.Equal(53, (byte)RequestRefusal.NotEnoughMaterials);
        Assert.Equal(72, (byte)RequestRefusal.NotABranch);
        Assert.Equal(82, (byte)RequestRefusal.SlotAlreadyEmpty);
        Assert.Equal(3, (byte)FreezeReason.DungeonStart);
        Assert.Equal(15, (byte)RequestKind.ClearSkillbarSlot);
    }
}
