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
public sealed class Legalizer(Mover mover, SaveCatalog catalog)
{
    private const int Kept = 20;

    private readonly LegalizerService _service = new();
    private readonly ConcurrentQueue<(string Token, Prepared Change)> _ready = new();

    public Repair Preview(string id, string hash, Place place)
    {
        var (before, note) = ((MonView?)null, "");
        var prepared = mover.Prepare(id, hash, session =>
        {
            before = View(session, place) ?? throw new RefusedException("Essa vaga está vazia.");
            if (new LegalityService().Analyze(session, place.Box, place.Slot).Valid) throw new RefusedException($"{before.Species} já é legal.");
            // O motor só conhece os itens do jogo original: sobre um item novo, a versão "legal" seria um palpite.
            if (before.Item is { } item && (item.StartsWith("nº ") || item.Contains('?'))) throw new RefusedException($"{before.Species} segura um item que não existe no jogo original. Tire o item antes de tornar legal.");
            var outcome = _service.LegalizeSlot(session, place.Box, place.Slot);
            if (!outcome.Success) throw new RefusedException($"Não achei uma versão legal de {before.Species} neste jogo. ({outcome.Message})");
            if (!new LegalityService().Analyze(session, place.Box, place.Slot).Valid) throw new RefusedException($"O resultado para {before.Species} ainda não passou na análise. Nada foi gravado.");
            note = outcome.Message;
            return ($"{before.Species} tornado legal", [place]);
        }, onlyMons: true);
        var after = catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(prepared.Change.After);
            return View(session, place)!;
        });
        var token = Guid.NewGuid().ToString("N");
        _ready.Enqueue((token, prepared));
        while (_ready.Count > Kept) _ready.TryDequeue(out _);
        return new(token, before!, after, note);
    }

    public Operation Commit(string token) => _ready.FirstOrDefault(r => r.Token == token).Change is { } change
        ? mover.Commit(change) : throw new RefusedException("Essa prévia expirou. Abra de novo e confira o resultado.");

    private static MonView? View(ISaveEngineSession session, Place place) =>
        session.Snapshot.Slots.FirstOrDefault(s => s.Box == place.Box && s.Slot == place.Slot) is { Species: not null } slot ? SaveView.Mon(session, slot) : null;
}
