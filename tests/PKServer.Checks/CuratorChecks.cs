using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;
using PKServer.Web;

/// <summary>Juntar, ordenar, etiquetar e restaurar o banco; cobertura das gerações; time sorteado.</summary>
internal static class CuratorChecks
{
    private const string Red = "a/FireRed.sav", Emerald = "b/Emerald.sav", Glass = "c/Emerald Seaglass.srm", Soul = "d/Heart and Soul.srm", Boundless = "g/Boundless Black 2.sav", Platinum = "e/Platinum.sav";

    public static void Run(Action<string, bool> check)
    {
        using var lab = new WriteChecks.Lab();
        void Add(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(lab.Saves, path))!);
            File.WriteAllBytes(Path.Combine(lab.Saves, path), bytes);
        }
        Add(Glass, ExtraChecks.Hack());
        Add(Soul, ExtraChecks.HeartAndSoul());
        Add(Platinum, BankChecks.Ds(GameVersion.Pt, Species.Garchomp));
        Add(Boundless, BankChecks.BoundlessSave());
        var editor = new Editor(lab.Mover);
        void Works(string what, Func<bool> act)
        {
            try { check(what, act()); }
            catch (Exception error) { check($"{what}: {error.GetType().Name} {error.Message}", false); }
        }
        SaveEntry Entry(string save) => lab.Catalog.Find(lab.Id(save))!;
        T Read<T>(string save, Func<ISaveEngineSession, T> read) => lab.Catalog.Read(Entry(save), read);
        bool Refuses(Action act) { try { act(); return false; } catch (RefusedException) { return true; } }
        SaveEntry[] All() => [Entry(Red), Entry(Emerald), Entry(Glass), Entry(Soul), Entry(Platinum), Entry(Boundless)];
        string Files() => string.Join("|", new[] { Red, Emerald, Glass, Soul, Platinum, Boundless }.Select(lab.Hash));
        List<MonView> Mons() => [.. lab.Bank.All().Select(e => lab.Bank.View(e)!)];
        var files = Files();
        var origin = lab.State();

        // Cada um com seu número interno, como em um jogo de verdade.
        Works("juntar: copia o que falta sem mexer nos saves", () =>
        {
            lab.Mover.Collect(All());
            var keys = All().SelectMany(s => lab.Catalog.Read(s, x => x.Snapshot.Slots.Where(y => y is { Species: not null, IsEgg: false }).Select(y => SaveView.Mon(x, y).Key).ToList())).Distinct().Count();
            Console.WriteLine($"      {lab.Bank.All().Count} no banco, {keys} diferentes nos saves; {string.Join(", ", lab.Bank.Names().Skip(10))}");
            return Files() == files && lab.Bank.All().Count > 5 && Mons().Select(m => m.Key).Distinct().Count() == lab.Bank.All().Count && lab.Bank.Names().Skip(10).Any(n => n.StartsWith("Emerald Seaglass") || n.Contains("Seaglass"));
        });
        Works("juntar: de novo não repete", () => Refuses(() => lab.Mover.Collect(All())));
        Works("ordenar o banco inteiro", () =>
        {
            var had = lab.Bank.All().Select(e => e.Id).Order().ToList();
            lab.Mover.SortBank(null, "nivel");
            var all = lab.Bank.All();
            return all.Select(e => e.Id).Order().SequenceEqual(had) && all.Select((e, i) => e.Box * 30 + e.Slot == i).All(x => x) && Mons().Zip(Mons().Skip(1), (a, b) => a.Level >= b.Level).All(x => x);
        });
        Works("ordenar: já ordenado", () => Refuses(() => lab.Mover.SortBank(null, "nivel")));
        Works("ordenar uma caixa", () => { lab.Mover.SortBank(0, "nome"); var names = lab.Bank.All().Where(e => e.Box == 0).Select(e => lab.Bank.View(e)!.Species).ToList(); return names.SequenceEqual(names.Order(StringComparer.Ordinal)); });
        Works("etiquetas e anotação", () =>
        {
            var (a, b) = (lab.Bank.All()[0].Id, lab.Bank.All()[1].Id);
            lab.Mover.Label([a], " Favorito, time 1, favorito", "herói da liga");
            lab.Mover.Label([a, b], "time 2", null, add: true);
            return lab.Bank.Find(a) is { Tags: ["favorito", "time 1", "time 2"], Note: "herói da liga" } && lab.Bank.Find(b)!.Tags is ["time 2"] && Refuses(() => lab.Mover.Label([a], new string('x', 30), null));
        });
        Works("etiquetas: editar e mudar de vaga mantém", () =>
        {
            var a = lab.Bank.All()[0];
            editor.Edit(Mover.BankId, "", [a.Id], new(new(Nickname: "Zé")), true);
            lab.Mover.Move(new(Mover.BankId, "", [a.Id], Mover.BankId, "", new Place(20, 3)));
            return lab.Bank.Find(a.Id) is { Tags.Count: 3, Note: "herói da liga", Box: 20 };
        });
        Works("backup: apagar e restaurar", () =>
        {
            var zip = lab.Mover.BackUpBank();
            var before = lab.Bank.All().Select(e => $"{e.Id}{e.Place}{Ledger.HashOf(e.Data)}{e.Note}").Order().ToList();
            var gone = lab.Bank.All().Take(4).Select(e => e.Id).ToList();
            lab.Mover.Delete(Mover.BankId, "", gone);
            lab.Mover.RestoreBank(new MemoryStream(zip));
            return lab.Bank.All().Select(e => $"{e.Id}{e.Place}{Ledger.HashOf(e.Data)}{e.Note}").Order().SequenceEqual(before) && Refuses(() => lab.Mover.RestoreBank(new MemoryStream(zip)));
        });
        Works("backup: em um banco novo", () =>
        {
            var zip = lab.Mover.BackUpBank();
            var ledger = new Ledger(new DiskFiles(), lab.Saves, Path.Combine(lab.Root, "novo"), Path.Combine(lab.Root, "banco-novo"));
            var bank = new Bank(ledger, lab.Catalog);
            new Mover(lab.Catalog, ledger, bank).RestoreBank(new MemoryStream(zip));
            return bank.All().Select(e => e.Id).SequenceEqual(lab.Bank.All().Select(e => e.Id)) && bank.Names().SequenceEqual(lab.Bank.Names());
        });
        Works("backup: lixo recusado", () =>
        {
            var state = lab.State();
            var evil = Exports.Zip([("../fora.json", "{}"u8.ToArray()), ("x.json", "[]"u8.ToArray()), ($"{Guid.NewGuid():N}.json", """{"Id":"abc","Data":"AAAA"}"""u8.ToArray())]);
            return Refuses(() => lab.Mover.RestoreBank(new MemoryStream([1, 2, 3]))) && Refuses(() => lab.Mover.RestoreBank(new MemoryStream(evil))) && lab.State() == state;
        });

        foreach (var (name, save) in new[] { ("Seaglass", Glass), ("Heart and Soul", Soul), ("Boundless", Boundless), ("FireRed", Red) })
            Works($"cobertura: {name}", () =>
            {
                var (rows, items) = Read(save, Coverage.Of);
                Console.WriteLine($"      {name}: espécies {string.Join(" ", rows.Select(r => $"{r.Species.Has}/{r.Species.Of}"))}; golpes {string.Join(" ", rows.Select(r => $"{r.Moves.Has}/{r.Moves.Of}"))}; habilidades {string.Join(" ", rows.Select(r => $"{r.Abilities.Has}/{r.Abilities.Of}"))}; itens {items}");
                return name == "FireRed" ? rows[2].Species == (135, 135) && rows[3].Species.Has == 0 && rows[8].Moves.Has == 0 : rows[8] is { Species.Has: 120, Moves.Has: > 20, Abilities.Has: > 20 } && items > 400;
            });
        Works("cobertura: busca", () => Read(Glass, s => Coverage.Find(s, "moonblast")).Any(f => f is { Kind: "Golpe", Has: true }) && Read(Red, s => Coverage.Find(s, "moonblast")).Any(f => f is { Kind: "Golpe", Has: false }));

        Works("buscar do RomM", () =>
        {
            var romm = Path.Combine(lab.Root, "romm");
            var (copy, data) = (Path.Combine(lab.Root, "copia-romm"), Path.Combine(lab.Root, "dados-romm"));
            Directory.CreateDirectory(copy);
            var ledger = new Ledger(new DiskFiles(), copy, data);
            var old = DateTime.UtcNow.AddHours(-3);
            void Play(string name, byte[] bytes, DateTime? at = null)
            {
                var file = Path.Combine(romm, "ana/saves/gba/1", name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
                File.SetLastWriteTimeUtc(file, at ?? old);
            }
            byte[] Mine(string name) => File.ReadAllBytes(Path.Combine(copy, "ana/saves/gba/1", name));
            string Romm() => string.Join('|', Directory.EnumerateFiles(romm, "*", SearchOption.AllDirectories).Order().Select(f => $"{f} {File.GetLastWriteTimeUtc(f):O} {Ledger.HashOf(File.ReadAllBytes(f))}"));
            var (one, two, three) = (Synthetic.FireRed(), Synthetic.Emerald(), Synthetic.RubySapphire());
            var sync = new RommSync(ledger, romm, copy, data);
            var none = sync.Run(TimeSpan.Zero).Problem is not null; // A pasta ainda não existe.
            Play("jogo.srm", one);
            Play("foto.state", two);
            Play("agora.srm", two, DateTime.UtcNow);
            var before = Romm();
            var first = sync.Run(TimeSpan.FromSeconds(30));
            var came = first is { New: 1, Waiting: 1, Problem: null } && Mine("jogo.srm").SequenceEqual(one) && !File.Exists(Path.Combine(copy, "ana/saves/gba/1/foto.state"))
                && Math.Abs((File.GetLastWriteTimeUtc(Path.Combine(copy, "ana/saves/gba/1/jogo.srm")) - old).TotalSeconds) < 2 && Romm() == before;
            var still = sync.Run(TimeSpan.Zero) is { New: 1 } && sync.Run(TimeSpan.Zero) is { New: 0, Updated: 0, Both: 0, Waiting: 0 };
            // Jogou mais: atualiza. Vale também depois de reiniciar o app.
            Play("jogo.srm", two, old.AddHours(1));
            sync = new RommSync(ledger, romm, copy, data);
            var newer = sync.Run(TimeSpan.Zero) is { Updated: 1, New: 0 } && Mine("jogo.srm").SequenceEqual(two);
            // Mudou só no app: fica. Depois mudou lá também: ficam os dois.
            File.WriteAllBytes(Path.Combine(copy, "ana/saves/gba/1/jogo.srm"), one);
            var kept = sync.Run(TimeSpan.Zero) is { Updated: 0, Both: 0 } && new RommSync(ledger, romm, copy, data).Run(TimeSpan.Zero) is { Updated: 0, Both: 0 } && Mine("jogo.srm").SequenceEqual(one);
            Play("jogo.srm", three, old.AddHours(2));
            var both = sync.Run(TimeSpan.Zero) is { Both: 1, Updated: 0 } && Mine("jogo.srm").SequenceEqual(one)
                && Directory.EnumerateFiles(Path.Combine(copy, "ana/saves/gba/1"), "jogo (RomM *).srm").Single() is var other && File.ReadAllBytes(other).SequenceEqual(three);
            // Apagado aqui de propósito: não volta. E desfazer a busca devolve o que havia.
            File.Delete(Path.Combine(copy, "ana/saves/gba/1/agora.srm"));
            var gone = sync.Run(TimeSpan.Zero) is { New: 0 } && !File.Exists(Path.Combine(copy, "ana/saves/gba/1/agora.srm"));
            ledger.Undo(ledger.History()[0].Id, false);
            var undone = sync.Run(TimeSpan.Zero) is { New: 0, Both: 0 } && Directory.EnumerateFiles(Path.Combine(copy, "ana/saves/gba/1")).Count() == 1;
            Directory.Delete(Path.Combine(copy, "ana"), true);
            if (!(none && came && still && newer && kept && both && gone && undone)) Console.WriteLine($"      {none} {came} {still} {newer} {kept} {both} {gone} {undone} {first}");
            return none && came && still && newer && kept && both && gone && undone;
        });
        Works("sigla do jogo de origem", () => new[] { ("Emerald Flow v1.0.0 beta (CF)", "E"), ("Emerald (ANA)", "E"), ("FireRed / LeafGreen (Ruby)", "FL"), ("Pokémon FireRed & LeafGreen+ (Flipwav)", "FL"), ("seaglass v3.0 (Emerald)", "SG"),
            ("Black 2 (X)", "B2"), ("Pokemon Unbound", "UB"), ("Coisa Nova (Emerald)", "*"), ("Soul Gold", "SGD") }.All(x => GameTag.Of(x.Item1) == x.Item2) && GameTag.Of(null) is null);
        Works("banco: favoritos, nomes padrão e repetidos", () =>
        {
            var state = lab.State();
            List<Operation> did = [];
            var collection = new Collection(lab.Catalog, new ExtraChecks.Provider(lab.Bank));
            did.Add(lab.Mover.Create(new(lab.Id(Red), lab.Hash(Red), new(60, 0), true, "", 25, 30)));
            var one = lab.Bank.Layout().At[new(60, 0)].Id;
            did.Add(lab.Mover.Create(new(lab.Id(Red), lab.Hash(Red), new(60, 1), true, "", 26, 40)));
            var two = lab.Bank.Layout().At[new(60, 1)].Id;
            var editor = new Editor(lab.Mover);
            foreach (var id in new[] { one, two }) did.Add(editor.Edit(Mover.BankId, Ledger.HashOf(lab.Bank.Find(id)!.Data)!, [id], new(new(Nickname: "Zapinho")), true));
            var paired = collection.LookAlikes().Any(g => g.Count == 2 && g.All(o => o.Banked!.Id == one || o.Banked.Id == two));
            did.Add(lab.Mover.SetFavorite([one, two], true));
            var loved = collection.All().Count(o => o.Banked?.Favorite == true) == 2;
            did.Add(lab.Mover.KeepOne(two, [one, two]));
            var kept = lab.Bank.Find(one) is null && lab.Bank.Find(two) is { Favorite: true };
            did.Add(lab.Mover.RenameBankBox(60, "FireRed 1"));
            did.Add(lab.Mover.ResetBankNames(60));
            var named = lab.Bank.Names()[60] == "Caixa 61";
            foreach (var operation in Enumerable.Reverse(did)) lab.Ledger.Undo(operation.Id, false);
            return paired && loved && kept && named && lab.State() == state;
        });

        // O que saiu em gerações novas precisa atravessar de uma romhack para outra.
        foreach (var (name, from, to) in new[] { ("Seaglass → Heart and Soul", Glass, Soul), ("Heart and Soul → Boundless", Soul, Boundless), ("Boundless → Seaglass", Boundless, Glass) })
            Works($"geração 9 atravessa: {name}", () =>
            {
                lab.Mover.Create(new(lab.Id(from), lab.Hash(from), new(10, 0), false, $"Annihilape @ {(from == Boundless || to == Boundless ? "Heavy-Duty Boots" : "Covert Cloak")}\nAbility: Defiant\nLevel: 50\nAdamant Nature\n- {(from == Boundless ? "Stomping Tantrum" : "Rage Fist")}\n- Drain Punch\n- Shadow Claw\n- Bulk Up"));
                lab.Mover.Adapt(new(lab.Id(from), lab.Hash(from), ["10.0"], lab.Id(to), lab.Hash(to), new Place(10, 5)));
                var now = Read(to, s => SaveView.Mon(s, s.Snapshot.Slots.First(x => x is { Box: 10, Slot: 5 })));
                Console.WriteLine($"      {now.Species} @ {now.Item}, {now.Ability}, {now.Nature}: {string.Join(", ", now.Moves)}");
                return now is { Species: "Annihilape", Item: "Covert Cloak" or "Heavy-Duty Boots", Ability: "Defiant", Nature: "Adamant", Level: 50 } && (now.Moves.Contains("Rage Fist") || from == Boundless || to == Boundless) && now.Moves.Count == 4;
            });
        foreach (var (name, save, generation) in new[] { ("FireRed", Red, 1), ("Seaglass", Glass, 9), ("Boundless", Boundless, 8), ("Platinum", Platinum, 4) })
            Works($"sortear: {name}", () =>
            {
                lab.Mover.Roll(new(lab.Id(save), lab.Hash(save), new(6, 0), false, "", Level: 5), 6, generation, false);
                var team = Read(save, s => s.Snapshot.Slots.Where(x => x is { Box: 6, Species: not null }).Select(x => SaveView.Mon(s, x)).ToList());
                Console.WriteLine($"      {string.Join(", ", team.Select(m => $"{m.Species} {m.Level}"))}");
                return team.Count == 6 && team.All(m => Coverage.GenerationOf(m.SpeciesId) == generation && m.Moves.Count > 0) && team.Select(m => m.SpeciesId).Distinct().Count() == 6 && team.All(m => Read(save, x => Coverage.Strength(x, m.SpeciesId)) < 570);
            });
        Works("sortear: geração que o jogo não tem", () => Refuses(() => lab.Mover.Roll(new(lab.Id(Red), lab.Hash(Red), new(8, 0), false, "", Level: 5), 6, 7, false)));
        check("linhas evolutivas das 9 gerações", Family.Line(18).SequenceEqual([18, 17, 16]) && Family.Line(901).SequenceEqual([901, 217, 216]) && Family.Line(1000).SequenceEqual([1000, 999]) && Family.Line(6).SequenceEqual([6, 5, 4]) && Family.Line(292)[^1] == 290);
        check("TM com o nome do golpe", Coverage.ItemLabel(3, "TM26") == "TM26 Earthquake" && Coverage.ItemLabel(4, "TM92") == "TM92 Trick Room" && Coverage.ItemLabel(5, "TM26") == "TM26 Earthquake" && Coverage.ItemLabel(3, "Potion") == "Potion");
        Works("cuidar do banco: desfazer tudo volta ao começo", () =>
        {
            var history = lab.Ledger.History();
            foreach (var operation in history.Where(o => o is { Undoes: null, State: OperationState.Done } && history.All(h => h.Undoes != o.Id)).ToList()) lab.Ledger.Undo(operation.Id, false);
            return lab.State() == origin;
        });
    }
}
