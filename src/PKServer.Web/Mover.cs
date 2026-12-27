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
/// <param name="Swap">Troca de lugar com o Pokémon que ocupa <paramref name="Start"/>.</param>
/// <param name="AcceptChanges">O usuário viu a prévia de um Pokémon que não chega igual ao outro jogo.</param>
/// <param name="Start">A primeira vaga de destino; as seguintes livres recebem os demais. Null para o banco.</param>
public sealed record MoveRequest(string Source, string SourceHash, IReadOnlyList<string> Items, string Target, string TargetHash, Place? Start, bool Swap = false, bool AcceptChanges = false);

/// <summary>O que muda em um Pokémon ao entrar em outro jogo. Os textos do motor vêm em inglês.</summary>
public sealed record Crossing(string Name, IReadOnlyList<string> Changes, IReadOnlyList<string> Losses, bool? Legal);

/// <summary>Uma mudança pronta e conferida, ainda não gravada.</summary>
public sealed record Prepared(string Title, FileChange Change);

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

    private sealed record Traveler(byte[] Data, string? Format, string Name, int Species);

    private const string OriginalFormat = "PK3";

    public static string LabelOf(SaveEntry entry) => entry.Description is not { } d ? entry.FileName
        : string.IsNullOrWhiteSpace(d.TrainerName) ? GameOf(entry) : $"{GameOf(entry)} ({d.TrainerName})";

    /// <summary>O nome do jogo. Várias romhacks usam o mesmo motor e o save não diz qual é: aí vale o nome do arquivo.</summary>
    public static string GameOf(SaveEntry entry)
    {
        if (entry.Description is not { } d) return entry.FileName;
        if (!d.GameName.Contains("expansion", StringComparison.OrdinalIgnoreCase)) return d.GameName;
        var name = Path.GetFileNameWithoutExtension(entry.FileName);
        return name.IndexOfAny(['[', '(']) is > 0 and var cut ? name[..cut].Trim() : name;
    }

    /// <summary>Por que este save não aceita mudanças; null se aceita.</summary>
    public string? WhyReadOnly(SaveEntry entry)
    {
        if (entry.Description is null) return "Este arquivo não é um save que o app consiga ler.";
        if (entry.Problem is not null) return "O formato deste save não é reconhecido com certeza. Gravar nele poderia estragá-lo.";
        try
        {
            return catalog.Read(entry, session => session.Snapshot.Generation == 3 ? null : "Este save é de outra geração. Por enquanto, o app só mostra.");
        }
        catch (Exception) { return "Não consegui abrir este save agora."; }
    }

    /// <summary>Por que os Pokémon e a mochila deste save não podem ser editados; null se podem.</summary>
    public string? WhyNotEditable(SaveEntry entry)
    {
        if (WhyReadOnly(entry) is { } why) return why;
        try { return catalog.Read(entry, session => IsPlainGen3(session) ? null : "Este save é de uma romhack. Nela o app só move Pokémon."); }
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
        if (request.Swap) return Swap(source, places, request);
        return request.Target == request.Source ? Within(source, places, Start(request)) : Between(source, places, Load(request.Target, request.TargetHash), Start(request), request.AcceptChanges);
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

    private Operation Swap(Loaded source, List<Place> places, MoveRequest request)
    {
        if (places is not [var from]) throw new RefusedException("A troca é de um Pokémon por vez.");
        var to = Start(request);
        if (request.Target == request.Source)
        {
            if (from == to) throw new RefusedException("Escolha outra vaga.");
            List<Traveler> pair = [];
            var after = Edit(source, session =>
            {
                pair = Take(session, places, leaving: false);
                pair.AddRange(Take(session, [to], leaving: false));
                session.MoveSlot(from.Box, from.Slot, to.Box, to.Slot);
                return [from, to];
            });
            // Um ovo pode ter entrado na equipe no lugar de quem batalhava.
            if (catalog.WithEngine(engine =>
            {
                using var session = engine.OpenSession(after);
                return session.Snapshot.Slots.Where(s => s is { Box: Place.Party, Species: not null }).All(s => s.IsEgg);
            })) throw new RefusedException("A equipe precisa ficar com pelo menos um Pokémon que não seja ovo.");
            CheckNoneLost([source.Bytes], [after], [], []);
            return ledger.Apply($"Troca de {pair[0].Name} com {pair[1].Name}: {source.Label}", [Change(source, after)]);
        }

        if (from.Box == Place.Party || to.Box == Place.Party) throw new RefusedException("Entre dois saves, a troca é só de caixa para caixa.");
        var target = Load(request.Target, request.TargetHash);
        var goes = Read(source, session => Take(session, places))[0];
        var comes = Read(target, session => Take(session, [to]))[0];
        var left = Edit(source, session => Replace(session, from, comes));
        var arrived = Edit(target, session => Replace(session, to, goes));
        CheckNoneLost([source.Bytes, target.Bytes], [left, arrived], [], []);
        return ledger.Apply($"Troca: {goes.Name} de {source.Label} com {comes.Name} de {target.Label}", [Change(target, arrived), Change(source, left)]);

        static IReadOnlyList<Place> Replace(ISaveEngineSession session, Place place, Traveler with)
        {
            session.ReleaseSlot(place.Box, place.Slot);
            if (!session.ImportSlot(place.Box, place.Slot, with.Data.ToArray(), with.Format)) throw new RefusedException($"O jogo de destino não aceita {with.Name}.");
            return [place];
        }
    }

    private T Read<T>(Loaded save, Func<ISaveEngineSession, T> read) => catalog.Read(save.Entry, save.Bytes, read);

    /// <summary>
    /// Uma mudança dentro de um save só. Nenhuma vaga fora das que <paramref name="change"/> devolve pode mudar;
    /// com <paramref name="rearranges"/>, as devolvidas só podem ter trocado de lugar.
    /// </summary>
    public Operation Change(string id, string hash, Func<ISaveEngineSession, (string What, IReadOnlyList<Place> Touched)> change, bool rearranges = false) =>
        Commit(Prepare(id, hash, change, rearranges));

    /// <summary>Grava uma mudança preparada, se o save ainda for o mesmo.</summary>
    public Operation Commit(Prepared prepared) => ledger.Apply(prepared.Title, [prepared.Change]);

    /// <summary>O mesmo que <see cref="Change"/>, sem gravar: para mostrar o resultado antes.</summary>
    public Prepared Prepare(string id, string hash, Func<ISaveEngineSession, (string What, IReadOnlyList<Place> Touched)> change, bool rearranges = false)
    {
        var save = Load(id, hash);
        if (WhyNotEditable(save.Entry) is { } why) throw new RefusedException(why);
        var (what, touched) = ("", (IReadOnlyList<Place>)[]);
        var after = Edit(save, session =>
        {
            (what, touched) = change(session);
            return touched;
        });
        var free = touched.ToHashSet();
        // Tirar alguém da equipe desloca os outros, mas nenhuma destas mudanças faz isso.
        if (!Kept(save.Bytes).SequenceEqual(Kept(after))) throw new RefusedException("A conferência final achou uma mudança fora do pedido. Nada foi gravado.");
        if (rearranges) CheckNoneLost([save.Bytes], [after], [], []);
        return new($"{what}: {save.Label}", Change(save, after));

        List<string> Kept(byte[] bytes) => catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(bytes);
            return session.Snapshot.Slots.Where(s => s.Species is not null && !free.Contains(new Place(s.Box, s.Slot)))
                .Select(s => $"{s.Box}.{s.Slot}:{Convert.ToHexString(session.ExportSlot(s.Box, s.Slot).Data)}").ToList();
        });
    }

    private Operation Between(Loaded source, List<Place> places, Loaded target, Place start, bool accept)
    {
        List<Traveler> travelers = [];
        var left = Edit(source, session =>
        {
            travelers = Take(session, places);
            Release(session, places);
            return places;
        });
        var arrived = Arrive(target, travelers, start, accept, out var changed);
        if (changed) CheckLeft(source.Bytes, left, travelers);
        else CheckNoneLost([source.Bytes, target.Bytes], [left, arrived], [], []);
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
        var travelers = entries.Select(e => bank.View(e) is { } view ? new Traveler(e.Data, e.Format, view.Species, view.SpeciesId) : throw new RefusedException("Um dos Pokémon do banco não pôde ser lido.")).ToList();
        var arrived = Arrive(target, travelers, Start(request), request.AcceptChanges, out var changed);
        if (!changed) CheckNoneLost([target.Bytes], [arrived], entries, []);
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
        IReadOnlyList<Place> touched;
        try { touched = change(session); }
        catch (Exception error) when (error is not RefusedException) { throw new RefusedException($"O motor recusou a mudança. Nada foi gravado. ({error.Message})"); }
        var candidate = session.Serialize().ToArray();
        if (candidate.Length != save.Bytes.Length || !engine.Validate(candidate))
            throw new RefusedException("O save gerado não passou na validação. Nada foi gravado.");
        if (engine.CheckWriteSafety(save.Bytes, candidate, WriteScope.Only([.. touched.Select(p => new SlotRef(p.Box, p.Slot))])) is { } reason)
            throw new RefusedException(reason.Contains("couldn't be checked") && !IsPlainGen3(session)
                ? "Com essa mudança, sobrariam Pokémon de menos para o app reconhecer esta romhack de novo. Nada foi gravado. Deixe mais alguns nela."
                : $"A conferência de segurança barrou a gravação. Nada foi gravado. ({reason})");
        return candidate;
    });

    private static List<Traveler> Take(ISaveEngineSession session, List<Place> places, bool leaving = true)
    {
        var travelers = new List<Traveler>();
        foreach (var place in places)
        {
            var slot = session.Snapshot.Slots.FirstOrDefault(s => s.Box == place.Box && s.Slot == place.Slot);
            if (slot?.Species is null) throw new RefusedException("Uma das vagas escolhidas está vazia.");
            var detail = session.ReadEntity(place.Box, place.Slot);
            var name = detail.SpeciesName;
            if (!slot.IsLegal) throw new RefusedException($"Os dados de {name} estão inconsistentes. O app não move Pokémon assim.");
            var export = session.ExportSlot(place.Box, place.Slot);
            if (export.Format == OriginalFormat && SAV3.IsMail(new PK3(export.Data.ToArray()).HeldItem))
                throw new RefusedException($"{name} está segurando uma carta (Mail), que fica guardada em outra parte do save. Tire a carta dentro do jogo primeiro.");
            travelers.Add(new(export.Data, export.Format, name, detail.Species));
        }
        var staying = session.Snapshot.Slots.Where(s => s is { Box: Place.Party, Species: not null } && !places.Contains(new Place(s.Box, s.Slot))).ToList();
        if (leaving && places.Any(p => p.Box == Place.Party) && staying.All(s => s.IsEgg))
            throw new RefusedException("A equipe precisa ficar com pelo menos um Pokémon que não seja ovo.");
        return travelers;
    }

    private static List<Place> Land(ISaveEngineSession session, List<Traveler> travelers, Place start, bool accept = false)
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
            var (place, traveler) = (free[i], travelers[i]);
            // De uma romhack para um jogo original, o Pokémon é convertido e perde o que o jogo não tem.
            if (session is SaveEngineSession original && traveler.Format != OriginalFormat)
            {
                if (!accept) throw new RefusedException($"{traveler.Name} muda ao entrar neste jogo. Confira a prévia antes de mover.");
                if (original.ImportSlotWithReport(place.Box, place.Slot, traveler.Data.ToArray(), out var why, traveler.Format) is null)
                    throw new RefusedException($"O jogo de destino não aceita {traveler.Name}. ({why})");
            }
            else if (!session.ImportSlot(place.Box, place.Slot, traveler.Data.ToArray(), traveler.Format))
            {
                var why = TransferCompatibility.ExplainRefusal(traveler.Data, traveler.Name, session.Snapshot.Format, 3, "this game", traveler.Format);
                throw new RefusedException($"O jogo de destino não aceita {traveler.Name}.{(why is null ? "" : $" ({why})")}");
            }
        }
        return free[..travelers.Count];
    }

    /// <summary>Põe os Pokémon no destino e confere que nada mais mudou nele.</summary>
    /// <param name="changed">Se algum chegou diferente do que saiu.</param>
    private byte[] Arrive(Loaded target, List<Traveler> travelers, Place start, bool accept, out bool changed)
    {
        List<Place> landed = [];
        var after = Edit(target, session => landed = Land(session, travelers, start, accept));
        var (arrivals, species) = catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(after);
            return (landed.Select(p => Key(session.ExportSlot(p.Box, p.Slot).Data)).ToList(), landed.Select(p => session.ReadEntity(p.Box, p.Slot).Species).ToList());
        });
        changed = !arrivals.SequenceEqual(travelers.Select(t => Key(t.Data)));
        if (!changed) return after;
        if (!accept) throw new RefusedException("Um dos Pokémon muda ao entrar neste jogo. Confira a prévia antes de mover.");
        if (!species.SequenceEqual(travelers.Select(t => t.Species)) || !Without(Keys(after), arrivals).SequenceEqual(Keys(target.Bytes).Order(StringComparer.Ordinal)))
            throw new RefusedException("A conferência final do destino não bateu. Nada foi gravado.");
        return after;
    }

    private void CheckLeft(byte[] before, byte[] after, List<Traveler> travelers)
    {
        if (!Without(Keys(before), travelers.Select(t => Key(t.Data))).SequenceEqual(Keys(after).Order(StringComparer.Ordinal)))
            throw new RefusedException("A conferência final da origem não bateu. Nada foi gravado.");
    }

    private static IEnumerable<string> Without(List<string> all, IEnumerable<string> gone)
    {
        foreach (var key in gone) all.Remove(key);
        return all.Order(StringComparer.Ordinal);
    }

    private List<string> Keys(byte[] save) => catalog.WithEngine(engine =>
    {
        using var session = engine.OpenSession(save);
        return session.Snapshot.Slots.Where(s => s.Species is not null).Select(s => Key(session.ExportSlot(s.Box, s.Slot).Data)).ToList();
    });

    // Os 80 bytes que viajam entre jogos; o resto são os atributos de batalha da equipe, que o jogo recalcula.
    private static string Key(byte[] data) => Convert.ToHexString(data.AsSpan(0, Math.Min(80, data.Length)));

    /// <summary>Ensaia a entrada no destino, sem gravar. Vazio quando todos chegam iguais.</summary>
    public IReadOnlyList<Crossing> Rehearse(MoveRequest request)
    {
        if (request.Target is BankId || request.Target == request.Source) return [];
        var target = Load(request.Target, request.TargetHash);
        List<Traveler> travelers;
        if (request.Source == BankId)
        {
            travelers = [.. request.Items.Select(bank.Find).OfType<BankEntry>().Select(e => bank.View(e) is { } view ? new Traveler(e.Data, e.Format, view.Species, view.SpeciesId) : null).OfType<Traveler>()];
        }
        else
        {
            var places = request.Items.Select(Place.Parse).OfType<Place>().ToList();
            travelers = Read(Load(request.Source, request.SourceHash), session => Take(session, places));
        }
        return [.. travelers.Select(t => Read(target, scratch =>
        {
            var free = scratch.Snapshot.Slots.FirstOrDefault(s => s.Box >= 0 && s.Species is null) ?? throw new RefusedException("As caixas do destino estão cheias.");
            var preview = new TransferPreviewService(new LegalityService()).Preview(scratch, free.Box, free.Slot, t.Data.ToArray(), t.Format);
            if (preview is null)
            {
                var why = TransferCompatibility.ExplainRefusal(t.Data, t.Name, scratch.Snapshot.Format, 3, "this game", t.Format);
                throw new RefusedException($"O jogo de destino não aceita {t.Name}.{(why is null ? "" : $" ({why})")}");
            }
            var same = Key(scratch.ExportSlot(free.Box, free.Slot).Data) == Key(t.Data);
            return new Crossing(t.Name, same ? [] : preview.Changes, preview.Warnings, preview.Legality == TransferLegality.Unknown ? null : preview.Legality == TransferLegality.Legal);
        })).Where(c => c.Changes.Count + c.Losses.Count > 0)];
    }

    // A equipe fecha o buraco a cada saída: de trás para frente, os números das outras vagas não mudam.
    private static void Release(ISaveEngineSession session, List<Place> places)
    {
        foreach (var place in places.OrderByDescending(p => p.Slot)) session.ReleaseSlot(place.Box, place.Slot);
    }

    /// <summary>A prova final: os mesmos Pokémon, byte a byte, antes e depois, somando saves e banco.</summary>
    private void CheckNoneLost(byte[][] before, byte[][] after, IReadOnlyList<BankEntry> bankBefore, IReadOnlyList<BankEntry> bankAfter)
    {
        var was = before.SelectMany(Keys).Concat(bankBefore.Select(e => Key(e.Data))).Order(StringComparer.Ordinal);
        var now = after.SelectMany(Keys).Concat(bankAfter.Select(e => Key(e.Data))).Order(StringComparer.Ordinal);
        if (!was.SequenceEqual(now)) throw new RefusedException("A contagem dos Pokémon não bateu na conferência final. Nada foi gravado.");
    }

    private static string Names(List<Traveler> travelers) =>
        travelers.Count <= 3 ? string.Join(", ", travelers.Select(t => t.Name)) : $"{travelers[0].Name} e mais {travelers.Count - 1}";

    private static string PlaceName(Place place) => place.Box == Place.Party ? "para a equipe" : $"para a caixa {place.Box + 1}";
}
