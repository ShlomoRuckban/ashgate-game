using Ashgate.Online.Protocol;

namespace Ashgate.Online.Tests.Protocol;

/// <summary>
/// The largest player item state a client is ever sent, laid out like the backend's item state (an item is its id,
/// definition id, rarity, level and count, plus the slot's unusable flag; chests are sent as a count only), must fit one packet.
/// </summary>
public class PlayerStateLimitTests
{
    private const MessageKind TestStateKind = (MessageKind)200;
    private const int MaxDefinitionIdBytes = 64;
    private const int MaxEquipmentSlotIdBytes = 32;

    private sealed record Item(long Id, string DefinitionId, byte Rarity, byte Level, int Count, bool Unusable);

    private sealed record TestItemState(
        IReadOnlyList<(ushort Slot, Item Item)> Bag,
        IReadOnlyList<(string Slot, Item Item)> Equipment,
        IReadOnlyList<(ushort Slot, Item Item)> Runes,
        ushort ChestCount) : IMessage
    {
        public MessageKind Kind => TestStateKind;

        public void Write(PacketWriter w)
        {
            w.U16((ushort)Bag.Count);
            foreach (var (slot, item) in Bag) { w.U16(slot); WriteItem(w, item); }
            w.U8((byte)Equipment.Count);
            foreach (var (slot, item) in Equipment) { w.Text(slot, 1, MaxEquipmentSlotIdBytes); WriteItem(w, item); }
            w.U8((byte)Runes.Count);
            foreach (var (slot, item) in Runes) { w.U16(slot); WriteItem(w, item); }
            w.U16(ChestCount);
        }

        private static void WriteItem(PacketWriter w, Item item)
        {
            w.I64(item.Id);
            w.Text(item.DefinitionId, 1, MaxDefinitionIdBytes);
            w.U8(item.Rarity);
            w.U8(item.Level);
            w.I32(item.Count);
            w.U8(item.Unusable ? (byte)1 : (byte)0);
        }

        public static IMessage? Read(PacketReader r)
        {
            var bag = new List<(ushort, Item)>();
            var equipment = new List<(string, Item)>();
            var runes = new List<(ushort, Item)>();
            if (!r.U16(out var bagCount)) return null;
            for (var i = 0; i < bagCount; i++)
                if (r.U16(out var slot) && ReadItem(r) is { } item) bag.Add((slot, item)); else return null;
            if (!r.U8(out var equipCount)) return null;
            for (var i = 0; i < equipCount; i++)
                if (r.Text(1, MaxEquipmentSlotIdBytes, out var slot) && ReadItem(r) is { } item) equipment.Add((slot, item)); else return null;
            if (!r.U8(out var runeCount)) return null;
            for (var i = 0; i < runeCount; i++)
                if (r.U16(out var slot) && ReadItem(r) is { } item) runes.Add((slot, item)); else return null;
            if (!r.U16(out var chests)) return null;
            return new TestItemState(bag, equipment, runes, chests);
        }

        private static Item? ReadItem(PacketReader r) =>
            r.I64(out var id) && r.Text(1, MaxDefinitionIdBytes, out var def) && r.U8(out var rarity) && r.U8(out var level) && r.I32(out var count) && r.U8(out var unusable)
                ? new Item(id, def, rarity, level, count, unusable == 1)
                : null;
    }

    [Fact]
    public void The_largest_player_item_state_fits_its_kinds_limit()
    {
        static Item Full(long id) => new(long.MaxValue - id, new string('d', MaxDefinitionIdBytes), 4, 20, int.MaxValue, true);
        var state = new TestItemState(
            Enumerable.Range(0, 500).Select(i => ((ushort)i, Full(i))).ToList(),
            Enumerable.Range(0, 32).Select(i => (new string((char)('a' + i % 26), MaxEquipmentSlotIdBytes), Full(1000 + i))).ToList(),
            Enumerable.Range(0, 100).Select(i => ((ushort)i, Full(2000 + i))).ToList(),
            200);
        var catalog = MessageCatalog.Protocol.With(new MessageType(TestStateKind, MessageCatalog.MaxPacketBytes, MessageDirection.ServerToClient, TestItemState.Read));

        Assert.True(MessageCodec.TryEncode(state, out var packet, out var refusal, catalog), $"refused: {refusal}");
        Assert.True(packet.Length <= MessageCatalog.MaxPacketBytes, $"{packet.Length} bytes");

        var decoded = MessageCodec.Decode(packet, catalog);
        Assert.Null(decoded.Refusal);
        var back = Assert.IsType<TestItemState>(decoded.Message);
        Assert.Equal(state.Bag, back.Bag);
        Assert.Equal(state.Equipment, back.Equipment);
        Assert.Equal(state.Runes, back.Runes);
        Assert.Equal(200, back.ChestCount);
    }
}
