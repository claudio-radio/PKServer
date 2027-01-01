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
builder.Services.AddSingleton<Presence>();
if (mode.On)
{
    builder.Services.AddSingleton(new Ledger(new DiskFiles(), saves, data!, bankFolder));
    if (builder.Configuration["PKSERVER_ROMM"] is { Length: > 0 } romm && Directory.Exists(romm))
    {
        builder.Services.AddSingleton(sp => new RommSync(sp.GetRequiredService<Ledger>(), romm, saves, data!));
        builder.Services.AddHostedService<SyncClock>();
        if (builder.Configuration["PKSERVER_ROMM_URL"] is { Length: > 0 } url && builder.Configuration["PKSERVER_ROMM_TOKEN"] is { Length: > 0 } token)
            builder.Services.AddSingleton(sp => new RommSender(sp.GetRequiredService<RommSync>(), sp.GetRequiredService<Ledger>(), RommSender.Client(url, token), romm, data!));
    }
    builder.Services.AddSingleton<Bank>();
    builder.Services.AddSingleton<Mover>();
    builder.Services.AddSingleton<Editor>();
    builder.Services.AddSingleton<Legalizer>();
    // As chaves dos formulários precisam sobreviver a um reinício do container.
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(data!, "chaves")));
}
builder.Services.AddRazorComponents();
builder.Services.AddHttpContextAccessor();

var app = builder.Build();
if (mode.Problem is { } problem) app.Logger.LogWarning("{Problem}", problem);
if (mode.On) app.Services.GetRequiredService<Ledger>().Recover();

app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; script-src 'self'; connect-src 'self'; img-src 'self'; font-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers.CacheControl = "no-store";
    return next();
});
// A página sai em português; esta etapa entrega no idioma escolhido.
app.Use(async (context, next) =>
{
    if (Language.For(Language.Of(context.Request)) is not { } language)
    {
        await next();
        return;
    }
    var real = context.Response.Body;
    using var page = new MemoryStream();
    context.Response.Body = page;
    try { await next(); }
    finally { context.Response.Body = real; }
    page.Position = 0;
    if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) != true)
    {
        await page.CopyToAsync(real);
        return;
    }
    var html = System.Text.Encoding.UTF8.GetBytes(language.Page(System.Text.Encoding.UTF8.GetString(page.ToArray())));
    context.Response.ContentLength = html.Length;
    await real.WriteAsync(html);
});
// O navegador guarda, mas pergunta se mudou: uma atualização do app aparece na hora.
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "no-cache" });
app.Use((context, next) =>
{
    if (context.Request.Path != "/health" && !context.Request.Path.StartsWithSegments(Icons.Route)) context.RequestServices.GetRequiredService<Presence>().Mark();
    return next();
});
if (Path.Combine(AppContext.BaseDirectory, "icones") is var icons && Directory.Exists(icons))
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(icons), RequestPath = Icons.Route,
        OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "public, max-age=604800",
    });
