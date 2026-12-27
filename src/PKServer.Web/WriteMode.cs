namespace PKServer.Web;

/// <summary>
/// Se o app pode gravar. Além da opção ligada, a pasta de saves precisa ter o arquivo de marca que o
/// script de instalação põe nas cópias: apontar por engano para a pasta do RomM não libera nada.
/// </summary>
public sealed record WriteMode(bool On, string? Problem)
{
    public const string Marker = ".pkserver-copia";

    public static WriteMode From(bool wanted, string saves, string? data, string? bank = null)
    {
        if (!wanted) return new(false, null);
        if (!File.Exists(Path.Combine(saves, Marker)))
            return new(false, "Gravação desligada: a pasta de saves não está marcada como cópia.");
        if (string.IsNullOrWhiteSpace(data)) return new(false, "Gravação desligada: falta a pasta de dados (PKSERVER_DATA).");
        try
        {
            foreach (var folder in new[] { saves, data, bank ?? data })
            {
                var probe = Path.Combine(folder, $".teste-{Guid.NewGuid():N}");
                File.WriteAllBytes(probe, []);
                File.Delete(probe);
            }
            return new(true, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(false, "Gravação desligada: o container não consegue gravar nas pastas. Confira PUID e PGID.");
        }
    }
}
