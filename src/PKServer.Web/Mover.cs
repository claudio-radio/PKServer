using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Uma vaga de um save. Caixa -1 é a equipe; as duas contagens começam em 0.</summary>
public readonly record struct Place(int Box, int Slot)
{
    public const int Party = -1;

    public override string ToString() => $"{Box}.{Slot}";

    public static Place? Parse(string? text) =>
        text?.Split('.') is [var box, var slot] && int.TryParse(box, out var b) && int.TryParse(slot, out var s)
        && b is >= Party and < 32 && s >= 0 && s < (b == Party ? 6 : BoxView.Slots) ? new Place(b, s) : null;
}

/// <param name="Items">Vagas do save de origem ou ids do banco.</param>
/// <param name="SourceHash">O save de origem como estava na tela; vazio quando a origem é o banco.</param>
/// <param name="Start">A primeira vaga de destino; as seguintes livres recebem os demais. Null para o banco.</param>
public sealed record MoveRequest(string Source, string SourceHash, IReadOnlyList<string> Items, string Target, string TargetHash, Place? Start);

/// <summary>Move Pokémon entre vagas, saves e banco. Prepara e confere tudo em memória; só então entrega ao diário.</summary>
public sealed class Mover(SaveCatalog catalog, Ledger ledger, Bank bank)
{
    public const string BankId = "banco";
    public const int MaxItems = 30;

    private sealed record Loaded(SaveEntry Entry, byte[] Bytes, string Hash)
    {
        public string Path => System.IO.Path.Combine(Entry.Folder, Entry.FileName);
        public string Label => LabelOf(Entry);
    }

    private sealed record Traveler(byte[] Data, string? Format, string Name);

    public static string LabelOf(SaveEntry entry) => entry.Description is { } d ? $"{d.GameName} ({d.TrainerName})" : entry.FileName;

    /// <summary>Por que este save não aceita mudanças; null se aceita.</summary>
    public string? WhyReadOnly(SaveEntry entry)
    {
        if (entry.Description is null) return "Este arquivo não é um save que o app consiga ler.";
        if (entry.Problem is not null) return "O formato deste save não é reconhecido com certeza. Gravar nele poderia estragá-lo.";
        try
        {
            return catalog.Read(entry, session => IsPlainGen3(session) ? null
                : "Este save é de uma romhack ou de outra geração. Por enquanto, o app só mostra.");
        }
        catch (Exception) { return "Não consegui abrir este save agora."; }
    }

    // As romhacks conhecidas têm sessões próprias, com outro formato de Pokémon.
    private static bool IsPlainGen3(ISaveEngineSession session) => session.GetType() == typeof(SaveEngineSession) && session.Snapshot.Generation == 3;

