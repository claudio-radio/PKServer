using PKForge.Domain;

namespace PKForge.Engine.Expansion;

/// <summary>Which saves can take an origin, for the app that moves Pokémon into them.</summary>
public static class ExpansionOrigin
{
    /// <summary>True for the pokeemerald-expansion family, whose records keep the place, level and game as Emerald does.</summary>
    public static bool Keeps(ISaveEngineSession session) => session is ExpansionEngineSession;
}
