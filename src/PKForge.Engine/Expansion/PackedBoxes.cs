using System.Buffers.Binary;
using PKHeX.Core;

namespace PKForge.Engine.Expansion;

/// <summary>
/// Platinum Emerald's save envelope, measured on two real saves of one game (no source is public). It is
/// pokeemerald-expansion's with three changes:
/// <list type="bullet">
/// <item>15 sectors per slot, and every sector id has 0x8000 added.</item>
/// <item>The checksum of a sector is the sum of its block data plus the sum of the 116 bytes of SaveBlock3
/// after it, each folded on its own.</item>
/// <item>18 boxes. A boxed Pokémon takes 73 bytes, not encrypted; ids 5 to 14 hold 54 each. The 26 bytes left
/// in every one of those sectors carry, in a row, the current box, the 18 names and the 18 wallpapers.</item>
/// </list>
/// The engine works on the usual storage block (80-byte records), built here and packed back slot by slot.
/// </summary>
internal static class PackedBoxes
{
    public const int Boxes = 18, SlotsPerBox = 30, Record = 73, SectorCount = 15;
    public const int StorageSize = NamesOffset + Boxes * 9 + Boxes, NamesOffset = MonsOffset + Mons * Stored;

    private const int IdBase = 0x8000, FirstSector = 5, PerSector = 54, Stored = 80, MonsOffset = 4, Mons = Boxes * SlotsPerBox;
    private const int MonBytes = PerSector * Record, Tail = BlockData - MonBytes, TailTotal = 1 + Boxes * 9 + Boxes;
    private const int BlockData = 0xF80, SaveBlock3End = 0xFF4;

    /// <summary>
    /// The bits of a decrypted record (header, then substructs 0 to 3) in order, and whether the box keeps them.
    /// Left out: the checksum, the unused bits, Tera type, Hyper Training and Dynamax. Three of the bits between
    /// the contest ribbons and the ability are taken to be the marine, land and sky ribbons: every record seen has
    /// all its ribbons at zero, so which three they are is not proven (see <see cref="HasRibbons"/>).
    /// </summary>
    private static readonly (int Width, bool Kept)[] Fields =
    [
        (64 + 80 + 8, true), (3, true), (1, false), (3, true), (1, false), (56 + 8, true), (16, false), (15, true), (1, false),
        (11, true), (5, false), (10, true), (6, false), (21 + 8, true), (3, false), (8 + 8 + 6 + 8, true), (2, false),
        (16 + 16 + 11, true), (5, false), (11, true), (5, false), (7, true), (1, false), (7, true), (1, false), (7, true), (1, false), (7, true), (1, false),
        (96, true),
        (8 + 8 + 7 + 4, true), (4, false), (1 + 30 + 1, true), (1, false), (15 + 5 + 3 + 4, true), (2, false), (2 + 1, true),
    ];

    private static readonly int[] Kept = [.. KeptBits()];

    private static IEnumerable<int> KeptBits()
    {
        var bit = 0;
        foreach (var (width, kept) in Fields)
        {
            if (kept) for (var i = 0; i < width; i++) yield return bit + i;
            bit += width;
        }
    }

    /// <summary>The newest complete slot: the offset of each logical sector, or null when these bytes are no such save.</summary>
    public static int[]? Sections(ReadOnlySpan<byte> data)
    {
        var slots = new Dictionary<uint, int[]>();
        for (var offset = 0; offset + ExpansionFormat.SectorSize <= Math.Min(data.Length, ExpansionFormat.FileSize); offset += ExpansionFormat.SectorSize)
        {
            var sector = data.Slice(offset, ExpansionFormat.SectorSize);
            if (BinaryPrimitives.ReadUInt32LittleEndian(sector[0xFF8..]) != ExpansionFormat.Signature) continue;
            var id = BinaryPrimitives.ReadUInt16LittleEndian(sector[0xFF4..]) - IdBase;
            if (id is < 0 or >= SectorCount || !Holds(sector, id)) continue;
            var counter = BinaryPrimitives.ReadUInt32LittleEndian(sector[0xFFC..]);
            if (!slots.TryGetValue(counter, out var found)) Array.Fill(slots[counter] = found = new int[SectorCount], -1);
            found[id] = offset;
        }
        return slots.Where(s => s.Value.All(o => o >= 0)).OrderByDescending(s => s.Key).Select(s => s.Value).FirstOrDefault();
    }