app.UseAntiforgery();
var boxIcons = new BoxIcons(Path.Combine(icons, "icons.png"));
app.MapGet(Icons.Route + "/caixa/{index:int}.png", IResult (int index, HttpContext context) =>
{
    if (boxIcons.Get(index) is not { } png) return Results.NotFound();
    context.Response.Headers.CacheControl = "public, max-age=604800";
    return Results.Bytes(png, "image/png");
});
app.MapGet("/health", () => "ok");
app.MapGet("/idioma/{codigo}", IResult (string codigo, string? volta, HttpContext context) =>
{
    if (Language.Choices.Any(c => c.Code == codigo))
        context.Response.Cookies.Append(Language.Cookie, codigo, new() { MaxAge = TimeSpan.FromDays(3650), HttpOnly = true, SameSite = SameSiteMode.Lax });
    // Só endereços deste app.
    return Results.LocalRedirect(volta is ['/', not ('/' or '\\'), ..] ? volta : "/");
});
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
        return Attempt(() => mover.Move(new(from, Field("h"), items, to, Field("hp"), Place.Parse(Field("em")), Field("trocar") == "1", Field("aceita") == "1", Field("copiar") == "1", Field("forma") == "1", Field("legal") == "1")),
            done => Screen(Field("tela"), done) is { } screen ? screen : Field("lado") == "1" ? $"{Page(from)}?caixa={Number(form["caixa"]) ?? 1}&banco={(Place.Parse(Field("em"))?.Box ?? 0) + 1}&feito={done.Id}#caixas" : to == Mover.BankId ? BankPage(Place.Parse(Field("em"))?.Box, done) : $"{Page(to)}?feito={done.Id}", Page(from));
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
                Field("habilidade") is { Length: > 0 } ability ? Number(ability) ?? 0 : null, Field("item") == "true", Field("evs") == "true",
                form.ContainsKey("iv") && Field("ivs") != "true" ? Field("ivMax") == "true" ? [31, 31, 31, 31, 31, 31] : [.. form["iv"].Select(v => Number(v) ?? -1)] : null,
                form.ContainsKey("ev") ? (IReadOnlyList<int>)[.. form["ev"].Select(v => Number(v) ?? -1)] : null,
                form.ContainsKey("natureza") && Field("mesma") != "true" ? Number(Field("natureza")) ?? -1 : null,
                form.ContainsKey("iv") ? Field("shiny") == "true" : null, Field("ovo") == "1", Number(Field("local"))) : null;
            return mover.Adapt(new(from, Field("h"), [.. form["v"].OfType<string>()], to, Field("hp"), place, wish, Number(Field("nivel")), Field("inicio") == "1", Field("forma") == "1", Field("ovo") == "1", Field("evs") == "true", Field("legal") == "true"));
        }, done => Screen(Field("tela"), done) ?? $"{Page(to)}?feito={done.Id}", Page(from));
    });
    app.MapPost("/comecar", IResult (IFormCollection form, Mover mover) =>
    {
        var to = form["para"].ToString();
        return Attempt(() => mover.StartWithBank(form["resultado"].ToString()), done => $"{Page(to)}?feito={done.Id}#caixas", $"/comecar?para={Uri.EscapeDataString(to)}");
    });
    app.MapPost("/banco/caixa", IResult (IFormCollection form, Mover mover) =>
        Attempt(() => mover.RenameBankBox(Number(form["caixa"]) ?? -1, form["nome"].ToString()), done => BankPage(Number(form["caixa"]), done), "/banco"));
    app.MapPost("/banco/nomes", IResult (IFormCollection form, Mover mover) =>
        Attempt(() => mover.ResetBankNames(Number(form["caixa"])), done => BankPage(Number(form["caixa"]), done), "/banco"));
    app.MapPost("/banco/favorito", IResult (IFormCollection form, Mover mover, Bank bank) =>
    {
        // Do detalhe vem um só, no nome do botão; da escolha de vários, a lista.
        var one = form["por"].FirstOrDefault() ?? form["tirar"].FirstOrDefault();
        List<string> ids = one is null ? [.. form["v"].OfType<string>()] : [one];
        var on = one is null ? form["valor"] == "1" : form.ContainsKey("por");
        return Attempt(() => mover.SetFavorite(ids, on), done => BankPage(bank.All().FirstOrDefault(e => e.Id == ids[0])?.Box, done), "/banco");
    });
    app.MapPost("/banco/ficar", IResult (IFormCollection form, Mover mover) =>
        Attempt(() =>
        {
            // "so" é o botão de um grupo; sem ele, valem todos. Quem marcou "Ficar com todos" manda o campo vazio.
            var groups = Number(form["so"]) is { } only ? [only] : Enumerable.Range(0, Number(form["grupos"]) ?? 0);
            return mover.KeepChosen([.. groups.Where(g => form[$"fica{g}"].ToString().Length > 0).Select(g => (form[$"fica{g}"].ToString(), (IReadOnlyList<string>)[.. form[$"grupo{g}"].OfType<string>()]))]);
        }, done => $"/repetidos?feito={done.Id}", "/repetidos"));
    app.MapPost("/buscar", IResult (IFormCollection form, IServiceProvider services) =>
    {
        services.GetService<RommSync>()?.Run(TimeSpan.FromSeconds(5));
        return Results.LocalRedirect("/?busca=true");
    });
    app.MapPost("/save/{id}/enviar", async Task<IResult> (string id, IFormCollection form, IServiceProvider services, SaveCatalog catalog) =>
    {
        try
        {
            if (services.GetService<RommSender>() is not { } sender || catalog.Find(id) is not { } entry) throw new RefusedException("O envio ao RomM não está ligado.");
            var there = await sender.Send(Path.Combine(entry.Folder, entry.FileName).Replace('\\', '/'), form["h"].ToString(), form["assim"] == "1");
            // A versão enviada vira a mais nova daqui também.
            services.GetService<RommSync>()?.Run(TimeSpan.Zero);
            var now = catalog.List().Saves.FirstOrDefault(s => Path.Combine(s.Folder, s.FileName).Replace('\\', '/') == there);
            return Results.LocalRedirect($"{Page(now?.Id ?? id)}?enviado=true");
        }
        catch (RefusedException refused)
        {
            return new RazorComponentResult<App>(new { Refusal = new Refusal(refused.Message, Page(id), null) }) { StatusCode = StatusCodes.Status409Conflict };
        }
    });
    app.MapGet("/romm/teste", async (IServiceProvider services) => services.GetService<RommSender>() is { } sender ? await sender.Problem() ?? "ok" : "desligado");
    app.MapPost("/banco/juntar", IResult (IFormCollection form, Mover mover, SaveCatalog catalog, Bank bank) =>
    {
        var latest = catalog.List().Groups.Select(g => g.Latest).ToList();
        var boxes = bank.Names().Count;
        return Attempt(() => mover.Collect(form["id"].FirstOrDefault() is { Length: > 0 } id ? [.. latest.Where(s => s.Id == id)] : latest, Number(form["geracao"]) ?? 3), done => BankPage(boxes, done), "/banco");
    });
    app.MapPost("/banco/ordenar", IResult (IFormCollection form, Mover mover) =>
        Attempt(() => mover.SortBank(Number(form["caixa"]), form["ordem"].ToString()), done => BankPage(Number(form["caixa"]), done), "/banco"));
    app.MapPost("/banco/etiquetar", IResult (IFormCollection form, Mover mover, Bank bank) =>
    {
        var ids = form["v"].OfType<string>().ToList();
        return Attempt(() => mover.Label(ids, form["etiquetas"].FirstOrDefault(), form["nota"].FirstOrDefault(), form["somar"] == "1"), done => BankPage(bank.Find(ids[0])?.Box, done), "/banco");
    });
    app.MapGet("/banco/backup.zip", (Mover mover) => Results.File(mover.BackUpBank(), "application/zip", $"pkserver-banco-{DateTime.Now:yyyy-MM-dd}.zip"));
    app.MapPost("/banco/restaurar", IResult (IFormCollection form, Mover mover) => Attempt(() =>
    {
        if (form.Files["arquivo"] is not { Length: > 0 } file) throw new RefusedException("Esse arquivo não é um backup do banco.");
        using var stream = file.OpenReadStream();
        return mover.RestoreBank(stream);
    }, done => BankPage(0, done), "/banco"));
    app.MapPost("/sortear", IResult (IFormCollection form, Mover mover) =>
    {
        string Field(string name) => form[name].FirstOrDefault() ?? "";
        var toBank = Field("para") == Mover.BankId;
        var place = Place.Parse(Field("em"));
        return Attempt(() => mover.Roll(new(Field("save"), Field("h"), place, toBank, "", Level: Number(Field("nivel")) ?? 0), Number(Field("quantos")) ?? 0, Number(Field("geracao")), Field("lendarios") == "true"),
            done => toBank ? BankPage(place?.Box, done) : $"{Page(Field("save"))}?feito={done.Id}", toBank ? "/banco" : Page(Field("save")));
    });
    app.MapPost("/banco/apagar", IResult (IFormCollection form, Mover mover, Bank bank) =>
    {
        var box = bank.All().FirstOrDefault(e => e.Id == form["id"].ToString())?.Box;
        return Attempt(() => mover.DeleteFromBank(form["id"].ToString()), done => BankPage(box, done), "/banco");
    });
    Tool("ordenar", "organizar", (editor, id, h, f) => editor.Sort(id, h, Enum.TryParse<SortCriteria>(f["ordem"], out var order) ? order : (SortCriteria)(-1), Number(f["caixa"])));
    app.MapPost("/save/{id}/origens", IResult (string id, IFormCollection form, Mover mover) =>
        Attempt(() => mover.FixOrigins(id, form["h"].ToString()), done => $"{Page(id)}?feito={done.Id}", Page(id)));
    app.MapPost("/save/{id}/arrumar", IResult (string id, IFormCollection form, Mover mover) =>
        Attempt(() => mover.SortGame(id, form["h"].ToString(), Number(form["caixa"]), form["ordem"].ToString()), done => Screen(form["tela"].ToString(), done) ?? $"{Page(id)}?feito={done.Id}", Page(id)));
    Tool("trocar-caixas", "organizar", (editor, id, h, f) => editor.SwapBoxes(id, h, Number(f["a"]) ?? -1, Number(f["b"]) ?? -1));
    Tool("nome-caixa", "organizar", (editor, id, h, f) => editor.RenameBox(id, h, Number(f["caixa"]) ?? -1, f["nome"].ToString()));
    Tool("dinheiro", "mochila", (editor, id, h, f) => editor.SetMoney(id, h, Number(f["dinheiro"]) ?? -1, Number(f["fichas"])));
    Tool("mochila", "mochila", (editor, id, h, f) =>
    {
        var counts = f.Where(x => x.Key.StartsWith('i') && Number(x.Key[1..]) is not null).ToDictionary(x => Number(x.Key[1..])!.Value, x => Number(x.Value) ?? -1);
        if (Number(f["novo"]) is { } added) counts[added] = Number(f["quantos"]) ?? -1;
        return editor.SetItems(id, h, f["bolso"].ToString(), counts);
    });
    Tool("arrumar-mochila", "mochila", (editor, id, h, f) => editor.SortBag(id, h, f["bolso"].ToString(), f["ordem"].ToString()));
    Tool("ingresso", "presentes", (editor, id, h, f) => editor.EnableTicket(id, h, f["evento"].ToString()));
    Tool("relogio", "eventos", (editor, id, h, f) => editor.RepairClock(id, h, f["acao"] == nameof(ClockAction.BerryFix) ? ClockAction.BerryFix : ClockAction.ArmReset));
    Tool("dados", "", (editor, id, h, f) => editor.SetBasics(id, h, new(f["nome"].ToString().Trim(), Number(f["tid"]) ?? -1, Number(f["sid"]) ?? -1, 0, Number(f["sexo"]) ?? -1),
        f.ContainsKey("dinheiro") ? Number(f["dinheiro"]) ?? -1 : null));
    Tool("treinador", "treinador", (editor, id, h, f) => editor.SetTrainer(id, h, new(f["nome"].ToString().Trim(), Number(f["tid"]) ?? -1, Number(f["sid"]) ?? -1, 0, Number(f["sexo"]) ?? 0),
        new(PlayTimeHours: Number(f["horas"]), PlayTimeMinutes: Number(f["minutos"])), f.ContainsKey("temInsignias") ? [.. Enumerable.Range(0, Number(f["temInsignias"]) ?? 0).Select(n => f["insignia"].Contains($"{n}"))] : null, f["rival"].ToString().Trim()));
    Tool("papel", "organizar", (editor, id, h, f) => editor.SetWallpaper(id, h, Number(f["caixa"]) ?? -1, Number(f["papel"]) ?? -1));
    Tool("recurso", "recursos", (editor, id, h, f) => editor.UseGadget(id, h, f["recurso"].ToString(), Number(f["numero"])));
    Tool("sinal", "sinais", (editor, id, h, f) => editor.SetEventValue(id, h, f["tipo"] == nameof(EventEntryKind.Work) ? EventEntryKind.Work : EventEntryKind.Flag, Number(f["indice"]) ?? -1, Number(f["valor"]) ?? -1));
    Tool("presente", "presentes", (editor, id, h, f) => editor.ReceiveGift(id, h, Number(f["presente"]) ?? -1));
    var items = app.Services.GetRequiredService<Bank>();
    Tool("guardar-item", "itens", (editor, id, h, f) => f["item"].ToString().Split('|') is [var pouch, var item] ? editor.MoveItem(id, h, items, true, pouch, Number(item) ?? -1, Number(f["quantos"]) ?? 0) : throw new RefusedException("Escolha um item."));
    Tool("trazer-item", "itens", (editor, id, h, f) => editor.MoveItem(id, h, items, false, f["item"].ToString(), 0, Number(f["quantos"]) ?? 0));

    // Um ou vários Pokémon, em um save ou no banco.
    app.MapPost("/pokemon/{acao}", IResult (string acao, IFormCollection form, Editor editor, Mover mover, Bank bank) =>
    {
        string Field(string name) => form[name].FirstOrDefault() ?? "";
        var (from, hash, ids) = (Field("de"), Field("h"), form["v"].OfType<string>().ToList());
        var box = from == Mover.BankId && ids.Count > 0 ? bank.Find(ids[0])?.Box : null;
        var accept = Field("ilegal") == "true";
        // Quem estava na tela de edição continua nela, com o que acabou de mudar.
        var stays = ids.Count == 1 && form["caixa"].Count == 0 && acao is ("editar" or "evoluir" or "recomecar" or "curar" or "fitas" or "pp" or "iv-max" or "ev-zero");
        Operation Set(MonForm change, string what) => editor.Edit(from, hash, ids, change, accept, what);
        return Attempt(() => acao switch
        {
            "editar" => editor.Edit(from, hash, ids, ReadForm(form), accept),
            "recomecar" => editor.Restart(from, hash, ids, Number(Field("nivel")) ?? 0),
            "recomecar-5" => editor.Restart(from, hash, ids, 5),
            "recomecar-1" => editor.Restart(from, hash, ids, 1),
            "evoluir" => editor.Evolve(from, hash, ids.FirstOrDefault() ?? "", Number(Field("opcao")) ?? -1),
            "curar" => editor.Heal(from, hash, ids),
            "chocar" => editor.Hatch(from, hash, ids.FirstOrDefault() ?? ""),
            "ovo" => editor.MakeEgg(from, hash, ids.FirstOrDefault() ?? ""),
            "legalizar" => editor.Legalize(from, hash, ids),
            "apagar" => mover.Delete(from, hash, ids),
            "shiny" => Set(new(new(IsShiny: true)), "Shiny"),
            "sem-shiny" => Set(new(new(IsShiny: false)), "Cor normal"),
            "iv-max" => Set(new(new(IVs: [31, 31, 31, 31, 31, 31])), "IVs no máximo"),
            "ev-zero" => Set(new(new(EVs: [0, 0, 0, 0, 0, 0])), "EVs zerados"),
            "amizade" => Set(new(new(Friendship: 255)), "Amizade no máximo"),
            "pp" => Set(new(new(), PPUps: [3, 3, 3, 3]), "PP no máximo"),
            "fitas" => Set(new(new(), AllRibbons: true), "Fitas possíveis"),
            "nivel" => Set(new(new(Level: Number(Field("nivel")) ?? -1)), "Nível"),
            "natureza" => Set(new(new(Nature: Number(Field("natureza")) ?? -1)), "Natureza"),
            _ => throw new RefusedException("Essa ação não existe."),
        }, done => stays ? $"/editar?de={Uri.EscapeDataString(from)}&v={Uri.EscapeDataString(ids[0])}&feito={done.Id}&tela={Uri.EscapeDataString(Field("tela"))}" : from == Mover.BankId ? BankPage(box, done) : Number(form["caixa"]) is { } seen ? $"{Page(from)}?caixa={seen}&banco={Number(form["banco"]) ?? 1}&feito={done.Id}#caixas" : $"{Page(from)}?feito={done.Id}",
            stays ? $"/editar?de={Uri.EscapeDataString(from)}&v={Uri.EscapeDataString(ids[0])}" : Page(from));
    });
    app.MapPost("/criar", IResult (IFormCollection form, Mover mover) =>
    {
        string Field(string name) => form[name].FirstOrDefault() ?? "";
        var toBank = Field("para") == Mover.BankId;
        var place = Place.Parse(Field("em"));
        return Attempt(() => mover.Create(new(Field("save"), Field("h"), place, toBank, Field("texto"), Number(Field("especie")) ?? 0, Number(Field("nivel")) ?? 0, Field("shiny") == "true", Number(Field("natureza")))),
            done => toBank ? BankPage(place?.Box, done) : $"{Page(Field("save"))}?feito={done.Id}", toBank ? "/banco" : Page(Field("save")));
    });
    app.MapPost("/save/{id}/legalizar", IResult (string id, IFormCollection form, Legalizer legalizer) =>
        Attempt(() => legalizer.Commit(form["resultado"].ToString()), done => $"{Page(id)}?feito={done.Id}", Page(id) + "/legalidade"));
    app.MapPost("/save/{id}/legalizar-todos", IResult (string id, IFormCollection form, Mover mover) =>
        Attempt(() => mover.FixAll(id, form["h"].ToString(), Number(form["caixa"]) - 1), done => $"{Page(id)}/legalidade?feito={done.Id}{(Number(form["caixa"]) is { } box ? $"&caixa={box}" : "")}", Page(id) + "/legalidade"));
    app.MapPost("/banco/legalizar-todos", IResult (Mover mover) =>
        Attempt(mover.FixBank, done => $"/banco/legalidade?feito={done.Id}", "/banco/legalidade"));
    app.MapPost("/legalidade", IResult (IFormCollection form, Legalizer legalizer, Bank bank) =>
    {
        var (from, mon) = (form["de"].ToString(), form["v"].ToString());
        return Attempt(() => legalizer.Commit(form["resultado"].ToString()), done => Screen(form["tela"].ToString(), done) ?? (from == Mover.BankId ? BankPage(bank.Find(mon)?.Box, done) : $"{Page(from)}?feito={done.Id}"),
            $"/legalidade?de={Uri.EscapeDataString(from)}&v={Uri.EscapeDataString(mon)}");
    });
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

