using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.FileProviders;
using PKForge.Domain;
using PKForge.Engine;
using PKServer.Web;
using PKServer.Web.Components;

var builder = WebApplication.CreateBuilder(args);
var saves = builder.Configuration["PKSERVER_SAVES"] ?? "/saves";
var data = builder.Configuration["PKSERVER_DATA"];
var bankFolder = builder.Configuration["PKSERVER_BANK"];
var mode = WriteMode.From(builder.Configuration["PKSERVER_WRITE"] == "1", saves, data, bankFolder);
builder.Services.AddSingleton<ISaveEngine, SaveEngine>();
builder.Services.AddSingleton(sp => new SaveCatalog(sp.GetRequiredService<ISaveEngine>(), saves));
builder.Services.AddSingleton(mode);
builder.Services.AddSingleton<Collection>();
if (mode.On)
{
    builder.Services.AddSingleton(new Ledger(new DiskFiles(), saves, data!, bankFolder));
    builder.Services.AddSingleton<Bank>();
    builder.Services.AddSingleton<Mover>();
    builder.Services.AddSingleton<Editor>();
    builder.Services.AddSingleton<Legalizer>();
    // As chaves dos formulários precisam sobreviver a um reinício do container.
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(data!, "chaves")));
}
builder.Services.AddRazorComponents();

var app = builder.Build();
if (mode.Problem is { } problem) app.Logger.LogWarning("{Problem}", problem);
if (mode.On) app.Services.GetRequiredService<Ledger>().Recover();

app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers.CacheControl = "no-store";
    return next();
});
app.UseStaticFiles();
if (Path.Combine(AppContext.BaseDirectory, "icones") is var icons && Directory.Exists(icons))
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(icons), RequestPath = Icons.Route,
        OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "public, max-age=604800",
    });
app.UseAntiforgery();
app.MapGet("/health", () => "ok");
app.MapGet("/save/{id}/arquivo", IResult (string id, SaveCatalog catalog) => catalog.Find(id) is { Description: not null } entry
    ? Results.File(catalog.Bytes(entry), "application/octet-stream", entry.FileName)
    : Results.NotFound());
app.MapGet("/save/{id}/pokemon.zip", IResult (string id, SaveCatalog catalog) => catalog.Find(id) is { Description: not null } entry
    ? Results.File(Exports.Zip(catalog.Read(entry, Exports.Mons)), "application/zip", $"{Path.GetFileNameWithoutExtension(entry.FileName)}.zip")
    : Results.NotFound());
app.MapGet("/save/{id}/pokemon", IResult (string id, string? v, SaveCatalog catalog) => OneOf(catalog, id, v, (session, place) =>
{
    var export = session.ExportSlot(place.Box, place.Slot);
    return Results.File(export.Data, "application/octet-stream", export.FileName);
}));
app.MapGet("/save/{id}/showdown", IResult (string id, string? v, SaveCatalog catalog) => OneOf(catalog, id, v, (session, place) =>
    session is SaveEngineSession ? Results.Text(session.GetShowdownText(place.Box, place.Slot)) : Results.NotFound()));

