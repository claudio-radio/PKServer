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
        && b is >= Party and < Bank.MaxBoxes && s >= 0 && s < (b == Party ? 6 : BoxView.Slots) ? new Place(b, s) : null;
}

/// <param name="Items">Vagas do save de origem ou ids do banco.</param>
/// <param name="SourceHash">O save de origem como estava na tela; vazio quando a origem é o banco.</param>
/// <param name="Swap">Troca de lugar com o Pokémon que ocupa <paramref name="Start"/>.</param>
/// <param name="AcceptChanges">O usuário viu a prévia de um Pokémon que não chega igual ao outro jogo.</param>
/// <param name="Legal">Ajusta quem chegar fora do que o jogo original geraria.</param>
/// <param name="Copy">Deixa o original onde está.</param>
/// <param name="Shape">Cada um fica na mesma posição que tinha na caixa de origem, como quem cola a caixa inteira.</param>
/// <param name="Start">A primeira vaga de destino; as seguintes livres recebem os demais. Null só para o banco: a primeira livre.</param>
public sealed record MoveRequest(string Source, string SourceHash, IReadOnlyList<string> Items, string Target, string TargetHash, Place? Start, bool Swap = false, bool AcceptChanges = false, bool Copy = false, bool Shape = false, bool Legal = false);

/// <summary>O que muda em um Pokémon ao entrar em outro jogo. Os textos do motor vêm em inglês.</summary>
public sealed record Crossing(string Name, IReadOnlyList<string> Changes, IReadOnlyList<string> Losses, bool? Legal);

/// <summary>Uma mudança pronta e conferida, ainda não gravada.</summary>
public sealed record Prepared(string Title, FileChange Change);

/// <summary>Move Pokémon entre vagas, saves e banco. Prepara e confere tudo em memória; só então entrega ao diário.</summary>
public sealed partial class Mover(SaveCatalog catalog, Ledger ledger, Bank bank)
{
    public const string BankId = "banco";
    /// <summary>Quatro caixas. Mais do que isso não caberia no endereço das páginas de escolha.</summary>
    public const int MaxItems = 120;

    private sealed record Loaded(SaveEntry Entry, byte[] Bytes, string Hash)
    {
        public string Path => System.IO.Path.Combine(Entry.Folder, Entry.FileName);
        public string Label => LabelOf(Entry);
    }

    /// <param name="Slot">A posição na caixa de onde ele sai.</param>
    private sealed record Traveler(byte[] Data, string? Format, string Name, int Species, int Slot);

    /// <summary>O formato em que um jogo original guarda os Pokémon.</summary>
    private static string NativeFormat(ISaveEngineSession session) => $"PK{session.Snapshot.Generation}";

    /// <summary>"ANA · 12:30:00 de jogo · ", sem o que o save não diz. Várias romhacks não guardam o tempo onde o motor lê.</summary>
    public static string AboutOf(SaveEntry save) => save.Description is not { } game ? "" :
        (game.TrainerName.Trim() is { Length: > 0 } name ? $"{name} · " : "") + (game.PlayTime.ToString() is { Length: > 0 } time && time.Any(c => c is >= '1' and <= '9') ? $"{time} de jogo · " : "");

    public static string LabelOf(SaveEntry entry) => entry.Description is not { } d ? entry.FileName
        : string.IsNullOrWhiteSpace(d.TrainerName) ? GameOf(entry) : $"{GameOf(entry)} ({d.TrainerName})";

