using System.Collections.Concurrent;
using System.Text.Json;
using PKForge.Domain;

namespace PKServer.Web;

/// <summary>Um Pokémon guardado fora dos saves: os bytes exatos que saíram do jogo e de onde vieram.</summary>
/// <param name="Box">Caixa do banco, a partir de 0; <paramref name="Slot"/>, a vaga dela.</param>
public sealed record BankEntry(string Id, byte[] Data, string? Format, DateTime DepositedUtc, string From, int Box = 0, int Slot = 0,
    IReadOnlyList<string>? Tags = null, string? Note = null, bool Favorite = false)
{
    public Place Place => new(Box, Slot);
}

/// <summary>Lê o banco: um arquivo por Pokémon. Quem grava é o <see cref="Ledger"/>.</summary>
public sealed class Bank(Ledger ledger, SaveCatalog catalog)
{
    private readonly ConcurrentDictionary<string, MonView> _views = new();

    public const string NamesPath = "caixas.json";
    public const int MaxBoxes = 200, MaxName = 20;
    private const int FirstBoxes = 10;

    public static string PathOf(string id) => id + ".json";

    /// <summary>Os nomes das caixas, na ordem. Sempre há caixa para todo Pokémon guardado.</summary>
    public IReadOnlyList<string> Names()
    {
        List<string> names = [];
        try { if (ledger.Current(Area.Bank, NamesPath) is { } json) names = JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch (JsonException) { }
        var needed = Math.Max(names.Count == 0 ? FirstBoxes : names.Count, All().Select(e => e.Box + 1).DefaultIfEmpty(1).Max());
        while (names.Count < needed) names.Add($"Caixa {names.Count + 1}");
        return names;
    }

    public static byte[] Serialize(IReadOnlyList<string> names) => JsonSerializer.SerializeToUtf8Bytes(names);

    public const string ItemsPath = "itens.json";

    public ItemBank Items()
    {
        try { return ledger.Current(Area.Bank, ItemsPath) is { } json ? JsonSerializer.Deserialize<ItemBank>(json) ?? ItemBank.Empty : ItemBank.Empty; }
        catch (JsonException) { throw new RefusedException("O arquivo do banco de itens está ilegível. O app não mexe nele."); }
    }

    public static byte[] Serialize(ItemBank items) => JsonSerializer.SerializeToUtf8Bytes(items);

    /// <summary>As caixas para mostrar e, por vaga, o Pokémon guardado nela.</summary>
    public (IReadOnlyList<BoxView> Boxes, IReadOnlyDictionary<Place, BankEntry> At, int Unreadable) Layout()
    {
        var (at, unreadable) = (All().ToDictionary(e => e.Place), 0);
        var mons = new List<(int Box, MonView Mon)>();
        foreach (var (place, entry) in at)
        {
            if (View(entry) is { } view) mons.Add((place.Box, view with { Slot = place.Slot + 1 }));
            else unreadable++;
        }
        return ([.. Names().Select((name, box) => new BoxView(box + 1, name, [.. mons.Where(m => m.Box == box).Select(m => m.Mon).OrderBy(m => m.Slot)]))], at, unreadable);
    }

    /// <summary>As vagas livres a partir de uma, passando para as caixas seguintes.</summary>
    public List<Place> FreeFrom(Place start, int count)
    {
        var taken = All().Select(e => e.Place).ToHashSet();
        return [.. Enumerable.Range(0, MaxBoxes * BoxView.Slots).Select(i => new Place(i / BoxView.Slots, i % BoxView.Slots))
            .Where(p => (p.Box, p.Slot).CompareTo((start.Box, start.Slot)) >= 0 && !taken.Contains(p)).Take(count)];
    }

    public static byte[] Serialize(BankEntry entry) => JsonSerializer.SerializeToUtf8Bytes(entry);

    /// <summary>Todos, por vaga. Se dois arquivos disserem a mesma vaga, o mais novo aparece na próxima livre.</summary>
    public IReadOnlyList<BankEntry> All()
    {
        var taken = new Dictionary<Place, BankEntry>();
        foreach (var entry in new DirectoryInfo(ledger.BankFolder).EnumerateFiles("*.json").Select(f => Find(Path.GetFileNameWithoutExtension(f.Name)))
            .OfType<BankEntry>().OrderBy(e => e.DepositedUtc).ThenBy(e => e.Id, StringComparer.Ordinal))
        {
            var place = entry.Place;
            while (taken.ContainsKey(place)) place = place.Slot + 1 < BoxView.Slots ? new(place.Box, place.Slot + 1) : new(place.Box + 1, 0);
            taken[place] = entry with { Box = place.Box, Slot = place.Slot };
        }
        return [.. taken.Values.OrderBy(e => e.Box).ThenBy(e => e.Slot)];
    }

    public BankEntry? Find(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        try { return ledger.Current(Area.Bank, PathOf(id)) is { } json ? JsonSerializer.Deserialize<BankEntry>(json) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>O Pokémon para mostrar; null se os bytes não puderem ser lidos.</summary>
    public MonView? View(BankEntry entry)
    {
        // Um Pokémon editado mantém o id: a chave é o conteúdo.
        var key = Ledger.HashOf(entry.Data)! + entry.Format;
        if (_views.TryGetValue(key, out var known)) return known;
        try
        {
            return _views[key] = catalog.WithEngine(engine =>
            {
                using var session = engine.OpenEntitySession(entry.Data, null, entry.Format) ?? throw new InvalidDataException();
                return SaveView.Mon(session, session.Snapshot.Slots.First(s => s is { Box: 0, Slot: 0 }));
            });
        }
        catch (Exception) { return null; }
    }
}
