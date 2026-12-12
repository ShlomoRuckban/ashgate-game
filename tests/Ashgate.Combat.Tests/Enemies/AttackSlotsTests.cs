using Ashgate.Combat.Enemies;

namespace Ashgate.Combat.Tests.Enemies;

public class AttackSlotsTests
{
    [Fact]
    public void At_most_the_slot_count_hold_a_slot_on_one_player_and_the_rest_wait_in_order()
    {
        var slots = new AttackSlots(2);
        Assert.True(slots.Request(1, 100));
        Assert.True(slots.Request(2, 100));
        Assert.False(slots.Request(3, 100));
        Assert.False(slots.Request(4, 100));
        Assert.Equal(new[] { 1UL, 2UL }, slots.Holders(100));
        Assert.Equal(new[] { 3UL, 4UL }, slots.Waiting(100));
        Assert.True(slots.IsWaiting(3));
        Assert.False(slots.HoldsAny(3));
    }

    [Fact]
    public void A_freed_slot_goes_to_the_one_that_waited_longest_and_asking_again_keeps_the_place()
    {
        var slots = new AttackSlots(1);
        slots.Request(1, 100);
        slots.Request(2, 100);
        slots.Request(3, 100);
        Assert.False(slots.Request(3, 100));
        Assert.False(slots.Request(2, 100));
        slots.Release(1);
        Assert.Equal(new[] { 2UL }, slots.Holders(100));
        Assert.False(slots.Request(1, 100));
        Assert.Equal(new[] { 3UL, 1UL }, slots.Waiting(100));
        slots.Release(2);
        Assert.True(slots.Holds(3, 100));
    }

    [Fact]
    public void Each_player_has_their_own_slots()
    {
        var slots = new AttackSlots(1);
        Assert.True(slots.Request(1, 100));
        Assert.True(slots.Request(2, 200));
        Assert.False(slots.Request(3, 100));
    }

    [Fact]
    public void Asking_for_another_player_leaves_the_old_slot_or_line()
    {
        var slots = new AttackSlots(1);
        slots.Request(1, 100);
        slots.Request(2, 100);
        Assert.True(slots.Request(1, 200));
        Assert.False(slots.Holds(1, 100));
        Assert.True(slots.Holds(2, 100));

        slots.Request(3, 200);
        Assert.True(slots.IsWaiting(3));
        Assert.False(slots.Request(3, 100));
        Assert.Empty(slots.Waiting(200));
    }

    [Fact]
    public void Releasing_a_waiting_enemy_or_one_with_nothing_is_safe()
    {
        var slots = new AttackSlots(1);
        slots.Release(9);
        slots.Request(1, 100);
        slots.Request(2, 100);
        slots.Release(2);
        Assert.Empty(slots.Waiting(100));
        Assert.Equal(new[] { 1UL }, slots.Holders(100));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(17)]
    public void A_bad_slot_count_falls_back_to_two(int count)
    {
        var slots = new AttackSlots(count);
        Assert.Equal(AttackSlots.DefaultSlotsPerPlayer, slots.SlotsPerPlayer);
        Assert.Single(slots.Problems);
    }

    [Fact]
    public void Ranged_slots_have_their_own_cap_and_line()
    {
        var slots = new AttackSlots(1, rangedSlotsPerPlayer: 2);
        Assert.True(slots.Request(1, 100));
        Assert.True(slots.Request(2, 100, SlotClass.Ranged));
        Assert.True(slots.Request(3, 100, SlotClass.Ranged));
        Assert.False(slots.Request(4, 100, SlotClass.Ranged));
        Assert.False(slots.Request(5, 100));
        Assert.Equal(new[] { 1UL }, slots.Holders(100));
        Assert.Equal(new[] { 2UL, 3UL }, slots.Holders(100, SlotClass.Ranged));
        Assert.Equal(new[] { 4UL }, slots.Waiting(100, SlotClass.Ranged));
        slots.Release(2);
        Assert.True(slots.Holds(4, 100, SlotClass.Ranged));
        Assert.Equal(new[] { 5UL }, slots.Waiting(100));
    }

    [Fact]
    public void Slot_class_none_always_may_attack_and_registers_nothing()
    {
        var slots = new AttackSlots(1);
        slots.Request(1, 100);
        Assert.True(slots.Request(2, 100, SlotClass.None));
        Assert.False(slots.HoldsAny(2));
        Assert.False(slots.IsWaiting(2));
        Assert.Equal(new[] { 1UL }, slots.Holders(100));
        Assert.Equal(0, slots.Cap(SlotClass.None));
        Assert.True(slots.HasFreeSlot(100, SlotClass.None));
    }

    [Fact]
    public void A_free_slot_means_room_and_nobody_waiting()
    {
        var slots = new AttackSlots(2);
        Assert.True(slots.HasFreeSlot(100));
        slots.Request(1, 100);
        Assert.True(slots.HasFreeSlot(100));
        slots.Request(2, 100);
        Assert.False(slots.HasFreeSlot(100));
        slots.Request(3, 100);
        slots.Release(1);
        Assert.False(slots.HasFreeSlot(100));
    }

    [Fact]
    public void A_bad_ranged_slot_count_falls_back_to_its_default()
    {
        var slots = new AttackSlots(2, rangedSlotsPerPlayer: 0);
        Assert.Equal(AttackSlots.DefaultRangedSlotsPerPlayer, slots.RangedSlotsPerPlayer);
        Assert.Single(slots.Problems);
    }

    [Fact]
    public void The_default_is_two_slots()
    {
        var slots = new AttackSlots();
        Assert.Equal(2, slots.SlotsPerPlayer);
        Assert.Empty(slots.Problems);
    }
}
