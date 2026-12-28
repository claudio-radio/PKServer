using System.Collections.Concurrent;
using System.Diagnostics;
using PKForge.Domain;
using PKForge.Engine;

namespace PKServer.Web;

/// <summary>Como os Pokémon do banco chegam ao jogo que está começando.</summary>
public enum StartMode { Five, One, Egg, Same }

/// <summary>Como um Pokémon ficou na análise de legalidade ao chegar.</summary>
public enum Fit { Unknown, Legal, Fixed, Left }

/// <param name="Boxes">Caixas do banco, a partir de 0; vazio para todas.</param>
/// <param name="OnePerLine">De cada linha evolutiva vai um só: o favorito, senão o shiny, senão o de maior nível.</param>
public sealed record StartRequest(string Target, string TargetHash, StartMode Mode, IReadOnlyList<int> Boxes, bool OnePerLine = false, bool Legal = false);

/// <param name="Hatched">Nasceu de ovo no jogo. Lendários e outros sem ovo recomeçam sem isso.</param>
public sealed record StartGuest(MonView Mon, string Becomes, int Level, bool Hatched, Fit Fit);

/// <param name="Left">Os que o jogo não aceita, com o motivo.</param>
/// <param name="NoRoom">Quantos ficaram de fora por falta de vaga.</param>
/// <param name="Repeated">Quantos ficaram porque já ia um da mesma linha.</param>
/// <param name="Free">Vagas livres nas caixas depois da cópia.</param>
public sealed record StartReport(IReadOnlyList<StartGuest> Guests, IReadOnlyList<(string Name, string Why)> Left, int NoRoom, int Free, int Repeated, string Token = "");

/// <summary>Copia o banco inteiro para um jogo de uma vez. Quem não passa fica de fora, e os outros seguem.</summary>
public sealed partial class Mover
{
    private const int Tries = 3;

    /// <summary>Procurar versões legais é lento, e o motor atende um pedido por vez. Quem passar do prazo fica como está.</summary>
    private static readonly TimeSpan FixTime = TimeSpan.FromSeconds(45);

    private readonly LegalizerService _fixer = new();
    private readonly ConcurrentQueue<(string Token, Prepared Change)> _starts = new();

    /// <summary>Faz tudo em memória e guarda o resultado: o que a prévia mostra é exatamente o que se grava.</summary>
    public StartReport RehearseStart(StartRequest request)
    {
        var (target, after, report) = Settle(request);
        var token = Guid.NewGuid().ToString("N");
        if (report.Guests.Count > 0) _starts.Enqueue((token, new($"Cópia de {report.Guests.Count} Pokémon do banco → {target.Label}", Change(target, after))));
        while (_starts.Count > 10) _starts.TryDequeue(out _);
        return report with { Token = token };
    }

    public Operation StartWithBank(string token) => _starts.FirstOrDefault(s => s.Token == token).Change is { } change
        ? Commit(change) : throw new RefusedException("Essa prévia expirou. Abra de novo e confira o resultado.");

    /// <summary>Ajusta os Pokémon das caixas que não passam na análise. Quem não dá para ajustar sem perder algo fica como está.</summary>
    /// <param name="box">A partir de 0; null para todas as caixas.</param>
    public Operation FixAll(string id, string hash, int? box = null) => Change(id, hash, session =>
    {
        var clock = Stopwatch.StartNew();
        var wrong = new LegalityService().Sweep(session).Where(r => !r.Valid && r.Box >= 0 && (box is null || r.Box == box)).Select(r => new Place(r.Box, r.Slot)).ToList();
        // Um ovo tem regras próprias, e uma carta mora em outra parte do save.
        var touched = wrong.Where(p => session.Snapshot.Slots.First(s => s.Box == p.Box && s.Slot == p.Slot) is { IsEgg: false } && !HoldsMail(session.ExportSlot(p.Box, p.Slot)) && !SaveView.Misread(session, p.Box, p.Slot)).ToList();
        var count = touched.Count(p => Fix(session, p, clock) == Fit.Fixed);
        if (count == 0) throw new RefusedException("Não achei ajuste que mantenha espécie, nível, natureza, IVs, EVs, shiny, item e apelido. Tente um por um.");
        return ($"Ajuste de legalidade em {count} Pokémon", touched);
    }, onlyMons: true);

