using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Como o Pokémon deve ficar no jogo de destino.</summary>
/// <param name="Ability">Null quando o motor não deixa escolher nesse jogo.</param>
/// <param name="IVs">Null para manter os dele, como na natureza e no shiny.</param>
/// <param name="EVs">Vale quando não é para manter; null para zerar.</param>
/// <param name="Egg">Nasce de um ovo no jogo de destino, com o treinador de lá.</param>
/// <param name="HatchedAt">Onde o ovo chocou; null para o lugar que o jogo costuma gravar.</param>
public sealed record AdaptWish(int Species, int Level, IReadOnlyList<int> Moves, int? Ability, bool KeepItem, bool KeepEvs,
    IReadOnlyList<int>? IVs = null, IReadOnlyList<int>? EVs = null, int? Nature = null, bool? Shiny = null, bool Egg = false, int? HatchedAt = null);

public sealed record AdaptMove(int Id, string Name, int? Level);

/// <summary>O que não cabe no destino, e as escolhas possíveis.</summary>
/// <param name="Problems">Avisos já em português.</param>
/// <param name="Line">Ele e as formas anteriores que o destino tem.</param>
/// <param name="Learned">O que ele aprende por nível até o nível escolhido.</param>
/// <param name="EggMoves">O que a linha dele pode herdar ao nascer.</param>
/// <param name="CanHatch">O motor sabe fazer um ovo da linha dele neste jogo.</param>
/// <param name="Places">Onde um ovo pode chocar neste jogo.</param>
public sealed record AdaptPlan(MonView Mon, IReadOnlyList<string> Problems, AdaptWish Wish, IReadOnlyList<(int Id, string Name)> Line,
    IReadOnlyList<AdaptMove> Learned, IReadOnlyList<AdaptMove> Others, IReadOnlyList<(int Id, string Name)> Abilities, string? Item,
    IReadOnlyList<AdaptMove> EggMoves, bool CanHatch, IReadOnlyList<NamedChoice> Places, EntityDetail Detail);

/// <param name="First">Volta para a primeira forma da linha, para recomeçar a história com ele.</param>
/// <param name="Wish">Null para decidir sozinho, que é como vários vão de uma vez.</param>
public sealed record AdaptRequest(string Source, string SourceHash, IReadOnlyList<string> Items, string Target, string TargetHash, Place Start, AdaptWish? Wish = null, int? Level = null, bool First = false, bool Shape = false, bool Egg = false, bool KeepEvs = false, bool Legal = false);

/// <summary>
/// Leva um Pokémon a um jogo que não o aceita como ele é, com golpes, habilidade e nível que o jogo tem.
/// É sempre uma cópia: o original, com tudo o que tinha, continua onde estava.
/// </summary>
public sealed partial class Mover
{
    private const int Tackle = 33;

    /// <summary>Um Pokémon de origem com tudo o que a adaptação precisa saber dele.</summary>
    private sealed record Original(Traveler Traveler, EntityDetail Detail, MonView View, string? ItemName, Past? Past = null);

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
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (request.Legal) foreach (var place in landed) Fix(session, place, clock);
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