    public Operation Move(MoveRequest request)
    {
        if (request.Items.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        if (request.Items.Distinct().Count() != request.Items.Count) throw new RefusedException("O mesmo Pokémon foi escolhido duas vezes.");
        if (request is { Source: BankId, Target: BankId }) throw new RefusedException("Este Pokémon já está no banco.");
        if (request.Source == BankId) return Withdraw(request);

        var source = Load(request.Source, request.SourceHash);
        var places = request.Items.Select(i => Place.Parse(i) ?? throw new RefusedException("Vaga de origem inválida.")).ToList();
        if (request.Target == BankId) return Deposit(source, places);
        return request.Target == request.Source ? Within(source, places, Start(request)) : Between(source, places, Load(request.Target, request.TargetHash), Start(request));
    }

    private static Place Start(MoveRequest request) => request.Start ?? throw new RefusedException("Escolha a vaga de destino.");

    private Operation Within(Loaded save, List<Place> places, Place start)
    {
        if (start.Box == Place.Party && places.Any(p => p.Box == Place.Party)) throw new RefusedException("Este Pokémon já está na equipe.");
        List<Traveler> travelers = [];
        var after = Edit(save, session =>
        {
            travelers = Take(session, places);
            var landed = Land(session, travelers, start);
            Release(session, places);
            return [.. places, .. landed];
        });
        CheckNoneLost([save.Bytes], [after], [], []);
        return ledger.Apply($"{Names(travelers)}: {save.Label}, {PlaceName(start)}", [Change(save, after)]);
    }

    private Operation Between(Loaded source, List<Place> places, Loaded target, Place start)
    {
        List<Traveler> travelers = [];
        var left = Edit(source, session =>
        {
            travelers = Take(session, places);
            Release(session, places);
            return places;
        });
        var arrived = Edit(target, session => Land(session, travelers, start));
        CheckNoneLost([source.Bytes, target.Bytes], [left, arrived], [], []);
        return ledger.Apply($"{Names(travelers)}: {source.Label} → {target.Label}", [Change(target, arrived), Change(source, left)]);
    }

    private Operation Deposit(Loaded source, List<Place> places)
    {
        List<Traveler> travelers = [];
        var left = Edit(source, session =>
        {
            travelers = Take(session, places);
            Release(session, places);
            return places;
        });
        var now = DateTime.UtcNow;
        var entries = travelers.Select((t, i) => new BankEntry(Guid.NewGuid().ToString("N"), t.Data, t.Format, now.AddTicks(i), source.Label)).ToList();
        CheckNoneLost([source.Bytes], [left], [], entries);
        return ledger.Apply($"{Names(travelers)}: {source.Label} → Banco",
            [.. entries.Zip(travelers, (e, t) => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{t.Name} no banco", null, Bank.Serialize(e))), Change(source, left)]);
    }

    private Operation Withdraw(MoveRequest request)
    {
        var target = Load(request.Target, request.TargetHash);
        var entries = request.Items.Select(id => bank.Find(id) ?? throw new RefusedException("Um dos Pokémon escolhidos não está mais no banco.")).ToList();
        var travelers = entries.Select(e => new Traveler(e.Data, e.Format, bank.View(e)?.Species ?? throw new RefusedException("Um dos Pokémon do banco não pôde ser lido."))).ToList();
        var arrived = Edit(target, session => Land(session, travelers, Start(request)));
        CheckNoneLost([target.Bytes], [arrived], entries, []);
        return ledger.Apply($"{Names(travelers)}: Banco → {target.Label}",
            [Change(target, arrived), .. entries.Zip(travelers, (e, t) => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{t.Name} no banco", ledger.Current(Area.Bank, Bank.PathOf(e.Id)), null))]);
    }

    private static FileChange Change(Loaded save, byte[] after) => new(Area.Saves, save.Path, save.Label, save.Bytes, after);

    private Loaded Load(string id, string hash)
    {
        var entry = catalog.Find(id) ?? throw new RefusedException("Este save não foi encontrado.");
        if (WhyReadOnly(entry) is { } why) throw new RefusedException(why);
        var bytes = catalog.Bytes(entry);
        var loaded = new Loaded(entry, bytes, Ledger.HashOf(bytes)!);
        return loaded.Hash == hash ? loaded
            : throw new RefusedException($"{loaded.Label} mudou desde que você abriu a página. Nada foi gravado. Abra de novo e repita.");
    }

    /// <summary>Altera uma cópia em memória e só a devolve depois das conferências do motor.</summary>
    private byte[] Edit(Loaded save, Func<ISaveEngineSession, IReadOnlyList<Place>> change) => catalog.WithEngine(engine =>
    {
        using var session = engine.OpenSession(save.Bytes);
        var touched = change(session);
        var candidate = session.Serialize().ToArray();
        if (candidate.Length != save.Bytes.Length || !engine.Validate(candidate))
            throw new RefusedException("O save gerado não passou na validação. Nada foi gravado.");
        if (engine.CheckWriteSafety(save.Bytes, candidate, WriteScope.Only([.. touched.Select(p => new SlotRef(p.Box, p.Slot))])) is { } reason)
            throw new RefusedException($"A conferência de segurança barrou a gravação. Nada foi gravado. ({reason})");
        return candidate;
    });

    private static List<Traveler> Take(ISaveEngineSession session, List<Place> places)
    {
        var travelers = new List<Traveler>();
        foreach (var place in places)
        {
            var slot = session.Snapshot.Slots.FirstOrDefault(s => s.Box == place.Box && s.Slot == place.Slot);
            if (slot?.Species is null) throw new RefusedException("Uma das vagas escolhidas está vazia.");
            var name = session.ReadEntity(place.Box, place.Slot).SpeciesName;
            if (!slot.IsLegal) throw new RefusedException($"Os dados de {name} estão inconsistentes. O app não move Pokémon assim.");
            var export = session.ExportSlot(place.Box, place.Slot);
            if (SAV3.IsMail(new PK3(export.Data.ToArray()).HeldItem))
                throw new RefusedException($"{name} está segurando uma carta (Mail), que fica guardada em outra parte do save. Tire a carta dentro do jogo primeiro.");
            travelers.Add(new(export.Data, export.Format, name));
        }
        var staying = session.Snapshot.Slots.Where(s => s is { Box: Place.Party, Species: not null } && !places.Contains(new Place(s.Box, s.Slot))).ToList();
        if (places.Any(p => p.Box == Place.Party) && staying.All(s => s.IsEgg))
            throw new RefusedException("A equipe precisa ficar com pelo menos um Pokémon que não seja ovo.");
        return travelers;
    }

    private static List<Place> Land(ISaveEngineSession session, List<Traveler> travelers, Place start)
    {
        var slots = session.Snapshot.Slots;
        List<Place> free;
        if (start.Box == Place.Party)
        {
            var count = slots.Count(s => s is { Box: Place.Party, Species: not null });
            free = [.. Enumerable.Range(count, 6 - count).Select(s => new Place(Place.Party, s))];
        }
        else
        {
            if (slots.FirstOrDefault(s => s.Box == start.Box && s.Slot == start.Slot) is not { } first) throw new RefusedException("Essa vaga não existe neste jogo.");
            if (first.Species is not null) throw new RefusedException("A vaga de destino está ocupada.");
            free = [.. slots.Where(s => s.Box >= 0 && s.Species is null && (s.Box, s.Slot).CompareTo((start.Box, start.Slot)) >= 0)
                .OrderBy(s => s.Box).ThenBy(s => s.Slot).Select(s => new Place(s.Box, s.Slot))];
        }
        if (free.Count < travelers.Count)
            throw new RefusedException(start.Box == Place.Party ? $"A equipe só tem {free.Count} vaga(s) livre(s)." : $"Só há {free.Count} vaga(s) livre(s) a partir desse ponto.");

        for (var i = 0; i < travelers.Count; i++)
        {
            if (!session.ImportSlot(free[i].Box, free[i].Slot, travelers[i].Data.ToArray(), travelers[i].Format))
                throw new RefusedException($"O jogo de destino não aceita {travelers[i].Name}.");
        }
        return free[..travelers.Count];
    }

    // A equipe fecha o buraco a cada saída: de trás para frente, os números das outras vagas não mudam.
    private static void Release(ISaveEngineSession session, List<Place> places)
    {
        foreach (var place in places.OrderByDescending(p => p.Slot)) session.ReleaseSlot(place.Box, place.Slot);
    }

    /// <summary>A prova final: os mesmos Pokémon, byte a byte, antes e depois, somando saves e banco.</summary>
    private void CheckNoneLost(byte[][] before, byte[][] after, IReadOnlyList<BankEntry> bankBefore, IReadOnlyList<BankEntry> bankAfter)
    {
        var was = before.SelectMany(All).Concat(bankBefore.Select(e => Key(e.Data))).Order(StringComparer.Ordinal);
        var now = after.SelectMany(All).Concat(bankAfter.Select(e => Key(e.Data))).Order(StringComparer.Ordinal);
        if (!was.SequenceEqual(now)) throw new RefusedException("A contagem dos Pokémon não bateu na conferência final. Nada foi gravado.");

        List<string> All(byte[] save) => catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(save);
            return session.Snapshot.Slots.Where(s => s.Species is not null).Select(s => Key(session.ExportSlot(s.Box, s.Slot).Data)).ToList();
        });

        // Os 80 bytes que viajam entre jogos; o resto são os atributos de batalha da equipe, que o jogo recalcula.
        static string Key(byte[] data) => Convert.ToHexString(data.AsSpan(0, 80));
    }

    private static string Names(List<Traveler> travelers) =>
        travelers.Count <= 3 ? string.Join(", ", travelers.Select(t => t.Name)) : $"{travelers[0].Name} e mais {travelers.Count - 1}";

    private static string PlaceName(Place place) => place.Box == Place.Party ? "para a equipe" : $"para a caixa {place.Box + 1}";
}
