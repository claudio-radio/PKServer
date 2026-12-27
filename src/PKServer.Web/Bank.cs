using System.Collections.Concurrent;
using System.Text.Json;
using PKForge.Domain;

namespace PKServer.Web;

/// <summary>Um Pokémon guardado fora dos saves: os bytes exatos que saíram do jogo e de onde vieram.</summary>
public sealed record BankEntry(string Id, byte[] Data, string? Format, DateTime DepositedUtc, string From);

/// <summary>Lê o banco: um arquivo por Pokémon. Quem grava é o <see cref="Ledger"/>.</summary>
public sealed class Bank(Ledger ledger, SaveCatalog catalog)
{
    private readonly ConcurrentDictionary<string, MonView> _views = new();

    public static string PathOf(string id) => id + ".json";

    public static byte[] Serialize(BankEntry entry) => JsonSerializer.SerializeToUtf8Bytes(entry);

    public IReadOnlyList<BankEntry> All() =>
    [
        .. new DirectoryInfo(ledger.BankFolder).EnumerateFiles("*.json").Select(f => Find(Path.GetFileNameWithoutExtension(f.Name)))
            .OfType<BankEntry>().OrderBy(e => e.DepositedUtc).ThenBy(e => e.Id, StringComparer.Ordinal),
    ];

    public BankEntry? Find(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        try { return ledger.Current(Area.Bank, PathOf(id)) is { } json ? JsonSerializer.Deserialize<BankEntry>(json) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>O Pokémon para mostrar; null se os bytes não puderem ser lidos.</summary>
    public MonView? View(BankEntry entry)
    {
        if (_views.TryGetValue(entry.Id, out var known)) return known;
        try
        {
            return _views[entry.Id] = catalog.WithEngine(engine =>
            {
                using var session = engine.OpenEntitySession(entry.Data, null, entry.Format) ?? throw new InvalidDataException();
                return SaveView.Mon(session, session.Snapshot.Slots.First(s => s is { Box: 0, Slot: 0 }));
            });
        }
        catch (Exception) { return null; }
    }
}