    /// <summary>How much block data the checksum covers. The sector where the names and wallpapers end counts only what it uses.</summary>
    private static int Window(int id) => TailIn(id) is var tail && id >= FirstSector && tail is > 0 and < Tail ? MonBytes + tail : BlockData;

    private static int TailIn(int id) => Math.Clamp(TailTotal - (id - FirstSector) * Tail, 0, Tail);

    /// <summary>
    /// The last three sectors carry Pokémon alone, 3942 bytes. By the rule above the checksum would leave out the last
    /// two of them, but on every save seen those are zero: both readings count as good, and <see cref="Stamp"/> makes them agree.
    /// </summary>
    private static bool Unsure(int id) => id >= FirstSector && TailIn(id) == 0;

    private static ushort Sum(ReadOnlySpan<byte> sector, int window) =>
        (ushort)(ExpansionFormat.Checksum(sector, window) + ExpansionFormat.Checksum(sector[BlockData..], SaveBlock3End - BlockData));

    private static bool Holds(ReadOnlySpan<byte> sector, int id)
    {
        var stored = BinaryPrimitives.ReadUInt16LittleEndian(sector[0xFF6..]);
        return Sum(sector, Window(id)) == stored || Unsure(id) && Sum(sector, MonBytes) == stored;
    }

    /// <summary>Writes the checksum of a sector.</summary>
    public static void Stamp(byte[] data, int[] sections, int id)
    {
        var sector = data.AsSpan(sections[id], ExpansionFormat.SectorSize);
        if (Unsure(id))
        {
            // The two bytes after the last record are not used by the game: with the right value there, the
            // checksum is the same whether it covers the end of that record or not.
            var filler = sector.Slice(MonBytes, 2);
            var last = BinaryPrimitives.ReadUInt16LittleEndian(sector[(MonBytes - 2)..]);
            uint total = 0;
            for (var at = 0; at < (MonBytes & ~3); at += 4) total += BinaryPrimitives.ReadUInt32LittleEndian(sector[at..]);
            var carry = ((total & 0xFFFF) + last) >> 16;
            BinaryPrimitives.WriteUInt16LittleEndian(filler, last == 0 ? (ushort)0 : (ushort)(0u - last - carry));
        }
        BinaryPrimitives.WriteUInt16LittleEndian(sector[0xFF6..], Sum(sector, Window(id)));
    }

    private static (int Id, int Offset) Where(int index) => (FirstSector + index / PerSector, index % PerSector * Record);

    /// <summary>The storage block as the other expansion games have it: 80-byte encrypted records, names, wallpapers.</summary>
    public static byte[] Read(ReadOnlySpan<byte> data, int[] sections)
    {
        var storage = new byte[StorageSize];
        for (var i = 0; i < Mons; i++)
        {
            var (id, offset) = Where(i);
            Unpack(data.Slice(sections[id] + offset, Record)).CopyTo(storage, MonsOffset + i * Stored);
        }
        var tail = new byte[TailTotal];
        for (var (id, at) = (FirstSector, 0); at < TailTotal; id++, at += Tail)
            data.Slice(sections[id] + MonBytes, TailIn(id)).CopyTo(tail.AsSpan(at));
        storage[0] = tail[0];
        tail.AsSpan(1).CopyTo(storage.AsSpan(NamesOffset));
        return storage;
    }

