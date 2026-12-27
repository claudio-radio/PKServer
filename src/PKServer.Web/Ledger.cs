using System.Security.Cryptography;
using System.Text.Json;
using PKForge.Infrastructure;

namespace PKServer.Web;

/// <summary>Um motivo para não gravar, em palavras para o usuário. Nenhum arquivo ficou alterado.</summary>
public sealed class RefusedException(string message, bool canForce = false) : Exception(message)
{
    /// <summary>A recusa pode ser passada por cima se o usuário confirmar o que perde.</summary>
    public bool CanForce { get; } = canForce;
}

/// <summary>Os arquivos em disco. Existe para os testes simularem falhas e quedas.</summary>
public interface IFiles
{
    byte[]? Read(string path);
    void Write(string path, byte[] bytes);
    void Delete(string path);
}

public sealed class DiskFiles : IFiles
{
    public byte[]? Read(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;
    public void Write(string path, byte[] bytes) => AtomicFile.Write(path, bytes);
    public void Delete(string path) => File.Delete(path);
}

public enum Area { Saves, Bank }

public enum OperationState { Started, Done, Cancelled, Conflict, Dismissed }

/// <param name="Before">Conteúdo que o arquivo precisa ter agora; null se ele ainda não existe.</param>
/// <param name="After">Conteúdo novo; null apaga o arquivo.</param>
public sealed record FileChange(Area Area, string Path, string Label, byte[]? Before, byte[]? After);

public sealed record FileRecord(Area Area, string Path, string Label, string? BeforeHash, string? AfterHash);

public sealed record Operation(string Id, DateTime WhenUtc, string Title, OperationState State, IReadOnlyList<FileRecord> Files, string? Undoes = null);

/// <summary>
/// Grava vários arquivos como uma operação só. O antes e o depois de cada um vão para o disco antes da
/// primeira gravação: essa pasta é o diário que resolve uma queda no meio e também o backup que o
/// histórico restaura. Quem chama põe o destino antes da origem, para o Pokémon nunca faltar nos dois.
/// </summary>
public sealed class Ledger
{
    private readonly IFiles _files;
    private readonly string _operations;
    private readonly Dictionary<Area, string> _roots;
    private readonly Lock _gate = new();

    /// <param name="bank">A pasta do banco, se ele não ficar junto do histórico.</param>
    public Ledger(IFiles files, string saves, string data, string? bank = null)
    {
        _files = files;
        _operations = Path.Combine(Path.GetFullPath(data), "operacoes");
        _roots = new() { [Area.Saves] = Path.GetFullPath(saves), [Area.Bank] = bank is null ? Path.Combine(Path.GetFullPath(data), "banco") : Path.GetFullPath(bank) };
        Directory.CreateDirectory(_operations);
        Directory.CreateDirectory(_roots[Area.Bank]);
    }

    public string BankFolder => _roots[Area.Bank];

    public static string? HashOf(byte[]? bytes) => bytes is null ? null : Convert.ToHexStringLower(SHA256.HashData(bytes));

    public byte[]? Current(Area area, string path) => _files.Read(Locate(area, path));

    public IReadOnlyList<Operation> History()
    {
        lock (_gate)
            return [.. Directory.EnumerateDirectories(_operations).Select(f => Load(Path.GetFileName(f))).OfType<Operation>().OrderByDescending(o => o.Id, StringComparer.Ordinal)];
    }

