using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PKServer.Web;

/// <param name="Newer">Há no RomM um save mais novo que o app não conhece: jogaram depois da última busca.</param>
public sealed record SendState(bool Pending, string? Newer);

/// <summary>
/// Manda ao RomM, pela API dele, um save mudado aqui. Entra sempre como uma versão nova: nada do que está lá é trocado nem apagado,
/// e a pasta do RomM continua montada somente para leitura.
/// </summary>
public sealed partial class RommSender(RommSync sync, Ledger ledger, HttpClient http, string romm, string data)
{
    private readonly Lock _gate = new();
    private readonly string _sent = Path.Combine(data, "enviados.json");

    /// <summary>O endereço e a chave ficam só no .env do servidor.</summary>
    public static HttpClient Client(string url, string token) => new()
    {
        BaseAddress = new Uri(url.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30),
        DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
    };

    // usuario/saves/plataforma/rom[/emulador]/arquivo
    private static (string Folder, int Rom, string? Emulator)? Place(string path) =>
        path.Split('/') is { Length: 5 or 6 } p && p[1] == "saves" && int.TryParse(p[3], out var rom) ? (string.Join('/', p[..4]), rom, p.Length == 6 ? p[4] : null) : null;

    public SendState StateOf(string path)
    {
        if (Place(path) is not { } place || Ledger.HashOf(ledger.Current(Area.Saves, path)) is not { } here) return new(false, null);
        var known = sync.KnownHash(path);
        var sent = Sent();
        if (here == known || sent.Contains(here)) return new(false, null);
        var folder = new DirectoryInfo(Path.Combine(romm, place.Folder));
        var newest = folder.Exists
            ? folder.EnumerateFiles("*", SearchOption.AllDirectories).Where(f => SaveCatalog.IsSaveName(f.Name) && f.Length is > 0 and <= SaveCatalog.MaxBytes).MaxBy(f => f.LastWriteTimeUtc) : null;
        if (newest is null) return new(true, null);
        var there = Ledger.HashOf(File.ReadAllBytes(newest.FullName))!;
        return new(there != here, there == here || there == known || sent.Contains(there) ? null : $"{newest.LastWriteTime:dd/MM HH:mm}");
    }

    /// <returns>O caminho da versão nova, como o app a guarda depois de buscá-la.</returns>
    public async Task<string> Send(string path, string hash, bool anyway)
    {
        var bytes = ledger.Current(Area.Saves, path);
        if (bytes is null || Ledger.HashOf(bytes) != hash) throw new RefusedException("O save mudou desde que você abriu a página. Nada foi enviado. Abra de novo e repita.");
        if (Place(path) is not { } place) throw new RefusedException("O app não sabe de que jogo do RomM é este save. Baixe o arquivo e envie pelo RomM.");
        var state = StateOf(path);
        if (!state.Pending) throw new RefusedException("O RomM já tem este save.");
        if (state.Newer is not null && !anyway) throw new RefusedException("O RomM tem um save mais novo deste jogo. Nada foi enviado. Busque do RomM, confira e repita.");

        using var form = new MultipartContent("form-data") { HeaderEncodingSelector = (_, _) => Encoding.UTF8 };
        var part = new ByteArrayContent(bytes);
        part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"saveFile\"; filename=\"{Tag().Replace(path[(path.LastIndexOf('/') + 1)..], "").Replace("\"", "")}\"");
        part.Headers.ContentType = new("application/octet-stream");
        form.Add(part);
        // Com um slot, o RomM põe data e hora no nome e guarda ao lado das outras versões. Este é o que o player dele usa.
        var query = $"api/saves?rom_id={place.Rom}&slot=autosave{(place.Emulator is { } core ? $"&emulator={Uri.EscapeDataString(core)}" : "")}";
        using var made = JsonDocument.Parse(await Ask(HttpMethod.Post, query, form));
        var (id, full) = (made.RootElement.GetProperty("id").GetInt32(), made.RootElement.GetProperty("full_path").GetString() ?? "");
        // Só vale depois de reler o que ficou lá.
        if (Ledger.HashOf(await Ask(HttpMethod.Get, $"api/saves/{id}/content", null)) != hash)
            throw new RefusedException("O RomM recebeu o save, mas devolveu um arquivo diferente. Não use a versão mais nova de lá; as anteriores continuam iguais.");
        lock (_gate) new DiskFiles().Write(_sent, JsonSerializer.SerializeToUtf8Bytes(Sent().Append(hash).TakeLast(500)));
        return full.StartsWith("users/", StringComparison.Ordinal) ? full[6..] : full;
    }

    /// <summary>Se o endereço e a chave funcionam, sem gravar nada. Null quando sim.</summary>
    public async Task<string?> Problem()
    {
        try { await Ask(HttpMethod.Get, "api/saves/identifiers", null); return null; }
        catch (RefusedException refused) { return refused.Message; }
    }

    private async Task<byte[]> Ask(HttpMethod method, string query, HttpContent? content)
    {
        try
        {
            using var request = new HttpRequestMessage(method, query) { Content = content };
            using var answer = await http.SendAsync(request);
            if (answer.IsSuccessStatusCode) return await answer.Content.ReadAsByteArrayAsync();
            throw new RefusedException(answer.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "O RomM não aceitou a chave. Ela precisa das permissões assets.read e assets.write, e pode ter vencido.",
                HttpStatusCode.NotFound => "O RomM não achou este jogo na conta da chave. Ela precisa ser da mesma conta que joga.",
                HttpStatusCode.Conflict => "O RomM recusou: este save está ligado a uma sincronização de aparelhos. Baixe o arquivo e envie pelo RomM.",
                _ => $"O RomM respondeu com o erro {(int)answer.StatusCode}. Os saves de lá continuam iguais.",
            });
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            throw new RefusedException("Não consegui falar com o RomM. Veja se ele está ligado e tente de novo.");
        }
    }

    private List<string> Sent()
    {
        try { return File.Exists(_sent) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllBytes(_sent)) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    // A data e a hora que o RomM põe no nome de cada versão, e a marca que o app põe quando ficam as duas.
    [GeneratedRegex(@" ?(\[\d{4}-\d{2}-\d{2}[^\]]*\]|\(RomM \d{4}-\d{2}-\d{2}_\d{6}\))")]
    private static partial Regex Tag();
}
