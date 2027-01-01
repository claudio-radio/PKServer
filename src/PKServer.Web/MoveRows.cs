using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>As seções da lista, na ordem em que aparecem.</summary>
public enum MoveGroup { Egg, Level, Machine, Tutor, Special, Other }

/// <summary>Um golpe na lista de escolha. Força 0: não tem, ou varia. Precisão 0: não erra. <paramref name="How"/> nulo: ele não aprende, pelo que o app sabe.</summary>
public sealed record MoveRow(int Id, string Name, int Type, MoveCategory Category, int Power, int Accuracy, int PP, string? How, MoveGroup Group, int Rank)
{
    public string TypeName => Collection.TypeNames.ElementAtOrDefault(Type) ?? "";
    public string CategoryName => Category switch { MoveCategory.Physical => "Físico", MoveCategory.Special => "Especial", _ => "Sem dano" };
}

public static class MoveRows
{
    /// <summary>Os golpes da lista, com tipo, força e como ele aprende. Chame antes de mexer na sessão.</summary>
    public static List<MoveRow> Of(ISaveEngineSession session, Place place, int? species, IEnumerable<(int Id, string Name)> moves, IReadOnlyList<AdaptMove> learned, IReadOnlyList<AdaptMove> eggLegal, IReadOnlyList<AdaptMove> eggOther, IReadOnlyDictionary<int, MoveChoice> facts)
    {
        var (levels, eggs, others) = (learned.ToDictionary(m => m.Id, m => m.Level), eggLegal.Select(m => m.Id).ToHashSet(), eggOther.Select(m => m.Id).ToHashSet());
        var (machines, tutors) = Mover.Taught(session, species ?? session.ReadEntity(place.Box, place.Slot).Species);
        // Nas romhacks o número do TM pode ser outro, então não aparece.
        var numbers = session is SaveEngineSession ? Numbers(session.Generation) : [];
        return [.. moves.DistinctBy(m => m.Id).Select(m =>
        {
            var choice = facts.GetValueOrDefault(m.Id);
            var (how, group, rank) = levels.TryGetValue(m.Id, out var level) ? ($"Nível {level}", MoveGroup.Level, level ?? 0)
                : eggs.Contains(m.Id) ? ("Golpe de ovo", MoveGroup.Egg, 0)
                : choice?.Learn.Kind switch
                {
                    LearnKind.Machine => Machine(m.Id),
                    LearnKind.Tutor => ("Tutor", MoveGroup.Tutor, 0),
                    LearnKind.Evolution => ("Ao evoluir", MoveGroup.Level, 0),
                    LearnKind.LevelUp => ("Por nível", MoveGroup.Level, 101),
                    LearnKind.Egg => ("Golpe de ovo", MoveGroup.Egg, 0),
                    LearnKind.Relearn or LearnKind.Special => ("Especial", MoveGroup.Special, 0),
                    _ => others.Contains(m.Id) ? (session is SaveEngineSession ? "Ovo, se nascer neste jogo" : "Golpe de ovo", MoveGroup.Egg, 1)
                        : machines.Contains(m.Id) ? Machine(m.Id)
                        : tutors.Contains(m.Id) ? ("Tutor", MoveGroup.Tutor, 0) : ((string?)null, MoveGroup.Other, 0),
                };
            var fact = DexFacts.Move(m.Id);
            var (power, accuracy) = session is SaveEngineSession && Old(session.Generation).TryGetValue(m.Id, out var old) ? old : (fact?.Power ?? 0, fact?.Accuracy ?? 0);
            return new MoveRow(m.Id, m.Name, choice?.Type ?? fact?.Type ?? 0, choice?.Category ?? fact?.Category ?? MoveCategory.Status, power, accuracy, choice?.PP ?? 0, how, group, (int)group * 1000 + rank);
        }).OrderBy(r => r.Rank).ThenBy(r => r.Name, StringComparer.Ordinal)];

        (string?, MoveGroup, int) Machine(int move) => numbers.TryGetValue(move, out var machine)
            ? (machine, MoveGroup.Machine, (machine[0] == 'H' ? 200 : 0) + int.Parse(machine[2..])) : ("TM", MoveGroup.Machine, 500);
    }

    /// <summary>"TM24" ou "HM03" de cada golpe, nos jogos originais. Um TM de outra geração fica sem número.</summary>
    private static Dictionary<int, string> Numbers(int generation)
    {
        Dictionary<int, string> numbers = [];
        void Add(string kind, ReadOnlySpan<ushort> moves) { for (var i = 0; i < moves.Length; i++) numbers.TryAdd(moves[i], $"{kind}{i + 1:00}"); }
        if (generation == 3) { Add("TM", PersonalInfo3.MachineMovesTechnical); Add("HM", PersonalInfo3.MachineMovesHidden); }
        if (generation == 4) { Add("TM", PersonalInfo4.MachineMovesTechnical); Add("HM", PersonalInfo4.MachineMovesHiddenDPPt); Add("HM", PersonalInfo4.MachineMovesHiddenHGSS); }
        // Na geração 5, a lista traz os 95 TMs e depois os 6 HMs.
        if (generation == 5) { Add("TM", PersonalInfo5BW.MachineMoves[..95]); Add("HM", PersonalInfo5BW.MachineMoves[95..101]); }
        return numbers;
    }

