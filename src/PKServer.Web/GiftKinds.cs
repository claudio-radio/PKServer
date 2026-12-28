using System.Text.RegularExpressions;
using PKForge.Domain;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Os filtros do Mystery Gift: que tipo de presente é e de onde veio.</summary>
public static partial class GiftKinds
{
    /// <summary>Itens que abrem um lugar ou um acontecimento do jogo.</summary>
    private static readonly HashSet<string> Keys = ["Enigma Stone", "Liberty Pass", "Member Card", "Oak’s Letter", "Oak's Letter", "Azure Flute", "Secret Key", "Lock Capsule"];

    public static readonly (string Id, string Label, Func<EventGift, bool> Fits)[] Types =
    [
        ("chave", "Itens-chave", IsKey), ("mitico", "Míticos", IsMythical), ("shiny", "Shiny", g => g.Shiny), ("mitico-shiny", "Míticos shiny", g => g.Shiny && IsMythical(g)),
        ("ovo", "Ovos", g => g.Details?.IsEgg == true), ("item", "Outros itens", g => g.Kind == EventGiftKind.Item && !IsKey(g)),
        // O treinador do evento às vezes é a loja: TRU é a Toys "R" Us.
        ("tru", "Toys R Us", g => g.Details?.OriginalTrainer == "TRU"), ("gamestop", "GameStop", g => g.Details?.OriginalTrainer.Equals("GAMESTP", StringComparison.OrdinalIgnoreCase) == true),
        ("outro", "Outros Pokémon", g => g.Species > 0 && !g.Shiny && !IsMythical(g) && g.Details?.IsEgg != true),
    ];

    public static readonly (string Id, string Label)[] Regions =
        [("us", "EUA"), ("en", "Inglês"), ("eu", "Europa"), ("fr", "França"), ("it", "Itália"), ("de", "Alemanha"), ("es", "Espanha"), ("jp", "Japão"), ("kr", "Coreia")];

    private static bool IsKey(EventGift gift) => gift.Kind == EventGiftKind.Item && gift.Details?.Items.Any(i => Keys.Contains(i.Name)) == true;

    private static bool IsMythical(EventGift gift) => gift.Species > 0 && SpeciesCategory.IsMythical((ushort)gift.Species);

    /// <summary>Os que abrem lugares primeiro, depois os míticos e os shiny.</summary>
    public static int Rank(EventGift gift) => IsKey(gift) ? 0 : IsMythical(gift) ? gift.Shiny ? 1 : 2 : gift.Shiny ? 3 : gift.Kind == EventGiftKind.Item ? 5 : 4;

    /// <summary>De onde veio. Null quando nem o cartão nem o PKHeX dizem.</summary>
    public static string? RegionOf(EventGift gift)
    {
        // Na geração 3 o título já diz o lugar.
        if (gift.Generation == 3) return gift.Title.Contains("Japão") ? "jp" : gift.Title.Contains("Europa") ? "eu" : gift.Title.Contains("EUA") || gift.Title.Contains("Nova York") || gift.Title.Contains("Houston") || gift.Title.Contains("America") ? "us" : null;
        if (gift.Generation == 5) return ByLanguage(gift.Language);
        // O cartão da geração 4 não guarda a língua: vale a do título.
        var title = gift.Title;
        return title.Length == 0 ? null : Kana().IsMatch(title) ? "jp" : Hangul().IsMatch(title) ? "kr" : French().IsMatch(title) ? "fr" : Italian().IsMatch(title) ? "it"
            : German().IsMatch(title) ? "de" : Spanish().IsMatch(title) ? "es" : title.StartsWith("De ", StringComparison.Ordinal) ? "eu" : "en";
    }

    private static string? ByLanguage(int language) => language switch { 1 => "jp", 2 => "en", 3 => "fr", 4 => "it", 5 => "de", 7 => "es", 8 => "kr", _ => null };

    [GeneratedRegex(@"[\u3040-\u30ff\u4e00-\u9fff]")] private static partial Regex Kana();
    [GeneratedRegex(@"[\uac00-\ud7af]")] private static partial Regex Hangul();
    [GeneratedRegex(@"Cadeau|Dresseur|légendaire|ascension|Rencontrez|Voyagez|Waouh|vœu|rarissime| est (là|arrivé)|^UN |^Un EVOLI")] private static partial Regex French();
    [GeneratedRegex(@"^Dono |^Ecco|Allenatore|Esprimi|^Il |ascesa|Preparati|arrivato")] private static partial Regex Italian();
    [GeneratedRegex(@"Geheim|^Toll|^Zeit |^Lerne|Trainer:$(?<=Geschätzter.*)|^Hier kommt|eingetroffen|^(Das|DAS|Der) |Wünsch|andersfarbig")] private static partial Regex German();
    [GeneratedRegex(@"¡|^Regalo|^Estimado|^El |Pídele")] private static partial Regex Spanish();
}
