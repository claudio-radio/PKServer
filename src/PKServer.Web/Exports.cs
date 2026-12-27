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

    /// <summary>Confere um .pk3 enviado; null se não for um Pokémon de GBA íntegro.</summary>
    public static byte[]? ReadPk3(byte[] bytes)
    {
        if (bytes.Length is not (80 or 100)) return null;
        // Com 80 bytes faltam só os atributos de batalha, que o jogo recalcula.
        var data = new byte[100];
        bytes.CopyTo(data, 0);
        var mon = new PK3(data);
        if (!mon.ChecksumValid || mon.Species is 0 or > Collection.DexSize || mon.FlagIsBadEgg || SAV3.IsMail(mon.HeldItem)) return null;
        var decrypted = new byte[mon.SIZE_PARTY];
        mon.WriteDecryptedDataParty(decrypted);
        return decrypted;
    }

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ' ? c : '_'));
}
