using System.Buffers.Binary;
using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine;

/// <summary>
/// PKHeX takes a Gen 3 record for already decrypted when its 16-bit checksum holds as it is. For one
/// record in 65,536 the encrypted bytes happen to add up too, and it is then read as garbage. A record
/// that also adds up once decrypted is the encrypted one: that is how a save always stores it.
/// </summary>
public static class Gen3Cipher
{
    private const int Checksum = 0x1C, Body = 0x20, Stored = 80;

    /// <summary>Decrypts a record from a save where PKHeX would leave it encrypted; any other stays as it is.</summary>
    internal static void Settle(Span<byte> record)
    {
        if (Hidden(record) is { } plain) plain.CopyTo(record);
    }

    /// <summary>True for a record PKHeX handed over still encrypted.</summary>
    internal static bool Misread(PK3 mon) => Hidden(mon.Data) is not null;

    /// <summary>True for a slot of an original Gen 3 game that PKHeX reads wrong: editing it would ruin it.</summary>
    public static bool Misread(ISaveEngineSession session, int box, int slot) => session is SaveEngineSession { SaveFile: SAV3 save }
        && (box >= 0 ? save.GetBoxSlotAtIndex(box, slot) : slot < save.PartyCount ? save.GetPartySlotAtIndex(slot) : null) is PK3 mon && Misread(mon);

    private static byte[]? Hidden(ReadOnlySpan<byte> record)
    {
        if (!Holds(record)) return null;
        var plain = record[..Stored].ToArray();
        PokeCrypto.Decrypt3(plain);
        return Holds(plain) && !plain.AsSpan().SequenceEqual(record[..Stored]) ? plain : null;
    }

    private static bool Holds(ReadOnlySpan<byte> record)
    {
        ushort sum = 0;
        for (var at = Body; at < Stored; at += 2) sum += BinaryPrimitives.ReadUInt16LittleEndian(record[at..]);
        return sum == BinaryPrimitives.ReadUInt16LittleEndian(record[Checksum..]);
    }
}
