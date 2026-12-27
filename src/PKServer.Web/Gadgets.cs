using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>Uma mudança de um toque só, que alguns jogos têm.</summary>
/// <param name="Max">Se pede um número, o maior aceito.</param>
/// <param name="Risk">O que a pessoa precisa saber antes.</param>
public sealed record Gadget(string Group, string Id, string Title, Func<ISaveEngineSession, bool> Fits, Action<ISaveEngineSession, int> Act, int? Max = null, string? Risk = null, Func<ISaveEngineSession, string>? Now = null);

public static class Gadgets
{
    private const string Dex = "Pokédex", Trip = "Viagem", Roam = "Lendários", Items = "Itens dos jogos de DS", Entree = "Entralink", Hall = "Hall da Fama";

    public static readonly IReadOnlyList<Gadget> All =
    [
        new(Dex, "dex-vistos", "Marcar todos como vistos", HasDex, (s, _) => MarkDex(s, caught: false), Now: DexNow),
        new(Dex, "dex-pegos", "Marcar todos como capturados", HasDex, (s, _) => MarkDex(s, caught: true), Risk: "Alguns prêmios do jogo dependem da Pokédex e podem sair todos de uma vez."),

        new(Trip, "insignias", "Todas as insígnias", s => Card(s) is { SupportsBadges: true }, (s, _) => TrainerCardService.Apply(s, new(Badges: [.. Card(s)!.Badges.Select(_ => true)])),
            Risk: "Pular insígnias no meio da história pode travar o jogo.", Now: s => $"{Card(s)!.BadgeCount}/{Card(s)!.Badges.Count}"),
        new(Trip, "voar", "Todos os destinos de voo", s => Card(s) is { SupportsFlyDestinations: true }, (s, _) => TrainerCardService.Apply(s, new(FlyDestinations: [.. Card(s)!.FlyDestinations.Select(_ => true)]))),
        new(Trip, "bp", "Pontos de batalha (BP)", s => s.GetTrainerStats().SupportsBP, (s, n) => s.SetTrainerStats(new(BP: Math.Min(n, s.GetTrainerStats().BPMax))), 9999, Now: s => $"{s.GetTrainerStats().BP}"),

        new(Roam, "errante", "Sortear de novo o lendário errante", s => Roamer(s) >= 0, (s, _) => RoamerService.Reroll(s, Roamer(s), false), Now: RoamerNow),
        new(Roam, "errante-shiny", "Lendário errante shiny", s => Roamer(s) >= 0, (s, _) => RoamerService.Reroll(s, Roamer(s), true)),

        new(Items, "apricorns", "Quantidade de cada Apricorn", ApricornService.IsSupported, (s, n) => ApricornService.SetAll(s, n), ApricornService.MaxCount),
        new(Items, "pokewalker", "Liberar as rotas do Pokéwalker", PokewalkerService.IsSupported, (s, _) => PokewalkerService.UnlockAll(s), Now: s => $"{PokewalkerService.GetState(s).Courses.Count(c => c.Unlocked)}/{PokewalkerService.CourseCount}"),
        new(Items, "watts", "Watts do Pokéwalker", PokewalkerService.IsSupported, (s, n) => PokewalkerService.SetCounters(s, PokewalkerService.GetState(s).Steps, (uint)n), (int)PokewalkerService.MaxCounter, Now: s => $"{PokewalkerService.GetState(s).Watts}"),
        new(Items, "mel", "Munchlax pronto nas árvores de mel", HoneyTreeService.IsSupported, (s, _) => { foreach (var tree in HoneyTreeService.GetMunchlaxTrees(s).Distinct().ToList()) HoneyTreeService.SetMunchlaxReady(s, tree); }),
        new(Items, "esferas", "Encher as esferas do subterrâneo", SinnohUndergroundService.IsSupported, (s, _) => SinnohUndergroundService.Fill(s, UndergroundPocket.Spheres)),
        new(Items, "tesouros", "Encher os tesouros do subterrâneo", SinnohUndergroundService.IsSupported, (s, _) => SinnohUndergroundService.Fill(s, UndergroundPocket.Treasures)),
        new(Items, "armadilhas", "Encher as armadilhas do subterrâneo", SinnohUndergroundService.IsSupported, (s, _) => SinnohUndergroundService.Fill(s, UndergroundPocket.Traps)),
        new("Concursos", "doces", "Encher a caixa de Pokéblocks ou Poffins", TreatCaseService.IsSupported, (s, _) => TreatCaseService.Fill(s), Now: s => $"{TreatCaseService.GetTreats(s).Count}/{TreatCaseService.Capacity(s)}"),

        new(Entree, "entralink-areas", "Liberar as áreas do Entralink", EntralinkService.IsSupported, (s, _) => EntralinkService.UnlockAllAreas(s), Now: s => $"{EntralinkService.GetState(s).UnlockedAreas}"),
        new(Entree, "entralink-floresta", "Encher a floresta com Pokémon possíveis", EntralinkService.IsSupported, (s, _) => EntralinkService.FillForestLegally(s)),
        new(Entree, "entralink-missoes", "Liberar as missões", s => EntralinkService.IsSupported(s) && EntralinkService.GetState(s).IsB2W2, (s, _) => EntralinkService.UnlockAllMissions(s)),

        new(Hall, "hall-registrar", "Registrar a equipe de agora", s => HallOfFameService.IsSupported(s) && HallOfFameService.Get(s).Capabilities is { } && !s.Snapshot.Slots.Any(x => x is { Box: Place.Party, IsEgg: true }),
            (s, _) => HallOfFameService.RecordParty(s), Now: s => $"{HallOfFameService.Get(s).Teams.Count}"),
    ];

    private static TrainerCardDetails? Card(ISaveEngineSession session) => TrainerCardService.IsSupported(session) ? TrainerCardService.Get(session) : null;

    private static bool HasDex(ISaveEngineSession session) => session.GetDexProgress().Total > 0 && Mover.IsOriginal(session);

    private static string DexNow(ISaveEngineSession session) => session.GetDexProgress() is var d ? $"{d.Caught}/{d.Seen}/{d.Total}" : "";

    private static void MarkDex(ISaveEngineSession session, bool caught)
    {
        for (var species = 1; species <= session.MaxSpeciesId; species++)
            if (session.IsDexSpecies(species)) session.SetDexEntry(species, true, caught || session.GetDexEntry(species).Caught);
    }

    private static int Roamer(ISaveEngineSession session) => RoamerService.IsSupported(session) ? RoamerService.GetRoamers(session).FirstOrDefault(r => r.CanReroll)?.Index ?? -1 : -1;

    private static string RoamerNow(ISaveEngineSession session) => RoamerService.GetRoamers(session).First(r => r.CanReroll) is var r ? $"{r.SpeciesName}, Nv. {r.Level}, IVs {string.Join("/", r.CatchIVs)}{(r.IsShiny ? " ★" : "")}" : "";
}
