using PKHeX.Core;

namespace PKServer.Web;

/// <summary>A linha evolutiva pelas gerações 1 a 9. Nenhum jogo recente tem todas as espécies, então junta as árvores de vários.</summary>
public static class Family
{
    private static readonly EvolutionTree[] Trees = [EvolutionTree.Evolves9, EvolutionTree.Evolves8a, EvolutionTree.Evolves8, EvolutionTree.Evolves8b, EvolutionTree.Evolves7, EvolutionTree.Evolves9a];

    /// <summary>A espécie e as formas anteriores dela, da mais evoluída para a primeira.</summary>
    public static List<int> Line(int species) => Trees
        .Select(t => (List<int>)[species, .. t.Reverse.GetPreEvolutions((ushort)species, 0).Select(p => (int)p.Species).Reverse().Where(s => s != species).Distinct()])
        .MaxBy(line => line.Count)!;

    public static int First(int species) => Line(species)[^1];
}
