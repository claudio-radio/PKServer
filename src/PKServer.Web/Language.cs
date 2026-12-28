using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>
/// O app é escrito em português. Para inglês e espanhol, cada texto da página pronta é trocado pelo de
/// Idiomas/textos.txt. Traduzir na saída cobre também os avisos do motor de gravação e os títulos que o
/// Histórico guardou. O que estiver sob translate="no" (apelidos, nomes de treinador e de caixa) fica como está.
/// </summary>
public sealed partial class Language
{
    public const string Cookie = "idioma";
    public static readonly (string Code, string Name)[] Choices = [("pt", "Português"), ("en", "English"), ("es", "Español")];

    private const int Remembered = 50_000;
    private static readonly ConcurrentDictionary<string, Language> Loaded = new();

    private readonly Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    private readonly List<(string Anchor, Regex Match, string Text)> _patterns = [];
    private readonly ConcurrentDictionary<string, string> _known = new(StringComparer.Ordinal);

    /// <summary>A escolhida no topo da página ou, sem escolha, a primeira do navegador que o app tenha.</summary>
    public static string Of(HttpRequest request)
    {
        if (request.Cookies[Cookie] is { } chosen && Choices.Any(c => c.Code == chosen)) return chosen;
        foreach (var wanted in request.GetTypedHeaders().AcceptLanguage.OrderByDescending(l => l.Quality ?? 1))
            if (Choices.FirstOrDefault(c => wanted.Value.StartsWith(c.Code, StringComparison.OrdinalIgnoreCase)).Code is { } code) return code;
        return "pt";
    }

    /// <summary>Null para o português, que é o texto original.</summary>
    public static Language? For(string code) => code is "en" or "es" ? Loaded.GetOrAdd(code, c => new(c)) : null;

    private Language(string code)
    {
        var column = code == "en" ? 1 : 2;
        using var stream = typeof(Language).Assembly.GetManifestResourceStream("textos.txt") ?? throw new InvalidOperationException("Faltam os textos dos idiomas.");
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split(" ¦ ");
            if (parts.Length != 3) throw new InvalidOperationException($"Linha de idioma inválida: {line}");
            if (!parts[0].Contains('{')) _exact.TryAdd(parts[0], parts[column]);
            else
            {
                var pieces = Regex.Split(parts[0], @"\{\d\}");
                _patterns.Add((pieces.MaxBy(p => p.Length)!, new($"^{string.Join("(.+?)", pieces.Select(Regex.Escape))}$", RegexOptions.CultureInvariant | RegexOptions.Singleline), parts[column]));
            }
        }
        // O padrão com mais texto fixo é o mais específico.
        _patterns.Sort((a, b) => b.Match.ToString().Replace("(.+?)", "").Length.CompareTo(a.Match.ToString().Replace("(.+?)", "").Length));
        if (code == "es") AddGameNames();
    }

    /// <summary>Golpes, habilidades, itens e naturezas: os nomes oficiais em espanhol. Não existem em português.</summary>
    private void AddGameNames()
    {
        var (from, to) = (GameInfo.GetStrings("en"), GameInfo.GetStrings("es"));
        foreach (var (a, b) in new[] { (from.movelist, to.movelist), (from.abilitylist, to.abilitylist), (from.natures, to.natures), (from.itemlist, to.itemlist), (from.types, to.types) })
            for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
                if (a[i].Length > 1 && b[i].Length > 1) _exact.TryAdd(a[i], b[i]);
    }

    public string Text(string text)
    {
        if (_exact.TryGetValue(text, out var exact)) return exact;
        if (_known.TryGetValue(text, out var known)) return known;
        var result = Work(text);
        if (_known.Count < Remembered) _known[text] = result;
        return result;
    }

    private string Work(string text)
    {
        foreach (var (anchor, match, into) in _patterns)
        {
            if (!text.Contains(anchor, StringComparison.Ordinal) || match.Match(text) is not { Success: true } found) continue;
            return Hole().Replace(into, hole => Text(found.Groups[int.Parse(hole.Groups[1].Value) + 1].Value));
        }
        // Listas, como as de golpes.
        foreach (var separator in (string[])[" · ", ", "])
            if (text.Contains(separator, StringComparison.Ordinal)) return string.Join(separator, text.Split(separator).Select(Text));
        return text;
    }

    public string Page(string html)
    {
        var output = new StringBuilder(html.Length + 1024);
        var (at, keep) = (0, false);
        foreach (Match tag in Tag().Matches(html))
        {
            AppendText(output, html[at..tag.Index], keep);
            var text = tag.Value;
            keep = text.Contains("translate=\"no\"", StringComparison.Ordinal) || text.StartsWith("<style", StringComparison.Ordinal);
            output.Append(text.Contains('"') ? Attribute().Replace(text, a => $"{a.Groups[1].Value}\"{Encode(Text(WebUtility.HtmlDecode(a.Groups[2].Value)))}\"") : text);
            at = tag.Index + tag.Length;
        }
        AppendText(output, html[at..], keep);
        return output.ToString();
    }

    private void AppendText(StringBuilder output, string raw, bool keep)
    {
        var trimmed = raw.Trim();
        if (keep || trimmed.Length == 0 || !trimmed.Any(char.IsLetter))
        {
            output.Append(raw);
            return;
        }
        var lead = raw.Length - raw.TrimStart().Length;
        output.Append(raw, 0, lead).Append(Encode(Text(Spaces().Replace(WebUtility.HtmlDecode(trimmed), " ")))).Append(raw, lead + trimmed.Length, raw.Length - lead - trimmed.Length);
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    [GeneratedRegex(@"\{(\d)\}")] private static partial Regex Hole();
    [GeneratedRegex("<[^>]*>")] private static partial Regex Tag();
    [GeneratedRegex("((?:aria-label|placeholder|label|title|data-zerar|data-dex|data-az)=)\"([^\"]*)\"")] private static partial Regex Attribute();
    [GeneratedRegex(@"[ \t\r\n]+")] private static partial Regex Spaces();
}