if (mode.On)
{
    // Receber o formulário inteiro mantém a verificação do token antifalsificação.
    app.MapPost("/mover", IResult (IFormCollection form, Mover mover) =>
    {
        string Field(string name) => form[name].FirstOrDefault() ?? "";
        var (from, to) = (Field("de"), Field("para"));
        var items = form["v"].OfType<string>().ToList();
        return Attempt(() => mover.Move(new(from, Field("h"), items, to, Field("hp"), Place.Parse(Field("em")), Field("trocar") == "1", Field("aceita") == "1", Field("copiar") == "1", Field("forma") == "1")),
            done => to == Mover.BankId ? BankPage(Place.Parse(Field("em"))?.Box, done) : $"{Page(to)}?feito={done.Id}", Page(from));
    });
    app.MapPost("/adaptar", IResult (IFormCollection form, Mover mover) =>
    {
        string Field(string name) => form[name].FirstOrDefault() ?? "";
        var (from, to) = (Field("de"), Field("para"));
        return Attempt(() =>
        {
            var place = Place.Parse(Field("em")) ?? throw new RefusedException("Vaga de destino inválida.");
            // Um campo que falta ou não é número vira 0, que a conferência recusa.
            var wish = Field("especie") is { Length: > 0 } species ? new AdaptWish(Number(species) ?? 0, Number(Field("nivel")) ?? 0, [.. form["golpe"].Select(m => Number(m) ?? 0)],
                Field("habilidade") is { Length: > 0 } ability ? Number(ability) ?? 0 : null, Field("item") == "true", Field("evs") == "true") : null;
            return mover.Adapt(new(from, Field("h"), [.. form["v"].OfType<string>()], to, Field("hp"), place, wish, Number(Field("nivel")), Field("inicio") == "1", Field("forma") == "1"));
        }, done => $"{Page(to)}?feito={done.Id}", Page(from));
    });
    app.MapPost("/banco/caixa", IResult (IFormCollection form, Mover mover) =>
        Attempt(() => mover.RenameBankBox(Number(form["caixa"]) ?? -1, form["nome"].ToString()), done => BankPage(Number(form["caixa"]), done), "/banco"));
    app.MapPost("/banco/apagar", IResult (IFormCollection form, Mover mover, Bank bank) =>
    {
        var box = bank.All().FirstOrDefault(e => e.Id == form["id"].ToString())?.Box;
        return Attempt(() => mover.DeleteFromBank(form["id"].ToString()), done => BankPage(box, done), "/banco");
    });
    Tool("ordenar", "organizar", (editor, id, h, f) => editor.Sort(id, h, Enum.TryParse<SortCriteria>(f["ordem"], out var order) ? order : (SortCriteria)(-1), Number(f["caixa"])));
    Tool("trocar-caixas", "organizar", (editor, id, h, f) => editor.SwapBoxes(id, h, Number(f["a"]) ?? -1, Number(f["b"]) ?? -1));
    Tool("nome-caixa", "organizar", (editor, id, h, f) => editor.RenameBox(id, h, Number(f["caixa"]) ?? -1, f["nome"].ToString()));
    Tool("dinheiro", "mochila", (editor, id, h, f) => editor.SetMoney(id, h, Number(f["dinheiro"]) ?? -1, Number(f["fichas"])));
    Tool("mochila", "mochila", (editor, id, h, f) =>
    {
        var counts = f.Where(x => x.Key.StartsWith('i') && Number(x.Key[1..]) is not null).ToDictionary(x => Number(x.Key[1..])!.Value, x => Number(x.Value) ?? -1);
        if (Number(f["novo"]) is { } added) counts[added] = Number(f["quantos"]) ?? -1;
        return editor.SetItems(id, h, f["bolso"].ToString(), counts);
    });
    Tool("ingresso", "eventos", (editor, id, h, f) => editor.EnableTicket(id, h, f["evento"].ToString()));
    Tool("relogio", "eventos", (editor, id, h, f) => editor.RepairClock(id, h, f["acao"] == nameof(ClockAction.BerryFix) ? ClockAction.BerryFix : ClockAction.ArmReset));
    Tool("evoluir", "editar", (editor, id, h, f) => editor.Evolve(id, h, At(f), Number(f["opcao"]) ?? -1));
    Tool("editar", "editar", (editor, id, h, f) =>
    {
        // Um campo que falta ou não é número vira -1, que a conferência recusa.
        int Field(string name) => Number(f[name]) ?? -1;
        var moves = f["golpe"].Select(m => Number(m) ?? 0).ToList();
        if (moves.Count != 4 || moves.Any(m => m < 0)) throw new RefusedException("Golpe inválido.");
        return editor.Edit(id, h, At(f), new(Nickname: f["apelido"].ToString().Trim(), Level: Field("nivel"), HeldItem: Field("item"),
            Move1: moves[0], Move2: moves[1], Move3: moves[2], Move4: moves[3], IVs: [.. f["iv"].Select(x => Number(x) ?? -1)],
            EVs: [.. f["ev"].Select(x => Number(x) ?? -1)], Friendship: Field("amizade")), f["ilegal"] == "true");
    });
    app.MapPost("/save/{id}/legalizar", IResult (string id, IFormCollection form, Legalizer legalizer) =>
        Attempt(() => legalizer.Commit(form["resultado"].ToString()), done => $"{Page(id)}?feito={done.Id}", Page(id) + "/legalidade"));
    app.MapGet("/banco/{id}/arquivo", IResult (string id, Bank bank) => bank.Find(id) is { } entry
        ? Results.File(entry.Data, "application/octet-stream", Exports.FileName(entry, bank.View(entry))) : Results.NotFound());
    app.MapGet("/banco/pokemon.zip", (Bank bank) => Results.File(Exports.Zip(bank.All().Select(e => (Exports.FileName(e, bank.View(e)), e.Data))), "application/zip", "banco.zip"));
    app.MapPost("/banco/importar", IResult (IFormCollection form, Ledger ledger, Bank bank) => Attempt(() =>
    {
        if (form.Files["arquivo"] is not { Length: > 0 and <= 236 } file) throw new RefusedException("Envie um arquivo .pk3, .pk4 ou .pk5.");
        using var memory = new MemoryStream();
        file.CopyTo(memory);
        var data = Exports.ReadMon(memory.ToArray(), file.FileName) ?? throw new RefusedException("Este arquivo não é um Pokémon íntegro de GBA ou DS.");
        var place = bank.FreeFrom(new(0, 0), 1).Cast<Place?>().FirstOrDefault() ?? throw new RefusedException("O banco está cheio.");
        var entry = new PKServer.Web.BankEntry(Guid.NewGuid().ToString("N"), data.Data, data.Format, DateTime.UtcNow, "arquivo enviado", place.Box, place.Slot);
        return ledger.Apply("Arquivo → Banco", [new(Area.Bank, Bank.PathOf(entry.Id), "Pokémon enviado", null, Bank.Serialize(entry))]);
    }, done => $"/banco?feito={done.Id}", "/banco"));
    app.MapPost("/desfazer", IResult (IFormCollection form, Ledger ledger) =>
    {
        var id = form["id"].FirstOrDefault() ?? "";
        return Attempt(() => ledger.Undo(id, form["mesmoAssim"] == "true"), _ => "/historico", "/historico", id);
    });
    app.MapPost("/aceitar", IResult (IFormCollection form, Ledger ledger) =>
    {
        ledger.Dismiss(form["id"].FirstOrDefault() ?? "");
        return Results.LocalRedirect("/historico");
    });
}
app.MapRazorComponents<App>();
app.Run();

