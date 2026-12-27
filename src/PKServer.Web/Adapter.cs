using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Como o Pokémon deve ficar no jogo de destino.</summary>
/// <param name="Ability">Null quando o motor não deixa escolher nesse jogo.</param>
public sealed record AdaptWish(int Species, int Level, IReadOnlyList<int> Moves, int? Ability, bool KeepItem, bool KeepEvs);

public sealed record AdaptMove(int Id, string Name, int? Level);

/// <summary>O que não cabe no destino, e as escolhas possíveis.</summary>
/// <param name="Problems">Avisos já em português.</param>
/// <param name="Line">Ele e as formas anteriores que o destino tem.</param>
/// <param name="Learned">O que ele aprende por nível até o nível escolhido.</param>
public sealed record AdaptPlan(MonView Mon, IReadOnlyList<string> Problems, AdaptWish Wish, IReadOnlyList<(int Id, string Name)> Line,
    IReadOnlyList<AdaptMove> Learned, IReadOnlyList<AdaptMove> Others, IReadOnlyList<(int Id, string Name)> Abilities, string? Item);

/// <param name="First">Volta para a primeira forma da linha, para recomeçar a história com ele.</param>
/// <param name="Wish">Null para decidir sozinho, que é como vários vão de uma vez.</param>
public sealed record AdaptRequest(string Source, string SourceHash, IReadOnlyList<string> Items, string Target, string TargetHash, Place Start, AdaptWish? Wish = null, int? Level = null, bool First = false, bool Shape = false);

/// <summary>
/// Leva um Pokémon a um jogo que não o aceita como ele é, com golpes, habilidade e nível que o jogo tem.
/// É sempre uma cópia: o original, com tudo o que tinha, continua onde estava.
/// </summary>
public sealed partial class Mover
{
    private const int Tackle = 33;

    /// <summary>Um Pokémon de origem com tudo o que a adaptação precisa saber dele.</summary>
    private sealed record Original(Traveler Traveler, EntityDetail Detail, MonView View, string? ItemName);

    // Onde procurar os golpes por nível, do jogo mais parecido para o menos.
    private static readonly GameVersion[] Gen3 = [GameVersion.E, GameVersion.FR, GameVersion.R], Gen4 = [GameVersion.HG, GameVersion.Pt, .. Gen3],
        Gen5 = [GameVersion.B2, GameVersion.B, .. Gen4], Latest = [GameVersion.SL, GameVersion.SW, GameVersion.BD, GameVersion.US, GameVersion.OR, .. Gen5];

    public IReadOnlyList<AdaptPlan> PlanAdapt(AdaptRequest request, int? species = null)
    {
        var target = Load(request.Target, request.TargetHash);
        var originals = Originals(request);
        return Read(target, session => originals.Select(o => Plan(session, o, species, request)).ToList());
    }

    public Operation Adapt(AdaptRequest request)
    {
        if (request.Target is BankId) throw new RefusedException("O banco guarda qualquer Pokémon como ele é.");
        if (request.Wish is not null && request.Items.Count != 1) throw new RefusedException("Escolha um Pokémon por vez para ajustar à mão.");
        var target = Load(request.Target, request.TargetHash);
        var originals = Originals(request);
        List<Place> landed = [];
        var after = Edit(target, session =>
        {
            landed = Landing(session, [.. originals.Select(o => o.Traveler)], request.Start, request.Shape);
            for (var i = 0; i < originals.Count; i++)
            {
                var plan = Plan(session, originals[i], null, request);
                Build(session, landed[i], originals[i], request.Wish ?? plan.Wish);
            }
            return landed;
        });
        // Só as vagas novas podem ter mudado.
        var arrivals = catalog.WithEngine(engine =>
        {
            using var session = engine.OpenSession(after);
            return landed.Select(p => Key(session.ExportSlot(p.Box, p.Slot).Data)).ToList();
        });
        if (!Without(Keys(after), arrivals).SequenceEqual(Keys(target.Bytes).Order(StringComparer.Ordinal)))
            throw new RefusedException("A conferência final do destino não bateu. Nada foi gravado.");
        return ledger.Apply($"Cópia adaptada de {Names([.. originals.Select(o => o.Traveler)])} → {target.Label}", [Change(target, after)]);
    }