    /// <summary>Jogos modificados que o motor toma pelo original. O autor do FRLG+ avisa que editar a mochila corrompe o save.</summary>
    /// <remarks>O save não diz qual é o jogo: só o nome do arquivo, que o RomM tira da ROM.</remarks>
    public static bool IsPatched(SaveEntry entry)
    {
        var name = string.Concat(entry.FileName.Where(c => char.IsLetterOrDigit(c) || c == '+'));
        return name.Contains('+') || name.Contains("FRLGPlus", StringComparison.OrdinalIgnoreCase) || name.Contains("EmeraldFlow", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Platinum Emerald: o app decifrou o formato com um save real, e o jogo ainda não leu muitos saves gravados por ele.</summary>
    public static bool IsNew(SaveEntry entry) => entry.Description?.GameName == "Platinum Emerald";

    /// <summary>O formato do Radical Red é o da base CFRU, que muitas romhacks de FireRed usam (o Amethyst, por exemplo). Cada
    /// uma numera Pokémon, golpes e itens do seu jeito, então só vale como Radical Red o arquivo que se chama assim.</summary>
    public static bool IsOtherCfru(SaveEntry entry) => entry.Description?.GameName == "Radical Red" && !entry.FileName.Contains("radical", StringComparison.OrdinalIgnoreCase);

    /// <summary>Uma romhack de GBA que o motor toma pelo jogo original. Ela pode ter trocado Pokémon, golpes e itens sem mudar
    /// o formato, e o save não denuncia: só o nome do arquivo.</summary>
    public static bool IsDisguised(SaveEntry entry)
    {
        if (entry.Description is not { Generation: 3 } d || !GameTag.IsOfficial(d.GameName) || IsPatched(entry)) return false;
        var name = string.Concat(entry.FileName.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return entry.FileName.Contains("(hack", StringComparison.OrdinalIgnoreCase) || Disguises.Any(name.Contains);
    }

    private static readonly string[] Disguises = ["amethyst", "azoth", "journey", "evolved", "swordandshield", "swordshield", "swsh", "rocketedition", "chronicles", "quetzal", "lazarus", "unbound", "soulgold", "heartandsoul", "advanceredux"];

    /// <summary>Uma romhack que abre pelo formato comum da pokeemerald-expansion, mas cujas tabelas ninguém conferiu com o jogo.</summary>
    public static bool IsUnverified(SaveEntry entry) => entry.Description is { } d && d.GameName.Contains("expansion", StringComparison.OrdinalIgnoreCase)
        && !entry.FileName.Contains("seaglass", StringComparison.OrdinalIgnoreCase);

    /// <summary>FireRed &amp; LeafGreen+: segundo o autor, os Pokémon seguem o formato e as regras da geração 3.</summary>
    public static bool IsFrlgPlus(string fileName) => string.Concat(fileName.Where(c => char.IsLetterOrDigit(c) || c == '+')) is var name
        && (name.Contains("FRLG+", StringComparison.OrdinalIgnoreCase) || name.Contains("FRLGPlus", StringComparison.OrdinalIgnoreCase) || name.Contains("LeafGreen+", StringComparison.OrdinalIgnoreCase));

    /// <summary>O nome do jogo. Várias romhacks usam o mesmo motor e o save não diz qual é: aí vale o nome do arquivo.</summary>
    public static string GameOf(SaveEntry entry)
    {
        if (entry.Description is not { } d) return entry.FileName;
        if (!IsPatched(entry) && !IsOtherCfru(entry) && !IsDisguised(entry) && !d.GameName.Contains("expansion", StringComparison.OrdinalIgnoreCase)) return d.GameName;
        var name = Path.GetFileNameWithoutExtension(entry.FileName);
        name = (name.IndexOfAny(['[', '(']) is > 0 and var cut ? name[..cut] : name).Replace('-', ' ').Trim();
        // Muita ROM se chama só "seaglass v3.0".
        return name.StartsWith("seaglass", StringComparison.OrdinalIgnoreCase) ? $"Emerald Seaglass{name["seaglass".Length..]}" : name;
    }

    /// <summary>Por que este save não aceita mudanças; null se aceita.</summary>
    public string? WhyReadOnly(SaveEntry entry)
    {
        if (entry.Description is null) return "Este arquivo não é um save que o app consiga ler.";
        if (entry.Problem is not null) return "O formato deste save não é reconhecido com certeza. Gravar nele poderia estragá-lo.";
        if (IsOtherCfru(entry)) return "Este jogo guarda o save no mesmo formato do Radical Red, mas pode ter outra numeração de Pokémon, golpes e itens. O app só mostra, e os nomes podem estar errados. Se for mesmo o Radical Red, ponha esse nome no arquivo.";
        if (IsDisguised(entry)) return "O save abre como o do jogo original, mas o nome do arquivo é de uma romhack, que pode ter outra numeração de Pokémon, golpes e itens. O app só mostra, e os nomes podem estar errados.";
        try
        {
            return catalog.Read(entry, session => session.Snapshot.Generation switch { >= 3 and <= 5 => null, 1 or 2 => ClassicOnly, _ => "O app só grava em jogos de GBA e DS." });
        }
        catch (Exception) { return "Não consegui abrir este save agora."; }
    }

    private const string ClassicOnly = "Dos jogos de Game Boy, o app só copia Pokémon para fora. Ele ainda não grava neles.";

    /// <summary>Um save de Game Boy: os Pokémon saem como cópia, e nada é gravado nele.</summary>
    public bool OnlyCopies(SaveEntry entry) => WhyReadOnly(entry) == ClassicOnly;

    /// <summary>Por que os Pokémon e a mochila deste save não podem ser editados; null se podem.</summary>
    /// <param name="onlyMons">A ferramenta só mexe em Pokémon e caixas, que os jogos modificados não mudaram de lugar.</param>
    public string? WhyNotEditable(SaveEntry entry, bool onlyMons = false)
    {
        if (WhyReadOnly(entry) is { } why) return why;
        if (!onlyMons && IsPatched(entry)) return "Este jogo é uma versão modificada: a mochila e os dados da história mudaram de lugar, e esta ferramenta poderia estragar o save. Mover e editar Pokémon continua valendo.";
        try { return catalog.Read(entry, session => IsOriginal(session) ? null : "Esta ferramenta não funciona em romhacks."); }
        catch (Exception) { return "Não consegui abrir este save agora."; }
    }

    /// <summary>Um jogo oficial, sem modificação que o nome do arquivo denuncie.</summary>
    public static bool IsVanilla(SaveEntry entry) => entry.Description is { } d && !IsPatched(entry) && GameTag.IsOfficial(d.GameName);

    private const string PlusBag = "O autor do FireRed & LeafGreen+ avisa que mexer na mochila por fora corrompe o save. Por isso o app não muda itens nem dinheiro nele.";

    /// <summary>Por que a mochila deste jogo não pode mudar; null se pode.</summary>
    public static string? WhyBagLocked(SaveEntry entry, ISaveEngineSession session)
    {
        if (IsFrlgPlus(entry.FileName)) return PlusBag;
        if (IsOriginal(session) && !IsPatched(entry)) return null;
        var bag = session.GetBag();
        if (bag.Count == 0) return "O app ainda não conhece a mochila deste jogo.";
        if (!IsOriginal(session) && bag.All(p => session.GetPouchLegalItems(p.Name).Count == 0)) return "Por enquanto, a mochila deste jogo é só para ver. Falta conferir com o jogo se cada item está certo.";
        // Um item fora do lugar é sinal de que a romhack mudou a mochila de lugar.
        return !IsOriginal(session) || bag.All(p => session.GetPouchLegalItems(p.Name).ToHashSet() is var legal && p.Items.All(i => legal.Contains(i.Id) && i.Count is > 0 and <= 999))
            ? null : "A mochila deste jogo tem itens que o app não reconhece, então ele não mexe nela.";
    }

    /// <summary>Por que o dinheiro deste jogo não pode mudar; null se pode.</summary>
    public static string? WhyMoneyLocked(SaveEntry entry, ISaveEngineSession session) => IsFrlgPlus(entry.FileName) ? PlusBag
        : !IsVanilla(entry) && session.GetTrainer().Money > Editor.MaxMoney ? "O dinheiro deste jogo não está onde o app esperava, então ele não mexe nele." : null;

    /// <summary>Se o motor sabe gravar o treinador. Testa na própria sessão, que não deve ser usada depois.</summary>
    /// <param name="ids">Testa também a troca do ID e do gênero, que alguns motores recusam.</param>
    public static bool TakesTrainer(ISaveEngineSession session, bool ids = false)
    {
        try
        {
            var trainer = session.GetTrainer();
            if (ids) trainer = trainer with { TID = trainer.TID ^ 1, SID = trainer.SID ^ 1, Gender = trainer.Gender ^ 1 };
            session.SetTrainer(trainer);
            return session.GetTrainer() == trainer;
        }
        catch (Exception) { return false; }
    }

    // As romhacks conhecidas têm sessões próprias, com outro formato de Pokémon.
    public static bool IsOriginal(ISaveEngineSession session) => session.GetType() == typeof(SaveEngineSession) && session.Snapshot.Generation is >= 3 and <= 5;

    public Operation Move(MoveRequest request)
    {
        if (request.Items.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        if (request.Items.Distinct().Count() != request.Items.Count) throw new RefusedException("O mesmo Pokémon foi escolhido duas vezes.");
        if (request is { Source: BankId, Target: BankId }) return Rearrange(request);
        if (request.Copy && request.Swap) throw new RefusedException("Escolha uma vaga livre para a cópia.");
        if (request.Source == BankId) return Withdraw(request);

        var source = Load(request.Source, request.SourceHash, copying: request.Copy && request.Target != request.Source);
        var places = request.Items.Select(i => Place.Parse(i) ?? throw new RefusedException("Vaga de origem inválida.")).ToList();
        if (request.Target == BankId) return Deposit(source, places, request);
        if (request.Swap) return Swap(source, places, request);
        if (request.Copy && request.Target == request.Source) return Duplicate(source, places, Start(request));
        return request.Target == request.Source ? Within(source, places, Start(request)) : Between(source, places, Load(request.Target, request.TargetHash), Start(request), request);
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

    private Operation Duplicate(Loaded save, List<Place> places, Place start)
    {
        List<Traveler> travelers = [];
        var after = Edit(save, session => Land(session, travelers = Take(session, places, leaving: false), start));
        CheckLeft(after, save.Bytes, travelers);
        return ledger.Apply($"Cópia de {Names(travelers)}: {save.Label}, {PlaceName(start)}", [Change(save, after)]);
    }

    /// <summary>Tira Pokémon de um save ou do banco. Volta pelo Histórico.</summary>
    public Operation Delete(string target, string hash, IReadOnlyList<string> items)
    {
        if (items.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        if (target == BankId)
        {
            var gone = Entries(items);
            return ledger.Apply($"{BankNames(gone)} apagado do banco", [.. gone.Select(e => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{bank.View(e)?.Species} no banco", ledger.Current(Area.Bank, Bank.PathOf(e.Id)), null))]);
        }
        var save = Load(target, hash);
        var places = Places(items);
        List<Traveler> travelers = [];
        var left = Edit(save, session =>
        {
            travelers = Take(session, places);
            Release(session, places);
            return places;
        });
        CheckLeft(save.Bytes, left, travelers);
        return ledger.Apply($"{Names(travelers)} apagado: {save.Label}", [Change(save, left)]);
    }

    /// <summary>
    /// Muda um ou vários Pokémon onde eles estão, em um save (romhacks também) ou no banco.
    /// O que <paramref name="act"/> recusar cancela tudo.
    /// </summary>
    public Operation ChangeMons(string target, string hash, IReadOnlyList<string> items, string what, Action<ISaveEngineSession, Place> act)
    {
        if (items.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        if (target != BankId)
        {
            var places = Places(items);
            return Change(target, hash, session =>
            {
                List<string> names = [];
                foreach (var place in places)
                {
                    names.Add(Editor.Occupied(session, place).SpeciesName);
                    act(session, place);
                    CheckReadable(session, place);
                }
                return ($"{what} de {(names.Count <= 3 ? string.Join(", ", names) : $"{names[0]} e mais {names.Count - 1}")}", places);
            }, hacks: true);
        }
        var entries = Entries(items);
        if (hash.Length > 0 && (entries is not [var only] || Ledger.HashOf(only.Data) != hash)) throw new RefusedException("Este Pokémon mudou desde que você abriu a página. Abra de novo e repita.");
        return ledger.Apply($"{what} de {BankNames(entries)}: Banco", [.. entries.Select(entry =>
        {
            var data = Alone(entry, session =>
            {
                act(session, new(0, 0));
                CheckReadable(session, new(0, 0));
                return session.ExportSlot(0, 0);
            });
            // Guardar algo que depois não abre seria perder o Pokémon.
            var changed = entry with { Data = data.Data, Format = data.Format ?? entry.Format };
            Alone(changed, session => session.ReadEntity(0, 0));
            return new FileChange(Area.Bank, Bank.PathOf(entry.Id), $"{bank.View(entry)?.Species} no banco", ledger.Current(Area.Bank, Bank.PathOf(entry.Id)), Bank.Serialize(changed));
        })]);
    }

    /// <summary>Em um a cada dezenas de milhares, a soma do registro cifrado do GBA coincide com a do aberto, e o PKHeX o lê trocado.</summary>
    private static void CheckReadable(ISaveEngineSession session, Place place)
    {
        if (SaveView.Misread(session, place.Box, place.Slot)) throw new RefusedException("Por uma coincidência rara da cifra do GBA, o app não conseguiria reler o resultado. Nada foi gravado. Tente de novo ou mude mais algum detalhe.");
    }

    /// <summary>Muda um save e um arquivo do banco na mesma operação: ou os dois, ou nenhum.</summary>
    public Operation ChangeWithBank(string id, string hash, string path, string label, Func<ISaveEngineSession, (string What, byte[] Bank)> change)
    {
        var (before, after) = (ledger.Current(Area.Bank, path), (byte[]?)null);
        var prepared = Prepare(id, hash, session =>
        {
            (var what, after) = change(session);
            return (what, []);
        });
        return ledger.Apply(prepared.Title, [prepared.Change, new(Area.Bank, path, label, before, after)]);
    }

    /// <summary>Abre um Pokémon do banco sozinho, na vaga 0.0 de um save vazio.</summary>
    public T Alone<T>(BankEntry entry, Func<ISaveEngineSession, T> use) => catalog.WithEngine(engine =>
    {
        try
        {
            using var session = engine.OpenEntitySession(entry.Data, null, entry.Format) ?? throw new RefusedException("Um dos Pokémon do banco não pôde ser lido.");
            return use(session);
        }
        catch (Exception error) when (error is not RefusedException) { throw new RefusedException($"O motor recusou a mudança. Nada foi gravado. ({error.Message})"); }
    });

    private List<BankEntry> Entries(IReadOnlyList<string> ids) => [.. ids.Select(id => bank.Find(id) ?? throw new RefusedException("Um dos Pokémon escolhidos não está mais no banco."))];

    private string BankNames(List<BankEntry> entries) => entries.Count <= 3 ? string.Join(", ", entries.Select(e => bank.View(e)?.Species ?? "?")) : $"{bank.View(entries[0])?.Species} e mais {entries.Count - 1}";

    private static List<Place> Places(IReadOnlyList<string> items) => [.. items.Distinct().Select(i => Place.Parse(i) ?? throw new RefusedException("Vaga de origem inválida."))];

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
    public Operation Change(string id, string hash, Func<ISaveEngineSession, (string What, IReadOnlyList<Place> Touched)> change, bool rearranges = false, bool hacks = false, bool onlyMons = false, Func<SaveEntry, ISaveEngineSession, string?>? guard = null) =>
        Commit(Prepare(id, hash, change, rearranges, hacks, onlyMons, guard));

    internal Prepared PrepareBank(string title, string name, BankEntry changed) =>
        new(title, new(Area.Bank, Bank.PathOf(changed.Id), $"{name} no banco", ledger.Current(Area.Bank, Bank.PathOf(changed.Id)), Bank.Serialize(changed)));

    /// <summary>Grava uma mudança preparada, se o save ainda for o mesmo.</summary>
    public Operation Commit(Prepared prepared) => ledger.Apply(prepared.Title, [prepared.Change]);

    /// <summary>O mesmo que <see cref="Change"/>, sem gravar: para mostrar o resultado antes.</summary>
    public Prepared Prepare(string id, string hash, Func<ISaveEngineSession, (string What, IReadOnlyList<Place> Touched)> change, bool rearranges = false, bool hacks = false, bool onlyMons = false, Func<SaveEntry, ISaveEngineSession, string?>? guard = null)
    {
        var save = Load(id, hash);
        if (!hacks && WhyNotEditable(save.Entry, onlyMons) is { } why) throw new RefusedException(why);
        var (what, touched) = ("", (IReadOnlyList<Place>)[]);
        var after = Edit(save, session =>
        {
            if (guard?.Invoke(save.Entry, session) is { } locked) throw new RefusedException(locked);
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

    private Operation Between(Loaded source, List<Place> places, Loaded target, Place start, MoveRequest request)
    {
        if (request.Copy)
        {
            var copies = Read(source, session => Take(session, places, leaving: false));
            return ledger.Apply($"Cópia de {Names(copies)}: {source.Label} → {target.Label}", [Change(target, Arrive(target, copies, start, request, out _))]);
        }
        List<Traveler> travelers = [];
        var left = Edit(source, session =>
        {
            travelers = Take(session, places);
            Release(session, places);
            return places;
        });
        var arrived = Arrive(target, travelers, start, request, out var changed);
        if (changed) CheckLeft(source.Bytes, left, travelers);
        else CheckNoneLost([source.Bytes, target.Bytes], [left, arrived], [], []);
        return ledger.Apply($"{Names(travelers)}: {source.Label} → {target.Label}", [Change(target, arrived), Change(source, left)]);
    }

    private List<FileChange> Entries(List<Traveler> travelers, string from, Place? start, bool shape, out List<BankEntry> entries)
    {
        var free = shape && start is { } corner ? Shaped(travelers, corner, bank.FreeFrom(corner with { Slot = 0 }, BoxView.Slots)) : bank.FreeFrom(start ?? new(0, 0), travelers.Count);
        if (start is { Box: < 0 } || free.Count < travelers.Count) throw new RefusedException("Não há vaga no banco a partir desse ponto.");
        if (!shape && start is { } wanted && free[0] != wanted) throw new RefusedException("Essa vaga do banco já está ocupada.");
        var now = DateTime.UtcNow;
        entries = [.. travelers.Select((t, i) => new BankEntry(Guid.NewGuid().ToString("N"), t.Data, t.Format, now.AddTicks(i), from, free[i].Box, free[i].Slot))];
        return [.. entries.Zip(travelers, (e, t) => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{t.Name} no banco", null, Bank.Serialize(e)))];
    }

    /// <summary>Muda de vaga dentro do banco. Uma vaga ocupada troca, se for um só.</summary>
    private Operation Rearrange(MoveRequest request)
    {
        var start = Start(request);
        if (request.Copy)
        {
            var copies = Entries(request.Items).Select(e => new Traveler(e.Data, e.Format, bank.View(e)?.Species ?? "?", 0, e.Slot)).ToList();
            return ledger.Apply($"Cópia de {Names(copies)}: Banco", Entries(copies, bank.Find(request.Items[0])!.From, start, request.Shape, out _));
        }
        var all = bank.All();
        var moving = request.Items.Select(id => all.FirstOrDefault(e => e.Id == id) ?? throw new RefusedException("Um dos Pokémon escolhidos não está mais no banco.")).ToList();
        FileChange To(BankEntry entry, Place place) => new(Area.Bank, Bank.PathOf(entry.Id), $"{bank.View(entry)?.Species} no banco",
            ledger.Current(Area.Bank, Bank.PathOf(entry.Id)), Bank.Serialize(entry with { Box = place.Box, Slot = place.Slot }));
        if (start.Box < 0) throw new RefusedException("O banco não tem equipe.");
        if (all.FirstOrDefault(e => e.Place == start && !moving.Contains(e)) is { } there)
        {
            if (moving is not [var one]) throw new RefusedException("Essa vaga do banco já está ocupada.");
            return ledger.Apply($"Troca de {bank.View(one)?.Species} com {bank.View(there)?.Species} no banco", [To(one, start), To(there, one.Place)]);
        }
        var free = bank.FreeFrom(start, moving.Count);
        if (free.Count < moving.Count) throw new RefusedException("Não há vaga no banco a partir desse ponto.");
        return ledger.Apply($"{(moving.Count == 1 ? bank.View(moving[0])?.Species : $"{moving.Count} Pokémon")} para {bank.Names().ElementAtOrDefault(start.Box) ?? "outra caixa"} do banco", [.. moving.Zip(free, To)]);
    }

    public Operation RenameBankBox(int box, string name)
    {
        var names = bank.Names().ToList();
        name = name.Trim();
        if (box < 0 || box > names.Count || box >= Bank.MaxBoxes) throw new RefusedException("Essa caixa não existe no banco.");
        if (name.Length is 0 or > Bank.MaxName) throw new RefusedException($"O nome da caixa tem de 1 a {Bank.MaxName} letras.");
        var before = ledger.Current(Area.Bank, Bank.NamesPath);
        var added = box == names.Count;
        if (added) names.Add(name);
        else names[box] = name;
        return ledger.Apply(added ? $"Caixa {name} criada no banco" : $"Caixa do banco agora se chama {name}", [new(Area.Bank, Bank.NamesPath, "Caixas do banco", before, Bank.Serialize(names))]);
    }

    /// <summary>Devolve às caixas do banco o nome com que nasceram.</summary>
    /// <param name="box">Null para todas.</param>
    public Operation ResetBankNames(int? box)
    {
        var names = bank.Names().ToList();
        if (box is < 0 || box >= names.Count) throw new RefusedException("Essa caixa não existe no banco.");
        List<string> now = [.. names.Select((n, i) => box is null || box == i ? $"Caixa {i + 1}" : n)];
        if (now.SequenceEqual(names)) throw new RefusedException("Os nomes já são os padrões.");
        return ledger.Apply("Nomes das caixas do banco de volta ao padrão", [new(Area.Bank, Bank.NamesPath, "Caixas do banco", ledger.Current(Area.Bank, Bank.NamesPath), Bank.Serialize(now))]);
    }

    public Operation SetFavorite(IReadOnlyList<string> ids, bool favorite)
    {
        if (ids.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        var entries = Entries(ids);
        return ledger.Apply($"{BankNames(entries)}: {(favorite ? "favorito" : "fora dos favoritos")}", [.. entries.Select(e => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{bank.View(e)?.Species} no banco",
            ledger.Current(Area.Bank, Bank.PathOf(e.Id)), Bank.Serialize(e with { Favorite = favorite })))]);
    }

    /// <summary>De um grupo de repetidos do banco, fica só um.</summary>
    public Operation KeepOne(string keep, IReadOnlyList<string> group) => KeepChosen([(keep, group)]);

    /// <summary>De cada grupo de repetidos do banco, fica só o escolhido. Tudo em uma operação, que o Histórico desfaz.</summary>
    public Operation KeepChosen(IReadOnlyList<(string Keep, IReadOnlyList<string> Group)> choices)
    {
        if (choices.Count == 0) throw new RefusedException("Você escolheu ficar com todos, então nada muda.");
        if (choices.Any(c => !c.Group.Contains(c.Keep) || c.Group.Distinct().Count() < 2)) throw new RefusedException("Escolha qual deles fica.");
        Entries([.. choices.Select(c => c.Keep)]);
        var kept = choices.Select(c => c.Keep).ToHashSet();
        var gone = Entries([.. choices.SelectMany(c => c.Group).Distinct().Where(id => !kept.Contains(id))]);
        return ledger.Apply($"{BankNames(gone)} apagado do banco", [.. gone.Select(e => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{bank.View(e)?.Species} no banco", ledger.Current(Area.Bank, Bank.PathOf(e.Id)), null))]);
    }

    public Operation DeleteFromBank(string id) => Delete(BankId, "", [id]);

    private Operation Deposit(Loaded source, List<Place> places, MoveRequest request)
    {
        if (request.Copy)
        {
            var copies = Read(source, session => Take(session, places, leaving: false));
            return ledger.Apply($"Cópia de {Names(copies)}: {source.Label} → Banco", Entries(copies, source.Label, request.Start, request.Shape, out _));
        }
        List<Traveler> travelers = [];
        var left = Edit(source, session =>
        {
            travelers = Take(session, places);
            Release(session, places);
            return places;
        });
        var changes = Entries(travelers, source.Label, request.Start, request.Shape, out var entries);
        CheckNoneLost([source.Bytes], [left], [], entries);
        return ledger.Apply($"{Names(travelers)}: {source.Label} → Banco",
            [.. changes, Change(source, left)]);
    }

    private Operation Withdraw(MoveRequest request)
    {
        var target = Load(request.Target, request.TargetHash);
        var entries = request.Items.Select(id => bank.Find(id) ?? throw new RefusedException("Um dos Pokémon escolhidos não está mais no banco.")).ToList();
        var travelers = entries.Select(e => bank.View(e) is { } view ? new Traveler(e.Data, e.Format, view.Species, view.SpeciesId, e.Slot) : throw new RefusedException("Um dos Pokémon do banco não pôde ser lido.")).ToList();
        var arrived = Arrive(target, travelers, Start(request), request, out var changed);
        if (request.Copy) return ledger.Apply($"Cópia de {Names(travelers)}: Banco → {target.Label}", [Change(target, arrived)]);
        if (!changed) CheckNoneLost([target.Bytes], [arrived], entries, []);
        return ledger.Apply($"{Names(travelers)}: Banco → {target.Label}",
            [Change(target, arrived), .. entries.Zip(travelers, (e, t) => new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{t.Name} no banco", ledger.Current(Area.Bank, Bank.PathOf(e.Id)), null))]);
    }

    private static FileChange Change(Loaded save, byte[] after) => new(Area.Saves, save.Path, save.Label, save.Bytes, after);

    private Loaded Load(string id, string hash, bool copying = false)
    {
        var entry = catalog.Find(id) ?? throw new RefusedException("Este save não foi encontrado.");
        if (WhyReadOnly(entry) is { } why && !(copying && OnlyCopies(entry))) throw new RefusedException(why);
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
        HashSet<Place> wrong = [.. session.Snapshot.Slots.Where(s => s.Species is not null && SaveView.Misread(session, s.Box, s.Slot)).Select(s => new Place(s.Box, s.Slot))];
        try { touched = change(session); }
        catch (Exception error) when (error is not RefusedException) { throw new RefusedException($"O motor recusou a mudança. Nada foi gravado. ({error.Message})"); }
        if (touched.Any(wrong.Contains)) throw new RefusedException("O motor lê errado um dos Pokémon escolhidos, por uma coincidência rara nos dados dele. O app não mexe nele, e nada foi gravado. No jogo ele está bem.");
        var candidate = session.Serialize().ToArray();
        using (var written = engine.OpenSession(candidate))
            if (touched.Any(p => SaveView.Misread(written, p.Box, p.Slot))) throw new RefusedException("O número sorteado para o Pokémon caiu em uma coincidência rara, que o app leria errado depois. Nada foi gravado. Repita a operação.");
        if (candidate.Length != save.Bytes.Length || !engine.Validate(candidate))
            throw new RefusedException("O save gerado não passou na validação. Nada foi gravado.");
        if (engine.CheckWriteSafety(save.Bytes, candidate, WriteScope.Only([.. touched.Select(p => new SlotRef(p.Box, p.Slot))])) is { } reason)
            throw new RefusedException(reason.Contains("couldn't be checked") && !IsOriginal(session)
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
            if (!slot.IsLegal || SaveView.Misread(session, place.Box, place.Slot)) throw new RefusedException($"Os dados de {name} estão inconsistentes. O app não move Pokémon assim.");
            var export = session.ExportSlot(place.Box, place.Slot);
            if (HoldsMail(export))
                throw new RefusedException($"{name} está segurando uma carta (Mail), que fica guardada em outra parte do save. Tire a carta dentro do jogo primeiro.");
            travelers.Add(new(export.Data, export.Format, name, detail.Species, place.Slot));
        }
        var staying = session.Snapshot.Slots.Where(s => s is { Box: Place.Party, Species: not null } && !places.Contains(new Place(s.Box, s.Slot))).ToList();
        if (leaving && places.Any(p => p.Box == Place.Party) && staying.All(s => s.IsEgg))
            throw new RefusedException("A equipe precisa ficar com pelo menos um Pokémon que não seja ovo.");
        return travelers;
    }

    private static bool HoldsMail(SlotExport export) => export.Format switch
    {
        "PK3" => SAV3.IsMail(new PK3(export.Data.ToArray()).HeldItem),
        "PK4" => new PK4(export.Data.ToArray()).HeldItem is >= 137 and <= 148,
        "PK5" => new PK5(export.Data.ToArray()).HeldItem is >= 137 and <= 148,
        _ => false,
    };

    /// <summary>As mesmas posições da caixa de origem, na caixa de <paramref name="corner"/>.</summary>
    private static List<Place> Shaped(List<Traveler> travelers, Place corner, IEnumerable<Place> free)
    {
        var places = travelers.Select(t => new Place(corner.Box, t.Slot)).ToList();
        if (corner.Box < 0 || places.Distinct().Count() != places.Count || places.Except(free).Any()) throw new RefusedException("A caixa inteira não cabe nessa. Escolha uma caixa vazia.");
        return places;
    }

    private static List<Place> Landing(ISaveEngineSession session, List<Traveler> travelers, Place start, bool shape = false)
    {
        var slots = session.Snapshot.Slots;
        if (shape) return Shaped(travelers, start, slots.Where(s => s.Species is null).Select(s => new Place(s.Box, s.Slot)));
        var count = travelers.Count;
        List<Place> free;
        if (start.Box == Place.Party)
        {
            var present = slots.Count(s => s is { Box: Place.Party, Species: not null });
            free = [.. Enumerable.Range(present, 6 - present).Select(s => new Place(Place.Party, s))];
        }
        else
        {
            if (slots.FirstOrDefault(s => s.Box == start.Box && s.Slot == start.Slot) is not { } first) throw new RefusedException("Essa vaga não existe neste jogo.");
            if (first.Species is not null) throw new RefusedException("A vaga de destino está ocupada.");
            free = [.. slots.Where(s => s.Box >= 0 && s.Species is null && (s.Box, s.Slot).CompareTo((start.Box, start.Slot)) >= 0)
                .OrderBy(s => s.Box).ThenBy(s => s.Slot).Select(s => new Place(s.Box, s.Slot))];
        }
        if (free.Count < count)
            throw new RefusedException(start.Box == Place.Party ? $"A equipe só tem {free.Count} vaga(s) livre(s)." : $"Só há {free.Count} vaga(s) livre(s) a partir desse ponto.");
        return free[..count];
    }

    private static List<Place> Land(ISaveEngineSession session, List<Traveler> travelers, Place start, bool accept = false, bool shape = false)
    {
        var free = Landing(session, travelers, start, shape);
        for (var i = 0; i < travelers.Count; i++)
        {
            var (place, traveler) = (free[i], travelers[i]);
            // De uma romhack para um jogo original, o Pokémon é convertido e perde o que o jogo não tem.
            if (session is SaveEngineSession original && traveler.Format != NativeFormat(session))
            {
                if (!accept) throw new RefusedException($"{traveler.Name} muda ao entrar neste jogo. Confira a prévia antes de mover.");
                if (original.ImportSlotWithReport(place.Box, place.Slot, traveler.Data.ToArray(), out var why, traveler.Format) is null)
                    throw new RefusedException($"O jogo de destino não aceita {traveler.Name}. ({why})");
            }
            else if (!session.ImportSlot(place.Box, place.Slot, traveler.Data.ToArray(), traveler.Format))
            {
                var why = TransferCompatibility.ExplainRefusal(traveler.Data, traveler.Name, session.Snapshot.Format, session.Snapshot.Generation, "this game", traveler.Format);
                throw new RefusedException($"O jogo de destino não aceita {traveler.Name}.{(why is null ? "" : $" ({why})")}");
            }
        }
        return free;
    }

    /// <summary>Põe os Pokémon no destino e confere que nada mais mudou nele.</summary>
    /// <param name="changed">Se algum chegou diferente do que saiu.</param>
    private byte[] Arrive(Loaded target, List<Traveler> travelers, Place start, MoveRequest request, out bool changed)
    {
        var accept = request.AcceptChanges || request.Legal;
        List<Place> landed = [];
        var after = Edit(target, session => 
        {
            landed = Land(session, travelers, start, accept, request.Shape);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (request.Legal) foreach (var place in landed) Fix(session, place, clock);
            return landed;
        });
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

    // Os bytes que viajam entre jogos (80 no GBA, 136 no DS); o resto são os atributos de batalha da equipe, que o jogo recalcula.
    private static string Key(byte[] data) => Convert.ToHexString(data.AsSpan(0, data.Length switch { 100 => 80, 220 or 236 => 136, _ => data.Length }));

    /// <summary>Ensaia a entrada no destino, sem gravar. Vazio quando todos chegam iguais.</summary>
    public IReadOnlyList<Crossing> Rehearse(MoveRequest request)
    {
        if (request.Target is BankId || request.Target == request.Source) return [];
        var target = Load(request.Target, request.TargetHash);
        List<Traveler> travelers;
        if (request.Source == BankId)
        {
            travelers = [.. request.Items.Select(bank.Find).OfType<BankEntry>().Select(e => bank.View(e) is { } view ? new Traveler(e.Data, e.Format, view.Species, view.SpeciesId, e.Slot) : null).OfType<Traveler>()];
        }
        else
        {
            var places = request.Items.Select(Place.Parse).OfType<Place>().ToList();
            travelers = Read(Load(request.Source, request.SourceHash, copying: true), session => Take(session, places, leaving: false));
        }
        return [.. travelers.Select(t => Read(target, scratch =>
        {
            var free = scratch.Snapshot.Slots.FirstOrDefault(s => s.Box >= 0 && s.Species is null) ?? throw new RefusedException("As caixas do destino estão cheias.");
            var preview = new TransferPreviewService(new LegalityService()).Preview(scratch, free.Box, free.Slot, t.Data.ToArray(), t.Format);
            if (preview is null)
            {
                var why = TransferCompatibility.ExplainRefusal(t.Data, t.Name, scratch.Snapshot.Format, scratch.Snapshot.Generation, "this game", t.Format);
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