    /// <summary>Packs the records a range of the storage block touches back into their sectors. What the box does not keep is dropped here too, as the game does.</summary>
    public static void Write(byte[] data, int[] sections, byte[] storage, int offset, int length)
    {
        var (first, last) = ((offset - MonsOffset) / Stored, (offset + length - 1 - MonsOffset) / Stored);
        if (offset < MonsOffset || last >= Mons) throw new InvalidOperationException("Only the Pokémon of the boxes can be written in this game.");
        var touched = new HashSet<int>();
        for (var i = first; i <= last; i++)
        {
            var record = storage.AsSpan(MonsOffset + i * Stored, Stored);
            var packed = Pack(record);
            Unpack(packed).CopyTo(record);
            var (id, at) = Where(i);
            var target = data.AsSpan(sections[id] + at, Record);
            if (target.SequenceEqual(packed)) continue;
            packed.CopyTo(target);
            touched.Add(id);
        }
        foreach (var id in touched) Stamp(data, sections, id);
    }

    /// <summary>The record after a stay in a box.</summary>
    public static byte[] Normalize(ReadOnlySpan<byte> record) => Unpack(Pack(record));

    /// <summary>True for a record with any ribbon. A party Pokémon's are where the expansion keeps them; where a box puts them is not proven.</summary>
    public static bool HasRibbons(ReadOnlySpan<byte> record) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(Plain(record).AsSpan(0x4C)) & 0x07FF_FFFF) != 0;

    private static byte[] Plain(ReadOnlySpan<byte> record)
    {
        var plain = record[..Stored].ToArray();
        PokeCrypto.Decrypt3(plain);
        return plain;
    }

    public static byte[] Pack(ReadOnlySpan<byte> record)
    {
        var packed = new byte[Record];
        if (record[..Stored].IndexOfAnyExcept((byte)0) < 0) return packed;
        var plain = Plain(record);
        if (ChecksumOf(plain) != BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(0x1C))) throw new InvalidOperationException("The Pokémon's checksum doesn't match.");
        for (var i = 0; i < Kept.Length; i++)
            if ((plain[Kept[i] >> 3] >> (Kept[i] & 7) & 1) != 0) packed[i >> 3] |= (byte)(1 << (i & 7));
        return packed;
    }

    public static byte[] Unpack(ReadOnlySpan<byte> packed)
    {
        var plain = new byte[Stored];
        for (var i = 0; i < Kept.Length; i++)
            if ((packed[i >> 3] >> (i & 7) & 1) != 0) plain[Kept[i] >> 3] |= (byte)(1 << (Kept[i] & 7));
        BinaryPrimitives.WriteUInt16LittleEndian(plain.AsSpan(0x1C), ChecksumOf(plain));
        PokeCrypto.Encrypt3(plain);
        return plain;
    }

    private static ushort ChecksumOf(ReadOnlySpan<byte> plain)
    {
        ushort sum = 0;
        for (var at = 0x20; at < Stored; at += 2) sum += BinaryPrimitives.ReadUInt16LittleEndian(plain[at..]);
        return sum;
    }

    /// <summary>The save is recognized by its envelope, 18 box names a game could write and a party of real Pokémon.</summary>
    public static bool LooksLike(ReadOnlySpan<byte> data)
    {
        if (data.Length < ExpansionFormat.FileSize || Sections(data) is not { } sections) return false;
        if (!ExpansionFormat.HasBoxNames(Read(data, sections), NamesOffset, Boxes)) return false;
        var profile = ExpansionProfile.PlatinumEmerald;
        var party = data.Slice(sections[ExpansionFormat.SaveBlock1FirstSection], BlockData);
        var count = party[profile.PartyCountOffset];
        if (count > 6) return false;
        for (var i = 0; i < count; i++)
        {
            ExpansionFormat.RecordHasExpansionEvidence(party.Slice(profile.PartyOffset + i * profile.PartyMonSize, profile.PartyMonSize), ExpansionData.Instance.MaxSpecies, out var valid);
            if (!valid) return false;
        }
        return true;
    }

    /// <summary>The footers of an empty save, for a session that only hosts a Pokémon.</summary>
    public static void Blank(byte[] image)
    {
        for (var id = 0; id < SectorCount; id++)
        {
            var footer = image.AsSpan(id * ExpansionFormat.SectorSize + 0xFF4);
            BinaryPrimitives.WriteUInt16LittleEndian(footer, (ushort)(IdBase + id));
            BinaryPrimitives.WriteUInt32LittleEndian(footer[4..], ExpansionFormat.Signature);
        }
    }
}
