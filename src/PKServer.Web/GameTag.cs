namespace PKServer.Web;

/// <summary>A sigla do jogo de onde um Pokémon do banco veio.</summary>
public static class GameTag
{
    // Do nome mais específico para o mais geral: "Emerald Seaglass" também contém "Emerald".
    private static readonly (string Name, string Tag)[] Tags =
    [
        ("seaglass", "SG"), ("emeraldrogue", "ER"), ("lazarus", "LZ"), ("unbound", "UB"), ("radicalred", "RR"), ("heartandsoul", "H&S"), ("heartsoul", "H&S"), ("originheartgold", "OHG"),
        ("crystaladvance", "CAR"), ("journey", "PJ"), ("generation3evolved", "G3E"), ("gen3evolved", "G3E"), ("boundlessblack2", "BB2"), ("soulgold", "SGD"), ("gschronicles", "GSC"), ("eliteredux", "EX"),
        ("quetzal", "QZ"), ("firered+", "FL"), ("leafgreen+", "FL"), ("frlg+", "FL"), ("fireredleafgreen", "FL"), ("firered", "FR"), ("leafgreen", "LG"), ("rubysapphire", "RS"), ("ruby", "R"), ("sapphire", "S"),
        ("emerald", "E"), ("diamondpearl", "DP"), ("platinum", "Pt"), ("diamond", "D"), ("pearl", "P"), ("heartgoldsoulsilver", "HS"), ("heartgold", "HG"), ("soulsilver", "SS"),
        ("black2white2", "B2W2"), ("black2", "B2"), ("white2", "W2"), ("blackwhite", "BW"), ("black", "B"), ("white", "W"), ("crystal", "C"), ("goldsilver", "GS"), ("gold", "G"), ("silver", "S"),
    ];

    private static readonly HashSet<string> Official = ["FL", "FR", "LG", "RS", "R", "S", "E", "DP", "Pt", "D", "P", "HS", "HG", "SS", "B2W2", "B2", "W2", "BW", "B", "W"];

    /// <summary>Se é exatamente o nome de um jogo oficial de GBA ou DS.</summary>
    public static bool IsOfficial(string game) => string.Concat(game.Where(c => char.IsLetterOrDigit(c) || c == '+')).ToLowerInvariant() is var name
        && !name.Contains('+') && Tags.Any(t => t.Name == name && Official.Contains(t.Tag));

    /// <param name="from">A origem guardada no banco, como "FireRed (ANA)".</param>
    /// <returns>Um asterisco quando a origem é uma romhack que não está na lista; null quando não há origem.</returns>
    public static string? Of(string? from)
    {
        if (string.IsNullOrWhiteSpace(from)) return null;
        // O nome do treinador fica entre parênteses no fim, e não pode decidir o jogo.
        var game = from.LastIndexOf('(') is > 0 and var cut ? from[..cut] : from;
        var name = string.Concat(game.Where(c => char.IsLetterOrDigit(c) || c == '+')).ToLowerInvariant();
        return Tags.FirstOrDefault(t => name.Contains(t.Name, StringComparison.Ordinal)).Tag ?? "*";
    }
}