static MonForm ReadForm(IFormCollection f)
{
    // Um campo do formulário que não é número vira -1, que a conferência recusa; um que não veio fica como está.
    int? Field(string name) => !f.ContainsKey(name) ? null : Number(f[name]) ?? -1;
    IReadOnlyList<int>? Many(string name) => f.ContainsKey(name) ? [.. f[name].Select(x => Number(x) ?? -1)] : null;
    var moves = Many("golpe");
    if (moves is not null && (moves.Count != 4 || moves.Any(m => m < 0))) throw new RefusedException("Golpe inválido.");
    // Nas romhacks, o lugar vem com o jogo dele: "12:16".
    var from = f["lugar"].ToString().Split(':') is [var g, var spot] ? (Game: Number(g), Place: Number(spot)) : (null, null);
    var met = f.ContainsKey("temOrigem") ? new MetEdit(MetLocation: from.Place ?? Field("local"), MetLevel: Field("localNivel"), MetDate: f["data"].ToString(), Version: from.Game ?? Field("versao"), Language: Field("idioma"),
        Fateful: f.ContainsKey("lugar") ? null : f["fateful"] == "true", TID: Field("tid"), SID: Field("sid")) : null;
    var looks = Many("concurso") is { Count: 6 } contest && contest.All(c => c is >= 0 and <= 255) ? new CosmeticEdit(ContestStats: contest, Markings: Many("marca")) : null;
    return new(new(Species: Field("especie"), Nickname: f.ContainsKey("apelido") ? f["apelido"].ToString() : null, Level: Field("nivel"), Nature: Field("natureza"), Ability: Field("habilidade"), HeldItem: Field("item"),
        Move1: moves?[0], Move2: moves?[1], Move3: moves?[2], Move4: moves?[3], IVs: Many("iv"), EVs: Many("ev"), IsShiny: f.ContainsKey("cor") ? f["cor"] == "1" : null, Ball: Field("bola"),
        OriginalTrainer: f.ContainsKey("treinador") ? f["treinador"].ToString() : null, Gender: Field("sexo"), Friendship: Field("amizade")),
        Field("forma"), Many("ppup"), f.ContainsKey("pokerus") && Enum.TryParse<PokerusStatus>(f["pokerus"], out var virus) ? virus : null, met, looks,
        f.ContainsKey("temFitas") ? f["fita"].OfType<string>().Select(x => x.Split('=')).Where(x => x.Length == 2).ToDictionary(x => x[0], x => Number(x[1]) ?? 0) : null);
}

