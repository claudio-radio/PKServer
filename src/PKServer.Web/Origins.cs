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
    /// <param name="from">Null quando não se sabe de onde ele veio.</param>
    internal static void GiveOrigin(ISaveEngineSession session, Place place, MetInfo? from)
    {
        if (!LacksOrigin(session, place)) return;
        var (now, mon) = (session.GetMetInfo(place.Box, place.Slot), session.ReadEntity(place.Box, place.Slot));
        var known = from is { Version: >= 1 and <= 5 or 7 or 8 or 10 or 11 or 12 };
        // O campo do lugar vai até 255. Os números maiores do DS são trocas, eventos e a creche.
        var (game, spot) = (known ? from!.Version : EmeraldGame, known && from!.MetLocation is >= 0 and < Traded ? from.MetLocation : Traded);
        var hatched = now.MetLevel == 0 || known && (from!.WasEgg || from.Version <= 5 && from.MetLevel == 0);
        var level = known ? from!.MetLevel : mon.Level;
        if (!hatched && (!known || level > mon.Level)) hatched = Breeding.CanHatchAsEgg((ushort)Family.First(mon.Species));
        session.ApplyMetEdit(place.Box, place.Slot, new(MetLocation: spot, MetLevel: hatched ? 0 : Math.Clamp(level, 1, mon.Level), Version: game));
    }

    private static MetInfo? OriginIn(ISaveEngineSession session, Place place)
    {
        try { return session.Generation < 3 ? null : session.GetMetInfo(place.Box, place.Slot); }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>Corrige a origem dos que o app já levou ao jogo, pelo original que ficou no banco.</summary>
    public Operation FixOrigins(string id, string hash)
    {
        Dictionary<string, MetInfo?> originals = [];
        foreach (var entry in bank.All())
        {
            try
            {
                var (key, met) = Alone(entry, session => (Twin(session.ReadEntity(0, 0)), OriginIn(session, new(0, 0))));
                if (met is { Version: not 0 }) originals[key] = originals.TryGetValue(key, out var other) && other != met ? other ?? met : met;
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
