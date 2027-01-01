using System.Buffers.Binary;
using PKForge.Domain;

namespace PKForge.Engine.Expansion;

/// <summary>
/// Platinum Emerald's bag, measured on one real save and checked line by line against the game's own bag screens (no
/// source is public). Items, balls and the PC keep 20 bits per item, back to back from the lowest bit: 10 of id, 10 of
/// count, without the security key. The items pocket opens with a 16-bit mark. Key items are plain ids after their own
/// mark. Only berries keep the usual id and keyed count. The ids are pokeemerald-expansion's; the key items also hold
/// ids past that list, the game's own. The flags between the key items and the berries (0x690 to 0x748) are not
/// understood, so TMs are not listed.
/// </summary>
public static class PackedBag
{
    private const int Balls = 0x4D2, Pc = 0x4FA, Items = 0x560, KeyItems = 0x5D8, KeyEnd = 0x690, Berries = 0x748, BerryEnd = 0x848;
    private const int ItemsMark = 0xFE7E, KeyMark = 0xFE7D, MaxCount = 99;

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

    // The game's own key items, by the names its bag shows.
    private static readonly Dictionary<int, string> Own = new() { [898] = "Works Key", [914] = "Vs. Recorder" };

    public static string? NameOf(int id) => Own.GetValueOrDefault(id);

    /// <summary>What a pocket may receive: items generation 4 already had, in the ids measured. Key items receive none,
    /// and the PC only what it holds, because its size was not measured.</summary>
    public static IReadOnlyList<int> Legal(string pouch, IReadOnlyList<BagPouch> bag)
    {
        var held = bag.FirstOrDefault(p => p.Name == pouch)?.Items.Select(i => i.Id) ?? [];
        var (first, last) = pouch switch { "Balls" => (1, 21), "Items" => (28, 513), "Berries" => (514, 581), _ => (1, 0) };
        if (pouch == "KeyItems") return [];
        var names = ExpansionData.PlatinumEmerald.ItemNames();
        return [.. held.Concat(Enumerable.Range(first, last - first + 1).Where(id => FourthGeneration.Value.Contains(names[id]) && !names[id].EndsWith(" Mail", StringComparison.Ordinal))).Distinct().Order()];
    }

    /// <summary>The names of what Platinum's own bag holds, key items and machines aside.</summary>
    private static readonly Lazy<HashSet<string>> FourthGeneration = new(() =>
    {
        var names = PKHeX.Core.GameInfo.GetStrings("en").GetItemStrings(PKHeX.Core.EntityContext.Gen4);
        HashSet<string> known = [];
        foreach (var type in (PKHeX.Core.InventoryType[])[PKHeX.Core.InventoryType.Items, PKHeX.Core.InventoryType.Medicine, PKHeX.Core.InventoryType.Balls, PKHeX.Core.InventoryType.Berries, PKHeX.Core.InventoryType.BattleItems])
            foreach (var id in PKHeX.Core.ItemStorage4Pt.Instance.GetItems(type)) known.Add(names[id]);
        return known;
    });

    /// <summary>The names offered to hold: the same items, every other id left blank.</summary>
    public static IReadOnlyList<string> HeldNames(IReadOnlyList<string> names) => [.. names.Select((name, id) => id == 0 || FourthGeneration.Value.Contains(name) && !name.EndsWith(" Mail", StringComparison.Ordinal) ? name : "")];

    /// <summary>Sets one count, 0 to take the item out, and returns what the pocket then holds. Nothing outside the pocket changes.</summary>
    public static int Write(Span<byte> block1, ushort key, string pouch, int id, int count)
    {
        var bag = Read(block1, key);
        if (bag.FirstOrDefault(p => p.Name == pouch) is not { } pocket || pouch == "KeyItems") return 0;
        List<BagItem> items = [.. pocket.Items];
        var at = items.FindIndex(i => i.Id == id);
        var had = at < 0 ? 0 : items[at].Count;
        // 99 is what the games of this generation hold per item; a pile already bigger may only shrink.
        count = Math.Clamp(count, 0, Math.Max(MaxCount, had));
        if (count == had) return had;
        // Nobody measured a fuller pocket, so the limits are Emerald's: 30 items, 16 balls.
        var slots = pouch switch { "Balls" => 16, "Items" => 30, "Berries" => (BerryEnd - Berries) / 4, _ => items.Count };
        if (at < 0 && (items.Count >= slots || !Legal(pouch, bag).Contains(id))) return 0;
        if (at < 0) items.Add(new(id, count)); else if (count == 0) items.RemoveAt(at); else items[at] = new(id, count);
        Put(block1, key, pouch, items, pocket.Items.Count + 1);
        return count;
    }

    /// <summary>Puts a pocket in order: the same items and counts in the same slots. Key items stay as the game left them.</summary>
    public static void Sort(Span<byte> block1, ushort key, string pouch, Comparison<BagItem> order)
    {
        if (pouch == "KeyItems" || Read(block1, key).FirstOrDefault(p => p.Name == pouch) is not { } pocket) return;
        Put(block1, key, pouch, [.. pocket.Items.Order(Comparer<BagItem>.Create(order))], pocket.Items.Count);
    }

    // Writes the first slots of a pocket; those past the last item become empty.
    private static void Put(Span<byte> block1, ushort key, string pouch, List<BagItem> items, int slots)
    {
        if (pouch == "Berries")
        {
            for (var i = 0; i < Math.Min(slots, (BerryEnd - Berries) / 4); i++)
            {
                var (berry, number) = i < items.Count ? (items[i].Id, items[i].Count) : (0, 0);
                BinaryPrimitives.WriteUInt16LittleEndian(block1[(Berries + i * 4)..], (ushort)berry);
                BinaryPrimitives.WriteUInt16LittleEndian(block1[(Berries + i * 4 + 2)..], (ushort)(number ^ key));
            }
            return;
        }
        var bytes = pouch switch { "Balls" => block1[Balls..Pc], "Items" => block1[(Items + 2)..KeyItems], _ => block1[Pc..Items] };
        for (var i = 0; i < slots; i++)
        {
            if ((i + 1) * 20 > bytes.Length * 8) break;
            var value = i < items.Count ? items[i].Id | items[i].Count << 10 : 0;
            for (var bit = 0; bit < 20; bit++)
            {
                var place = i * 20 + bit;
                bytes[place / 8] = (byte)(bytes[place / 8] & ~(1 << place % 8) | (value >> bit & 1) << place % 8);
            }
        }
    }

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