static int? Number(string? text) => int.TryParse(text, out var number) ? number : null;

static Place At(IFormCollection form) => Place.Parse(form["v"]) ?? throw new RefusedException("Vaga inválida.");

static IResult OneOf(SaveCatalog catalog, string id, string? v, Func<ISaveEngineSession, Place, IResult> use) =>
    catalog.Find(id) is { Description: not null } entry && Place.Parse(v) is { } place
        ? catalog.Read(entry, session => session.Snapshot.Slots.Any(s => s.Box == place.Box && s.Slot == place.Slot && s is { Species: not null, IsLegal: true }) ? use(session, place) : Results.NotFound())
        : Results.NotFound();

// Os formulários de um save: gravam e voltam para a página de onde saíram.
void Tool(string action, string page, Func<Editor, string, string, IFormCollection, Operation> act) =>
    app.MapPost($"/save/{{id}}/{action}", IResult (string id, IFormCollection form, Editor editor) =>
    {
        var back = $"{Page(id)}/{page}";
        var place = Place.Parse(form["v"]) is { } p ? $"v={p}" : "";
        return Attempt(() => act(editor, id, form["h"].ToString(), form), done => $"{back}?{(place.Length > 0 ? place + "&" : "")}feito={done.Id}", $"{back}?{place}".TrimEnd('?'));
    });

static string BankPage(int? box, Operation done) => $"/banco?caixa={(box ?? 0) + 1}&feito={done.Id}";

static string Page(string id) => id == Mover.BankId ? "/banco" : $"/save/{Uri.EscapeDataString(id)}";

IResult Attempt(Func<Operation> act, Func<Operation, string> next, string back, string? undo = null)
{
    string message;
    var force = false;
    try { return Results.LocalRedirect(next(act())); }
    catch (RefusedException refused) { (message, force) = (refused.Message, refused.CanForce); }
    catch (Exception error)
    {
        app.Logger.LogError(error, "Falha em uma operação de gravação");
        message = error is InvalidOperationException ? error.Message : "Algo deu errado. Veja no Histórico se a operação aconteceu.";
    }
    return new RazorComponentResult<App>(new { Refusal = new Refusal(message, back, force ? undo : null) }) { StatusCode = StatusCodes.Status409Conflict };
}

namespace PKServer.Web
{
    /// <param name="ForceUndo">A operação que ainda pode ser desfeita se o usuário aceitar o que perde.</param>
    public sealed record Refusal(string Message, string Back, string? ForceUndo);
}
