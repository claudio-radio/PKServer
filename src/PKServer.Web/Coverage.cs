using PKForge.Domain;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Quanto de uma geração um jogo tem.</summary>
public sealed record CoverageRow(int Generation, (int Has, int Of) Species, (int Has, int Of) Moves, (int Has, int Of) Abilities);

/// <summary>O que um jogo aceita das gerações 1 a 9, pelas tabelas que o motor tem dele.</summary>
public static class Coverage
{
    // O último número de cada geração. Os golpes de Let's Go e de Legends contam na geração em que saíram.
    private static readonly int[] LastSpecies = [151, 251, 386, 493, 649, 721, 809, 905, 1025], LastMove = [165, 251, 354, 467, 559, 621, 742, 850, 919], LastAbility = [0, 0, 76, 123, 164, 191, 233, 267, 310];

    public static int GenerationOf(int species) => Array.FindIndex(LastSpecies, last => species <= last) + 1;

    /// <summary>A soma dos atributos base neste jogo.</summary>
    public static int Strength(ISaveEngineSession session, int species) => session.GetBaseStats(species) is { } b ? b.Hp + b.Atk + b.Def + b.SpA + b.SpD + b.Spe : 0;

    public static (IReadOnlyList<CoverageRow> Rows, int Items) Of(ISaveEngineSession session)
    {
        var species = Enumerable.Range(1, LastSpecies[^1]).Where(s => Mover.Exists(session, s)).ToList();
        var abilities = AbilitiesOf(session, species);
        (int, int) Count(int[] last, int g, Func<int, bool> has)
        {
            var from = g == 0 ? 1 : last[g - 1] + 1;
            return (Enumerable.Range(from, Math.Max(0, last[g] - from + 1)).Count(has), Math.Max(0, last[g] - from + 1));
        }
        var known = species.ToHashSet();
        var text = GameInfo.GetStrings("en");
        return ([.. Enumerable.Range(0, 9).Select(g => new CoverageRow(g + 1, Count(LastSpecies, g, known.Contains), Count(LastMove, g, m => m < text.movelist.Length && session.StoresMove(m)), Count(LastAbility, g, abilities.Contains)))],
            ItemsOf(session).Count);
    }

    private static HashSet<int> AbilitiesOf(ISaveEngineSession session, IEnumerable<int> species) => [.. species.SelectMany(s => session.GetAbilityChoices(s, 0)).Where(a => a > 0)];

    public static IReadOnlyList<string> ItemsOf(ISaveEngineSession session) => [.. session.GetHeldItemNames().Skip(1).Where(n => n.Length > 0 && !n.StartsWith('?')).Distinct()];

    /// <summary>O que tem esse texto no nome, e se este jogo tem.</summary>
    public static IReadOnlyList<(string Kind, string Name, bool Has)> Find(ISaveEngineSession session, string query)
    {
        query = query.Trim();
        var text = GameInfo.GetStrings("en");
        bool Match(string name) => name.Contains(query, StringComparison.OrdinalIgnoreCase);
        var abilities = new Lazy<HashSet<int>>(() => AbilitiesOf(session, Enumerable.Range(1, LastSpecies[^1]).Where(s => Mover.Exists(session, s))));
        var items = ItemsOf(session).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Enumerable.Range(1, LastSpecies[^1]).Where(s => Match(text.specieslist[s])).Select(s => ("Pokémon", text.specieslist[s], Mover.Exists(session, s))),
            .. Enumerable.Range(1, LastMove[^1]).Where(m => m < text.movelist.Length && Match(text.movelist[m])).Select(m => ("Golpe", text.movelist[m], session.StoresMove(m))),
            .. Enumerable.Range(1, LastAbility[^1]).Where(a => a < text.abilitylist.Length && Match(text.abilitylist[a])).Select(a => ("Habilidade", text.abilitylist[a], abilities.Value.Contains(a))),
            .. text.itemlist.Concat(items).Where(i => i.Length > 0 && !i.StartsWith('?') && Match(i)).Distinct(StringComparer.OrdinalIgnoreCase).Select(i => ("Item", i, items.Contains(i)))];
    }

    /// <summary>"TM26" vira "TM26 Earthquake", nos jogos originais de GBA e DS.</summary>
    public static string ItemLabel(int generation, string name)
    {
        if (name.Length != 4 || !int.TryParse(name[2..], out var number) || number < 1) return name;
        var moves = (name[..2], generation) switch
        {
            ("TM", 3) => PersonalInfo3.MachineMovesTechnical,
            ("TM", 4) => PersonalInfo4.MachineMovesTechnical,
            // Na geração 5, os HMs vêm depois do TM92 e o TM93 a TM95 depois deles.
            ("TM", 5) => PersonalInfo5BW.MachineMoves,
            _ => [],
        };
        if (generation == 5 && number > 92) return name;
        return number <= moves.Length ? $"{name} {GameInfo.GetStrings("en").movelist[moves[number - 1]]}" : name;
    }
}
