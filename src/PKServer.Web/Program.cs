using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using PKForge.Domain;
using PKForge.Engine;
using PKServer.Web;
using PKServer.Web.Components;

var builder = WebApplication.CreateBuilder(args);
var saves = builder.Configuration["PKSERVER_SAVES"] ?? "/saves";
var data = builder.Configuration["PKSERVER_DATA"];
var mode = WriteMode.From(builder.Configuration["PKSERVER_WRITE"] == "1", saves, data);
builder.Services.AddSingleton<ISaveEngine, SaveEngine>();
builder.Services.AddSingleton(sp => new SaveCatalog(sp.GetRequiredService<ISaveEngine>(), saves));
builder.Services.AddSingleton(mode);
if (mode.On)
{
    builder.Services.AddSingleton(new Ledger(new DiskFiles(), saves, data!));
    builder.Services.AddSingleton<Bank>();
    builder.Services.AddSingleton<Mover>();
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
app.UseAntiforgery();
app.MapGet("/health", () => "ok");
app.MapGet("/save/{id}/arquivo", IResult (string id, SaveCatalog catalog) => catalog.Find(id) is { Description: not null } entry
    ? Results.File(catalog.Bytes(entry), "application/octet-stream", entry.FileName)
    : Results.NotFound());

if (mode.On)
{
    // Receber o formulário inteiro mantém a verificação do token antifalsificação.
    app.MapPost("/mover", IResult (IFormCollection form, Mover mover) =>
    {
        string Field(string name) => form[name].FirstOrDefault() ?? "";
        var (from, to) = (Field("de"), Field("para"));
        var items = form["v"].OfType<string>().ToList();
        return Attempt(() => mover.Move(new(from, Field("h"), items, to, Field("hp"), Place.Parse(Field("em")))), done => $"{Page(to)}?feito={done.Id}", Page(from));
    });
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
