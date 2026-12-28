using System.Collections.Concurrent;
using PKForge.Domain;
using PKForge.Engine;

namespace PKServer.Web;

/// <param name="Note">O que o motor diz que trocou, em inglês.</param>
public sealed record Repair(string Token, MonView Before, MonView After, string Note);

/// <summary>
/// Torna um Pokémon legal com o Auto Legality Mod, que já vem no motor. O resultado tem sorteio, então o que
/// a prévia mostrou fica guardado e é exatamente ele que se grava.
/// </summary>
public sealed class Legalizer(Mover mover, SaveCatalog catalog, Bank bank)
{
    private const int Kept = 20;

    private readonly LegalizerService _service = new();
    private readonly ConcurrentQueue<(string Token, Prepared Change)> _ready = new();

    /// <summary>O mesmo para um Pokémon guardado no banco.</summary>
    public Repair PreviewBank(string id) => Best(hatch => TryBank(id, hatch));

    private Repair TryBank(string id, bool hatch)
    {
        var entry = bank.Find(id) ?? throw new RefusedException("Este Pokémon não está mais no banco.");
        var (before, note) = ((MonView?)null, "");
        var made = mover.Alone(entry, session =>
        {
            if (!Mover.IsOriginal(session)) throw new RefusedException("A análise só vale para os jogos originais, não para romhacks.");
            Turn(session, new(0, 0), hatch, ref before, ref note);
            return (Export: session.ExportSlot(0, 0), After: View(session, new(0, 0))!);
        });
        return Keep(mover.PrepareBank($"{before!.Species} tornado legal: Banco", before.Species, entry with { Data = made.Export.Data, Format = made.Export.Format ?? entry.Format }), before, made.After, note);
    }

    public Repair Preview(string id, string hash, Place place) => Best(hatch => Try(id, hash, place, hatch));

    /// <summary>Quando a versão legal muda o nível ou não existe, a de quem nasceu de um ovo costuma manter tudo.</summary>
    private static Repair Best(Func<bool, Repair> attempt)
    {
        Repair? found = null;
        RefusedException? why = null;
        try { found = attempt(false); }
        catch (RefusedException refused) { why = refused; }
        if (found is { } good && good.After.Level == good.Before.Level && good.After.Species == good.Before.Species && good.After.IVs.SequenceEqual(good.Before.IVs)) return good;
        try { return attempt(true); }
        catch (RefusedException) { return found ?? throw why!; }
    }

    private Repair Try(string id, string hash, Place place, bool hatch)
    {
        var (before, note) = ((MonView?)null, "");
        var prepared = mover.Prepare(id, hash, session =>
        {
            Turn(session, place, hatch, ref before, ref note);
            return ($"{before!.Species} tornado legal", [place]);
        }, onlyMons: true);
        var after = catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(prepared.Change.After);
            return View(session, place)!;
        });
        return Keep(prepared, before!, after, note);
    }

    private void Turn(ISaveEngineSession session, Place place, bool hatch, ref MonView? before, ref string note)
    {
        before = View(session, place) ?? throw new RefusedException("Essa vaga está vazia.");
        if (new LegalityService().Analyze(session, place.Box, place.Slot).Valid) throw new RefusedException($"{before.Species} já é legal.");
        // O motor só conhece os itens do jogo original: sobre um item novo, a versão "legal" seria um palpite.
        if (before.Item is { } item && (item.StartsWith("nº ") || item.Contains('?'))) throw new RefusedException($"{before.Species} segura um item que não existe no jogo original. Tire o item antes de tornar legal.");
        if (hatch)
        {
            if (!Mover.BornHere(session, place) || !new LegalityService().Analyze(session, place.Box, place.Slot).Valid) throw new RefusedException($"{before.Species} não passaria nem nascendo de ovo.");
            note = "Agora ele nasceu de um ovo neste jogo, em uma Poké Ball. O resto continua igual.";
            return;
        }
        var outcome = _service.LegalizeSlot(session, place.Box, place.Slot);
        if (!outcome.Success) throw new RefusedException($"Não achei uma versão legal de {before.Species} neste jogo. ({outcome.Message})");
        if (!new LegalityService().Analyze(session, place.Box, place.Slot).Valid) throw new RefusedException($"O resultado para {before.Species} ainda não passou na análise. Nada foi gravado.");
        note = outcome.Message;
    }

    private Repair Keep(Prepared prepared, MonView before, MonView after, string note)
    {
        var token = Guid.NewGuid().ToString("N");
        _ready.Enqueue((token, prepared));
        while (_ready.Count > Kept) _ready.TryDequeue(out _);
        return new(token, before, after, note);
    }

    public Operation Commit(string token) => _ready.FirstOrDefault(r => r.Token == token).Change is { } change
        ? mover.Commit(change) : throw new RefusedException("Essa prévia expirou. Abra de novo e confira o resultado.");

    private static MonView? View(ISaveEngineSession session, Place place) =>
        session.Snapshot.Slots.FirstOrDefault(s => s.Box == place.Box && s.Slot == place.Slot) is { Species: not null } slot ? SaveView.Mon(session, slot) : null;
}