    private List<Original> Originals(AdaptRequest request)
    {
        if (request.Items.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        List<Original> originals = request.Source == BankId
            ? [.. request.Items.Select(id =>
            {
                var entry = bank.Find(id) ?? throw new RefusedException("Um dos Pokémon escolhidos não está mais no banco.");
                return catalog.WithEngine(engine =>
                {
                    using var session = engine.OpenEntitySession(entry.Data, null, entry.Format) ?? throw new RefusedException("Um dos Pokémon do banco não pôde ser lido.");
                    return Describe(session, new(0, 0), entry.Data, entry.Format, entry.Slot);
                });
            })]
            : Read(Load(request.Source, request.SourceHash), session => request.Items.Select(i =>
            {
                var place = Place.Parse(i) ?? throw new RefusedException("Vaga de origem inválida.");
                var taken = Take(session, [place], leaving: false)[0];
                return Describe(session, place, taken.Data, taken.Format, place.Slot);
            }).ToList());
        return originals.FirstOrDefault(o => o.View.Egg) is null ? originals : throw new RefusedException("O app não adapta ovos.");
    }

    private static Original Describe(ISaveEngineSession session, Place place, byte[] data, string? format, int from)
    {
        var slot = session.Snapshot.Slots.First(s => s.Box == place.Box && s.Slot == place.Slot);
        var detail = session.ReadEntity(place.Box, place.Slot);
        var view = SaveView.Mon(session, slot);
        return new(new(data, format, detail.SpeciesName, detail.Species, from), detail, view, view.Item);
    }

    private static AdaptPlan Plan(ISaveEngineSession target, Original original, int? species, AdaptRequest request)
    {
        var (detail, name) = (original.Detail, original.Traveler.Name);
        if (detail.Species <= 0) throw new RefusedException($"O app não sabe qual Pokémon é {name} fora da romhack dele.");
        var line = Line(detail.Species).Where(s => Exists(target, s)).Select(s => (s, Collection.SpeciesName(s))).ToList();
        if (line.Count == 0) throw new RefusedException($"{name} não existe no jogo de destino, nem as formas anteriores dele.");
        var chosen = species ?? (request.First ? line[^1].s : line.Any(l => l.s == detail.Species) ? detail.Species : line[0].s);
        if (line.All(l => l.s != chosen)) throw new RefusedException("Essa espécie não faz parte da linha dele neste jogo.");
        var at = request.Level ?? detail.Level;
        if (at is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");

        var moveNames = GameInfo.GetStrings("en").movelist;
        var learned = Learned(target, chosen, at);
        int[] had = [detail.Move1, detail.Move2, detail.Move3, detail.Move4];
        // Mais fraco ou em outra forma, ele recomeça com os golpes do nível; senão, fica com os que o jogo tem.
        var restarts = request.First || at < detail.Level || chosen != detail.Species;
        var kept = restarts ? [] : had.Where(m => m != 0 && target.StoresMove(m)).ToList();
        var moves = kept.Concat(learned.Select(l => l.Id).Reverse()).Distinct().Take(4).ToList();
        if (moves.Count == 0) moves.Add(Tackle);
        while (moves.Count < 4) moves.Add(0);

        var abilityNames = GameInfo.GetStrings("en").abilitylist;
        var abilities = target.GetAbilityChoices(chosen, 0).Where(a => a > 0).Distinct().Select(a => (a, a < abilityNames.Length ? abilityNames[a] : $"habilidade {a}")).ToList();
        int? ability = abilities.Count == 0 ? null : abilities.Any(a => a.a == detail.Ability) ? detail.Ability : abilities[0].a;

        List<string> problems = [];
        if (line.All(l => l.s != detail.Species) && species is null) problems.Add($"{name} não existe neste jogo. A forma mais próxima que existe é {Collection.SpeciesName(chosen)}.");
        var lost = had.Select((m, i) => m != 0 && target.StoresMove(m) ? null : detail.MoveNames?.ElementAtOrDefault(i) ?? (m == 0 ? null : moveNames[m])).OfType<string>().Where(m => m.Length > 0).ToList();
        if (lost.Count > 0) problems.Add($"Golpes que este jogo não tem: {string.Join(", ", lost)}.");
        if (abilities.Count > 0 && abilities.All(a => a.a != detail.Ability || detail.AbilityName is not null))
            problems.Add($"Neste jogo, {Collection.SpeciesName(chosen)} não pode ter a habilidade {original.View.Ability}.");
        var item = original.ItemName is { } held && ItemId(target, held) > 0 ? held : null;
        if (original.ItemName is not null && item is null) problems.Add($"O item {original.ItemName} não existe neste jogo e fica para trás.");
        if (detail.Form != 0) problems.Add("Ele tem uma forma especial, que pode não passar.");

        return new(original.View, problems, new(chosen, at, moves, ability, item is not null, !request.First && at >= detail.Level), line, learned,
            [.. Enumerable.Range(1, moveNames.Length - 1).Where(m => target.StoresMove(m) && moveNames[m].Length > 0 && learned.All(l => l.Id != m))
                .Select(m => new AdaptMove(m, moveNames[m], null)).OrderBy(m => m.Name, StringComparer.Ordinal)], abilities, item);
    }

    private static void Build(ISaveEngineSession session, Place place, Original original, AdaptWish wish)
    {
        var (detail, traveler) = (original.Detail, original.Traveler);
        if (wish.Level is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        if (!Line(detail.Species).Contains(wish.Species) || !Exists(session, wish.Species)) throw new RefusedException("Essa espécie não faz parte da linha dele neste jogo.");
        var moves = wish.Moves.Where(m => m > 0).ToList();
        if (wish.Moves.Count > 4 || moves.Count == 0 || moves.Distinct().Count() != moves.Count || moves.Any(m => !session.StoresMove(m)))
            throw new RefusedException("Escolha de 1 a 4 golpes diferentes que este jogo tenha.");
        if (wish.Ability is { } wanted && !session.GetAbilityChoices(wish.Species, 0).Contains(wanted)) throw new RefusedException("Ele não pode ter essa habilidade neste jogo.");
        while (moves.Count < 4) moves.Add(0);
        var item = wish.KeepItem && original.ItemName is { } held ? ItemId(session, held) : 0;
        IReadOnlyList<int> evs = wish.KeepEvs ? detail.EVs : [0, 0, 0, 0, 0, 0];
        var edit = new EntityEdit(Level: wish.Level, Ability: wish.Ability, HeldItem: item, Move1: moves[0], Move2: moves[1], Move3: moves[2], Move4: moves[3], EVs: evs);
        // O nome da espécie não é apelido, e em outra forma ele muda junto.
        var nickname = detail.Nickname.Equals(detail.SpeciesName, StringComparison.OrdinalIgnoreCase) || detail.Nickname.Length == 0 ? null : detail.Nickname;

        if (Imports(session, place, traveler))
        {
            session.ApplyEdit(place.Box, place.Slot, edit with { Species = wish.Species != detail.Species ? wish.Species : null });
            // As romhacks guardam o nome da espécie como apelido, e ele não muda sozinho.
            if (nickname is null && session.ReadEntity(place.Box, place.Slot).Nickname is var kept && !kept.Equals(Collection.SpeciesName(wish.Species), StringComparison.OrdinalIgnoreCase))
                session.ApplyEdit(place.Box, place.Slot, new(Nickname: Collection.SpeciesName(wish.Species)));
        }
        else
        {
            var whole = edit with
            {
                Species = wish.Species, Nature = detail.Nature, IVs = detail.IVs, IsShiny = detail.IsShiny, Gender = detail.Gender is 0 or 1 ? detail.Gender : null, Friendship = 70, Nickname = nickname,
            };
            if (!Creates(session, place, whole))
            {
                if (!session.ImportSlot(place.Box, place.Slot, Intermediate(session, whole, detail), "PK9"))
                    throw new RefusedException($"O motor não consegue pôr {traveler.Name} neste jogo.");
                session.ApplyEdit(place.Box, place.Slot, edit);
            }
        }

        // O motor pula em silêncio alguns campos que o jogo não guarda: conferir é a única prova.
        var now = session.ReadEntity(place.Box, place.Slot);
        int[] got = [now.Move1, now.Move2, now.Move3, now.Move4];
        if (now.Species != wish.Species || now.Level != wish.Level || !got.Where(m => m > 0).Order().SequenceEqual(moves.Where(m => m > 0).Order())
            || now.IsShiny != detail.IsShiny || (wish.Ability is { } ability && now.Ability != ability))
            throw new RefusedException($"O jogo não guardou {traveler.Name} como pedido. Nada foi gravado.");
    }

    private static bool Imports(ISaveEngineSession session, Place place, Traveler traveler) => traveler.Data.Length > 0 && (session is SaveEngineSession original
        ? original.ImportSlotWithReport(place.Box, place.Slot, traveler.Data.ToArray(), out _, traveler.Format) is not null
        : session.ImportSlot(place.Box, place.Slot, traveler.Data.ToArray(), traveler.Format));

    /// <summary>As romhacks da família do Seaglass sabem criar um Pokémon em uma vaga vazia; as outras recusam.</summary>
    private static bool Creates(ISaveEngineSession session, Place place, EntityEdit whole)
    {
        try
        {
            session.ApplyEdit(place.Box, place.Slot, whole);
            return !session.ReadEntity(place.Box, place.Slot).IsEmpty;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException) { return false; }
    }

    /// <summary>O Pokémon já adaptado no formato mais novo, que as outras romhacks sabem ler.</summary>
    private static byte[] Intermediate(ISaveEngineSession session, EntityEdit whole, EntityDetail detail)
    {
        var trainer = session.GetTrainer();
        var mon = new PK9
        {
            Species = (ushort)whole.Species!.Value, PID = (uint)Random.Shared.NextInt64(1, uint.MaxValue), Nature = (Nature)detail.Nature, StatAlignment = (Nature)detail.Nature,
            Gender = (byte)detail.Gender, TID16 = (ushort)trainer.TID, SID16 = (ushort)trainer.SID, OriginalTrainerName = trainer.Name, OriginalTrainerGender = (byte)trainer.Gender,
            Language = (int)LanguageID.English, Version = GameVersion.SL, Ball = 4, OriginalTrainerFriendship = 70, MetLocation = Locations.LinkTrade6, MetDate = DateOnly.FromDateTime(DateTime.UtcNow),
        };
        mon.EncryptionConstant = mon.PID;
        mon.Gender = mon.GetSaneGender();
        mon.CurrentLevel = mon.MetLevel = (byte)whole.Level!.Value;
        if (whole.Ability is { } ability) mon.Ability = ability;
        mon.SetMoves([(ushort)whole.Move1!.Value, (ushort)whole.Move2!.Value, (ushort)whole.Move3!.Value, (ushort)whole.Move4!.Value]);
        // O PKHeX põe a velocidade antes dos especiais.
        mon.SetIVs([whole.IVs![0], whole.IVs[1], whole.IVs[2], whole.IVs[5], whole.IVs[3], whole.IVs[4]]);
        if (detail.IsShiny) mon.SetShiny();
        if (whole.Nickname is { } nickname) (mon.IsNicknamed, mon.Nickname) = (true, nickname);
        else mon.ClearNickname();
        mon.ResetPartyStats();
        mon.RefreshChecksum();
        var data = new byte[mon.SIZE_PARTY];
        mon.WriteDecryptedDataParty(data);
        return data;
    }

    private static int ItemId(ISaveEngineSession session, string name)
    {
        var names = session.GetHeldItemNames();
        for (var id = 1; id < names.Count; id++)
            if (names[id].Equals(name, StringComparison.OrdinalIgnoreCase)) return Editor.IsMail(session, id) ? 0 : id;
        return 0;
    }

    /// <summary>A espécie e as formas anteriores dela, da mais evoluída para a primeira.</summary>
    private static List<int> Line(int species) =>
        [species, .. EvolutionTree.Evolves9.Reverse.GetPreEvolutions((ushort)species, 0).Select(p => (int)p.Species).Reverse().Where(s => s != species).Distinct()];

    internal static bool Exists(ISaveEngineSession session, int species)
    {
        if (species > session.MaxSpeciesId && IsOriginal(session)) return false;
        // Nas romhacks, só a tabela de atributos delas diz se a espécie está lá.
        try { return session.GetBaseStats(species) is { } stats && stats.Hp > 0; }
        catch (Exception) { return false; }
    }

    internal static List<AdaptMove> Learned(ISaveEngineSession session, int species, int level)
    {
        var names = GameInfo.GetStrings("en").movelist;
        var versions = !IsOriginal(session) ? Latest : session.Generation switch { 3 => Gen3, 4 => Gen4, _ => Gen5 };
        foreach (var version in versions)
        {
            Learnset set;
            try { set = GameData.GetLearnSource(version).GetLearnset((ushort)species, 0); }
            catch (Exception) { continue; } // Essa versão não conhece a espécie.
            var (moves, levels) = (set.GetAllMoves().ToArray(), set.GetAllLevels().ToArray());
            var learned = moves.Zip(levels).Where(m => m.Second <= level && session.StoresMove(m.First)).GroupBy(m => m.First)
                .Select(g => new AdaptMove(g.Key, names[g.Key], g.Max(m => m.Second))).OrderBy(m => m.Level).ToList();
            if (learned.Count > 0) return learned;
        }
        return [];
    }
}
