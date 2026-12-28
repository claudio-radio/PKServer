using PKForge.Domain;

namespace PKServer.Web;

/// <summary>Os ícones que o PKForge já traz (veja ATTRIBUTION.md na pasta deles).</summary>
public static class Icons
{
    public const string Route = "/icones";

    /// <summary>O endereço do ícone. Sem um exato, tenta a cor normal e depois a forma comum; null se não houver nenhum.</summary>
    public static string? Of(SpriteLook look)
    {
        if (look.Species <= 0 && look.Traits.Own is null) return null;
        var path = ShowdownCatalog.FrontPath(look) ?? ShowdownCatalog.FrontPath(look with { Shiny = false })
            ?? ShowdownCatalog.FrontPath(new(look.Species, 0, look.Shiny)) ?? ShowdownCatalog.FrontPath(new(look.Species, 0, false));
        return path is null ? null : Route + path["showdown".Length..];
    }

    /// <summary>Só se houver um ícone desta forma.</summary>
    public static string? Exactly(SpriteLook look) => ShowdownCatalog.FrontPath(look) is { } path ? Route + path["showdown".Length..] : null;

    public static string? Of(int species) => Of(new SpriteLook(species, 0, false));
}