    /// <summary>Aplica todas as mudanças ou nenhuma.</summary>
    public Operation Apply(string title, IReadOnlyList<FileChange> changes, string? undoes = null)
    {
        lock (_gate)
        {
            changes = [.. changes.Where(c => HashOf(c.Before) != HashOf(c.After))];
            if (changes.Count == 0) throw new RefusedException("Não há nada para mudar.");

            foreach (var open in Unsettled())
            {
                if (open.Id != undoes && open.Files.Any(f => changes.Any(c => c.Area == f.Area && c.Path == f.Path)))
                    throw new RefusedException("Um destes arquivos está preso em uma operação que não terminou. Resolva no Histórico primeiro.");
            }
            foreach (var change in changes)
            {
                if (HashOf(Current(change.Area, change.Path)) != HashOf(change.Before))
                    throw new RefusedException($"{change.Label} mudou desde que você abriu a página. Nada foi gravado. Abra de novo e repita.");
            }

            var now = DateTime.UtcNow;
            var operation = new Operation($"{now:yyyy-MM-dd_HHmmss_fff}-{Guid.NewGuid().ToString("N")[..6]}", now, title, OperationState.Started,
                [.. changes.Select(c => new FileRecord(c.Area, c.Path, c.Label, HashOf(c.Before), HashOf(c.After)))], undoes);
            try
            {
                for (var i = 0; i < changes.Count; i++)
                {
                    if (changes[i].Before is { } before) _files.Write(Copy(operation.Id, i, "antes"), before);
                    if (changes[i].After is { } after) _files.Write(Copy(operation.Id, i, "depois"), after);
                }
                Store(operation); // Por último: sem este arquivo, a operação não existe.
            }
            catch (Exception error)
            {
                // O registro pode ter chegado ao disco mesmo com a falha: nada foi gravado ainda, então ele se cancela.
                TryStore(operation with { State = OperationState.Cancelled });
                throw new RefusedException($"Não consegui guardar o backup, então nada foi gravado. ({error.Message})");
            }

            try
            {
                foreach (var change in changes) Put(change.Area, change.Path, change.After);
            }
            catch (Exception error)
            {
                var back = PutBack(changes);
                TryStore(operation with { State = back ? OperationState.Cancelled : OperationState.Conflict });
                throw back
                    ? new RefusedException($"A gravação falhou e tudo voltou ao que era. ({error.Message})")
                    : new InvalidOperationException("A gravação falhou no meio e não consegui voltar atrás. Os arquivos ficaram bloqueados: veja o Histórico.", error);
            }
            // Se só esta anotação falhar, os arquivos estão certos e a próxima abertura do app a refaz.
            TryStore(operation = operation with { State = OperationState.Done });
            return operation;
        }
    }

    /// <summary>Resolve, ao iniciar, o que uma queda deixou pela metade.</summary>
    public void Recover()
    {
        lock (_gate)
        {
            foreach (var operation in Unsettled().Where(o => o.State == OperationState.Started))
            {
                var now = operation.Files.Select(f => HashOf(Current(f.Area, f.Path))).ToList();
                var known = operation.Files.Select((f, i) => now[i] == f.BeforeHash || now[i] == f.AfterHash).All(k => k);
                var state = OperationState.Conflict;
                if (known)
                {
                    try
                    {
                        // Tudo o que falta está guardado e conferido: termina o que o usuário pediu.
                        for (var i = 0; i < operation.Files.Count; i++)
                        {
                            var file = operation.Files[i];
                            if (now[i] != file.AfterHash) Put(file.Area, file.Path, Saved(operation, i, "depois", file.AfterHash));
                        }
                        state = OperationState.Done;
                    }
                    catch (Exception) { state = OperationState.Conflict; }
                }
                TryStore(operation with { State = state });
            }
        }
    }

