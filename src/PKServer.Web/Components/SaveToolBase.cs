using Microsoft.AspNetCore.Components;
using PKForge.Domain;

namespace PKServer.Web.Components;

/// <summary>O que toda página de ferramenta de um save precisa: abrir, identificar a versão lida e saber se pode gravar.</summary>
public abstract class SaveToolBase : ComponentBase
{
    [Inject] protected SaveCatalog Catalog { get; set; } = null!;
    [Inject] protected IServiceProvider Services { get; set; } = null!;
    [Inject] private ILoggerFactory Logs { get; set; } = null!;

    [Parameter] public string Id { get; set; } = "";
    [SupplyParameterFromQuery] public string? Feito { get; set; }

    protected SaveEntry? Entry { get; private set; }
    protected string Hash { get; private set; } = "";
    protected string? Problem { get; private set; }

    /// <summary>Se este save aceita mudanças neste app.</summary>
    protected bool CanWrite { get; private set; }

    /// <summary>Se a página só existe para mudar o save.</summary>
    protected virtual bool NeedsWrite => false;

    /// <summary>Se a ferramenta também serve para romhacks.</summary>
    protected virtual bool AllowsHacks => false;

    /// <summary>Se a ferramenta só mexe em Pokémon e caixas: aí vale também nos jogos modificados.</summary>
    protected virtual bool OnlyMons => false;

    /// <summary>Lê o que a página mostra; devolve um problema em palavras, ou null.</summary>
    protected abstract string? Load(ISaveEngineSession session);

    protected override void OnInitialized()
    {
        Entry = Catalog.Find(Id);
        if (Entry?.Description is null)
        {
            Problem = Entry?.Problem ?? "Este save não foi encontrado. Ele pode ter sido movido ou apagado.";
            return;
        }
        var why = Services.GetService<Mover>() is { } mover ? (AllowsHacks ? mover.WhyReadOnly(Entry) : mover.WhyNotEditable(Entry, OnlyMons)) : "A gravação está desligada neste app.";
        CanWrite = why is null;
        if (NeedsWrite && why is not null)
        {
            Problem = why;
            return;
        }
        try
        {
            var bytes = Catalog.Bytes(Entry);
            Hash = Ledger.HashOf(bytes)!;
            Problem = Catalog.Read(Entry, bytes, Load);
        }
        catch (Exception error)
        {
            Logs.CreateLogger(GetType()).LogWarning(error, "Falha ao abrir um save");
            Problem = "Não consegui ler estes dados do save agora.";
        }
    }
}
