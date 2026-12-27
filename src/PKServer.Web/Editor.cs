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
    }, rearranges: true);

    public Operation SwapBoxes(string id, string hash, int first, int second) => mover.Change(id, hash, session =>
    {
        if (first == second || !Boxes(session).Contains(first) || !Boxes(session).Contains(second)) throw new RefusedException("Escolha duas caixas diferentes.");
        var what = $"{session.GetBoxName(first)} trocou de lugar com {session.GetBoxName(second)}";
        var touched = Slots(session, [first, second]);
        session.SwapBoxes(first, second);
        return (what, touched);
    }, rearranges: true);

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
    });

    /// <summary>As evoluções que o jogo faria agora, mais as por troca, que faltam a quem joga sozinho.</summary>
    public static IReadOnlyList<EvolutionOption> Evolutions(ISaveEngineSession session, Place place) =>
        [.. new EvolutionService().Plan(session, place.Box, place.Slot, hax: false).Options.Where(o => o.Readiness is EvolutionReadiness.Ready or EvolutionReadiness.Trade)];

    public Operation Evolve(string id, string hash, Place place, int option) => mover.Change(id, hash, session =>
    {
        var name = Occupied(session, place).SpeciesName;
        var chosen = Evolutions(session, place).FirstOrDefault(o => o.Id == option) ?? throw new RefusedException("Essa evolução não está disponível.");
        var outcome = new EvolutionService().Evolve(session, place.Box, place.Slot, new(option, LearnIntoFreeSlots: true));
        if (!outcome.Success) throw new RefusedException($"Não evoluiu. ({outcome.Message})");
        return ($"{name} evoluiu para {chosen.SpeciesName}", [place]);
    });

    /// <param name="acceptIllegal">Grava mesmo que um Pokémon legal deixe de ser.</param>
    public Operation Edit(string id, string hash, Place place, EntityEdit edit, bool acceptIllegal) => mover.Change(id, hash, session =>
    {
        var before = Occupied(session, place);
        if (session.Snapshot.Slots.Any(s => s.Box == place.Box && s.Slot == place.Slot && s.IsEgg)) throw new RefusedException("O app não edita ovos.");
        if (edit.Level is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        if (edit.IVs is { } ivs && (ivs.Count != 6 || ivs.Any(v => v is < 0 or > 31))) throw new RefusedException("Cada IV vai de 0 a 31.");
        if (edit.EVs is { } evs && (evs.Count != 6 || evs.Any(v => v is < 0 or > 255) || evs.Sum() > MaxEvTotal))
            throw new RefusedException($"Cada EV vai de 0 a 255, e a soma vai até {MaxEvTotal}.");
        if (edit.Friendship is < 0 or > 255) throw new RefusedException("A amizade vai de 0 a 255.");
        if (edit.Nickname is { } nickname && (nickname.Trim().Length is 0 or > 10)) throw new RefusedException("O apelido tem de 1 a 10 letras.");
        int?[] moves = [edit.Move1, edit.Move2, edit.Move3, edit.Move4];
        if (moves.Any(m => m is { } id && !session.StoresMove(id))) throw new RefusedException("Este jogo não tem um dos golpes escolhidos.");
        if (moves.All(m => m == 0)) throw new RefusedException("O Pokémon precisa de pelo menos um golpe.");
        if (moves.Where(m => m > 0).GroupBy(m => m).Any(g => g.Count() > 1)) throw new RefusedException("O mesmo golpe foi escolhido duas vezes.");
        if (edit.HeldItem is { } item && item != before.HeldItem && (IsMail(session, item) || IsMail(session, before.HeldItem)))
            throw new RefusedException("O app não põe nem tira cartas (Mail): elas ficam em outra parte do save.");

        var legality = new LegalityService();
        var wasLegal = legality.Analyze(session, place.Box, place.Slot).Valid;
        session.ApplyEdit(place.Box, place.Slot, edit);
        var report = legality.Analyze(session, place.Box, place.Slot);
        if (wasLegal && !report.Valid && !acceptIllegal)
            throw new RefusedException($"Com essa mudança, {before.SpeciesName} deixa de ser legal. Nada foi gravado. Para gravar assim mesmo, marque a opção no formulário. ({string.Join(" ", report.Lines.Take(3))})");
        return ($"{before.SpeciesName} editado", [place]);
    });

    /// <summary>Muda as quantidades de um bolso; 0 tira o item.</summary>
    public Operation SetItems(string id, string hash, string pouch, IReadOnlyDictionary<int, int> counts) => mover.Change(id, hash, session =>
    {
        // Itens-chave ligam eventos da história: um a mais ou a menos pode travar o jogo.
        if (pouch == nameof(InventoryType.KeyItems)) throw new RefusedException("O app não mexe nos itens-chave.");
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
    });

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
    });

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
    });

    /// <summary>As cartas têm números próprios no GBA e outros no DS.</summary>
    public static bool IsMail(ISaveEngineSession session, int item) => session.Generation == 3 ? SAV3.IsMail(item) : item is >= 137 and <= 148;

    private static List<int> Boxes(ISaveEngineSession session) => [.. session.Snapshot.Slots.Where(s => s.Box >= 0).Select(s => s.Box).Distinct().Order()];

    private static List<Place> Slots(ISaveEngineSession session, IReadOnlyList<int> boxes)
    {
        var slots = session.Snapshot.Slots.Where(s => boxes.Contains(s.Box)).ToList();
        if (slots.Any(s => s is { Species: not null, IsLegal: false })) throw new RefusedException("Há um Pokémon com dados inconsistentes nessas caixas. O app não mexe nelas.");
        return [.. slots.Select(s => new Place(s.Box, s.Slot))];
    }

    private static EntityDetail Occupied(ISaveEngineSession session, Place place)
    {
        var slot = session.Snapshot.Slots.FirstOrDefault(s => s.Box == place.Box && s.Slot == place.Slot);
        if (slot?.Species is null) throw new RefusedException("Essa vaga está vazia.");
        return slot.IsLegal ? session.ReadEntity(place.Box, place.Slot) : throw new RefusedException("Os dados deste Pokémon estão inconsistentes. O app não mexe nele.");
    }
}
