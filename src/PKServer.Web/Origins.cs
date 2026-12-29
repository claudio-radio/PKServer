using PKHeX.Core;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Expansion;

namespace PKServer.Web;

/// <summary>
/// Onde e em que nível foi encontrado um Pokémon que o app montou numa romhack da pokeemerald-expansion. O motor cria todos com
/// nível 5, lugar 0 (Littleroot Town) e jogo 0; um jogo nunca grava 0 no campo do jogo, então é assim que se reconhece um deles.
/// </summary>
public sealed partial class Mover
{
    /// <summary>O número que a família usa para quem veio de troca. Com ele, o jogo não dá o nome de um lugar.</summary>
    private const int Traded = 254;
    private const int EmeraldGame = 3;

    internal static bool LacksOrigin(ISaveEngineSession session, Place place)
    {
        if (!ExpansionOrigin.Keeps(session)) return false;
        try { return session.GetMetInfo(place.Box, place.Slot) is { Version: 0, IsEgg: false }; }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException) { return false; }
    }

    /// <summary>Dá a origem que ele tinha no jogo de onde veio. Sem ela, ou se ele está abaixo do nível em que foi pego, vale como nascido de ovo.</summary>
    /// <param name="past">Null quando não se sabe de onde ele veio.</param>
    /// <param name="own">Falso para quem nasce de um ovo no próprio jogo: ele é do treinador de lá.</param>
    internal static void GiveOrigin(ISaveEngineSession session, Place place, Past? past, bool own = true)
    {
        if (!LacksOrigin(session, place)) return;
        var from = past?.Met;
        if (own && past?.Owner is { } owner)
        {
            var was = session.ReadEntity(place.Box, place.Slot);
            ExpansionOrigin.SetOwner(session, place.Box, place.Slot, owner.Tid, owner.Sid, owner.Name, owner.Gender);
            var got = session.ReadEntity(place.Box, place.Slot);
            if (got.OriginalTrainer != owner.Name || got.IsShiny != was.IsShiny || got.Nature != was.Nature || got.Gender != was.Gender || got.Ability != was.Ability || !got.IVs.SequenceEqual(was.IVs))
                throw new RefusedException($"O jogo não guardou {was.SpeciesName} como pedido. Nada foi gravado.");
        }
        var (now, mon) = (session.GetMetInfo(place.Box, place.Slot), session.ReadEntity(place.Box, place.Slot));
        var known = from is { Version: >= 1 and <= 5 or 7 or 8 or 10 or 11 or 12 };
        // O campo do lugar vai até 255. Os números maiores do DS são trocas, eventos e a creche.
        var (game, spot) = (known ? from!.Version : EmeraldGame, known && from!.MetLocation is >= 0 and < Traded ? from.MetLocation : Traded);
        var hatched = now.MetLevel == 0 || known && (from!.WasEgg || from.Version <= 5 && from.MetLevel == 0);
        var level = known ? from!.MetLevel : mon.Level;
        if (!hatched && (!known || level > mon.Level)) hatched = Breeding.CanHatchAsEgg((ushort)Family.First(mon.Species));
        session.ApplyMetEdit(place.Box, place.Slot, new(MetLocation: spot, MetLevel: hatched ? 0 : Math.Clamp(level, 1, mon.Level), Version: game));
    }

    /// <summary>De onde ele veio e de quem era.</summary>
    internal sealed record Past(MetInfo? Met, Keeper? Owner);

    internal sealed record Keeper(string Name, int Tid, int Sid, int? Gender);

    private static Past PastOf(ISaveEngineSession session, Place place, EntityDetail mon, byte[] data)
    {
        MetInfo? met;
        try { met = session.GetMetInfo(place.Box, place.Slot); }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException) { return new(null, null); }
        // Os jogos do GBA e as romhacks deles só têm espaço para 7 letras, e as latinas.
        var owner = mon.OriginalTrainer is { Length: > 0 and <= 7 } name && name.All(c => c < 0x250) && !met.SixDigitIds
            ? new Keeper(name, met.TID, met.SID, IsOriginal(session) && EntityFormat.GetFromBytes(data.ToArray()) is { } pk ? pk.OriginalTrainerGender & 1 : null) : null;
        return new(session.Generation < 3 ? null : met, owner);
    }

    /// <summary>Corrige a origem e o treinador dos que o app já levou ao jogo, pelo original que ficou no banco.</summary>
    public Operation FixOrigins(string id, string hash)
    {
        Dictionary<string, Past> originals = [];
        foreach (var entry in bank.All())
        {
            try
            {
                var (key, past) = Alone(entry, session => (Twin(session.ReadEntity(0, 0)), PastOf(session, new(0, 0), session.ReadEntity(0, 0), entry.Data)));
                // Uma cópia que já passou pelo jogo não serve de original.
                if (past.Owner is not null && past.Met is not { Version: 0 }) originals.TryAdd(key, past);
            }
            catch (RefusedException) { } // Um que não abre não ajuda, mas também não impede.
        }
        return Change(id, hash, session =>
        {
            var places = WithoutOrigin(session);
            if (places.Count == 0) throw new RefusedException("Todos já têm a origem certa.");
            foreach (var place in places) GiveOrigin(session, place, originals.GetValueOrDefault(Twin(session.ReadEntity(place.Box, place.Slot))));
            return ($"Origem corrigida em {places.Count} Pokémon", places);
        }, hacks: true);

        // O número interno muda na viagem; a linha de evolução, a natureza e os IVs ficam.
        static string Twin(EntityDetail mon) => $"{Family.First(mon.Species)} {mon.Nature} {string.Join(',', mon.IVs)}";
    }

    public static List<Place> WithoutOrigin(ISaveEngineSession session) => !ExpansionOrigin.Keeps(session) ? []
        : [.. session.Snapshot.Slots.Where(s => s is { Species: not null, IsEgg: false, IsLegal: true }).Select(s => new Place(s.Box, s.Slot)).Where(p => LacksOrigin(session, p) && !SaveView.Misread(session, p.Box, p.Slot))];
}
