using PKForge.Domain;

namespace PKServer.Web;

/// <summary>Os ícones que o PKForge já traz (veja ATTRIBUTION.md na pasta deles).</summary>
public static class Icons
{
    public const string Route = "/icones";

    /// <summary>O ícone de caixa. A folha não tem shiny; o que só existe em uma romhack usa a arte grande.</summary>
    public static string? Box(SpriteLook look)
    {
        if (look.Species <= 0 && look.Traits.Own is null) return null;
        var cell = ShowdownCatalog.IconCell(look with { Shiny = false });
        if (cell is null && look.Traits.Own is null) cell = ShowdownCatalog.IconCell(new(look.Species, 0, false));
        return cell is { } c ? $"{Route}/caixa/{c.Y / ShowdownCatalog.IconHeight * ShowdownCatalog.SheetColumns + c.X / ShowdownCatalog.IconWidth}.png" : Of(look);
    }

    /// <summary>O endereço da arte grande, com shiny. Sem uma exata, tenta a cor normal e depois a forma comum; null se não houver nenhum.</summary>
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
