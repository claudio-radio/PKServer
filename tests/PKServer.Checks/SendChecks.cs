using System.Net;
using System.Text;
using PKServer.Web;

/// <summary>O envio ao RomM, contra uma API de mentira que guarda os arquivos na pasta como o RomM faz.</summary>
internal static class SendChecks
{
    private sealed class Fake(string romm) : HttpMessageHandler
    {
        public readonly List<string> Asked = [], Files = [];
        public HttpStatusCode Answer = HttpStatusCode.Created;
        public bool Corrupt, Down;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (Down) throw new HttpRequestException("fora do ar");
            var query = request.RequestUri!.PathAndQuery;
            Asked.Add($"{request.Method} {query} {request.Headers.Authorization}");
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Corrupt ? [1] : File.ReadAllBytes(Path.Combine(romm, Files[int.Parse(query.Split('/')[3])]))) };
            if (Answer != HttpStatusCode.Created) return new(Answer);
            var body = await request.Content!.ReadAsByteArrayAsync(stop);
            // Cabeçalho da parte, linha em branco, arquivo, fim.
            var start = body.AsSpan().IndexOf("\r\n\r\n"u8) + 4;
            var head = Encoding.UTF8.GetString(body, 0, start);
            Asked.Add(head);
            var end = body.AsSpan().LastIndexOf("\r\n--"u8);
            var name = $"ana/saves/gba/7/mgba/novo {Files.Count}.srm";
            File.WriteAllBytes(Path.Combine(romm, name), body[start..end]);
            Files.Add(name);
            return new(HttpStatusCode.Created) { Content = new StringContent($$"""{"id": {{Files.Count - 1}}, "full_path": "users/{{name}}"}""") };
        }
    }

    public static void Run(Action<string, bool> check)
    {
        var root = Directory.CreateTempSubdirectory("pkserver-envio-").FullName;
        try
        {
            var (romm, copy, data) = (Path.Combine(root, "romm"), Path.Combine(root, "copia"), Path.Combine(root, "dados"));
            const string path = "ana/saves/gba/7/mgba/Pokémon X [2026-12-28_16-39-28-449].srm";
            foreach (var folder in new[] { romm, copy }) Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
            var (old, mine, played) = (Synthetic.FireRed(), Synthetic.Emerald(), Synthetic.RubySapphire());
            File.WriteAllBytes(Path.Combine(romm, path), old);
            File.SetLastWriteTimeUtc(Path.Combine(romm, path), DateTime.UtcNow.AddHours(-5));
            var ledger = new Ledger(new DiskFiles(), copy, data);
            var sync = new RommSync(ledger, romm, copy, data);
            sync.Run(TimeSpan.Zero);
            var fake = new Fake(romm);
            var client = RommSender.Client("http://romm:8080", "rmm_x");
            var http = new HttpClient(fake) { BaseAddress = client.BaseAddress, DefaultRequestHeaders = { Authorization = client.DefaultRequestHeaders.Authorization } };
            var sender = new RommSender(sync, ledger, http, romm, data);
            string Refused(string hash, bool anyway = false)
            {
                try { sender.Send(path, hash, anyway).GetAwaiter().GetResult(); return ""; }
                catch (RefusedException refused) { return refused.Message; }
            }
            int Count() => Directory.EnumerateFiles(romm, "*", SearchOption.AllDirectories).Count();
            check("enviar: nada pendente sem mudança", !sender.StateOf(path).Pending && Refused(Ledger.HashOf(old)!).Contains("já tem"));

            ledger.Apply("Mudança", [new(Area.Saves, path, "x", old, mine)]);
            var hash = Ledger.HashOf(mine)!;
            check("enviar: mudança fica pendente", sender.StateOf(path) == new SendState(true, null) && Refused("outro").Contains("mudou"));
            fake.Answer = HttpStatusCode.Forbidden;
            var denied = Refused(hash).Contains("chave");
            fake.Down = true;
            check("enviar: falhas não mudam nada", denied && Refused(hash).Contains("falar com o RomM") && Count() == 1 && sender.StateOf(path).Pending);
            (fake.Answer, fake.Down, fake.Corrupt) = (HttpStatusCode.Created, false, true);
            check("enviar: confere o que ficou lá", Refused(hash).Contains("diferente") && sender.StateOf(path) == new SendState(false, null));
            File.Delete(Path.Combine(romm, fake.Files[0]));
            fake.Corrupt = false;

            // Jogou lá depois da última busca: só com o aviso aceito.
            var other = Path.Combine(romm, "ana/saves/gba/7/mgba/jogado.srm");
            File.WriteAllBytes(other, played);
            check("enviar: save mais novo lá pede confirmação", sender.StateOf(path) is { Pending: true, Newer: not null } && Refused(hash).Contains("mais novo") && Count() == 2);
            var there = sender.Send(path, hash, true).GetAwaiter().GetResult();
            check("enviar: vira versão nova e o resto fica", Count() == 3 && File.ReadAllBytes(Path.Combine(romm, there)).SequenceEqual(mine) && File.ReadAllBytes(Path.Combine(romm, path)).SequenceEqual(old)
                && File.ReadAllBytes(other).SequenceEqual(played) && !sender.StateOf(path).Pending);
            check("enviar: jogo, núcleo, nome e chave certos", fake.Asked.Any(a => a == "POST /api/saves?rom_id=7&slot=autosave&emulator=mgba Bearer rmm_x") && fake.Asked.Any(a => a.Contains("filename=\"Pokémon X.srm\"")));
            sync.Run(TimeSpan.Zero);
            var again = Synthetic.FireRed();
            again[100] ^= 1;
            ledger.Apply("Mudança", [new(Area.Saves, there, "x", mine, again)]);
            check("enviar: a versão enviada volta pela busca e pode mudar de novo", sender.StateOf(there) == new SendState(true, null) && new RommSender(sync, ledger, http, romm, data).StateOf(path) == new SendState(false, null));
        }
        finally { Directory.Delete(root, true); }
    }
}