    private (Loaded Target, byte[] After, StartReport Report) Settle(StartRequest request)
    {
        if (request.Target is BankId) throw new RefusedException("Escolha um jogo.");
        var target = Load(request.Target, request.TargetHash);
        var entries = bank.All().Where(e => request.Boxes.Count == 0 || request.Boxes.Contains(e.Box)).ToList();
        if (entries.Count == 0) throw new RefusedException("Não há Pokémon nas caixas escolhidas do banco.");

        List<(string Name, string Why)> left = [];
        List<Original> originals = [];
        foreach (var entry in entries)
        {
            var name = bank.View(entry)?.Species ?? "?";
            try
            {
                var original = Alone(entry, session => Describe(session, new(0, 0), entry.Data, entry.Format, entry.Slot));
                if (original.View.Egg) left.Add((name, "O app não adapta ovos."));
                else originals.Add(original);
            }
            catch (RefusedException) { left.Add((name, "Um dos Pokémon do banco não pôde ser lido.")); }
        }

        var repeated = 0;
        if (request.OnePerLine)
        {
            var favorites = entries.Where(e => e.Favorite).Select(e => e.Data).ToHashSet();
            var chosen = originals.GroupBy(o => Family.First(o.Detail.Species))
                .Select(g => g.OrderByDescending(o => favorites.Contains(o.Traveler.Data)).ThenByDescending(o => o.Detail.IsShiny).ThenByDescending(o => o.Detail.Level).First()).ToHashSet();
            repeated = originals.RemoveAll(o => !chosen.Contains(o));
        }

        List<StartGuest> guests = [];
        List<Place> landed = [];
        var (noRoom, free) = (0, 0);
        var clock = new Stopwatch();
        var after = Edit(target, session =>
        {
            clock.Start();
            var open = new Queue<Place>(session.Snapshot.Slots.Where(s => s.Box >= 0 && s.Species is null).OrderBy(s => s.Box).ThenBy(s => s.Slot).Select(s => new Place(s.Box, s.Slot)));
            Place? spoiled = null;
            foreach (var original in originals)
            {
                if (open.Count == 0) { noRoom++; continue; }
                var (place, name) = (open.Peek(), original.Traveler.Name);
                AdaptPlan plan;
                try { plan = PlanStart(session, original, request.Mode, place); }
                catch (RefusedException refused) { left.Add((name, refused.Message)); continue; }
                if (!Settles(session, place, original, plan.Wish))
                {
                    left.Add((name, "O jogo não aceitou este Pokémon."));
                    spoiled = place;
                    continue;
                }
                landed.Add(open.Dequeue());
                guests.Add(new(original.View, plan.Line.First(l => l.Id == plan.Wish.Species).Name, plan.Wish.Level, plan.Wish.Egg, request.Legal ? Fix(session, place, clock) : Fit.Unknown));
            }
            free = open.Count;
            // A vaga de uma tentativa que falhou está vazia, mas foi escrita.
            return spoiled is { } touched && !landed.Contains(touched) ? [.. landed, touched] : landed;
        });

        var arrivals = catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(after);
            return landed.Select(p => Key(session.ExportSlot(p.Box, p.Slot).Data)).ToList();
        });
        // Quem já estava no jogo continua lá, e só entraram os que a lista diz.
        if (!Without(Keys(after), arrivals).SequenceEqual(Keys(target.Bytes).Order(StringComparer.Ordinal)))
            throw new RefusedException("A conferência final do destino não bateu. Nada foi gravado.");
        return (target, after, new(guests, left, noRoom, free, repeated));
    }

    private static AdaptPlan PlanStart(ISaveEngineSession session, Original original, StartMode mode, Place place)
    {
        var ask = new AdaptRequest("", "", [], "", "", place);
        if (mode == StartMode.Same) return Plan(session, original, null, ask with { KeepEvs = true });
        if (mode == StartMode.Egg)
        {
            var line = Family.Line(original.Detail.Species).Where(s => Exists(session, s)).ToList();
            if (line.Count > 0 && CanHatch(session, line[^1])) return Plan(session, original, null, ask with { Egg = true });
        }
        return Plan(session, original, null, ask with { First = true, Level = mode == StartMode.One ? 1 : 5 });
    }

    /// <summary>Os campos que ninguém aceita perder em troca de um Pokémon legal.</summary>
    private static string Core(EntityDetail mon) => $"{mon.Species} {mon.Level} {mon.Nature} {mon.IsShiny} {mon.HeldItem} {string.Join(',', mon.IVs)} {string.Join(',', mon.EVs)} {mon.Nickname}";

    /// <summary>Procura a versão legal de quem acabou de chegar. Se ela mudar espécie, nível, natureza, IVs, EVs, shiny, item, apelido ou der outro treinador que não o do jogo, tudo fica como estava.</summary>
    private Fit Fix(ISaveEngineSession session, Place place, Stopwatch clock)
    {
        if (!IsOriginal(session)) return Fit.Unknown;
        var legality = new LegalityService();
        if (legality.Analyze(session, place.Box, place.Slot).Valid) return Fit.Legal;
        // Na equipe, soltar a vaga desloca os outros: não haveria como voltar atrás.
        if (place.Box < 0 || clock.Elapsed > FixTime) return Fit.Left;
        var before = session.ReadEntity(place.Box, place.Slot);
        var was = session.ExportSlot(place.Box, place.Slot);
        try
        {
            if (_fixer.LegalizeSlot(session, place.Box, place.Slot).Success && session.ReadEntity(place.Box, place.Slot) is var now && Core(now) == Core(before)
                && (now.OriginalTrainer == before.OriginalTrainer || now.OriginalTrainer == session.GetTrainer().Name)
                && legality.Analyze(session, place.Box, place.Slot).Valid && !SaveView.Misread(session, place.Box, place.Slot)) return Fit.Fixed;
        }
        catch (Exception) { }
        Restore();
        // Ninguém o encontraria tão cedo, mas ele pode ter nascido de um ovo.
        try
        {
            if (BornHere(session, place) && Core(session.ReadEntity(place.Box, place.Slot)) == Core(before)
                && legality.Analyze(session, place.Box, place.Slot).Valid && !SaveView.Misread(session, place.Box, place.Slot)) return Fit.Fixed;
        }
        catch (Exception) { }
        Restore();
        return Fit.Left;

        void Restore()
        {
            session.ReleaseSlot(place.Box, place.Slot);
            if (!session.ImportSlot(place.Box, place.Slot, was.Data.ToArray(), was.Format) || Key(session.ExportSlot(place.Box, place.Slot).Data) != Key(was.Data))
                throw new RefusedException("O app não conseguiu voltar atrás em um ajuste de legalidade. Nada foi gravado.");
        }
    }

    private static bool Settles(ISaveEngineSession session, Place place, Original original, AdaptWish wish)
    {
        for (var i = 0; i < Tries; i++)
        {
            try
            {
                Build(session, place, original, wish);
                // Cada tentativa sorteia de novo o que a cifra do GBA leria errado.
                if (!SaveView.Misread(session, place.Box, place.Slot)) return true;
            }
            catch (Exception) { } // Um Pokémon que o motor não aceita não pode parar os outros.
            session.ReleaseSlot(place.Box, place.Slot);
        }
        return false;
    }
}
