using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using PKForge.Domain;

namespace PKServer.Web;

public sealed record SaveEntry(string Id, string FileName, string Folder, DateTime ModifiedUtc, long Size,
    SaveDescription? Description, string? Problem);

/// <summary>O save mais novo de uma mesma partida e as versões anteriores que o RomM guardou.</summary>
public sealed record SaveGroup(SaveEntry Latest, IReadOnlyList<SaveEntry> Older);

public sealed record CatalogResult(IReadOnlyList<SaveEntry> Saves, int StatesIgnored, string? Problem)
{
    /// <summary>Mesma pasta, jogo e treinador contam como a mesma partida. A ordem da lista é mantida.</summary>
    public IReadOnlyList<SaveGroup> Groups =>
    [
        .. Saves.GroupBy(s => s.Description is { } d ? (object)(Rom(s.Folder), Family(d.GameName), d.TrainerName, d.TrainerId) : s.Id)
            .Select(g => new SaveGroup(g.First(), [.. g.Skip(1)])),
    ];

    // O RomM guarda em usuario/saves/plataforma/rom, às vezes com mais uma pasta para o emulador.
    private static string Rom(string folder)
    {
        var parts = folder.Split('/', '\\');
        return Array.IndexOf(parts, "saves") is >= 0 and var at ? string.Join('/', parts.Take(at + 3)) : folder;
    }

    // O save não diz qual dos dois jogos da dupla é: o nome vem de um palpite que muda conforme os Pokémon.
    private static string Family(string game) => game.Contains("FireRed /") || game is "FireRed" or "LeafGreen" ? "FRLG"
        : game.Contains("Ruby /") || game is "Ruby" or "Sapphire" ? "RS" : game;
}

/// <summary>
/// Encontra e lê os saves da pasta montada. Esta classe só lê: quem grava é o <see cref="Ledger"/>,
/// e só quando <see cref="WriteMode"/> permite.
/// </summary>
public sealed class SaveCatalog(ISaveEngine engine, string root)
{
    /// <summary>Um save de GBA tem até 128 KB e um de DS, 512 KB, mais alguma sobra do emulador.</summary>
    public const long MaxBytes = 1024 * 1024;

