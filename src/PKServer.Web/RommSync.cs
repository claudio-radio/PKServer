using System.Text;

namespace PKServer.Web;

/// <param name="Waiting">Gravados há poucos segundos: o RomM ainda pode estar escrevendo.</param>
public sealed record SyncResult(DateTime WhenUtc, int New, int Updated, int Both, int Waiting, string? Problem = null);

/// <summary>
/// Traz do RomM o que você jogou, sem desfazer o que mudou no app. A pasta do RomM é montada somente para leitura, e aqui só é lida.
/// Segue as mesmas regras do <c>instalar.sh --atualizar</c> e divide com ele o arquivo que lembra como cada save veio de lá.
/// </summary>
/// <param name="romm">A pasta <c>assets/users</c> do RomM.</param>
/// <param name="data">A pasta de dados desta cópia.</param>
public sealed class RommSync(Ledger ledger, string romm, string copy, string data)
{
    private static readonly EnumerationOptions Walk = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

    private readonly Lock _gate = new();
    private readonly string _origin = Path.Combine(data, "origem.sha256");
    private readonly Dictionary<string, (DateTime Modified, long Size, string Hash)> _seen = [];

    public SyncResult? Last { get; private set; }

    /// <param name="settled">Há quanto tempo o save precisa estar parado para vir.</param>
    public SyncResult Run(TimeSpan settled)
    {
        lock (_gate)
        {
            try { return Last = Fetch(settled); }
            catch (RefusedException refused) { return Last = new(DateTime.UtcNow, 0, 0, 0, 0, refused.Message); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Last = new(DateTime.UtcNow, 0, 0, 0, 0, $"Não consegui ler a pasta do RomM. Nada mudou. ({error.Message})");
            }
        }
    }

    /// <summary>Como este save veio do RomM pela última vez.</summary>
    public string? KnownHash(string name)
    {
        lock (_gate) return Origin().GetValueOrDefault(name);
    }

    private SyncResult Fetch(TimeSpan settled)
    {
        var origin = Origin();
        var known = origin.Count;
        List<FileChange> changes = [];
        List<(string Path, DateTime Modified)> times = [];
        var (fresh, updated, both, waiting, learned) = (0, 0, 0, 0, false);
        foreach (var file in Files())
        {
            var name = Path.GetRelativePath(romm, file.FullName).Replace('\\', '/');
            if (DateTime.UtcNow - file.LastWriteTimeUtc < settled) { waiting++; continue; }
            var before = origin.GetValueOrDefault(name);
            if (_seen.TryGetValue(name, out var seen) && seen.Modified == file.LastWriteTimeUtc && seen.Size == file.Length && seen.Hash == before) continue;

            var bytes = File.ReadAllBytes(file.FullName);
            var after = new FileInfo(file.FullName);
            if (after.LastWriteTimeUtc != file.LastWriteTimeUtc || after.Length != file.Length || bytes.Length != file.Length) { waiting++; continue; }
            var there = Ledger.HashOf(bytes)!;
            _seen[name] = (file.LastWriteTimeUtc, file.Length, there);
            // Não mudou no RomM: o que está aqui, mudado ou apagado de propósito, fica como está.
            if (there == before) continue;

            origin[name] = there;
            learned = true;
            var mine = ledger.Current(Area.Saves, name);
            var here = Ledger.HashOf(mine);
            if (here == there) continue;
            var target = name;
            if (here is null) fresh++;
            else if (here == before) updated++;
            else
            {
                // Mudou dos dois lados: ficam os dois.
                both++;
                target = $"{name[..^Path.GetExtension(name).Length]} (RomM {DateTime.Now:yyyy-MM-dd_HHmmss}){Path.GetExtension(name)}";
                mine = null;
            }
            changes.Add(new(Area.Saves, target, Path.GetFileName(target), mine, bytes));
            times.Add((target, file.LastWriteTimeUtc));
        }
        if (changes.Count > 0)
        {
            ledger.Apply(changes.Count == 1 ? $"Buscado do RomM: {changes[0].Label}" : $"Buscados do RomM: {changes.Count} saves", changes);
            // A data é a de quando você jogou, e não a da busca: é ela que diz qual versão é a mais nova.
            foreach (var (path, modified) in times)
            {
                try { File.SetLastWriteTimeUtc(Path.Combine(copy, path), modified); }
                catch (IOException) { }
            }
        }
        if (learned) Remember(origin);
        return new(DateTime.UtcNow, fresh, updated, both, waiting);
    }

    private IEnumerable<FileInfo> Files() => new DirectoryInfo(romm).EnumerateDirectories().Where(u => u.LinkTarget is null)
        .Select(u => new DirectoryInfo(Path.Combine(u.FullName, "saves"))).Where(s => s.Exists && s.LinkTarget is null)
        .SelectMany(s => s.EnumerateFiles("*", Walk)).Where(f => SaveCatalog.IsSaveName(f.Name) && f.Length is > 0 and <= SaveCatalog.MaxBytes)
        .OrderBy(f => f.FullName, StringComparer.Ordinal).ToList();

    // O formato do sha256sum, para o script também ler.
    private Dictionary<string, string> Origin()
    {
        Dictionary<string, string> origin = new(StringComparer.Ordinal);
        if (!File.Exists(_origin)) return origin;
        foreach (var line in File.ReadLines(_origin))
            if (line.Length > 68 && line[64..68] == "  ./") origin[line[68..]] = line[..64];
        return origin;
    }

    private void Remember(Dictionary<string, string> origin) => new DiskFiles().Write(_origin,
        Encoding.UTF8.GetBytes(string.Concat(origin.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => $"{o.Value}  ./{o.Key}\n"))));
}

/// <summary>Quando alguém abriu uma página pela última vez, para a busca automática não trocar um save no meio de uma mudança.</summary>
public sealed class Presence
{
    private long _last;

    public void Mark() => Interlocked.Exchange(ref _last, DateTime.UtcNow.Ticks);

    public bool Quiet(TimeSpan time) => DateTime.UtcNow.Ticks - Interlocked.Read(ref _last) > time.Ticks;
}

/// <summary>Busca sozinho, de tempos em tempos, quando ninguém está usando o app.</summary>
public sealed class SyncClock(RommSync sync, Presence presence, ILogger<SyncClock> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var next = DateTime.MinValue;
        while (await timer.WaitForNextTickAsync(stopping))
        {
            if (DateTime.UtcNow < next || !presence.Quiet(TimeSpan.FromMinutes(3))) continue;
            next = DateTime.UtcNow.AddMinutes(5);
            var result = sync.Run(TimeSpan.FromSeconds(30));
            if (result.Problem is { } problem) log.LogWarning("{Problem}", problem);
            else if (result.New + result.Updated + result.Both > 0) log.LogInformation("RomM: {New} novos, {Updated} atualizados, {Both} dos dois lados", result.New, result.Updated, result.Both);
        }
    }
}
