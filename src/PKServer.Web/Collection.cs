using System.Collections.Concurrent;
using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Um Pokémon da coleção e onde ele está.</summary>
/// <param name="Box">Nome da caixa, "Equipe" ou "Banco".</param>
public sealed record Owned(MonView Mon, string Game, string Box, string Link, BankEntry? Banked = null, bool Hack = false);

public enum DexState { None, Seen, Caught, Owned }

/// <summary>Tudo o que há nos saves e no banco, para buscar e para a Pokédex. Só lê.</summary>
public sealed class Collection(SaveCatalog catalog, IServiceProvider services)
{
    /// <summary>A Pokédex Nacional da geração 3.</summary>
    public const int DexSize = 386;

    /// <summary>A da geração 5, a última do DS.</summary>
    public const int DsDexSize = 649;

    /// <summary>Até a geração 9, que várias romhacks têm.</summary>
    public const int FullDexSize = 1025;

    private sealed record Contents(SaveEntry Entry, IReadOnlyList<Owned> Mons, bool[] Seen, bool[] Caught);

    private readonly ConcurrentDictionary<string, Contents> _saves = new();
    private readonly ConcurrentDictionary<int, IReadOnlyList<GameEncounterListing>> _encounters = new();
    private readonly EncounterLookupService _lookup = new();

    public static readonly string[] TypeNames =
        ["Normal", "Lutador", "Voador", "Venenoso", "Terrestre", "Pedra", "Inseto", "Fantasma", "Aço", "Fogo", "Água", "Planta", "Elétrico", "Psíquico", "Gelo", "Dragão", "Sombrio", "Fada"];

    /// <summary>O jogo escreve o apóstrofo reto; a lista de nomes, o curvo (Farfetch’d).</summary>
    public static bool SameName(string a, string b) => a.Replace('’', '\'').Equals(b.Replace('’', '\''), StringComparison.OrdinalIgnoreCase);

    public static string SpeciesName(int species) => GameInfo.GetStrings("en").specieslist[species];

    public IReadOnlyList<MonView> Party(SaveEntry entry) => entry.Description is null ? [] : [.. Read(entry)?.Mons.Where(o => o.Box == "Equipe" && !o.Mon.Egg).Select(o => o.Mon) ?? []];

    /// <summary>De cada partida, só a versão mais nova: as antigas repetiriam os mesmos Pokémon.</summary>
    public IReadOnlyList<Owned> All() => [.. Current().SelectMany(c => c.Mons), .. InBank()];

    public IReadOnlyList<DexState> Dex()
    {
        var states = new DexState[FullDexSize + 1];
        foreach (var save in Current())
        {
            for (var species = 1; species <= DsDexSize; species++)
            {
                var state = save.Caught[species] ? DexState.Caught : save.Seen[species] ? DexState.Seen : DexState.None;
                if (state > states[species]) states[species] = state;
            }
        }
        foreach (var owned in All().Where(o => !o.Mon.Egg && o.Mon.SpeciesId is > 0 and <= FullDexSize)) states[owned.Mon.SpeciesId] = DexState.Owned;
        return states;
    }

    /// <summary>A mesma lista, contando só os shiny. A Pokédex dos jogos não guarda isso.</summary>
    public IReadOnlyList<DexState> ShinyDex()
    {
        var states = new DexState[FullDexSize + 1];
        foreach (var owned in All().Where(o => o.Mon is { Egg: false, Shiny: true, SpeciesId: > 0 and <= FullDexSize })) states[owned.Mon.SpeciesId] = DexState.Owned;
        return states;
    }

    /// <summary>Os que aparecem mais de uma vez, contando saves e banco.</summary>
    public IReadOnlyList<IReadOnlyList<Owned>> Repeated() => [.. All().Where(o => !o.Mon.Egg && o.Mon.Readable).GroupBy(o => o.Mon.Key).Where(g => g.Count() > 1).OrderBy(g => g.First().Mon.SpeciesId).Select(g => g.ToList())];

    /// <summary>A geração em que ele está guardado. As romhacks têm formatos próprios, todos de GBA ou DS.</summary>
    public static int GenerationOf(Owned owned) => owned.Banked?.Format is { Length: 3 } format && format.StartsWith("PK", StringComparison.Ordinal) && char.IsDigit(format[2]) ? format[2] - '0' : 3;

