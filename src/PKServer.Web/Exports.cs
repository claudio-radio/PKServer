using System.IO.Compression;
using PKForge.Domain;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Pokémon como arquivos .pk3, o formato que o PKHeX e o PKForge abrem.</summary>
public static class Exports
{
    public static byte[] Zip(IEnumerable<(string Name, byte[] Data)> files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, data) in files)
            {
                var unique = name;
                for (var copy = 2; !used.Add(unique); copy++) unique = $"{Path.ChangeExtension(name, null)} ({copy}){Path.GetExtension(name)}";
                using var entry = zip.CreateEntry(unique).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    public static List<(string Name, byte[] Data)> Mons(ISaveEngineSession session) =>
    [
        .. session.Snapshot.Slots.Where(s => s.Species is not null).Select(s =>
        {
            var export = session.ExportSlot(s.Box, s.Slot);
            return ($"{(s.Box < 0 ? "Equipe" : $"Caixa {s.Box + 1:00}")}/{s.Slot + 1:00} {Safe(export.FileName)}", export.Data);
        }),
    ];

    public static string FileName(BankEntry entry, MonView? view) => entry.Format == "PK3"
        ? Safe(new PK3(entry.Data.ToArray()).FileName) : $"{Safe(view?.Species ?? "Pokemon")} {entry.Id[..6]}.{entry.Format?.ToLowerInvariant()}";

    /// <summary>Confere um .pk3, .pk4 ou .pk5 enviado; null se não for um Pokémon íntegro.</summary>
    public static (byte[] Data, string Format)? ReadMon(byte[] bytes, string fileName)
    {
        // Sem a parte da equipe faltam só os atributos de batalha, que o jogo recalcula.
        PKM? mon = (Path.GetExtension(fileName).ToLowerInvariant(), bytes.Length) switch
        {
            (".pk3", 80 or 100) => new PK3(Whole(100)),
            (".pk4", 136 or 236) => new PK4(Whole(236)),
            (".pk5", 136 or 220) => new PK5(Whole(220)),
            _ => null,
        };
        if (mon is null || !mon.ChecksumValid || mon.Species == 0 || mon.Species > mon.MaxSpeciesID || mon is PK3 { FlagIsBadEgg: true }) return null;
        if (mon is PK3 ? SAV3.IsMail(mon.HeldItem) : mon.HeldItem is >= 137 and <= 148) return null;
        var decrypted = new byte[mon.SIZE_PARTY];
        mon.WriteDecryptedDataParty(decrypted);
        return (decrypted, mon.GetType().Name);

        byte[] Whole(int size)
        {
            var data = new byte[size];
            bytes.CopyTo(data, 0);
            return data;
        }
    }

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' ? c : '_'));
}
