using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <param name="Text">Um ou mais sets do Showdown; vazio para usar os outros campos.</param>
public sealed record CreateRequest(string Save, string Hash, Place? At, bool ToBank, string Text, int Species = 0, int Level = 5, bool Shiny = false, int? Nature = null, IReadOnlyList<(int Species, int Level)>? Team = null);

/// <summary>Cria Pokémon do zero. Nos jogos originais, o Auto Legality Mod procura um que o jogo geraria.</summary>
public sealed partial class Mover
{
    private readonly LegalizerService _maker = new();

    public Operation Create(CreateRequest request)
    {
        var save = Load(request.Save, request.Hash);
        var texts = string.IsNullOrWhiteSpace(request.Text) ? [] : ShowdownTeamService.Split(request.Text);
        if (!string.IsNullOrWhiteSpace(request.Text) && texts.Count is 0 or > MaxItems) throw new RefusedException("Não entendi esse texto do Showdown.");
        List<Traveler> made = [];
        List<Place> Fill(ISaveEngineSession session)
        {
            var count = request.Team?.Count ?? Math.Max(1, texts.Count);
            var start = request.ToBank ? new Place(0, 0) : request.At ?? throw new RefusedException("Escolha a vaga de destino.");
            var places = request.ToBank || request.At is null
                ? [.. session.Snapshot.Slots.Where(s => s is { Box: >= 0, Species: null }).Select(s => new Place(s.Box, s.Slot)).Take(count)]
                : Landing(session, [.. Enumerable.Repeat(new Traveler([], null, "", 0, 0), count)], start);
            if (places.Count < count) throw new RefusedException("As caixas estão cheias.");
            for (var i = 0; i < count; i++)
            {
                Make(session, places[i], request.Team is { } team ? request with { Species = team[i].Species, Level = team[i].Level } : request, texts.Count > 0 ? texts[i] : null);
                made.AddRange(Take(session, [places[i]], leaving: false));
            }
            return places;
        }

        if (request.ToBank)
        {
            Read(save, Fill); // O save serve só de molde: a sessão é descartada.
            return ledger.Apply($"{Names(made)} criado no banco", Entries(made, $"criado para {save.Label}", request.At, false, out _));
        }
        var after = Edit(save, Fill);
        CheckLeft(after, save.Bytes, made);
        return ledger.Apply($"{Names(made)} criado: {save.Label}", [Change(save, after)]);
    }

    /// <summary>Sorteia um time com o que o jogo tem, para começar uma história nova.</summary>
    /// <param name="generation">Só Pokémon desta geração; null para todas.</param>
    public Operation Roll(CreateRequest request, int count, int? generation, bool legendaries)
    {
        if (count is < 1 or > 6) throw new RefusedException("O time tem de 1 a 6 Pokémon.");
        if (request.Level is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        var save = Load(request.Save, request.Hash);
        // Só primeiras formas: uma evolução em nível baixo não combina com o começo da história.
        var pool = Read(save, session => Enumerable.Range(1, Collection.FullDexSize).Where(s => (generation is null || Coverage.GenerationOf(s) == generation) && Exists(session, s)
            && Family.First(s) == s
            // A lista de lendários do motor não traz os paradoxos: uma primeira forma forte assim também não é de começo de jogo.
            && (legendaries || Coverage.Strength(session, s) < 570)).ToList());
        var failed = 0;
        while (true)
        {
            var team = RandomTeamPlanner.Plan(pool, new HashSet<int>(), new(count, request.Level, request.Level, !legendaries, true, true), Random.Shared);
            if (team.Count < count) throw new RefusedException("Este jogo não tem Pokémon suficientes nesse filtro.");
            // Nos jogos originais, nem toda espécie sorteada pode existir em nível baixo.
            try { return Create(request with { Team = team }); }
            catch (RefusedException refused) when (refused.Message.StartsWith("Não achei", StringComparison.Ordinal) && ++failed < 8) { }
        }
    }

    private void Make(ISaveEngineSession session, Place place, CreateRequest request, (string Text, ShowdownSet Set)? showdown)
    {
        var set = showdown?.Set;
        var (species, level) = (set?.Species ?? request.Species, set?.Level ?? request.Level);
        if (species <= 0 || !Exists(session, species)) throw new RefusedException("Este jogo não tem essa espécie.");
        if (level is < 1 or > 100) throw new RefusedException("O nível vai de 1 a 100.");
        if (IsOriginal(session))
        {
            var outcome = showdown is { } text ? _maker.GenerateFromShowdown(session, place.Box, place.Slot, text.Text)
                : _maker.Generate(session, place.Box, place.Slot, new(species, level, request.Shiny, request.Nature, null, null, null));
            if (!outcome.Success) throw new RefusedException($"Não achei uma versão legal de {Collection.SpeciesName(species)} neste jogo. ({outcome.Message})");
            return;
        }

        // As romhacks não têm análise de legalidade: monta com o que o jogo conhece.
        var moves = (set?.Moves.Select(m => (int)m).Where(m => m > 0) ?? []).Concat(Learned(session, species, level).Select(l => l.Id).Reverse()).Where(session.StoresMove).Distinct().Take(4).ToList();
        if (moves.Count == 0) moves.Add(Tackle);
        while (moves.Count < 4) moves.Add(0);
        var abilities = session.GetAbilityChoices(species, 0).Where(a => a > 0).ToList();
        int? ability = abilities.Count == 0 ? null : set is not null && abilities.Contains(set.Ability) ? set.Ability : abilities[0];
        var nature = set is { Nature: var asked } && (int)asked < 25 ? (int)asked : request.Nature ?? Random.Shared.Next(25);
        // O PKHeX põe a velocidade antes dos especiais.
        IReadOnlyList<int> Order(int[] v) => [v[0], v[1], v[2], v[4], v[5], v[3]];
        var name = Collection.SpeciesName(species);
        var detail = new EntityDetail(place.Box, place.Slot, false, species, name, 0, set?.Nickname is { Length: > 0 } nick ? nick : name, level, nature, ability ?? 0, 0, 0, 0, 0, 0,
            set is null ? [31, 31, 31, 31, 31, 31] : Order(set.IVs), set is null ? [0, 0, 0, 0, 0, 0] : Order(set.EVs), set?.Shiny ?? request.Shiny, 4, session.GetTrainer().Name);
        var item = set is { HeldItem: > 0 } && GameInfo.GetStrings("en").itemlist.ElementAtOrDefault(set.HeldItem) is { Length: > 0 } held ? held : null;
        Build(session, place, new(new([], null, name, species, 0), detail, null!, item), new(species, level, moves, ability, item is not null, true));
    }
}
