using PKForge.Domain;
using PKHeX.Core;

namespace PKServer.Web;

/// <summary>
/// As distribuições oficiais da época do GBA. O jogo não tinha cartões de presente: cada Pokémon era passado por troca, por disco ou por máquina
/// de loja. O PKHeX conhece as regras de cada uma, e daqui sai um exemplar que ele mesmo confere.
/// </summary>
public static class OldGifts
{
    /// <summary>Longe dos números dos cartões da geração 4 em diante.</summary>
    private const int FirstId = 3_000_000;

    private static readonly Lazy<IReadOnlyList<(EventGift Gift, IEncounterable Encounter)>> Known = new(Load);

    public static IReadOnlyList<EventGift> All => [.. Known.Value.Select(k => k.Gift)];

    /// <summary>As romhacks guardam os Pokémon de outro jeito, e o app não converte ovos.</summary>
    public static bool Fits(ISaveEngineSession session, EventGift gift) => Mover.Exists(session, gift.Species) && (Mover.IsOriginal(session) || gift.Details?.IsEgg != true);

    /// <summary>Um exemplar legal deste presente, para o treinador do save.</summary>
    public static PK3 Make(int id, TrainerInfo trainer)
    {
        var (gift, encounter) = Known.Value.FirstOrDefault(k => k.Gift.Id == id);
        if (gift is null) throw new RefusedException("Esse presente não existe para este jogo.");
        var owner = new SimpleTrainerInfo(GameVersion.E) { OT = trainer.Name, TID16 = (ushort)trainer.TID, SID16 = (ushort)trainer.SID, Gender = (byte)trainer.Gender, Language = (int)LanguageID.English, Context = EntityContext.Gen3, Generation = 3 };
        // Cada um sorteia natureza e IVs; de vez em quando o sorteio cai numa combinação que a distribuição não dava.
        for (var attempt = 0; attempt < 60; attempt++)
            if (((IEncounterConvertible)encounter).ConvertToPKM(owner) is { } made && EntityConverter.ConvertToType(made, typeof(PK3), out _) is PK3 mon && new LegalityAnalysis(mon).Valid) return mon;
        throw new RefusedException($"Não consegui montar uma versão legal de {gift.Title}.");
    }

    private static IReadOnlyList<(EventGift, IEncounterable)> Load()
    {
        var names = GameInfo.GetStrings("en").movelist;
        List<(EventGift, IEncounterable)> found = [];
        HashSet<string> seen = [];
        for (ushort species = 1; species <= 386; species++)
        {
            EvoCriteria[] chain = [new() { Species = species, LevelMin = 1, LevelMax = 100, LevelUpRequired = 0 }];
            // Quase tudo saiu como Pokémon de Ruby, mas uma troca leva a qualquer jogo da geração.
            foreach (var encounter in new[] { GameVersion.R, GameVersion.S, GameVersion.E, GameVersion.FR }.SelectMany(v => Of(chain, v)))
            {
                // O Zigzagoon do Berry Fix de Sapphire é igual ao de Ruby, e o PKHeX não monta uma versão legal dele.
                if (encounter.Species != species || encounter is EncounterGift3 { OriginalTrainerName: "SAPHIRE" or "サファイア" }) continue;
                (string trainer, int language, long id) = encounter switch
                {
                    EncounterGift3 gift => (gift.OriginalTrainerName, (int)gift.Language, (long)gift.ID32),
                    EncounterGift3Colo colo => ("", colo.Version == GameVersion.R ? 1 : 2, (long)colo.TID16),
                    _ => ("", 0, 0L),
                };
                // Os aniversários da Europa saíram iguais em cinco línguas: basta a inglesa.
                if (encounter is EncounterGift3 && language is not (0 or -1 or (int)LanguageID.English or (int)LanguageID.Japanese)) continue;
                List<int> moves = encounter is IMoveset { Moves: var set } ? [.. new int[] { set.Move1, set.Move2, set.Move3, set.Move4 }.Where(m => m > 0)] : [];
                var title = Title(encounter, trainer, id);
                if (!seen.Add($"{species}.{encounter.LevelMin}.{title}.{encounter.IsShiny}.{encounter.IsEgg}.{string.Join('.', moves)}")) continue;
                found.Add((new(FirstId + found.Count, title, "", species, encounter.LevelMin, encounter.IsShiny || encounter.Shiny == Shiny.Always, 0, 3, language, null,
                    Details: new() { IsEgg = encounter.IsEgg, OriginalTrainer = trainer, Moves = [.. moves.Select(m => names[m])] }), encounter));
            }
        }
        return found;
    }

    private static IEnumerable<IEncounterable> Of(EvoCriteria[] chain, GameVersion version)
    {
        foreach (var encounter in new EncounterPossible3(chain, EncounterTypeGroup.Mystery, version)) yield return encounter;
    }

    private static string Title(IEncounterable encounter, string trainer, long id) => encounter switch
    {
        EncounterGift3NY => "Pokémon Center de Nova York",
        EncounterGift3JPN => "Pokémon Center do Japão",
        EncounterGift3Colo { Version: GameVersion.R } => "Disco bônus de Pokémon Colosseum, Japão",
        EncounterGift3Colo => "Pokémon Colosseum, prêmio de Mt. Battle",
        _ => (trainer, id) switch
        {
            ("10 ANIV", _) => $"Aniversário de 10 anos, EUA ({id:00000})",
            ("10ANNIV", _) => "Aniversário de 10 anos, Europa",
            ("MYSTRY", _) => "Mystery Mew, EUA",
            ("Aura", _) => "Aura Mew, Europa",
            ("WISHMKR", _) => "Jirachi do disco bônus de Pokémon Colosseum, EUA",
            ("CHANNEL", _) => "Jirachi de Pokémon Channel, Europa",
            ("DOEL", _) => "Doel Deoxys, EUA",
            ("SPACE C", _) => "Deoxys do Space Center Houston",
            ("ROCKS", _) => "Pokémon Rocks America",
            ("RUBY", _) => "Berry Fix, EUA",
            ("ルビー", _) => "Berry Fix, Japão",
            ("ＡＮＡ", _) => "ANA Pikachu, Japão",
            ("ＧＷ", _) => "Golden Week Pikachu, Japão",
            ("ヨコハマ", _) => "Yokohama Pikachu, Japão",
            ("サッポロ", _) => "Sapporo Pikachu, Japão",
            ("ポケパーク", _) => encounter.IsEgg ? "Ovo do PokéPark, Japão" : "PokéPark, Japão",
            ("ハドウ", _) => "Hadou, Japão",
            ("サンデー", _) => "Pokémon Sunday, Japão",
            ("ミツリン", _) => "Mitsurin Celebi, Japão",
            ("フェスタ", _) => "Pokémon Festa, Japão",
            ("ネガイボシ", _) => "Negai Boshi Jirachi, Japão",
            ("タナバタ", _) => $"Tanabata Jirachi, Japão ({2000 + id / 10000})",
            ("ＡＺＵＳＡ", _) => "Ovo de Pokémon Box",
            _ when encounter.IsEgg => "Ovo de evento com golpe especial",
            _ => "Evento da geração 3",
        },
    };
}
