using System.Collections.Concurrent;
using System.Diagnostics;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <param name="Lines">O que o PKHeX aponta, em inglês. Vazio quando passa.</param>
/// <param name="Checked">Falso para o formato de uma romhack, que a análise não conhece.</param>
public sealed record BankVerdict(BankEntry Entry, bool Checked, bool Valid, IReadOnlyList<string> Lines);

/// <summary>A análise de legalidade do banco inteiro.</summary>
public sealed partial class Mover
{
    // O resultado só depende dos bytes do Pokémon, então vale até ele mudar.
    private readonly ConcurrentDictionary<string, (bool Checked, bool Valid, IReadOnlyList<string> Lines)> _verdicts = new();

    /// <summary>Quem já foi tentado e não tem ajuste: sai da frente quando o prazo não deu para todos.</summary>
    private readonly ConcurrentDictionary<string, bool> _hopeless = new();

    public IReadOnlyList<BankVerdict> CheckBank()
    {
        List<BankVerdict> all = [];
        foreach (var entry in bank.All())
        {
            var key = $"{entry.Format}{Convert.ToHexString(entry.Data)}";
            if (!_verdicts.TryGetValue(key, out var verdict))
            {
                try
                {
                    verdict = Alone(entry, session =>
                    {
                        if (!IsOriginal(session)) return (false, false, []);
                        var report = new LegalityService().Analyze(session, 0, 0);
                        return (true, report.Valid, report.Valid ? (IReadOnlyList<string>)[] : [.. report.Lines]);
                    });
                }
                catch (RefusedException) { verdict = (false, false, []); }
                if (_verdicts.Count > 20_000) _verdicts.Clear();
                _verdicts[key] = verdict;
            }
            all.Add(new(entry, verdict.Checked, verdict.Valid, verdict.Lines));
        }
        return all;
    }

    /// <summary>O mesmo que <see cref="FixAll"/>, para o banco. Aqui o treinador também não pode mudar.</summary>
    public Operation FixBank()
    {
        var clock = Stopwatch.StartNew();
        List<FileChange> changes = [];
        var (late, tried) = (0, 0);
        foreach (var (entry, _, _, _) in CheckBank().Where(v => v is { Checked: true, Valid: false }))
        {
            var key = $"{entry.Format}{Convert.ToHexString(entry.Data)}";
            if (_hopeless.ContainsKey(key)) continue;
            if (clock.Elapsed > FixTime) { late++; continue; }
            tried++;
            var made = Alone(entry, session =>
            {
                if (session.Snapshot.Slots.First(s => s is { Box: 0, Slot: 0 }).IsEgg || SaveView.Misread(session, 0, 0) || Fix(session, new(0, 0), clock) != Fit.Fixed) return null;
                var export = session.ExportSlot(0, 0);
                return Owner(export.Data) is { } now && now == Owner(entry.Data) ? export : null;
            });
            if (made is null) { _hopeless[key] = true; continue; }
            changes.Add(PrepareBank("", bank.View(entry)?.Species ?? "?", entry with { Data = made.Data, Format = made.Format ?? entry.Format }).Change);
        }
        if (changes.Count > 0) return ledger.Apply($"Ajuste de legalidade em {changes.Count} Pokémon: Banco", changes);
        throw new RefusedException(late > 0 ? "O tempo acabou antes de achar um ajuste. Toque de novo para continuar com os outros."
            : "Não achei ajuste que mantenha espécie, nível, natureza, IVs, EVs, shiny, item e apelido. Tente um por um.");
    }

    private static string? Owner(byte[] data) => EntityFormat.GetFromBytes(data.ToArray()) is { } mon ? $"{mon.ID32} {mon.OriginalTrainerName} {mon.OriginalTrainerGender}" : null;
}
