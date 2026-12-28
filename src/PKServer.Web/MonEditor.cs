using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Tudo que o formulário de edição manda de um Pokémon. Null deixa como está.</summary>
/// <param name="Edit">Os campos principais. Os iguais aos de agora são ignorados.</param>
public sealed record MonForm(EntityEdit Edit, int? Form = null, IReadOnlyList<int>? PPUps = null, PokerusStatus? Pokerus = null, MetEdit? Met = null,
    CosmeticEdit? Looks = null, IReadOnlyDictionary<string, int>? Ribbons = null, bool AllRibbons = false);

/// <summary>Edita um Pokémon em uma sessão aberta e confere se o jogo guardou exatamente o pedido.</summary>
public static class MonEditor
{
    public static void Apply(ISaveEngineSession session, Place place, MonForm form, bool acceptIllegal)
    {
        var (box, slot) = place;
        var before = Editor.Occupied(session, place);
        if (session.Snapshot.Slots.Any(s => s.Box == box && s.Slot == slot && s.IsEgg)) throw new RefusedException("O app não edita ovos. Choque o ovo primeiro.");
        var edit = OnlyChanges(form.Edit, before);
        Check(session, place, before, edit);

        var judge = session is SaveEngineSession && session.SupportsLegalityAnalysis ? new LegalityService() : null;
        var wasLegal = judge?.Analyze(session, box, slot).Valid == true;

        // Um Pokémon sem apelido leva o nome da espécie nova. No motor, só os jogos originais fazem isso sozinhos.
        var plain = before.Nickname.Equals(before.SpeciesName, StringComparison.OrdinalIgnoreCase);
        if (edit is { Species: { } species, Nickname: null } && plain && !Mover.IsOriginal(session)) edit = edit with { Nickname = Collection.SpeciesName(species) };
        // Cada espécie tem sua curva de experiência: sem isto, a troca mudaria o nível.
        if (edit is { Species: not null, Level: null }) edit = edit with { Level = before.Level };
        session.ApplyEdit(box, slot, edit);
        if (form.Form is { } wantedForm && wantedForm != before.Form && MonFieldService.IsSupported(session)) MonFieldService.SetForm(session, box, slot, wantedForm);
        // Trocar golpes zera os PP Ups: eles entram depois.
        if (form.PPUps is { Count: 4 } ups)
        {
            if (ups.Any(u => u is < 0 or > 3)) throw new RefusedException("Os PP Ups vão de 0 a 3.");
            var moves = session.GetMoveDetails(box, slot).Moves;
            if (moves.Where((m, i) => m.Move != 0 && m.PPUps != ups[i]).Any())
            {
                session.ApplyMoveDetails(box, slot, new(PPUps: [.. moves.Select((m, i) => m.Move == 0 ? 0 : ups[i])]));
                session.ApplyMoveDetails(box, slot, new(PP: [.. session.GetMoveDetails(box, slot).Moves.Select(m => m.MaxPP)]));
            }
        }
        if (form.Pokerus is { } virus && session.GetPokerus(box, slot) is { Supported: true } now && now.Status != virus) session.SetPokerus(box, slot, virus);
        if (form.Met is { } met && OnlyChanges(met, session.GetMetInfo(box, slot)) is var origin && origin != new MetEdit()) {
            session.ApplyMetEdit(box, slot, origin);
            // Shiny depende do ID do treinador.
            if (session.ReadEntity(box, slot).IsShiny != (edit.IsShiny ?? before.IsShiny)) session.ApplyEdit(box, slot, new(IsShiny: edit.IsShiny ?? before.IsShiny));
        }
        if (form.Looks is { } looks) session.ApplyCosmeticEdit(box, slot, looks);
        if (form.Ribbons is { } ribbons)
            foreach (var ribbon in session.GetRibbons(box, slot).Where(r => !r.IsReadOnly && r.Value != ribbons.GetValueOrDefault(r.Id))) session.SetRibbon(box, slot, ribbon.Id, ribbons.GetValueOrDefault(ribbon.Id));
        if (form.AllRibbons) session.AwardAllObtainableRibbons(box, slot);

        Confirm(session, place, before, edit);
        if (judge is null || !wasLegal || acceptIllegal) return;
        var report = judge.Analyze(session, box, slot);
        if (!report.Valid)
            throw new RefusedException($"Com essa mudança, {before.SpeciesName} deixa de ser legal. Nada foi gravado. Para gravar assim mesmo, marque a opção no formulário. ({string.Join(" ", report.Lines.Take(3))})");
    }