static IResult OneOf(SaveCatalog catalog, string id, string? v, Func<ISaveEngineSession, Place, IResult> use) =>
    catalog.Find(id) is { Description: not null } entry && Place.Parse(v) is { } place
        ? catalog.Read(entry, session => session.Snapshot.Slots.Any(s => s.Box == place.Box && s.Slot == place.Slot && s is { Species: not null, IsLegal: true }) ? use(session, place) : Results.NotFound())
        : Results.NotFound();

// Os formulários de um save: gravam e voltam para a página de onde saíram.
void Tool(string action, string page, Func<Editor, string, string, IFormCollection, Operation> act) =>
    app.MapPost($"/save/{{id}}/{action}", IResult (string id, IFormCollection form, Editor editor) =>
    {
        var back = $"{Page(id)}/{page}".TrimEnd('/');
        var place = Place.Parse(form["v"]) is { } p ? $"v={p}" : "";
        return Attempt(() => act(editor, id, form["h"].ToString(), form), done => $"{back}?{(place.Length > 0 ? place + "&" : "")}feito={done.Id}", $"{back}?{place}".TrimEnd('?'));
    });

// A tela de onde o Pokémon foi arrastado, como "id do save.caixa.caixa do banco".
static string? Screen(string at, Operation done) => at == "legalidade" ? $"/banco/legalidade?feito={done.Id}" : PKServer.Web.Components.Pages.MovePage.BetweenLink(at, $"&feito={done.Id}") is { } between ? between : at.Split('.') is [var id, var game, var bank] && id.All(char.IsAsciiHexDigitLower) && Number(game) is { } g && Number(bank) is { } b
    ? $"/save/{id}?caixa={g}&banco={b}&feito={done.Id}#caixas" : null;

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