    /// <summary>Monta numa vaga livre um Pokémon que não veio de save nenhum, do jeito que o jogo aceitar.</summary>
    internal Action<ISaveEngineSession, Place> Bring(byte[] data, string format)
    {
        var original = catalog.WithEngine(engine =>
        {
            using var session = engine.OpenEntitySession(data, null, format) ?? throw new RefusedException("Esse Pokémon não pôde ser lido.");
            return Describe(session, new(0, 0), data, format, 0);
        });
        return (session, place) => Build(session, place, original, Plan(session, original, null, new("", "", [], "", "", place)).Wish);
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
            : Read(Load(request.Source, request.SourceHash, copying: true), session => request.Items.Select(i =>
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
        if (session.Generation < 3)
        {
            // O Game Boy usa outra escala de IVs e outro tipo de esforço, e não tinha natureza: ela sai dos IVs, para ser sempre a mesma.
            detail = detail with { IVs = [.. detail.IVs.Select(v => v * 2 + 1)], EVs = [0, 0, 0, 0, 0, 0], Nature = (detail.IVs.Sum() + detail.Level) % 25 };
        }
        return new(new(data, format, detail.SpeciesName, detail.Species, from), detail, view, view.Item, PastOf(session, place, detail, data));
    }

    private static AdaptPlan Plan(ISaveEngineSession target, Original original, int? species, AdaptRequest request)
    {
        var (detail, name) = (original.Detail, original.Traveler.Name);
        if (detail.Species <= 0) throw new RefusedException($"O app não sabe qual Pokémon é {name} fora da romhack dele.");
        var line = Family.Line(detail.Species).Where(s => Exists(target, s)).Select(s => (s, Collection.SpeciesName(s))).ToList();
        if (line.Count == 0) throw new RefusedException($"{name} não existe no jogo de destino, nem as formas anteriores dele.");
        var chosen = species ?? (request.First || request.Egg ? line[^1].s : line.Any(l => l.s == detail.Species) ? detail.Species : line[0].s);
        if (line.All(l => l.s != chosen)) throw new RefusedException("Essa espécie não faz parte da linha dele neste jogo.");
        var at = request.Level ?? (request.Egg ? EggService.HatchLevel(target) : detail.Level);
        if (at is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");

        var moveNames = GameInfo.GetStrings("en").movelist;
        var learned = Learned(target, chosen, at);
        int[] had = [detail.Move1, detail.Move2, detail.Move3, detail.Move4];
        // Mais fraco ou em outra forma, ele recomeça com os golpes do nível; senão, fica com os que o jogo tem.
        var restarts = request.First || request.Egg || at < detail.Level || chosen != detail.Species;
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
            if (original.View.Ability.Length == 0) problems.Add("O Game Boy não tinha natureza nem habilidade. O app escolheu, e você pode trocar abaixo.");
            else problems.Add($"Neste jogo, {Collection.SpeciesName(chosen)} não pode ter a habilidade {original.View.Ability}.");
        var item = original.ItemName is { } held && ItemId(target, held) > 0 ? held : null;
        if (original.ItemName is not null && item is null) problems.Add($"O item {original.ItemName} não existe neste jogo e fica para trás.");
        if (detail.Form != 0) problems.Add("Ele tem uma forma especial, que pode não passar.");

        var inherited = Inherited(target, chosen).Where(m => learned.All(l => l.Id != m)).Select(m => new AdaptMove(m, moveNames[m], null)).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        var hatches = CanHatch(target, chosen);
        if (request.Egg && !hatches) throw new RefusedException($"Neste jogo o app não sabe fazer {name} nascer de um ovo.");
        return new(original.View, problems, new(chosen, at, moves, ability, item is not null, request.KeepEvs, Egg: request.Egg), line, learned,
            [.. Enumerable.Range(1, moveNames.Length - 1).Where(m => target.StoresMove(m) && moveNames[m].Length > 0 && learned.All(l => l.Id != m) && inherited.All(l => l.Id != m))
                .Select(m => new AdaptMove(m, moveNames[m], null)).OrderBy(m => m.Name, StringComparer.Ordinal)], abilities, item, inherited, hatches, hatches ? EggService.GetHatchLocations(target) : [], detail);
    }

    private static void Build(ISaveEngineSession session, Place place, Original original, AdaptWish wish)
    {
        var (own, traveler) = (original.Detail, original.Traveler);
        var detail = own with { Nature = wish.Nature ?? own.Nature, IVs = wish.IVs ?? own.IVs, IsShiny = wish.Shiny ?? own.IsShiny };
        var caps = session.GetTrainingCaps();
        if (wish.Nature is < 0 or > 24) throw new RefusedException("Essa natureza não existe.");
        if (wish.IVs is { } ivs && (ivs.Count != 6 || ivs.Any(v => v < 0 || v > caps.IvMax))) throw new RefusedException($"Cada IV vai de 0 a {caps.IvMax}.");
        if (wish.EVs is { } asked && (asked.Count != 6 || asked.Any(v => v < 0 || v > caps.EvMax) || asked.Sum() > Editor.MaxEvTotal))
            throw new RefusedException($"Cada EV vai de 0 a {caps.EvMax}, e a soma vai até {Editor.MaxEvTotal}.");
        if (wish.Level is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        if (!Family.Line(detail.Species).Contains(wish.Species) || !Exists(session, wish.Species)) throw new RefusedException("Essa espécie não faz parte da linha dele neste jogo.");
        var moves = wish.Moves.Where(m => m > 0).ToList();
        if (wish.Moves.Count > 4 || moves.Count == 0 || moves.Distinct().Count() != moves.Count || moves.Any(m => !session.StoresMove(m)))
            throw new RefusedException("Escolha de 1 a 4 golpes diferentes que este jogo tenha.");
        if (wish.Ability is { } wanted && !session.GetAbilityChoices(wish.Species, 0).Contains(wanted)) throw new RefusedException("Ele não pode ter essa habilidade neste jogo.");
        while (moves.Count < 4) moves.Add(0);
        var item = wish.KeepItem && original.ItemName is { } held ? ItemId(session, held) : 0;
        IReadOnlyList<int> evs = wish.KeepEvs ? detail.EVs : wish.EVs ?? [0, 0, 0, 0, 0, 0];
        var edit = new EntityEdit(Level: wish.Level, Ability: wish.Ability, HeldItem: item, Move1: moves[0], Move2: moves[1], Move3: moves[2], Move4: moves[3], EVs: evs);
        // O nome da espécie não é apelido, e em outra forma ele muda junto.
        var nickname = detail.Nickname.Length == 0 || IsOwnName(detail) ? null : detail.Nickname;

        if (Imports(session, place, traveler))
        {
            session.ApplyEdit(place.Box, place.Slot, edit with { Species = wish.Species != detail.Species ? wish.Species : null, Nature = wish.Nature, IVs = wish.IVs });
            // As romhacks guardam o nome da espécie como apelido, e ele não muda sozinho.
            if (nickname is null && session.ReadEntity(place.Box, place.Slot).Nickname is var kept && !Collection.SameName(kept, Collection.SpeciesName(wish.Species)))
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
                // Os jogos originais recusam o formato mais novo: neles, ele já é montado no formato do jogo.
                var (data, format) = IsOriginal(session) ? (Native(session, whole, detail, original.Past?.Owner), NativeFormat(session)) : (Intermediate(session, whole, detail, original.Past?.Owner), "PK9");
                if (!session.ImportSlot(place.Box, place.Slot, data, format))
                    throw new RefusedException($"O motor não consegue pôr {traveler.Name} neste jogo.");
                session.ApplyEdit(place.Box, place.Slot, edit);
            }
        }

        // Shiny sai do número interno e do ID do treinador: a conversão pode acertar a conta por acaso.
        if (session.ReadEntity(place.Box, place.Slot).IsShiny != detail.IsShiny) session.ApplyEdit(place.Box, place.Slot, new(IsShiny: detail.IsShiny));

        if (wish.Egg) Hatch(session, place, original, wish, edit, nickname);
        GiveOrigin(session, place, original.Past, own: !wish.Egg);

        // O motor pula em silêncio alguns campos que o jogo não guarda: conferir é a única prova.
        var now = session.ReadEntity(place.Box, place.Slot);
        int[] got = [now.Move1, now.Move2, now.Move3, now.Move4];
        if (now.Species != wish.Species || now.Level != wish.Level || !got.Where(m => m > 0).Order().SequenceEqual(moves.Where(m => m > 0).Order())
            || now.IsShiny != detail.IsShiny || (wish.Nature is { } nature && now.Nature != nature) || (wish.IVs is not null && !now.IVs.SequenceEqual(wish.IVs)) || (wish.Ability is { } ability && now.Ability != ability))
            throw new RefusedException($"O jogo não guardou {traveler.Name} como pedido. Nada foi gravado.");
    }

    /// <summary>Troca o Pokémon da vaga por um que nasceu de um ovo no jogo, com a mesma natureza, os mesmos IVs e o mesmo shiny.</summary>
    private static void Hatch(ISaveEngineSession session, Place place, Original original, AdaptWish wish, EntityEdit edit, string? nickname)
    {
        var name = original.Traveler.Name;
        var before = session.ReadEntity(place.Box, place.Slot);
        if (!CanHatch(session, wish.Species)) throw new RefusedException($"Neste jogo o app não sabe fazer {name} nascer de um ovo.");
        var egg = EggService.MakeEgg(session, place.Box, place.Slot);
        if (!egg.Success || !EggService.Hatch(session, place.Box, place.Slot).Success) throw new RefusedException($"Neste jogo o app não sabe fazer {name} nascer de um ovo.");
        if (wish.HatchedAt is { } at)
        {
            if (EggService.GetHatchLocations(session).All(l => l.Id != at)) throw new RefusedException("Um ovo não choca nesse lugar neste jogo.");
            session.ApplyMetEdit(place.Box, place.Slot, new(MetLocation: at));
        }
        var born = session.ReadEntity(place.Box, place.Slot);
        session.ApplyEdit(place.Box, place.Slot, edit with
        {
            Species = wish.Species != born.Species ? wish.Species : null, Nickname = nickname,
            Nature = born.Nature != before.Nature ? before.Nature : null, IVs = born.IVs.SequenceEqual(before.IVs) ? null : before.IVs,
        });
        if (session.ReadEntity(place.Box, place.Slot).IsShiny != before.IsShiny) session.ApplyEdit(place.Box, place.Slot, new(IsShiny: before.IsShiny));
        var now = session.ReadEntity(place.Box, place.Slot);
        if (now.Nature != before.Nature || !now.IVs.SequenceEqual(before.IVs)) throw new RefusedException($"O jogo não guardou {name} como pedido. Nada foi gravado.");
    }

    /// <summary>
    /// O Pokémon da vaga passa a ter nascido de um ovo neste jogo, com o mesmo treinador, natureza, IVs, shiny, sexo, item e apelido.
    /// Falso, sem mudar nada, para lendários e outros que não nascem de ovo.
    /// </summary>
    internal static bool BornHere(ISaveEngineSession session, Place place, EntityEdit moves)
    {
        var (box, slot) = place;
        var was = session.ReadEntity(box, slot);
        if (!CanHatch(session, was.Species))
        {
            // Nas romhacks não há ovo para montar, mas a expansion marca quem nasceu de ovo com o nível 0 de encontro.
            if (IsOriginal(session) || !Breeding.CanHatchAsEgg((ushort)Family.First(was.Species))) return false;
            try { session.ApplyMetEdit(box, slot, new(MetLevel: 0)); return session.GetMetInfo(box, slot).MetLevel == 0; }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException) { return false; }
        }
        var met = session.GetMetInfo(box, slot);
        if (!EggService.MakeEgg(session, box, slot).Success) return false;
        if (!EggService.Hatch(session, box, slot).Success) throw new RefusedException($"Neste jogo o app não sabe fazer {was.SpeciesName} nascer de um ovo.");
        session.ApplyMetEdit(box, slot, new(TID: met.TID, SID: met.SID, Language: met.Language));
        var born = session.ReadEntity(box, slot);
        session.ApplyEdit(box, slot, moves with
        {
            Species = was.Species != born.Species ? was.Species : null, Nickname = IsOwnName(was) ? null : was.Nickname, OriginalTrainer = was.OriginalTrainer,
            HeldItem = was.HeldItem, Nature = born.Nature != was.Nature ? was.Nature : null, IVs = was.IVs, IsShiny = was.IsShiny, Gender = was.Gender is 0 or 1 && born.Gender != was.Gender ? was.Gender : null,
        });
        var now = session.ReadEntity(box, slot);
        if (now.IsShiny != was.IsShiny) session.ApplyEdit(box, slot, new(IsShiny: was.IsShiny));
        // O ovo recebe o nome na língua do save, que pode não ser a do Pokémon.
        if (IsOwnName(was) && SpeciesName.GetSpeciesNameGeneration((ushort)was.Species, met.Language, (byte)session.Generation) is { Length: > 0 } name && session.ReadEntity(box, slot).Nickname != name)
            session.ApplyEdit(box, slot, new(Nickname: name));
        now = session.ReadEntity(box, slot);
        if (now.Gender != was.Gender || now.OriginalTrainer != was.OriginalTrainer || session.GetMetInfo(box, slot) is var kept && (kept.TID != met.TID || kept.SID != met.SID))
            throw new RefusedException($"O jogo não guardou {was.SpeciesName} como pedido. Nada foi gravado.");
        return true;
    }

    /// <summary>O mesmo, com o nível, os golpes, a habilidade e os EVs que ele já tem.</summary>
    internal static bool BornHere(ISaveEngineSession session, Place place)
    {
        var mon = session.ReadEntity(place.Box, place.Slot);
        return IsOriginal(session) && mon.Level >= EggService.HatchLevel(session)
            && BornHere(session, place, new(Level: mon.Level, Ability: mon.Ability, Friendship: mon.Friendship, Move1: mon.Move1, Move2: mon.Move2, Move3: mon.Move3, Move4: mon.Move4, EVs: mon.EVs));
    }

    private static bool CanHatch(ISaveEngineSession session, int species) => EggService.IsSupported(session) && Breeding.CanHatchAsEgg((ushort)Family.First(species));

    /// <summary>Os golpes que a linha dele herda, no jogo mais parecido que conhece a espécie.</summary>
    private static IReadOnlyList<int> Inherited(ISaveEngineSession session, int species)
    {
        var first = (ushort)Family.First(species);
        foreach (var version in Versions(session))
        {
            try
            {
                List<int> moves = [.. GameData.GetLearnSource(version).GetEggMoves(first, 0).ToArray().Select(m => (int)m).Where(m => m > 0 && session.StoresMove(m)).Distinct()];
                if (moves.Count > 0) return moves;
            }
            catch (Exception) { } // Essa versão não conhece a espécie.
        }
        return [];
    }

    /// <summary>
    /// Os golpes de ovo da linha dele, separados pelo que a análise diz deste exemplar. Um que veio do GBA pelo Pal Park perde a origem e pode
    /// ter nascido de ovo lá; já um golpe de ovo que só existe no DS pede um que nasceu no DS.
    /// </summary>
    /// <remarks>Troca os golpes na própria sessão, que não deve ser usada depois.</remarks>
    public static (List<AdaptMove> Legal, List<AdaptMove> Other) EggMoves(ISaveEngineSession session, Place place)
    {
        var mon = session.ReadEntity(place.Box, place.Slot);
        var (first, names) = ((ushort)Family.First(mon.Species), GameInfo.GetStrings("en").movelist);
        HashSet<int> all = [];
        foreach (var version in Versions(session))
        {
            try { foreach (var move in GameData.GetLearnSource(version).GetEggMoves(first, 0)) if (session.StoresMove(move)) all.Add(move); }
            catch (Exception) { } // Essa versão não conhece a espécie.
        }
        var moves = all.Where(m => m > 0).Select(m => new AdaptMove(m, names[m], null)).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        if (!IsOriginal(session)) return ([], moves);
        var legality = new LegalityService();
        bool Allowed(int move)
        {
            try
            {
                session.ApplyEdit(place.Box, place.Slot, new(Move1: move, Move2: 0, Move3: 0, Move4: 0));
                return legality.Analyze(session, place.Box, place.Slot) is var report && (report.Valid || !report.Lines.Any(l => l.StartsWith("Invalid", StringComparison.Ordinal) && l.Contains("Move", StringComparison.Ordinal)
                    || l.Contains("Unable to match", StringComparison.Ordinal)));
            }
            catch (Exception) { return false; }
        }
        var allowed = moves.Where(m => Allowed(m.Id)).ToList();
        return (allowed, [.. moves.Except(allowed)]);
    }

    private static GameVersion[] Versions(ISaveEngineSession session) => !IsOriginal(session) ? session.MaxSpeciesId <= 493 ? Gen4 : Latest : session.Generation switch { 3 => Gen3, 4 => Gen4, _ => Gen5 };

    /// <summary>O nome da espécie em qualquer língua: um Ekans japonês se chama アーボ sem ter apelido.</summary>
    private static bool IsOwnName(EntityDetail mon) => Collection.SameName(mon.Nickname, mon.SpeciesName) || Enumerable.Range(1, 10).Where(l => l != 6)
        .Any(l => SpeciesName.GetSpeciesName((ushort)mon.Species, l).Equals(mon.Nickname, StringComparison.OrdinalIgnoreCase));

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

    /// <summary>O treinador que ele já tinha; sem saber qual, o deste jogo.</summary>
    private static Keeper OwnerOr(ISaveEngineSession session, Keeper? owner) =>
        owner ?? (session.GetTrainer() is var here ? new(here.Name, here.TID, here.SID, here.Gender) : null!);

    /// <summary>O Pokémon já adaptado no formato mais novo, que as outras romhacks sabem ler.</summary>
    private static byte[] Intermediate(ISaveEngineSession session, EntityEdit whole, EntityDetail detail, Keeper? owner)
    {
        var trainer = OwnerOr(session, owner);
        var mon = new PK9
        {
            Species = (ushort)whole.Species!.Value, PID = (uint)Random.Shared.NextInt64(1, uint.MaxValue), Nature = (Nature)detail.Nature, StatAlignment = (Nature)detail.Nature,
            Gender = (byte)detail.Gender, TID16 = (ushort)trainer.Tid, SID16 = (ushort)trainer.Sid, OriginalTrainerName = trainer.Name, OriginalTrainerGender = (byte)(trainer.Gender ?? 0),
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
        return Decrypted(mon);
    }

    /// <summary>
    /// O Pokémon já adaptado no formato do próprio jogo original. É o caminho de quem evoluiu além da geração dele,
    /// como um Sylveon que volta a Eevee: os bytes de origem não abrem lá.
    /// </summary>
    private static byte[] Native(ISaveEngineSession session, EntityEdit whole, EntityDetail detail, Keeper? owner)
    {
        var trainer = OwnerOr(session, owner);
        var (tid, sid, species) = ((ushort)trainer.Tid, (ushort)trainer.Sid, (ushort)whole.Species!.Value);
        PKM mon = session.Generation switch
        {
            3 => new PK3 { Version = GameVersion.E, MetLocation = Locations.LinkTrade3NPC },
            4 => new PK4 { Version = GameVersion.Pt, MetLocation = Locations.LinkTrade4 },
            _ => new PK5 { Version = GameVersion.B2, MetLocation = Locations.LinkTrade5 },
        };
        (mon.Species, mon.TID16, mon.SID16, mon.OriginalTrainerName, mon.OriginalTrainerGender) = (species, tid, sid, trainer.Name, (byte)(trainer.Gender ?? 0));
        (mon.Language, mon.Ball, mon.OriginalTrainerFriendship) = ((int)LanguageID.English, 4, 70);
        if (mon.Generation > 3) mon.MetDate = DateOnly.FromDateTime(DateTime.UtcNow);
        var ratio = mon.PersonalInfo;
        var second = whole.Ability is { } ability && ratio.AbilityCount > 1 && ratio.GetIndexOfAbility(ability) == 1;
        // No GBA e no DS, gênero, habilidade, natureza e shiny saem todos do mesmo número.
        bool Fits(uint pid) => (int)(pid % 25) == detail.Nature && (pid & 1) == (second ? 1u : 0u) && (ratio.IsDualGender is false || detail.Gender is not (0 or 1) || EntityGender.GetFromPIDAndRatio(pid, ratio.Gender) == detail.Gender);
        uint pid;
        do
        {
            var low = (uint)Random.Shared.Next(0x10000);
            var high = detail.IsShiny ? low ^ tid ^ sid ^ (uint)Random.Shared.Next(8) : (uint)Random.Shared.Next(0x10000);
            pid = (high << 16) | low;
        }
        while (!Fits(pid) || ((pid >> 16 ^ pid & 0xFFFF ^ tid ^ sid) < 8) != detail.IsShiny);
        mon.PID = pid;
        if (mon is PK5 five) five.Nature = (Nature)detail.Nature;
        mon.Gender = mon.GetSaneGender();
        mon.CurrentLevel = mon.MetLevel = (byte)whole.Level!.Value;
        mon.RefreshAbility(second ? 1 : 0);
        mon.SetMoves([(ushort)whole.Move1!.Value, (ushort)whole.Move2!.Value, (ushort)whole.Move3!.Value, (ushort)whole.Move4!.Value]);
        // O PKHeX põe a velocidade antes dos especiais.
        mon.SetIVs([whole.IVs![0], whole.IVs[1], whole.IVs[2], whole.IVs[5], whole.IVs[3], whole.IVs[4]]);
        if (whole.Nickname is { } nickname) (mon.IsNicknamed, mon.Nickname) = (true, nickname);
        else mon.ClearNickname();
        mon.ResetPartyStats();
        mon.RefreshChecksum();
        return Decrypted(mon);
    }

    public static byte[] Decrypted(PKM mon)
    {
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

    public static bool Exists(ISaveEngineSession session, int species)
    {
        if (species > session.MaxSpeciesId && IsOriginal(session)) return false;
        // Nas romhacks, só a tabela de atributos delas diz se a espécie está lá.
        try { return session.GetBaseStats(species) is { } stats && stats.Hp > 0; }
        catch (Exception) { return false; }
    }

    /// <summary>Os golpes de TM e de tutor que a espécie aprende nos jogos mais parecidos que a conhecem.</summary>
    internal static (HashSet<int> Machines, HashSet<int> Tutors) Taught(ISaveEngineSession session, int species)
    {
        HashSet<int> Of(MoveSourceType kind)
        {
            HashSet<int> moves = [];
            foreach (var version in Versions(session))
            {
                try
                {
                    var pk = EntityBlank.GetBlank(version.Context);
                    (pk.Species, pk.CurrentLevel) = ((ushort)species, 100);
                    var flags = new bool[GameInfo.GetStrings("en").movelist.Length];
                    GameData.GetLearnSource(version).GetAllMoves(flags, pk, new EvoCriteria { Species = pk.Species, LevelMax = 100, LevelMin = 1 }, kind);
                    for (var move = 1; move < flags.Length; move++) if (flags[move] && session.StoresMove(move)) moves.Add(move);
                }
                catch (Exception) { } // Essa versão não conhece a espécie.
            }
            return moves;
        }
        return (Of(MoveSourceType.AllMachines), Of(MoveSourceType.AllTutors));
    }

    internal static List<AdaptMove> Learned(ISaveEngineSession session, int species, int level)
    {
        var names = GameInfo.GetStrings("en").movelist;
        foreach (var version in Versions(session))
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