    /// <summary>Do banco, o de geração mais baixa vem primeiro: ele ainda serve para o GBA e para o DS.</summary>
    /// <remarks>Grupos do banco que parecem o mesmo Pokémon: o mesmo número interno, ou a mesma linha evolutiva com o mesmo apelido.</remarks>
    public IReadOnlyList<IReadOnlyList<Owned>> LookAlikes()
    {
        var mons = InBank().Where(o => o.Mon is { Egg: false, Readable: true }).ToList();
        var groups = new List<List<Owned>>();
        var home = new Dictionary<string, List<Owned>>();
        foreach (var owned in mons)
        {
            var nick = owned.Mon.Nickname is { Length: > 0 } n && !SameName(n, owned.Mon.Species) ? $"{Family.First(owned.Mon.SpeciesId)}/{n.ToUpperInvariant()}" : null;
            var keys = new[] { owned.Mon.Key, nick }.OfType<string>().ToList();
            var found = keys.Select(k => home.GetValueOrDefault(k)).OfType<List<Owned>>().Distinct().ToList();
            var into = found.FirstOrDefault() ?? [];
            if (found.Count == 0) groups.Add(into);
            // Um terceiro pode ligar dois grupos que pareciam separados.
            foreach (var other in found.Skip(1))
            {
                into.AddRange(other);
                groups.Remove(other);
                foreach (var key in home.Where(h => h.Value == other).Select(h => h.Key).ToList()) home[key] = into;
            }
            into.Add(owned);
            foreach (var key in keys) home[key] = into;
        }
        return [.. groups.Where(g => g.Count > 1).OrderBy(g => g[0].Mon.SpeciesId).Select(g => (IReadOnlyList<Owned>)[.. g.OrderBy(o => GenerationOf(o) is var gen && gen < 3 ? 99 : gen).ThenByDescending(o => o.Mon.Level)])];
    }

    /// <summary>Onde conseguir a espécie nos jogos de GBA e DS.</summary>
    public IReadOnlyList<GameEncounterListing> WhereToFind(int species) => _encounters.GetOrAdd(species, s =>
        catalog.WithEngine(_ => (IReadOnlyList<GameEncounterListing>)[.. _lookup.Describe(s, 0).Where(g => g.Generation is >= 3 and <= 5)]));

    private IEnumerable<Contents> Current() => catalog.List().Groups.Select(g => g.Latest).Where(s => s.Description is not null).Select(Read).OfType<Contents>().ToList();

    private Contents? Read(SaveEntry entry)
    {
        if (_saves.TryGetValue(entry.Id, out var known) && known.Entry == entry) return known;
        try
        {
            return _saves[entry.Id] = catalog.Read(entry, session =>
            {
                var view = SaveView.From(session);
                var (game, hack) = (Mover.LabelOf(entry), session.GetType() != typeof(SaveEngineSession));
                var (seen, caught) = (new bool[DsDexSize + 1], new bool[DsDexSize + 1]);
                // A Pokédex das romhacks não segue a numeração nacional.
                if (session.GetType() == typeof(SaveEngineSession))
                {
                    for (var species = 1; species <= Math.Min(DsDexSize, session.MaxSpeciesId); species++)
                        (seen[species], caught[species]) = session.GetDexEntry(species) is var d ? (d.Seen, d.Caught) : default;
                }
                return new Contents(entry,
                    [.. view.Party.Select(m => new Owned(m, game, "Equipe", $"/save/{entry.Id}", Hack: hack)),
                     .. view.Boxes.SelectMany(b => b.Mons.Select(m => new Owned(m, game, b.Name, $"/save/{entry.Id}#caixa{b.Number}", Hack: hack)))], seen, caught);
            });
        }
        // Um save que não abre não pode derrubar a busca nos outros.
        catch (Exception) { return null; }
    }

    private IEnumerable<Owned> InBank() => services.GetService<Bank>() is not { } bank ? []
        : bank.All().Select(e => (Entry: e, Mon: bank.View(e))).Where(e => e.Mon is not null).Select(e => new Owned(e.Mon! with { Slot = e.Entry.Slot + 1 }, "Banco", "Banco", $"/banco?caixa={e.Entry.Box + 1}", e.Entry));
}
