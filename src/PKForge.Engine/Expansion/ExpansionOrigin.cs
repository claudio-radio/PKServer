using PKForge.Domain;

namespace PKForge.Engine.Expansion;

/// <summary>Which saves can take an origin, for the app that moves Pokémon into them.</summary>
public static class ExpansionOrigin
{
    /// <summary>True for the pokeemerald-expansion family, whose records keep the place, level and game as Emerald does.</summary>
    public static bool Keeps(ISaveEngineSession session) => session is ExpansionEngineSession;

    /// <summary>Gives a Pokémon the trainer it had in the game it came from. The shininess, nature, gender and the rest stay.</summary>
    public static void SetOwner(ISaveEngineSession session, int box, int slot, int tid, int sid, string name, int? gender)
    {
        if (session is not ExpansionEngineSession game) throw new NotSupportedException("Only the pokeemerald-expansion family keeps an owner this way.");
        game.SetOwner(box, slot, (uint)(tid & 0xFFFF) | (uint)(sid & 0xFFFF) << 16, name, gender);
    }
}
