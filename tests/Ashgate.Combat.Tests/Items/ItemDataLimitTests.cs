using Ashgate.Combat.Items;

namespace Ashgate.Combat.Tests.Items;

/// <summary>
/// The data limits the backend can store (M8 plan, M8.2b), checked when the data loads: each value at its edge is accepted
/// and one past it is fixed or refused with one line.
/// </summary>
public class ItemDataLimitTests
{
    private static string Id(int length) => "gear." + new string('a', length - "gear.".Length);

    private static ItemData Gear(string id) => new() { Id = id, Name = "Test", Kind = ItemKind.Gear, Slot = "weapon", Stats = [new ItemStats { MaxMp = 1 }] };

    [Fact]
    public void A_definition_id_of_64_characters_is_accepted_and_one_of_65_is_refused_with_one_line()
    {
        Assert.True(Gear(Id(64)).TrySanitize(null, out _, out var none));
        Assert.Empty(none);
        Assert.False(Gear(Id(65)).TrySanitize(null, out _, out var problems));
        Assert.Equal([$"item id '{Id(65)}' must be dot-separated lower case segments (letters, digits, _) of at most 64 characters; refused"], problems);
    }

    [Fact]
    public void An_enhancement_material_id_past_64_characters_falls_back_with_one_line()
    {
        var edge = "material." + new string('s', 64 - "material.".Length);
        Assert.Equal(edge, new EnhancementTuning { MaterialId = edge }.Sanitized(out var none).MaterialId);
        Assert.Empty(none);
        var clean = new EnhancementTuning { MaterialId = edge + "s" }.Sanitized(out var problems);
        Assert.Equal("material.enhancement_stone", clean.MaterialId);
        Assert.Single(problems);
    }

    [Fact]
    public void An_equipment_slot_id_of_32_characters_is_accepted_and_one_of_33_is_dropped_with_one_line()
    {
        var edge = new string('s', 32);
        Assert.Equal(["weapon", edge], new ItemTuning { EquipmentSlots = ["weapon", edge] }.Sanitized(out var none).EquipmentSlots);
        Assert.Empty(none);
        var clean = new ItemTuning { EquipmentSlots = ["weapon", edge + "s"] }.Sanitized(out var problems);
        Assert.Equal(["weapon"], clean.EquipmentSlots);
        Assert.Equal([$"EquipmentSlots '{edge}s' is longer than 32 characters; dropped"], problems);
    }

    [Fact]
    public void Thirty_two_equipment_slots_are_accepted_and_a_33rd_is_dropped_with_one_line()
    {
        var slots = Enumerable.Range(1, 33).Select(i => $"slot_{i}").ToArray();
        Assert.Equal(32, new ItemTuning { EquipmentSlots = slots[..32] }.Sanitized(out var none).EquipmentSlots.Count);
        Assert.Empty(none);
        var clean = new ItemTuning { EquipmentSlots = slots }.Sanitized(out var problems);
        Assert.Equal(slots[..32], clean.EquipmentSlots);
        Assert.Equal(["EquipmentSlots has 33 slots, at most 32; the rest are dropped"], problems);
    }

    [Fact]
    public void An_enhancement_max_level_of_20_is_accepted_and_21_falls_back_with_one_line()
    {
        var chances = Enumerable.Repeat(50, 20).ToArray();
        Assert.Equal(20, new EnhancementTuning { MaxLevel = 20, ChancePercent = chances }.Sanitized(out var none).MaxLevel);
        Assert.Empty(none);
        Assert.Equal(10, new EnhancementTuning { MaxLevel = 21 }.Sanitized(out var problems).MaxLevel);
        Assert.Equal(["MaxLevel 21 must be 1 to 20; using 10"], problems);
    }

    [Fact]
    public void An_inventory_of_500_slots_is_accepted_and_501_falls_back_with_one_line()
    {
        Assert.Equal(500, new ItemTuning { InventorySlots = 500 }.Sanitized(out var none).InventorySlots);
        Assert.Empty(none);
        Assert.Equal(40, new ItemTuning { InventorySlots = 501 }.Sanitized(out var problems).InventorySlots);
        Assert.Equal(["InventorySlots 501 must be 1 to 500; using 40"], problems);
    }

    [Fact]
    public void A_pending_chest_cap_of_200_is_accepted_and_201_falls_back_with_one_line()
    {
        Assert.Equal(200, new ItemTuning { MaxPendingChests = 200 }.Sanitized(out var none).MaxPendingChests);
        Assert.Empty(none);
        Assert.Equal(1, new ItemTuning { MaxPendingChests = 1 }.Sanitized(out var low).MaxPendingChests);
        Assert.Empty(low);
        Assert.Equal(200, new ItemTuning { MaxPendingChests = 201 }.Sanitized(out var problems).MaxPendingChests);
        Assert.Equal(["MaxPendingChests 201 must be 1 to 200; using 200"], problems);
        Assert.Equal(200, new ItemTuning { MaxPendingChests = 0 }.Sanitized(out var zero).MaxPendingChests);
        Assert.Single(zero);
    }
}
