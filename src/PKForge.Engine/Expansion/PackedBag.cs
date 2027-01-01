using System.Buffers.Binary;
using PKForge.Domain;

namespace PKForge.Engine.Expansion;

/// <summary>
/// Platinum Emerald's bag, measured on one real save (no source is public). Items, balls and the PC keep 20 bits per
/// item, back to back from the lowest bit: 10 of id, 10 of count, without the security key. The items pocket opens with
/// a 16-bit mark. Key items are plain ids after their own mark. Only berries keep the usual id and keyed count.
/// Every pocket holds ids of pokeemerald-expansion's list; the key items also hold ids past it, the game's own.
/// The flags between the key items and the berries (0x690 to 0x748) are not understood, so TMs are not listed. Reading only.
/// </summary>
public static class PackedBag
{
    private const int Balls = 0x4D2, Pc = 0x4FA, Items = 0x560, KeyItems = 0x5D8, KeyEnd = 0x690, Berries = 0x748, BerryEnd = 0x848;
    private const int ItemsMark = 0xFE7E, KeyMark = 0xFE7D;

    /// <summary>The pockets, or none when the marks are not where the measured save has them.</summary>
    public static IReadOnlyList<BagPouch> Read(ReadOnlySpan<byte> block1, ushort key)
    {
        if (block1.Length < BerryEnd || BinaryPrimitives.ReadUInt16LittleEndian(block1[Items..]) != ItemsMark || BinaryPrimitives.ReadUInt16LittleEndian(block1[KeyItems..]) != KeyMark) return [];
        List<BagItem> keys = [], berries = [];
        for (var o = KeyItems + 2; o < KeyEnd && BinaryPrimitives.ReadUInt16LittleEndian(block1[o..]) is > 0 and var id; o += 2) keys.Add(new(id, 1));
        for (var o = Berries; o < BerryEnd; o += 4)
            if (BinaryPrimitives.ReadUInt16LittleEndian(block1[o..]) is > 0 and var id) berries.Add(new(id, BinaryPrimitives.ReadUInt16LittleEndian(block1[(o + 2)..]) ^ key));
        return [new("Items", Packed(block1[(Items + 2)..KeyItems])), new("Balls", Packed(block1[Balls..Pc])), new("Berries", berries), new("KeyItems", keys), new("PCItems", Packed(block1[Pc..Items]))];
    }

    /// <summary>The name an item id of this bag has in the expansion, or null for the game's own. Only for reading: the
    /// session itself still offers no item, because nothing written with one was ever opened in the game.</summary>
    public static string? NameOf(int id) => ExpansionData.SharedSince18.ItemNames() is var names && (uint)id < (uint)names.Count && names[id].Length > 0 ? names[id] : null;

    private static List<BagItem> Packed(ReadOnlySpan<byte> pocket)
    {
        List<BagItem> items = [];
        for (var bit = 0; bit + 20 <= pocket.Length * 8; bit += 20)
        {
            var value = (pocket[bit / 8] | pocket[bit / 8 + 1] << 8 | pocket[bit / 8 + 2] << 16) >> bit % 8 & 0xFFFFF;
            if (value != 0) items.Add(new(value & 0x3FF, value >> 10));
        }
        return items;
    }
}
