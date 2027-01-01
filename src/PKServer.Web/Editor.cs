using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

public enum ClockAction { ArmReset, BerryFix }

/// <summary>As mudanças que ficam dentro de um save. Todas passam por <see cref="Mover.Change(string, string, Func{ISaveEngineSession, ValueTuple{string, IReadOnlyList{Place}}}, bool)"/>.</summary>
public sealed class Editor(Mover mover)
{
    public const int MaxEvTotal = 510, MaxMoney = 999_999;

    public static readonly (SortCriteria Criteria, string Label)[] Sorts =
    [
        (SortCriteria.DexNumber, "Número da Pokédex"), (SortCriteria.Alphabetical, "Nome"), (SortCriteria.LevelDesc, "Nível, maior primeiro"),
        (SortCriteria.IvTotalDesc, "Soma dos IVs, maior primeiro"), (SortCriteria.Type, "Tipo"), (SortCriteria.ShinyFirst, "Shiny primeiro"),
        (SortCriteria.OriginalTrainer, "Treinador original"),
    ];

    /// <param name="box">Uma caixa só, ou null para todas.</param>
    public Operation Sort(string id, string hash, SortCriteria criteria, int? box) => mover.Change(id, hash, session =>
    {
        var label = Sorts.FirstOrDefault(s => s.Criteria == criteria).Label ?? throw new RefusedException("Escolha uma ordem.");
        var boxes = Boxes(session);
        if (box is { } one) boxes = boxes.Contains(one) ? [one] : throw new RefusedException("Essa caixa não existe neste jogo.");
        var touched = Slots(session, boxes);
        session.SortBoxes(criteria, boxes);
        return ($"{(box is null ? "Caixas ordenadas" : $"{session.GetBoxName(box.Value)} ordenada")} por {label.ToLowerInvariant()}", touched);
    }, rearranges: true, onlyMons: true);

    public Operation SwapBoxes(string id, string hash, int first, int second) => mover.Change(id, hash, session =>
    {
        if (first == second || !Boxes(session).Contains(first) || !Boxes(session).Contains(second)) throw new RefusedException("Escolha duas caixas diferentes.");
        var what = $"{session.GetBoxName(first)} trocou de lugar com {session.GetBoxName(second)}";
        var touched = Slots(session, [first, second]);
        session.SwapBoxes(first, second);
        return (what, touched);
    }, rearranges: true, onlyMons: true);

    public Operation RenameBox(string id, string hash, int box, string name) => mover.Change(id, hash, session =>
    {
        if (!Boxes(session).Contains(box) || !BoxLayoutService.SupportsNames(session)) throw new RefusedException("Essa caixa não pode mudar de nome.");
        name = name.Trim();
        var max = BoxLayoutService.GetNameMaxLength(session);
        if (name.Length == 0 || name.Length > max) throw new RefusedException($"O nome da caixa tem de 1 a {max} letras.");
        var old = session.GetBoxName(box);
        BoxLayoutService.Rename(session, box, name);
        // O jogo não tem todas as letras: o que ele não guarda não pode sumir em silêncio.
        if (session.GetBoxName(box) != name) throw new RefusedException("O jogo não tem alguma das letras desse nome.");
        return ($"{old} agora se chama {name}", []);
    }, onlyMons: true);

    /// <summary>As evoluções que o jogo faria agora, mais as por troca, que faltam a quem joga sozinho.</summary>
    public static IReadOnlyList<EvolutionOption> Evolutions(ISaveEngineSession session, Place place) =>
        [.. new EvolutionService().Plan(session, place.Box, place.Slot, hax: false).Options.Where(o => o.Readiness is EvolutionReadiness.Ready or EvolutionReadiness.Trade)];

    public Operation Evolve(string target, string hash, string item, int option) => mover.ChangeMons(target, hash, [item], "Evolução", (session, place) =>
    {
        if (Evolutions(session, place).All(o => o.Id != option)) throw new RefusedException("Essa evolução não está disponível.");
        var outcome = new EvolutionService().Evolve(session, place.Box, place.Slot, new(option, LearnIntoFreeSlots: true));
        if (!outcome.Success) throw new RefusedException($"Não evoluiu. ({outcome.Message})");
    });