    /// <summary>Um campo que volta igual ao de agora não é um pedido: mandá-lo ao motor poderia sortear outro número interno.</summary>
    private static EntityEdit OnlyChanges(EntityEdit e, EntityDetail d) => new(
        e.Species == d.Species ? null : e.Species, e.Nickname is null || e.Nickname.Trim() == d.Nickname ? null : e.Nickname.Trim(), e.Level == d.Level ? null : e.Level,
        e.Nature == d.Nature ? null : e.Nature, e.Ability == d.Ability ? null : e.Ability, e.HeldItem == d.HeldItem ? null : e.HeldItem,
        e.Move1 == d.Move1 ? null : e.Move1, e.Move2 == d.Move2 ? null : e.Move2, e.Move3 == d.Move3 ? null : e.Move3, e.Move4 == d.Move4 ? null : e.Move4,
        e.IVs is null || e.IVs.SequenceEqual(d.IVs) ? null : e.IVs, e.EVs is null || e.EVs.SequenceEqual(d.EVs) ? null : e.EVs, e.IsShiny == d.IsShiny ? null : e.IsShiny,
        e.Ball == d.Ball ? null : e.Ball, e.OriginalTrainer is null || e.OriginalTrainer.Trim() == d.OriginalTrainer ? null : e.OriginalTrainer.Trim(),
        e.Gender == d.Gender ? null : e.Gender, e.Friendship == d.Friendship ? null : e.Friendship);

