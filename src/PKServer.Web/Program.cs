using PKForge.Domain;
using PKForge.Engine;
using PKServer.Web;
using PKServer.Web.Components;

var builder = WebApplication.CreateBuilder(args);
var saves = builder.Configuration["PKSERVER_SAVES"] ?? "/saves";
builder.Services.AddSingleton<ISaveEngine, SaveEngine>();
builder.Services.AddSingleton(sp => new SaveCatalog(sp.GetRequiredService<ISaveEngine>(), saves));
builder.Services.AddRazorComponents();

var app = builder.Build();
app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers.CacheControl = "no-store";
    return next();
});
app.UseStaticFiles();
app.UseAntiforgery();
app.MapGet("/health", () => "ok");
app.MapRazorComponents<App>();
app.Run();