    private static readonly HashSet<string> SaveExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".sav", ".srm", ".sa1", ".fla", ".dsv" };

    public static bool IsSaveName(string file) => SaveExtensions.Contains(Path.GetExtension(file));

    // Links simbólicos ficam de fora: poderiam apontar para fora da pasta montada.
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private readonly string _root = Path.GetFullPath(root);
    private readonly ConcurrentDictionary<string, SaveEntry> _known = new();

    // O PKHeX guarda parte do estado em campos estáticos: um save é interpretado por vez.
    private readonly Lock _engineGate = new();

    public CatalogResult List()
    {
        if (!Directory.Exists(_root))
            return new([], 0, "A pasta de saves não foi encontrada. Confira o volume no docker-compose.");

        var saves = new List<SaveEntry>();
        var states = 0;
        try
        {
            foreach (var file in new DirectoryInfo(_root).EnumerateFiles("*", Walk))
            {
                if (IsState(file)) states++;
                else if (SaveExtensions.Contains(file.Extension)) saves.Add(Describe(file));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(saves, states, "Não consegui ler a pasta de saves. Confira o usuário (PUID/PGID) do container.");
        }
        return new([.. saves.OrderBy(s => s.Description is null).ThenByDescending(s => s.ModifiedUtc)], states, null);
    }

    public SaveEntry? Find(string id) => List().Saves.FirstOrDefault(s => s.Id == id);

    /// <summary>Abre o save e entrega a sessão a <paramref name="read"/>. O id só vale se vier da listagem.</summary>
    public T Read<T>(SaveEntry entry, Func<ISaveEngineSession, T> read) => Read(entry, Bytes(entry), read);

    /// <summary>O mesmo, sobre bytes já lidos: a página mostra e identifica o save pela mesma leitura.</summary>
    public T Read<T>(SaveEntry entry, byte[] bytes, Func<ISaveEngineSession, T> read) => WithEngine(e =>
    {
        using var session = e.OpenSession(bytes, entry.Description?.GameName);
        return read(session);
    });

    public byte[] Bytes(SaveEntry entry) => ReadStable(new FileInfo(Path.Combine(_root, entry.Folder, entry.FileName)));

    public T WithEngine<T>(Func<ISaveEngine, T> use)
    {
        lock (_engineGate) return use(engine);
    }

    private bool IsState(FileInfo file)
    {
        var folders = Path.GetRelativePath(_root, file.DirectoryName!).Split(Path.DirectorySeparatorChar);
        return folders.Contains("states", StringComparer.OrdinalIgnoreCase)
            || file.Extension.StartsWith(".state", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Jogos com fakemon, bloqueados a pedido. Os inventados podem usar os números dos Pokémon oficiais, e aí o save não os denuncia.</summary>
    /// <remarks>Elysium tem alguns, segundo o autor; Odyssey tem formas próprias, as variantes Etrian.</remarks>
    private static readonly string[] Fakemon = ["ghostgrey", "ghostgray", "monomyth", "elysium", "odyssey"];

    public static bool HasFakemon(string fileName) =>
        string.Concat(fileName.Where(char.IsLetterOrDigit)).ToLowerInvariant() is var name && Fakemon.Any(name.Contains);

    /// <summary>
    /// Rogue e Rogue EX: 104 bytes por Pokémon da equipe e outro empacotamento, segundo o código deles. Crown é um autobattler.
    /// Inclement usa uma versão antiga da pokeemerald-expansion, com numeração de espécies que o motor não conhece.
    /// </summary>
    private static readonly string[] OwnFormat = ["emeraldrogue", "rogueex", "pokemoncrown", "pokémoncrown", "inclement"];

    public static bool HasOwnFormat(string fileName) =>
        string.Concat(fileName.Where(char.IsLetterOrDigit)).ToLowerInvariant() is var name && OwnFormat.Any(name.Contains);

    private SaveEntry Describe(FileInfo file)
    {
        var relative = Path.GetRelativePath(_root, file.FullName);
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(relative)))[..16];
        if (_known.TryGetValue(id, out var known) && known.ModifiedUtc == file.LastWriteTimeUtc && known.Size == file.Length)
            return known;

        SaveDescription? description = null;
        string? problem = null;
        var transient = false;
        try
        {
            if (HasFakemon(file.Name))
                problem = "Jogo com Pokémon inventados (fakemon): bloqueado, porque eles não existem nos outros jogos e apareceriam trocados.";
            else if (HasOwnFormat(file.Name))
                problem = "Este jogo guarda os Pokémon em um formato próprio, que o app ainda não lê.";
            else if (file.Length > MaxBytes)
                problem = "Arquivo grande demais para um save de GBA ou DS. Pode ser um save state.";
            else
            {
                var bytes = ReadStable(file);
                lock (_engineGate)
                {
                    description = engine.TryDescribe(bytes);
                    if (description is null)
                        problem = "Não é um save de jogo reconhecido. Pode ser um save state ou um arquivo danificado.";
                    // No FRLG+, só a mochila mudou: os Pokémon são os do jogo original, e as ferramentas da mochila já ficam travadas.
                    else if (engine.AssessLayoutRisk(bytes) is { } risk && !(Mover.IsFrlgPlus(file.Name) && risk is { Kind: LayoutRiskKind.SuspectedHack } && risk.Reason.Contains("bag")))
                        problem = risk.Kind == LayoutRiskKind.SuspectedHack
                            ? "Parece uma romhack que o PKForge não conhece: os dados podem aparecer errados."
                            : "O formato não confere com o do jogo original: os dados podem aparecer errados.";
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException && error is not InvalidDataException)
        {
            problem = "Não consegui ler este arquivo agora.";
            transient = true;
        }
        // Um arquivo estranho não pode derrubar a lista dos outros.
        catch (Exception)
        {
            description = null;
            problem = "Este arquivo não pôde ser interpretado como save.";
        }

        var folder = Path.GetDirectoryName(relative) ?? "";
        var entry = new SaveEntry(id, file.Name, folder, file.LastWriteTimeUtc, file.Length, description, problem);
        if (!transient) _known[id] = entry;
        return entry;
    }

    /// <summary>Lê o arquivo inteiro e confirma que ele não mudou no meio: o RomM pode estar gravando.</summary>
    private static byte[] ReadStable(FileInfo file)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            file.Refresh();
            var (size, modified) = (file.Length, file.LastWriteTimeUtc);
            if (size > MaxBytes) throw new IOException("Arquivo grande demais.");
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[size];
            var read = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            file.Refresh();
            if (read == size && file.Length == size && file.LastWriteTimeUtc == modified) return bytes;
            Thread.Sleep(100);
        }
        throw new IOException("O arquivo está sendo alterado.");
    }
}