    public Operation Edit(string id, string hash, Place place, EntityEdit edit, bool acceptIllegal) => Edit(id, hash, [place.ToString()], new(edit), acceptIllegal);

    /// <param name="acceptIllegal">Grava mesmo que um Pokémon legal deixe de ser.</param>
    public Operation Edit(string target, string hash, IReadOnlyList<string> items, MonForm form, bool acceptIllegal, string what = "Edição") =>
        mover.ChangeMons(target, hash, items, what, (session, place) => MonEditor.Apply(session, place, form, acceptIllegal));

    /// <summary>Volta ao começo onde ele está: primeira forma, golpes do nível, sem EVs. Natureza, IVs, shiny, item e apelido ficam.</summary>
    public Operation Restart(string target, string hash, IReadOnlyList<string> items, int level) => mover.ChangeMons(target, hash, items, "Recomeço", (session, place) =>
    {
        if (level is not (1 or 5)) throw new RefusedException("Recomece no nível 5 ou no 1.");
        var mon = Occupied(session, place);
        if (session.Snapshot.Slots.First(s => s.Box == place.Box && s.Slot == place.Slot).IsEgg) throw new RefusedException("Um ovo já está no começo.");
        var first = Family.Line(mon.Species).Where(s => Mover.Exists(session, s)).DefaultIfEmpty(mon.Species).Last();
        // A habilidade segue a posição: a segunda da forma atual vira a segunda da primeira forma.
        var (had, has) = (session.GetAbilityChoices(mon.Species, mon.Form).ToList(), session.GetAbilityChoices(first, 0).ToList());
        int? ability = first == mon.Species || has.Count == 0 ? null : has[Math.Clamp(had.IndexOf(mon.Ability), 0, has.Count - 1)] is > 0 and var same ? same : has[0];
        var moves = Mover.Learned(session, first, level).Select(m => m.Id).Reverse().Take(4).ToList();
        if (moves.Count == 0) moves.Add(33); // Tackle
        while (moves.Count < 4) moves.Add(0);
        var renamed = first != mon.Species && Collection.SameName(mon.Nickname, mon.SpeciesName);
        session.ApplyEdit(place.Box, place.Slot, new(Species: first != mon.Species ? first : null, Level: level, Ability: ability, Friendship: 70, Move1: moves[0], Move2: moves[1], Move3: moves[2], Move4: moves[3], EVs: [0, 0, 0, 0, 0, 0]));
        if (renamed && !Collection.SameName(session.ReadEntity(place.Box, place.Slot).Nickname, Collection.SpeciesName(first))) session.ApplyEdit(place.Box, place.Slot, new(Nickname: Collection.SpeciesName(first)));
        Mover.GiveOrigin(session, place, null);
        // Quase ninguém é encontrado tão cedo num jogo: nascer de ovo é o que torna isso possível, e libera os golpes de ovo.
        var set = session.ReadEntity(place.Box, place.Slot);
        if (!Mover.BornHere(session, place, new(Level: level, Ability: set.Ability, Friendship: 70, Move1: moves[0], Move2: moves[1], Move3: moves[2], Move4: moves[3], EVs: [0, 0, 0, 0, 0, 0])))
        {
            // Ninguém pode ter sido encontrado num nível maior que o atual.
            try { if (session.GetMetInfo(place.Box, place.Slot) is { MetLevel: var met } && met > level) session.ApplyMetEdit(place.Box, place.Slot, new(MetLevel: level)); }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException) { } // Várias romhacks não guardam isso.
        }
        var now = session.ReadEntity(place.Box, place.Slot);
        if (now.Species != first || now.Level != level || now.EVs.Any(e => e != 0) || now.Nature != mon.Nature || !now.IVs.SequenceEqual(mon.IVs) || now.IsShiny != mon.IsShiny || now.HeldItem != mon.HeldItem)
            throw new RefusedException($"O jogo não guardou {mon.SpeciesName} como pedido. Nada foi gravado.");
    });

    public Operation Heal(string target, string hash, IReadOnlyList<string> items) => mover.ChangeMons(target, hash, items, "Cura", (session, place) =>
    {
        if (session is SaveEngineSession || BulkBoxActions.OwnBatch(session)) BulkBoxActions.Heal(session, [(place.Box, place.Slot)]);
        else session.ApplyMoveDetails(place.Box, place.Slot, new(PP: [.. session.GetMoveDetails(place.Box, place.Slot).Moves.Select(m => m.MaxPP)]));
    });

    public Operation Hatch(string target, string hash, string item) => mover.ChangeMons(target, hash, [item], "Ovo chocado", (session, place) => Done(EggService.Hatch(session, place.Box, place.Slot)));

    public Operation MakeEgg(string target, string hash, string item) => mover.ChangeMons(target, hash, [item], "Ovo", (session, place) => Done(EggService.MakeEgg(session, place.Box, place.Slot)));

    /// <summary>Procura a versão legal mais parecida, sem prévia. O Histórico desfaz.</summary>
    public Operation Legalize(string target, string hash, IReadOnlyList<string> items) => mover.ChangeMons(target, hash, items, "Tornar legal", (session, place) =>
    {
        var name = Occupied(session, place).SpeciesName;
        if (!Mover.IsOriginal(session)) throw new RefusedException("Esta ferramenta não funciona em romhacks.");
        if (new LegalityService().Analyze(session, place.Box, place.Slot).Valid) return;
        var outcome = new LegalizerService().LegalizeSlot(session, place.Box, place.Slot);
        if (!outcome.Success) throw new RefusedException($"Não achei uma versão legal de {name} neste jogo. ({outcome.Message})");
    });

    /// <summary>Guarda itens da mochila no banco de itens, ou traz de volta. Os dois arquivos mudam juntos.</summary>
    public Operation MoveItem(string id, string hash, Bank bank, bool toBank, string pouchOrKey, int item, int amount) => mover.ChangeWithBank(id, hash, Bank.ItemsPath, "Banco de itens", session =>
    {
        if (!ItemBankService.IsSupported(session)) throw new RefusedException("Esta ferramenta não funciona em romhacks.");
        if (amount < 1) throw new RefusedException("Escolha pelo menos 1.");
        var before = bank.Items();
        if (toBank)
        {
            var after = ItemBankService.Deposit(session, before, pouchOrKey, item, amount, out var deposit);
            return ($"{deposit.Moved} {deposit.Name} para o banco de itens", Bank.Serialize(after));
        }
        var name = before.Find(pouchOrKey)?.Name ?? throw new RefusedException("Esse item não está mais no banco.");
        var left = ItemBankService.Withdraw(session, before, pouchOrKey, amount, out var moved);
        return moved > 0 ? ($"{moved} {name} do banco de itens", Bank.Serialize(left)) : throw new RefusedException("Não cabe mais desse item na mochila.");
    });

    internal static void Done(GenerationOutcome outcome)
    {
        if (!outcome.Success) throw new RefusedException($"O jogo não aceita essa mudança. ({outcome.Message})");
    }

    public Operation SetTrainer(string id, string hash, TrainerInfo trainer, TrainerStatsEdit stats, IReadOnlyList<bool>? badges, string? rival) => mover.Change(id, hash, session =>
    {
        if (trainer.Name.Length is 0 or > 7) throw new RefusedException("O nome do treinador tem de 1 a 7 letras.");
        if (trainer.TID is < 0 or > 65535 || trainer.SID is < 0 or > 65535) throw new RefusedException("Cada ID vai de 0 a 65535.");
        var now = session.GetTrainer();
        if (now != trainer with { Money = now.Money }) session.SetTrainer(trainer with { Money = now.Money });
        if (stats != new TrainerStatsEdit()) session.SetTrainerStats(stats);
        if (TrainerCardService.IsSupported(session) && TrainerCardService.Get(session) is var card)
        {
            if (badges is not null && card.SupportsBadges && !badges.SequenceEqual(card.Badges.Select(b => b.Obtained))) TrainerCardService.Apply(session, new(Badges: badges));
            if (!string.IsNullOrEmpty(rival) && card.SupportsRivalName && rival != card.RivalName) TrainerCardService.Apply(session, new(RivalName: rival));
        }
        var saved = session.GetTrainer();
        if (saved.Name != trainer.Name || saved.TID != trainer.TID || saved.SID != trainer.SID || saved.Gender != trainer.Gender) throw new RefusedException("O jogo não guardou o treinador como pedido. Nada foi gravado.");
        return ("Treinador alterado", []);
    }, hacks: true);

    /// <summary>Nome, gênero, IDs e dinheiro de uma vez, como a página do jogo mostra.</summary>
    /// <param name="money">Null quando o app não mexe no dinheiro desse jogo.</param>
    public Operation SetBasics(string id, string hash, TrainerInfo trainer, int? money) => mover.Change(id, hash, session =>
    {
        if (trainer.Name.Length is 0 or > 7) throw new RefusedException("O nome do treinador tem de 1 a 7 letras.");
        if (trainer.TID is < 0 or > 65535 || trainer.SID is < 0 or > 65535) throw new RefusedException("Cada ID vai de 0 a 65535.");
        if (trainer.Gender is < 0 or > 1) throw new RefusedException("Escolha menino ou menina.");
        if (money is < 0 or > MaxMoney) throw new RefusedException($"O dinheiro vai de 0 a {MaxMoney}.");
        var now = session.GetTrainer();
        var wanted = now with { Name = trainer.Name, Gender = trainer.Gender, TID = trainer.TID, SID = trainer.SID, Money = (uint?)money ?? now.Money };
        if (wanted == now) throw new RefusedException("Não há nada para mudar.");
        session.SetTrainer(wanted);
        if (session.GetTrainer() != wanted) throw new RefusedException("O jogo não guardou o treinador como pedido. Nada foi gravado.");
        return ("Dados do save alterados", []);
    }, hacks: true, guard: (entry, session) => money is null ? null : Mover.WhyMoneyLocked(entry, session));

    /// <summary>Os cartões da geração 4 em diante mexem na mochila e no álbum, que as romhacks mudam; no GBA o presente é só um Pokémon.</summary>
    public static bool TakesGifts(ISaveEngineSession session) => session.Generation == 3 || Mover.IsOriginal(session);

    public Operation SetWallpaper(string id, string hash, int box, int wallpaper) => mover.Change(id, hash, session =>
    {
        if (!Boxes(session).Contains(box) || !BoxLayoutService.SupportsWallpapers(session) || BoxLayoutService.GetWallpapers(session).All(w => w.Index != wallpaper)) throw new RefusedException("Esse papel de parede não existe neste jogo.");
        BoxLayoutService.SetWallpaper(session, box, wallpaper);
        return ($"Papel de parede de {session.GetBoxName(box)} trocado", []);
    }, onlyMons: true);

    public Operation SetEventValue(string id, string hash, EventEntryKind kind, int index, long value) => mover.Change(id, hash, session =>
    {
        var catalog = EventFlagService.IsSupported(session) ? EventFlagService.Load(session) : throw new RefusedException("Este jogo não tem essa lista.");
        var entry = (kind == EventEntryKind.Flag ? catalog.Flags : catalog.Work).FirstOrDefault(e => e.Index == index && e.Bank == EventFlagBank.Event) ?? throw new RefusedException("Esse evento não existe neste jogo.");
        if (value < entry.Min || value > entry.Max) throw new RefusedException($"O valor vai de {entry.Min} a {entry.Max}.");
        Done(kind == EventEntryKind.Flag ? EventFlagService.SetFlag(session, entry.Bank, index, value != 0) : EventFlagService.SetWork(session, index, value));
        return ($"{entry.DisplayName} em {value}", []);
    });

    /// <summary>Recebe um presente de evento na primeira vaga livre das caixas, ou na mochila se for item.</summary>
    public Operation ReceiveGift(string id, string hash, int gift) => mover.Change(id, hash, session =>
    {
        if (session.Generation == 3)
        {
            var old = OldGifts.All.FirstOrDefault(g => g.Id == gift && OldGifts.Fits(session, g)) ?? throw new RefusedException("Esse presente não existe para este jogo.");
            var spot = session.Snapshot.Slots.FirstOrDefault(s => s is { Box: >= 0, Species: null }) ?? throw new RefusedException("As caixas estão cheias.");
            var (at, data) = (new Place(spot.Box, spot.Slot), Mover.Decrypted(OldGifts.Make(gift, session.GetTrainer())));
            if (!Mover.IsOriginal(session)) mover.Bring(data, "PK3")(session, at);
            else if (!session.ImportSlot(at.Box, at.Slot, data, "PK3")) throw new RefusedException($"Este jogo não aceita {Collection.SpeciesName(old.Species)}.");
            return ($"Presente recebido, {old.Title}", [at]);
        }
        if (!Mover.IsOriginal(session)) throw new RefusedException("Esta ferramenta não funciona em romhacks.");
        var events = new EventDatabaseService();
        var card = events.GetGifts(session).FirstOrDefault(g => g.Id == gift) ?? throw new RefusedException("Esse presente não existe para este jogo.");
        if (card.Kind == EventGiftKind.Item)
        {
            Done(events.ReceiveItems(session, gift));
            return ($"Presente recebido, {card.Title}", []);
        }
        var free = session.Snapshot.Slots.FirstOrDefault(s => s is { Box: >= 0, Species: null }) ?? throw new RefusedException("As caixas estão cheias.");
        var place = new Place(free.Box, free.Slot);
        Done(events.Receive(session, gift, place.Box, place.Slot));
        return ($"Presente recebido, {card.Title}", [place]);
    }, hacks: true);

    public Operation UseGadget(string id, string hash, string gadget, int? number) => mover.Change(id, hash, session =>
    {
        var chosen = Gadgets.All.FirstOrDefault(g => g.Id == gadget && g.Fits(session)) ?? throw new RefusedException("Este jogo não tem esse recurso.");
        if (chosen.Max is { } max && number is null or < 0 || number > chosen.Max) throw new RefusedException($"O valor vai de 0 a {chosen.Max}.");
        chosen.Act(session, number ?? 0);
        return (chosen.Title, []);
    });

    /// <summary>Muda as quantidades de um bolso; 0 tira o item.</summary>
    public Operation SetItems(string id, string hash, string pouch, IReadOnlyDictionary<int, int> counts) => mover.Change(id, hash, session =>
    {
        var current = session.GetBag().FirstOrDefault(p => p.Name == pouch) ?? throw new RefusedException("Esse bolso não existe neste jogo.");
        var allowed = session.GetPouchLegalItems(pouch).ToHashSet();
        var changed = counts.Where(c => (current.Items.FirstOrDefault(i => i.Id == c.Key)?.Count ?? 0) != c.Value).ToList();
        if (changed.Count == 0) throw new RefusedException("Não há nada para mudar.");
        foreach (var (item, count) in changed)
        {
            if (count is < 0 or > 999 || !allowed.Contains(item) && count > 0) throw new RefusedException("Item ou quantidade inválida para esse bolso.");
            if (session.SetItemCount(pouch, item, count) != count) throw new RefusedException($"O jogo não aceita {count} de {session.GetItemNames()[item]}.");
        }
        return (changed.Count == 1 ? $"Mochila, {session.GetItemNames()[changed[0].Key]} em {changed[0].Value}" : $"Mochila, {changed.Count} itens alterados", []);
    }, hacks: true, guard: (entry, session) => Mover.WhyBagLocked(entry, session)
        // Itens-chave ligam eventos da história, e cada romhack tem os seus.
        ?? (pouch == nameof(InventoryType.KeyItems) && !Mover.IsVanilla(entry) ? "O app só mexe nos itens-chave dos jogos originais." : null));

    /// <summary>Põe um bolso em ordem. Só a posição muda: se algum item ou quantidade sair diferente, nada é gravado.</summary>
    public Operation SortBag(string id, string hash, string pouch, string order) => mover.Change(id, hash, session =>
    {
        var names = session.GetItemNames();
        var by = BagOrder.By(order, item => item < names.Count ? names[item] : "") ?? throw new RefusedException("Escolha uma ordem.");
        var before = session.GetBag();
        var items = before.FirstOrDefault(p => p.Name == pouch)?.Items ?? throw new RefusedException("Esse bolso não existe neste jogo.");
        List<BagItem> wanted = [.. items.Order(Comparer<BagItem>.Create(by))];
        if (wanted.SequenceEqual(items)) throw new RefusedException("Este bolso já está nessa ordem.");
        session.SortPouch(pouch, by);
        var after = session.GetBag();
        if (after.Count != before.Count || !before.Zip(after).All(x => x.First.Name == x.Second.Name && (x.First.Name == pouch ? wanted : x.First.Items).SequenceEqual(x.Second.Items)))
            throw new RefusedException("Este jogo não deixa mudar a ordem deste bolso.");
        return (order switch { "tipo" => "Bolso arrumado por tipo", "nome" => "Bolso arrumado por nome", _ => "Bolso arrumado por quantidade" }, []);
    }, hacks: true, guard: (entry, session) => Mover.WhyBagLocked(entry, session) ?? (BagOrder.Fits(entry, pouch) ? null : "O próprio jogo cuida da ordem deste bolso."));

    public Operation SetMoney(string id, string hash, int money, int? coins) => mover.Change(id, hash, session =>
    {
        if (money is < 0 or > MaxMoney) throw new RefusedException($"O dinheiro vai de 0 a {MaxMoney}.");
        var trainer = session.GetTrainer();
        if (trainer.Money != money) session.SetTrainer(trainer with { Money = (uint)money });
        var stats = session.GetTrainerStats();
        if (coins is { } wanted && stats.SupportsCoins && wanted != stats.Coins)
        {
            if (wanted < 0 || wanted > stats.CoinsMax) throw new RefusedException($"As fichas vão de 0 a {stats.CoinsMax}.");
            session.SetTrainerStats(new(Coins: wanted));
        }
        return ("Dinheiro e fichas alterados", []);
    }, hacks: true, guard: Mover.WhyMoneyLocked);

    public Operation RepairClock(string id, string hash, ClockAction action) => mover.Change(id, hash, session =>
    {
        if (!ClockRepairService.IsSupported(session)) throw new RefusedException("Este jogo não tem relógio.");
        if (action == ClockAction.ArmReset) ClockRepairService.ArmInGameReset(session);
        else ClockRepairService.ApplyBerryFix(session);
        return (action == ClockAction.ArmReset ? "Acerto do relógio liberado" : "Correção das frutas aplicada", []);
    });

    public Operation EnableTicket(string id, string hash, string ticket) => mover.Change(id, hash, session =>
    {
        var chosen = KeyItemEventService.GetEvents(session).FirstOrDefault(e => e.Id == ticket) ?? throw new RefusedException("Esse evento não existe neste jogo.");
        if (chosen.State is not (KeyItemEventState.NotEnabled or KeyItemEventState.Partial)) throw new RefusedException("Esse evento já está liberado.");
        var outcome = KeyItemEventService.Enable(session, ticket);
        if (!outcome.Success) throw new RefusedException($"Não liberou o evento. ({outcome.Message})");
        return ($"{chosen.Title} liberado", []);
    }, hacks: true, guard: WhyNoTickets);

    /// <summary>Por que o app não libera lugares de evento neste save; null se libera.</summary>
    public static string? WhyNoTickets(SaveEntry entry, ISaveEngineSession session) => Mover.IsFrlgPlus(entry.FileName)
        ? "No FireRed & LeafGreen+, as ilhas de evento se abrem jogando. O app não põe os itens porque mexer na mochila dele por fora corrompe o save."
        : Mover.WhyBagLocked(entry, session);

    /// <summary>As cartas têm números próprios no GBA e outros no DS.</summary>
    public static bool IsMail(ISaveEngineSession session, int item) => session.Generation == 3 ? SAV3.IsMail(item) : item is >= 137 and <= 148;

    private static List<int> Boxes(ISaveEngineSession session) => [.. session.Snapshot.Slots.Where(s => s.Box >= 0).Select(s => s.Box).Distinct().Order()];

    private static List<Place> Slots(ISaveEngineSession session, IReadOnlyList<int> boxes)
    {
        var slots = session.Snapshot.Slots.Where(s => boxes.Contains(s.Box)).ToList();
        if (slots.Any(s => s is { Species: not null, IsLegal: false })) throw new RefusedException("Há um Pokémon com dados inconsistentes nessas caixas. O app não mexe nelas.");
        return [.. slots.Select(s => new Place(s.Box, s.Slot))];
    }

    internal static EntityDetail Occupied(ISaveEngineSession session, Place place)
    {
        var slot = session.Snapshot.Slots.FirstOrDefault(s => s.Box == place.Box && s.Slot == place.Slot);
        if (slot?.Species is null) throw new RefusedException("Essa vaga está vazia.");
        return slot.IsLegal ? session.ReadEntity(place.Box, place.Slot) : throw new RefusedException("Os dados deste Pokémon estão inconsistentes. O app não mexe nele.");
    }
}
