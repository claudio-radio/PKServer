using PKForge.Domain;

namespace PKForge.Engine;

/// <summary>The origin a hack's record proves: the met level (0 for a hatched Pokémon, as in every GBA game) and the
/// trainer's ids. The place is a number of the hack's own map table, named only where that table is known.</summary>
internal static class HackMet
{
    public static MetInfo Of(int level, uint otid, bool egg, int location = 0, string place = "", int version = 0, string game = "") =>
        new(location, place, level, "", false, egg, 0, "", "", false, version, game, 0, "", false,
            (int)(otid & 0xFFFF), (int)(otid >> 16), WasEgg: egg || level == 0);
}