    /// <summary>O que o motor sabe de cada golpe, só nos jogos originais. Nas romhacks valem os números de referência, os mais recentes.</summary>
    public static Dictionary<int, MoveChoice> Facts(ISaveEngineSession session, Place place, int? species)
    {
        try { return new MonInfoService().GetMoveChoices(session, place.Box, place.Slot, species).ToDictionary(m => m.Id); }
        catch (Exception) { return []; }
    }

    private static Dictionary<int, (int Power, int Accuracy)> Old(int generation) => Changed.GetValueOrDefault(generation) ?? [];

    // Número, força e precisão dos golpes que eram diferentes: a referência do motor só tem os valores mais recentes.
    // Tirado de @pkmn/dex 0.11.3, dados do Pokémon Showdown (MIT).
    private static readonly Dictionary<int, Dictionary<int, (int, int)>> Changed = new()
    {
        [3] = Parse("251 10 100,117 0 100,59 120 70,343 40 100,91 60 100,50 0 55,291 60 100,353 120 85,148 0 70,19 70 95,193 0 100,210 10 95,202 60 100,137 0 75,237 0 100,136 85 90,26 70 95,348 70 100,199 0 100,262 0 0,170 0 100,267 0 95,171 0 0,316 0 100,200 90 100,315 140 90,80 70 100,249 20 100,165 50 100,57 95 100,253 50 100,22 35 100,192 100 50,20 15 75,198 25 80,331 10 100,128 35 75,83 15 70,333 10 100,282 20 100,141 20 100,42 14 85,229 20 100,350 25 80,328 15 70,130 100 100,265 60 100,168 40 100,37 90 100,250 15 70,35 15 85,178 0 85,152 90 85,248 80 90,139 0 55,46 0 100,184 0 90,173 40 100,33 35 95,92 0 85,18 0 100,149 0 80,87 120 70,314 55 95,145 20 100,126 120 85,53 95 100,257 100 90,56 120 80,58 95 100,122 20 100,309 100 85,330 95 85,317 50 80,123 20 70,85 95 100,261 0 75,207 0 90,86 0 100,295 70 100,296 70 100"),
        [4] = Parse("251 10 100,20 15 75,198 25 80,331 10 100,448 60 100,128 35 75,178 0 85,343 40 100,152 90 85,50 0 80,353 120 85,409 60 100,364 50 100,83 15 70,210 10 95,248 80 90,202 60 100,137 0 75,136 100 90,333 10 100,26 85 95,282 20 100,387 130 100,463 120 70,80 90 100,139 0 55,229 20 100,46 0 100,350 25 80,328 15 70,184 0 90,173 40 100,389 80 100,33 35 95,37 90 100,92 0 85,253 50 100,250 15 70,18 0 100,35 15 85,372 50 100,141 20 100,42 14 85,149 0 80,265 60 100,57 95 100,168 40 100,87 120 70,358 60 100,314 55 95,396 90 0,59 120 70,145 20 100,434 140 90,406 90 100,412 80 100,126 120 85,53 95 100,441 120 70,257 100 90,237 0 100,56 120 80,58 95 100,437 140 90,122 20 100,309 100 85,330 95 85,315 140 90,408 70 100,375 0 90,317 50 80,130 100 100,123 20 70,85 95 100,22 35 100,261 0 75,464 0 80,207 0 90,86 0 100,295 70 100,296 70 100"),
        [5] = Parse("314 55 95,372 50 100,396 90 0,59 120 70,145 20 100,448 60 100,152 90 90,434 140 90,406 90 100,412 80 100,126 120 85,519 50 100,53 95 100,524 40 90,210 20 95,248 100 100,137 0 90,520 50 100,441 120 70,257 100 90,506 50 100,237 0 100,542 120 70,56 120 80,58 95 100,510 30 100,282 20 100,437 140 90,141 20 100,122 20 100,490 60 100,463 120 75,309 100 85,330 95 85,315 140 90,42 14 85,139 0 80,408 70 100,375 0 90,149 0 80,46 0 100,317 50 80,130 100 100,265 60 100,123 20 70,173 40 100,480 40 100,522 30 100,57 95 100,485 70 100,546 85 100,168 40 100,87 120 70,85 95 100,22 35 100,358 60 100,518 50 100,18 0 100,261 0 75,464 0 80,389 80 100,207 0 90,33 50 100,86 0 100,229 20 100,295 70 100,296 70 100"),
    };

    private static Dictionary<int, (int, int)> Parse(string text) => text.Split(',').Select(t => t.Split(' ')).ToDictionary(t => int.Parse(t[0]), t => (int.Parse(t[1]), int.Parse(t[2])));
}