    /// <summary>
    /// Devolve todos os arquivos da operação ao que eram antes dela, juntos. Sem <paramref name="force"/>,
    /// só quando nenhum mudou depois. Desfazer também é uma operação: tem backup e pode ser desfeita.
    /// </summary>
    public Operation Undo(string id, bool force)
    {
        lock (_gate)
        {
            var operation = Load(id) ?? throw new RefusedException("Esta operação não está mais no histórico.");
            if (operation.State is not (OperationState.Done or OperationState.Conflict))
                throw new RefusedException("Esta operação não alterou nada, então não há o que desfazer.");
            var current = operation.Files.Select(f => Current(f.Area, f.Path)).ToList();
            if (!force && operation.Files.Where((f, i) => HashOf(current[i]) != f.AfterHash).Select(f => f.Label).Distinct().ToList() is { Count: > 0 } moved)
                throw new RefusedException($"Mudou depois desta operação: {string.Join(", ", moved)}. Desfazer agora também apaga essas mudanças, " +
                    "e um Pokémon movido depois pode sumir ou ficar duplicado.", canForce: true);

            // Ordem inversa: a origem recebe de volta antes de o destino perder.
            var changes = operation.Files.Select((f, i) => new FileChange(f.Area, f.Path, f.Label, current[i], Saved(operation, i, "antes", f.BeforeHash))).Reverse().ToList();
            Operation? undone = null;
            if (changes.Any(c => HashOf(c.Before) != HashOf(c.After)))
                undone = Apply($"Desfeito: {operation.Title}", changes, operation.Id);
            if (operation.State == OperationState.Conflict) Store(operation with { State = OperationState.Dismissed });
            return undone ?? operation;
        }
    }

    /// <summary>Aceita os arquivos como estão e libera os que um conflito prendia.</summary>
    public void Dismiss(string id)
    {
        lock (_gate)
        {
            if (Load(id) is { State: OperationState.Conflict } operation) Store(operation with { State = OperationState.Dismissed });
        }
    }

    private IEnumerable<Operation> Unsettled() => Directory.EnumerateDirectories(_operations).Select(f => Load(Path.GetFileName(f)))
        .OfType<Operation>().Where(o => o.State is OperationState.Started or OperationState.Conflict).OrderBy(o => o.Id, StringComparer.Ordinal).ToList();

    private void Put(Area area, string path, byte[]? bytes)
    {
        var target = Locate(area, path);
        if (bytes is null) _files.Delete(target);
        else _files.Write(target, bytes);
        if (HashOf(_files.Read(target)) != HashOf(bytes)) throw new IOException("O arquivo gravado não confere.");
    }

    private bool PutBack(IReadOnlyList<FileChange> changes)
    {
        var back = true;
        foreach (var change in changes.Reverse())
        {
            try
            {
                var now = HashOf(Current(change.Area, change.Path));
                if (now == HashOf(change.Before)) continue;
                // Nem antes nem depois: outro programa gravou aqui, e isso não se apaga sem perguntar.
                if (now != HashOf(change.After)) back = false;
                else if (back) Put(change.Area, change.Path, change.Before);
            }
            catch (Exception) { back = false; }
        }
        return back;
    }

    private string Locate(Area area, string path)
    {
        var root = _roots[area];
        var full = Path.GetFullPath(Path.Combine(root, path));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full
            : throw new RefusedException("Caminho inválido.");
    }

    private string Copy(string id, int index, string which) => Path.Combine(_operations, id, $"{index}.{which}");

    private byte[]? Saved(Operation operation, int index, string which, string? hash)
    {
        if (hash is null) return null;
        var bytes = _files.Read(Copy(operation.Id, index, which));
        return HashOf(bytes) == hash ? bytes : throw new RefusedException("O backup desta operação está danificado. Nada foi gravado.");
    }

    private Operation? Load(string id)
    {
        // O id vem da página: só vale o nome de uma pasta que existe aqui.
        if (id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) return null;
        try { return _files.Read(Path.Combine(_operations, id, "operacao.json")) is { } json ? JsonSerializer.Deserialize<Operation>(json) : null; }
        catch (JsonException) { return null; }
    }

    private void Store(Operation operation) =>
        _files.Write(Path.Combine(_operations, operation.Id, "operacao.json"), JsonSerializer.SerializeToUtf8Bytes(operation));

    private void TryStore(Operation operation)
    {
        try { Store(operation); }
        catch (Exception) { /* Continua "iniciada" no disco: Recover decide pelo conteúdo dos arquivos. */ }
    }
}