    private static MetEdit OnlyChanges(MetEdit e, MetInfo m)
    {
        if (e.TID is < 0 or > 65535 || e.SID is < 0 or > 65535) throw new RefusedException("Cada ID vai de 0 a 65535.");
        if (e.MetLevel is < 0 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        return new(e.MetLocation == m.MetLocation ? null : e.MetLocation, e.MetLevel == m.MetLevel ? null : e.MetLevel, string.IsNullOrEmpty(e.MetDate) || e.MetDate == m.MetDate ? null : e.MetDate,
            Version: e.Version == m.Version ? null : e.Version, Language: e.Language == m.Language ? null : e.Language, Fateful: e.Fateful == m.Fateful ? null : e.Fateful,
            TID: e.TID == m.TID ? null : e.TID, SID: e.SID == m.SID ? null : e.SID);
    }

    private static void Check(ISaveEngineSession session, Place place, EntityDetail before, EntityEdit edit)
    {
        var limits = session.GetTrainingCaps();
        if (edit.Species is { } species && !Mover.Exists(session, species)) throw new RefusedException("Este jogo não tem essa espécie.");
        if (edit.Level is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        if (edit.Nature is < 0 or > 24) throw new RefusedException("Essa natureza não existe.");
        if (edit.IVs is { } ivs && (ivs.Count != 6 || ivs.Any(v => v < 0 || v > limits.IvMax))) throw new RefusedException($"Cada IV vai de 0 a {limits.IvMax}.");
        if (edit.EVs is { } evs && (evs.Count != 6 || evs.Any(v => v < 0 || v > limits.EvMax) || evs.Sum() > Editor.MaxEvTotal))
            throw new RefusedException($"Cada EV vai de 0 a {limits.EvMax}, e a soma vai até {Editor.MaxEvTotal}.");
        if (edit.Friendship is < 0 or > 255) throw new RefusedException("A amizade vai de 0 a 255.");
        if (edit.Nickname is { } nickname && nickname.Length is 0 or > 12) throw new RefusedException("O apelido tem de 1 a 12 letras.");
        if (edit.OriginalTrainer is { } trainer && trainer.Length is 0 or > 7) throw new RefusedException("O nome do treinador tem de 1 a 7 letras.");
        int?[] asked = [edit.Move1, edit.Move2, edit.Move3, edit.Move4];
        if (asked.Any(m => m is { } id && !session.StoresMove(id))) throw new RefusedException("Este jogo não tem um dos golpes escolhidos.");
        int[] had = [before.Move1, before.Move2, before.Move3, before.Move4];
        var moves = asked.Select((m, i) => m ?? had[i]).ToList();
        if (asked.Any(m => m is not null))
        {
            // Um golpe só da romhack não tem número: ele conta como golpe.
            if (moves.All(m => m == 0) && before.MoveNames?.Any(n => !string.IsNullOrEmpty(n)) != true) throw new RefusedException("O Pokémon precisa de pelo menos um golpe.");
            if (moves.Where(m => m > 0).GroupBy(m => m).Any(g => g.Count() > 1)) throw new RefusedException("O mesmo golpe foi escolhido duas vezes.");
        }
        if (edit.HeldItem is { } item && (Editor.IsMail(session, item) || Editor.IsMail(session, before.HeldItem)))
            throw new RefusedException("O app não põe nem tira cartas (Mail): elas ficam em outra parte do save.");
    }

    /// <summary>O motor pula em silêncio o que o jogo não guarda, e no GBA vários campos saem do mesmo número.</summary>
    private static void Confirm(ISaveEngineSession session, Place place, EntityDetail before, EntityEdit edit)
    {
        var now = session.ReadEntity(place.Box, place.Slot);
        List<string> missed = [];
        void Same(string what, bool kept) { if (!kept) missed.Add(what); }
        Same("espécie", now.Species == (edit.Species ?? before.Species));
        Same("nível", now.Level == (edit.Level ?? before.Level));
        Same("natureza", now.Nature == (edit.Nature ?? before.Nature));
        Same("shiny", now.IsShiny == (edit.IsShiny ?? before.IsShiny));
        if (edit.Ability is { } ability) Same("habilidade", now.Ability == ability);
        if (edit.Gender is { } gender) Same("sexo", now.Gender == gender);
        else if (edit.Species is null) Same("sexo", now.Gender == before.Gender);
        Same("item", now.HeldItem == (edit.HeldItem ?? before.HeldItem));
        Same("bola", now.Ball == (edit.Ball ?? before.Ball));
        Same("IVs", now.IVs.SequenceEqual(edit.IVs ?? before.IVs));
        Same("EVs", now.EVs.SequenceEqual(edit.EVs ?? before.EVs));
        if (edit.Friendship is { } friendship) Same("amizade", now.Friendship == friendship);
        if (edit.Nickname is { } nickname) Same("apelido", now.Nickname.Equals(nickname, StringComparison.OrdinalIgnoreCase));
        int?[] asked = [edit.Move1, edit.Move2, edit.Move3, edit.Move4];
        int[] had = [before.Move1, before.Move2, before.Move3, before.Move4], got = [now.Move1, now.Move2, now.Move3, now.Move4];
        // O jogo fecha os buracos entre os golpes.
        Same("golpes", asked.Select((m, i) => m ?? had[i]).Where(m => m > 0).Order().SequenceEqual(got.Where(m => m > 0).Order()));
        if (missed.Count > 4)
        {
            string J(EntityDetail d) => $"esp {d.Species} nv {d.Level} nat {d.Nature} ivs {string.Join(",", d.IVs)} evs {string.Join(",", d.EVs)} g {d.Move1},{d.Move2} {d.Nickname}";
            var slot = session.Snapshot.Slots.FirstOrDefault(x => x.Box == place.Box && x.Slot == place.Slot);
            Console.WriteLine($"DIAG {Environment.Version} {place} antes {J(before)} | agora {J(now)} | de novo {J(session.ReadEntity(place.Box, place.Slot))} | vaga {slot} | pedido {edit}");
            var copia = session.Serialize(); Console.WriteLine($"DIAG gravado {session.Validate(copia)}");
        }
        if (missed.Count > 0) throw new RefusedException($"O jogo não guarda essa combinação: {string.Join(", ", missed)}. Nada foi gravado.");
    }
}
