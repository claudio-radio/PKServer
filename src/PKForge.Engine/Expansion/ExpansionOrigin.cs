using PKForge.Domain;
using PKHeX.Core;

namespace PKForge.Engine.Expansion;

/// <summary>Which saves can take an origin, for the app that moves Pokémon into them.</summary>
public static class ExpansionOrigin
{
    /// <summary>True for the pokeemerald-expansion family, whose records keep the place, level and game as Emerald does.</summary>
    public static bool Keeps(ISaveEngineSession session) => session is ExpansionEngineSession;

    /// <summary>The places a Pokémon can have come from, game by game, for the hack whose numbers are those of the original
    /// games: Platinum Emerald. Empty for the others, whose map tables are their own.</summary>
    public static IReadOnlyList<(int Game, string Name, IReadOnlyList<NamedChoice> Places)> Places(ISaveEngineSession session) =>
        session is not ExpansionEngineSession { NamesPlaces: true } ? [] : [.. new[] { GameVersion.Pt, GameVersion.E, GameVersion.FR, GameVersion.HG }.Select(game => ((int)game, GameInfo.GetVersionName(game),
            (IReadOnlyList<NamedChoice>)[.. GameInfo.GetLocationList(game, game.Context, false).Where(c => c.Value < 253 && (c.Value > 0 || game.Generation == 3) && c.Text.Length > 0 && !c.Text.StartsWith('('))
                .DistinctBy(c => c.Value).OrderBy(c => c.Text, StringComparer.Ordinal).Select(c => new NamedChoice(c.Value, c.Text))]))];

    /// <summary>Gives a Pokémon the trainer it had in the game it came from. The shininess, nature, gender and the rest stay.</summary>
    public static void SetOwner(ISaveEngineSession session, int box, int slot, int tid, int sid, string name, int? gender)
    {
        if (session is not ExpansionEngineSession game) throw new NotSupportedException("Only the pokeemerald-expansion family keeps an owner this way.");
        game.SetOwner(box, slot, (uint)(tid & 0xFFFF) | (uint)(sid & 0xFFFF) << 16, name, gender);
    }
}
