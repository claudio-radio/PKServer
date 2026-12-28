using System.Buffers.Binary;
using PKForge.Engine;
using PKForge.Engine.BoundlessBlack2;
using PKHeX.Core;
using PKServer.Web;

/// <summary>Banco com caixas, cópia, adaptação entre jogos e saves de DS.</summary>
internal static class BankChecks
{
    private const string Red = "a/FireRed.sav", Emerald = "b/Emerald.sav", Glass = "c/Emerald Seaglass.srm", Soul = "d/Heart and Soul.srm",
        Platinum = "e/Platinum.sav", Black2 = "f/Black 2.sav", Boundless = "g/Boundless Black 2.sav";

    public static void Run(Action<string, bool> check)
    {
        using (var lab = new WriteChecks.Lab())
        {
            var origin = lab.State();
            lab.Mover.Move(lab.Request(Red, ["0.0", "0.29"], Mover.BankId, "3.5") with { Copy = true });
            check("banco: copiar não mexe no jogo", lab.In(Red).Count == 5 && Layout(lab) == "4.6:Bulbasaur 4.7:Mewtwo");
            lab.Move(Red, ["0.0"], Mover.BankId);
            check("banco: sem escolher, vai para a primeira vaga", Layout(lab) == "1.1:Bulbasaur 4.6:Bulbasaur 4.7:Mewtwo");
            check("banco: vaga ocupada recusada", Refuses(() => lab.Move(Red, ["0.29"], Mover.BankId, "3.5")));
            string Id(int box, int slot) => lab.Bank.Layout().At[new Place(box, slot)].Id;
            lab.Mover.Move(new(Mover.BankId, "", [Id(3, 6)], Mover.BankId, "", new Place(0, 0)));
            check("banco: trocar duas vagas", Layout(lab) == "1.1:Mewtwo 4.6:Bulbasaur 4.7:Bulbasaur");
            lab.Mover.Move(new(Mover.BankId, "", [Id(3, 5), Id(3, 6)], Mover.BankId, "", new Place(9, 29)));
            check("banco: mover vários passa de caixa", Layout(lab) == "1.1:Mewtwo 10.30:Bulbasaur 11.1:Bulbasaur" && lab.Bank.Names().Count == 11);
            lab.Mover.RenameBankBox(0, "Lendários");
            lab.Mover.RenameBankBox(11, "Nova");
            check("banco: nomes e caixa nova", lab.Bank.Names() is ["Lendários", ..] && lab.Bank.Names()[^1] == "Nova" && lab.Bank.Names().Count == 12);
            check("banco: nome vazio recusado", Refuses(() => lab.Mover.RenameBankBox(0, "  ")));
            lab.Mover.Move(new(Mover.BankId, "", [Id(0, 0)], lab.Id(Emerald), lab.Hash(Emerald), new Place(0, 0), Copy: true));
            check("banco: copiar para o jogo deixa no banco", lab.In(Emerald).Contains("c1.1:Mewtwo") && Layout(lab).Contains("Mewtwo"));
            lab.Mover.DeleteFromBank(Id(0, 0));
            check("banco: apagar", !Layout(lab).Contains("Mewtwo"));
            foreach (var operation in lab.Ledger.History().Where(o => o.Undoes is null).ToList()) lab.Ledger.Undo(operation.Id, false);
            check("banco: desfazer tudo", lab.State() == origin);

            // Copiar a caixa inteira e colar, com as mesmas posições.
            string[] whole = [.. lab.In(Red).Where(m => m.StartsWith("c1.")).Select(m => $"0.{int.Parse(m[3..m.IndexOf(':')]) - 1}")];
            lab.Mover.Move(lab.Request(Red, whole, Mover.BankId, "1.0") with { Copy = true, Shape = true });
            check("caixa inteira: copiada nas mesmas posições", whole.Length > 1 && Layout(lab) == string.Join(" ", lab.In(Red).Where(m => m.StartsWith("c1.")).Select(m => "2" + m[2..])));
            check("caixa inteira: só cabe em caixa livre", Refuses(() => lab.Mover.Move(lab.Request(Red, whole, Mover.BankId, "1.0") with { Copy = true, Shape = true })));
            lab.Mover.Move(new(Mover.BankId, "", [.. lab.Bank.All().Select(e => e.Id)], lab.Id(Emerald), lab.Hash(Emerald), new Place(11, 0), Copy: true, Shape: true));
            check("caixa inteira: colada no jogo", lab.In(Emerald).Where(m => m.StartsWith("c12.")).Select(m => m[4..]).SequenceEqual(lab.In(Red).Where(m => m.StartsWith("c1.")).Select(m => m[3..])));

            var shared = Path.Combine(lab.Root, "meu-banco");
            var first = new Ledger(new DiskFiles(), lab.Saves, lab.Data, shared);
            new Mover(lab.Catalog, first, new Bank(first, lab.Catalog)).Move(lab.Request(Red, ["0.0"], Mover.BankId, null) with { Copy = true });
            var later = new Ledger(new DiskFiles(), lab.Saves, Path.Combine(lab.Root, "outra-copia"), shared);
            check("banco: sobrevive a uma cópia nova dos saves", new Bank(later, lab.Catalog).All().Count == 1 && later.History().Count == 0);
        }

        using (var lab = new WriteChecks.Lab())
        {
            void Add(string path, byte[] bytes)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(lab.Saves, path))!);
                File.WriteAllBytes(Path.Combine(lab.Saves, path), bytes);
            }
            Add(Glass, ExtraChecks.Hack());
            Add(Soul, ExtraChecks.HeartAndSoul());
            Add(Platinum, Ds(GameVersion.Pt, Species.Garchomp));
            Add(Black2, Ds(GameVersion.B2, Species.Haxorus));
            Add(Boundless, BoundlessSave());
            foreach (var path in new[] { Platinum, Black2, Boundless })
            {
                var entry = lab.Catalog.Find(lab.Id(path))!;
                check($"DS: {path[2..^4]} aberto e gravável", entry.Problem is null && lab.Mover.WhyReadOnly(entry) is null);
                if (entry.Problem is not null || lab.Mover.WhyReadOnly(entry) is not null) Console.WriteLine($"      {entry.Description?.GameName} {entry.Problem} {lab.Mover.WhyReadOnly(entry)}");
            }
            lab.Move(Platinum, ["0.0"], Platinum, "5.5");
            lab.Move(Platinum, ["5.5"], Mover.BankId);
            var chomp = lab.Bank.All().Single();
            lab.Move(Mover.BankId, [chomp.Id], Platinum, "0.0");
            check("DS: mover e passar pelo banco", lab.In(Platinum).Contains("c1.1:Garchomp") && chomp.Format == "PK4");
            lab.Mover.Move(lab.Request(Platinum, ["0.0"], Black2, "3.0") with { AcceptChanges = true, Copy = true });
            var sent = Exports.ReadMon(chomp.Data, "Garchomp.pk4");
            check("DS: arquivo .pk4 importado", sent is { Format: "PK4" } && sent.Value.Data.AsSpan(0, 136).SequenceEqual(chomp.Data.AsSpan(0, 136)) && Exports.ReadMon(new byte[136], "x.pk5") is null);
            check("DS: Platinum → Black 2 convertido", lab.In(Black2).Contains("c4.1:Garchomp"));
            lab.Mover.Move(lab.Request(Red, ["0.0"], Platinum, "2.0") with { AcceptChanges = true, Copy = true });
            check("GBA → DS convertido", lab.In(Platinum).Contains("c3.1:Bulbasaur"));

            // Começar um jogo com o banco inteiro, bem maior que o limite de uma escolha à mão.
            {
                var (saved, stored) = (lab.State(), lab.Bank.All().Select(e => e.Id).ToHashSet());
                foreach (var from in new[] { Red, Glass, Soul })
                {
                    string[] all = [.. lab.Catalog.Read(lab.Catalog.Find(lab.Id(from))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null }).Select(x => $"{x.Box}.{x.Slot}").Take(30).ToArray())];
                    for (var round = 0; round < 4; round++) lab.Mover.Move(lab.Request(from, all, Mover.BankId, null) with { Copy = true });
                }
                var full = lab.State();
                var count = lab.Bank.All().Count;
                foreach (var to in new[] { Platinum, Emerald, Black2, Glass })
                    foreach (var mode in Enum.GetValues<StartMode>())
                    {
                        var already = lab.In(to);
                        var ask = new StartRequest(lab.Id(to), lab.Hash(to), mode, []);
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var report = lab.Mover.RehearseStart(ask);
                        check($"banco inteiro: a prévia não grava ({to[2..^4]}, {mode})", lab.State() == full);
                        var operation = lab.Mover.StartWithBank(report.Token);
                        var now = lab.In(to);
                        check($"banco inteiro → {to[2..^4]} ({mode})", report.Guests.Count > 0 && report.Guests.Count + report.Left.Count + report.NoRoom == count
                            && already.All(now.Contains) && now.Count() == already.Count() + report.Guests.Count && lab.Bank.All().Count == count);
                        Console.WriteLine($"      {to[2..^4]} {mode}: {report.Guests.Count} entram, {report.Left.Count} não, {report.NoRoom} sem vaga, {report.Free} livres, {clock.ElapsedMilliseconds} ms; {string.Join(" | ", report.Left.Distinct().Take(4))}");
                        // Quem evoluiu além da geração do destino volta à forma que ele tem.
                        check($"banco inteiro: Sylveon volta a Eevee ({to[2..^4]}, {mode})", to == Glass || (report.Guests.Any(g => g.Mon.Species == "Sylveon" && g.Becomes == "Eevee") && report.Left.All(l => l.Why.Contains("não existe"))));
                        if (mode == StartMode.Five) check($"banco inteiro: todos no nível 5 ({to[2..^4]})", report.Guests.All(g => g.Level == 5));
                        if (to != Glass)
                        {
                            var eevee = lab.Catalog.Read(lab.Catalog.Find(lab.Id(to))!, s => s.Snapshot.Slots.Where(x => x.Species is not null).Select(x => s.ReadEntity(x.Box, x.Slot)).Where(d => d.SpeciesName == "Eevee").ToList());
                            var sylveon = lab.Bank.All().Select(e => lab.Mover.Alone(e, s => s.ReadEntity(0, 0))).First(d => d.SpeciesName == "Sylveon");
                            check($"banco inteiro: natureza, IVs, shiny e gênero ficam ({to[2..^4]}, {mode})", eevee.Count > 0 && eevee.Any(d => d.Nature == sylveon.Nature && d.IVs.SequenceEqual(sylveon.IVs) && d.IsShiny == sylveon.IsShiny && d.Gender == sylveon.Gender));
                        }
                        lab.Ledger.Undo(operation.Id, false);
                        check($"banco inteiro: desfeito ({to[2..^4]}, {mode})", lab.State() == full);
                    }
                var part = lab.Mover.RehearseStart(new(lab.Id(Platinum), lab.Hash(Platinum), StartMode.Five, [0]));
                check("banco inteiro: só as caixas marcadas", part.Guests.Count + part.Left.Count == lab.Bank.All().Count(e => e.Box == 0));
                var single = lab.Mover.RehearseStart(new(lab.Id(Glass), lab.Hash(Glass), StartMode.Five, [], OnePerLine: true));
                check("banco inteiro: um de cada linha", single.Repeated > 0 && single.Guests.Select(g => g.Becomes).Distinct().Count() == single.Guests.Count && single.Guests.Count + single.Left.Count + single.NoRoom + single.Repeated == count);
                check("banco inteiro: save mudado é recusado", Refuses(() => lab.Mover.RehearseStart(new(lab.Id(Platinum), "x", StartMode.Five, []))) && Refuses(() => lab.Mover.StartWithBank("x")) && lab.State() == full);
                var past = lab.Ledger.History().Select(o => o.Id).ToHashSet();
                void Rewind(int count = 1000)
                {
                    var undone = lab.Ledger.History().Select(o => o.Undoes).ToHashSet();
                    foreach (var operation in lab.Ledger.History().Where(o => o.Undoes is null && !past.Contains(o.Id) && !undone.Contains(o.Id)).Take(count).ToList()) lab.Ledger.Undo(operation.Id, false);
                }
                // O mesmo Pokémon no Platinum e no GBA: o banco fica com o de GBA.
                {
                    var marks = lab.Bank.All().Select(e => e.Id).ToHashSet();
                    var copy = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null }).Select(x => $"{x.Box}.{x.Slot}").First());
                    lab.Mover.Delete(Mover.BankId, "", [.. marks.Take(120)]);
                    if (lab.Bank.All().Count > 0) lab.Mover.Delete(Mover.BankId, "", [.. lab.Bank.All().Select(e => e.Id).Take(120)]);
                    lab.Mover.Move(lab.Request(Red, [copy], Platinum, "16.0") with { Copy = true, AcceptChanges = true });
                    SaveEntry[] pair = [lab.Catalog.Find(lab.Id(Platinum))!, lab.Catalog.Find(lab.Id(Red))!];
                    int From(int prefer)
                    {
                        lab.Mover.Collect(pair, prefer);
                        var (old, ds) = (lab.Bank.All().Count(e => e.Format == "PK3"), lab.Bank.All().Count(e => e.Format == "PK4"));
                        Rewind(1);
                        return old - ds;
                    }
                    check("juntar: a geração preferida vence no mesmo Pokémon", From(3) > From(4));
                    lab.Mover.Collect(pair, 0);
                    check("juntar: todas as versões", lab.Bank.All().Any(e => e.Format == "PK3" && lab.Bank.All().Any(o => o.Format == "PK4" && lab.Bank.View(o)!.Key == lab.Bank.View(e)!.Key)));
                    check("juntar: todas as versões, sem repetir a mesma", Refuses(() => lab.Mover.Collect(pair, 0)));
                }
                Rewind();
                var fitted = lab.Mover.RehearseStart(new(lab.Id(Platinum), lab.Hash(Platinum), StartMode.Five, [], OnePerLine: true, Legal: true));
                var fit = lab.Mover.StartWithBank(fitted.Token);
                Console.WriteLine($"      legalidade: {string.Join(" ", fitted.Guests.Select(g => $"{g.Becomes}={g.Fit}"))}");
                check("banco inteiro: ajusta para ficar legal", fitted.Guests.Any(g => g.Fit == Fit.Fixed) && lab.In(Platinum).Count() > 1);
                Rewind(1);
                lab.Mover.StartWithBank(lab.Mover.RehearseStart(new(lab.Id(Platinum), lab.Hash(Platinum), StartMode.Five, [], OnePerLine: true)).Token);
                int Wrong() => lab.Catalog.Read(lab.Catalog.Find(lab.Id(Platinum))!, s => new PKForge.Engine.LegalityService().Sweep(s).Count(r => !r.Valid));
                var (bad, whole) = (Wrong(), lab.In(Platinum));
                // Os mesmos, ainda sem ajuste, para o banco.
                var raw = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Platinum))!, x => x.Snapshot.Slots.Where(m => m is { Box: >= 0, Species: not null, IsEgg: false }).Select(m => $"{m.Box}.{m.Slot}").ToArray());
                lab.Mover.Move(lab.Request(Platinum, raw, Mover.BankId, "") with { Copy = true });
                lab.Mover.FixAll(lab.Id(Platinum), lab.Hash(Platinum));
                check("legalidade: ajustar todos", Wrong() < bad && lab.In(Platinum).SequenceEqual(whole));
                {
                    string Faces() => string.Join("|", lab.Bank.All().OrderBy(e => e.Id).Select(e => lab.Bank.View(e)).Select(m => $"{m!.Species} {m.Level} {m.Nature} {m.Trainer} {m.Shiny} {m.Nickname} {string.Join(',', m.IVs)}"));
                    int Off() => lab.Mover.CheckBank().Count(v => v is { Checked: true, Valid: false });
                    var (wrong, faces, spots) = (Off(), Faces(), string.Join("|", lab.Bank.All().Select(e => $"{e.Id}{e.Place}").Order()));
                    var once = lab.Mover.FixBank();
                    Console.WriteLine($"      banco: {lab.Mover.CheckBank().Count} no total, ilegais {wrong} → {Off()}");
                    check("banco: ajustar todos", Off() < wrong && Faces() == faces && string.Join("|", lab.Bank.All().Select(e => $"{e.Id}{e.Place}").Order()) == spots);
                    lab.Ledger.Undo(once.Id, false);
                    check("banco: desfazer o ajuste", Off() == wrong && Faces() == faces);
                }
                foreach (var to in new[] { Black2, Boundless }) lab.Mover.StartWithBank(lab.Mover.RehearseStart(new(lab.Id(to), lab.Hash(to), StartMode.Same, [])).Token);
                PlatinumChecks.SortAll(lab, check);
                Rewind(2);
                // Golpes de ovo: do GBA valem no Platinum; os que só existem no DS pedem um nascido lá.
                {
                    lab.Mover.Create(new(lab.Id(Red), lab.Hash(Red), new Place(13, 0), false, "", 1, 5));
                    lab.Mover.Move(lab.Request(Red, ["13.0"], Platinum, "17.0") with { Copy = true, AcceptChanges = true });
                    var at = new Place(17, 0);
                    Console.WriteLine($"      {lab.Catalog.Read(lab.Catalog.Find(lab.Id(Platinum))!, s => $"{s.GetMetInfo(17, 0)?.MetLocationName}, {new PKForge.Engine.LegalityService().Analyze(s, 17, 0).Valid}")}");
                    var (legal, other) = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Platinum))!, s => Mover.EggMoves(s, at));
                    Console.WriteLine($"      ovo, Bulbasaur do GBA no Platinum: {string.Join(", ", legal.Select(m => m.Name))} | {string.Join(", ", other.Select(m => m.Name))}");
                    check("golpes de ovo: separados pela origem", legal.Any(m => m.Name == "Charm") && other.Any(m => m.Name == "Leaf Storm"));
                }
                // Recomeçar em jogo original: nasce de ovo, passa na análise e aceita golpe de ovo.
                foreach (var to in new[] { Red, Platinum, Black2 })
                {
                    lab.Mover.Create(new(lab.Id(to), lab.Hash(to), new Place(13, 5), false, "", 2, 40));
                    var at = new Place(13, 5);
                    T Look<T>(Func<PKForge.Domain.ISaveEngineSession, T> see) => lab.Catalog.Read(lab.Catalog.Find(lab.Id(to))!, see);
                    var (old, ids) = (Look(s => s.ReadEntity(at.Box, at.Slot)), Look(s => s.GetMetInfo(at.Box, at.Slot).Ids));
                    new Editor(lab.Mover).Restart(lab.Id(to), lab.Hash(to), [at.ToString()], 5);
                    var (kid, met, report) = Look(s => (s.ReadEntity(at.Box, at.Slot), SaveView.Origin(s, at.Box, at.Slot), new PKForge.Engine.LegalityService().Analyze(s, at.Box, at.Slot)));
                    var free = Look(s => Mover.EggMoves(s, at).Legal);
                    Console.WriteLine($"      {to[2..^4]}: {old.SpeciesName} {old.Level} → {kid.SpeciesName} {kid.Level}, {met}; {string.Join(" | ", report.Valid ? [] : report.Lines.Take(3))}; ovo: {string.Join(", ", free.Select(m => m.Name))}");
                    check($"recomeçar: nasce de ovo e fica legal ({to[2..^4]})", report.Valid && met!.StartsWith("Nasceu de ovo") && free.Count > 3 && kid.Nature == old.Nature && kid.IVs.SequenceEqual(old.IVs) && kid.IsShiny == old.IsShiny
                        && kid.Gender == old.Gender && kid.OriginalTrainer == old.OriginalTrainer && Look(s => s.GetMetInfo(at.Box, at.Slot).Ids) == ids && kid.Ball == (int)PKHeX.Core.Ball.Poke);
                    // Um que só está cedo demais: a sugestão é nascer de ovo, no mesmo nível.
                    var early = new Place(13, 6);
                    lab.Mover.Create(new(lab.Id(to), lab.Hash(to), early, false, "", 353, 40));
                    new Editor(lab.Mover).Edit(lab.Id(to), lab.Hash(to), early, new(Level: 5, Move1: 282, Move2: 0, Move3: 0, Move4: 0), true);
                    lab.Mover.ChangeMons(lab.Id(to), lab.Hash(to), [early.ToString()], "Origem", (s, p) => s.ApplyMetEdit(p.Box, p.Slot, new(MetLevel: 5)));
                    var fix = new Legalizer(lab.Mover, lab.Catalog, lab.Bank).Preview(lab.Id(to), lab.Hash(to), early);
                    Console.WriteLine($"      sugestão: {fix.Before.Level} → {fix.After.Level}, {fix.After.Met}, {string.Join("/", fix.After.Moves)}: {fix.Note}");
                    check($"sugestão mantém o nível 5 ({to[2..^4]})", fix.After.Level == 5);
                    lab.Mover.Move(lab.Request(to, [at.ToString()], Mover.BankId, "") with { Copy = true });
                    var kept = lab.Bank.All().MaxBy(e => e.DepositedUtc)!;
                    new Editor(lab.Mover).Restart(Mover.BankId, "", [kept.Id], 5);
                    check($"recomeçar no banco ({to[2..^4]})", lab.Mover.CheckBank().Single(v => v.Entry.Id == kept.Id).Valid && lab.Mover.Alone(lab.Bank.Find(kept.Id)!, s => s.GetMetInfo(0, 0).Ids) == ids);
                }
                foreach (var to in new[] { Platinum, Red, Glass })
                {
                    var (where, was) = lab.Catalog.Read(lab.Catalog.Find(lab.Id(to))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null, IsEgg: false }).Select(x => (new Place(x.Box, x.Slot), s.ReadEntity(x.Box, x.Slot))).Last());
                    new Editor(lab.Mover).Restart(lab.Id(to), lab.Hash(to), [where.ToString()], 5);
                    var now = lab.Catalog.Read(lab.Catalog.Find(lab.Id(to))!, s => s.ReadEntity(where.Box, where.Slot));
                    check($"recomeçar no lugar ({to[2..^4]}, {was.SpeciesName} → {now.SpeciesName})", now.Level == 5 && now.EVs.Sum() == 0 && now.Nature == was.Nature && now.IVs.SequenceEqual(was.IVs) && (now.Species == Family.First(was.Species) || was.SpeciesName == "Snorlax"));
                }
                var banked = lab.Bank.All();
                foreach (var one in banked.Where(e => lab.Bank.View(e)!.Species is "Bulbasaur" or "Sylveon").GroupBy(e => lab.Bank.View(e)!.Species).Select(g => g.Select(e => e.Id).ToList()).ToList() is { Count: 2 } groups ? new[] { groups } : [])
                {
                    lab.Mover.KeepChosen([(one[0][1], one[0]), (one[1][0], one[1])]);
                    check("repetidos: ficar com os escolhidos de vários grupos", lab.Bank.Find(one[0][1]) is not null && lab.Bank.Find(one[1][0]) is not null && lab.Bank.All().Count == banked.Count - one[0].Count - one[1].Count + 2);
                }
                var late = lab.Mover.RehearseStart(new(lab.Id(Platinum), lab.Hash(Platinum), StartMode.Five, []));
                lab.Move(Platinum, ["0.0"], Platinum, "17.29");
                check("banco inteiro: prévia velha é recusada", Refuses(() => lab.Mover.StartWithBank(late.Token)));
                Rewind();
                foreach (var added in lab.Bank.All().Where(e => !stored.Contains(e.Id)).Select(e => e.Id).Chunk(100)) lab.Mover.Delete(Mover.BankId, "", added);
                check("banco inteiro: volta ao começo", lab.State() == saved);
            }

            // O caso de uso: um Pokémon de uma romhack recomeça em outra.
            Operation Adapt(string from, string item, string to, string at, AdaptWish? wish = null, int? level = null) =>
                lab.Mover.Adapt(new(from == Mover.BankId ? from : lab.Id(from), from == Mover.BankId ? "" : lab.Hash(from), [item], lab.Id(to), lab.Hash(to), Place.Parse(at)!.Value, wish, level));
            AdaptPlan Plan(string from, string item, string to, int? level = null, int? species = null) =>
                lab.Mover.PlanAdapt(new(lab.Id(from), lab.Hash(from), [item], lab.Id(to), lab.Hash(to), default, Level: level), species).Single();
            MonView See(string save, string at) => lab.Catalog.Read(lab.Catalog.Find(lab.Id(save))!, s => SaveView.Mon(s, s.Snapshot.Slots.First(x => $"{x.Box}.{x.Slot}" == at)));

            var plan = Plan(Glass, "-1.1", Emerald);
            check("adaptar: avisa golpes que faltam", plan.Problems.Any(p => p.Contains("Moonblast") && p.Contains("Tera Blast")) && plan.Wish.Moves.Contains(94));
            check("adaptar: só habilidades possíveis", plan.Abilities.Count > 0 && plan.Abilities.Any(a => a.Id == plan.Wish.Ability));
            var before = lab.In(Glass);
            Adapt(Glass, "-1.1", Emerald, "8.0", plan.Wish);
            check("adaptar: Seaglass → Emerald, original fica", See(Emerald, "8.0") is { Species: "Gardevoir", Level: 40 } && lab.In(Glass).SequenceEqual(before));

            // Nascido de ovo: tem de ser legal, com golpe de ovo, natureza, IVs e shiny escolhidos.
            AdaptPlan Egg(string from, string item, string to) => lab.Mover.PlanAdapt(new(lab.Id(from), lab.Hash(from), [item], lab.Id(to), lab.Hash(to), default, Egg: true)).Single();
            foreach (var (name, to, level) in new[] { ("Emerald", Emerald, 5), ("Platinum", Platinum, 1), ("Black 2", Black2, 1), ("Boundless Black 2", Boundless, 1) })
            {
                try
                {
                    var laid = Egg(Red, "-1.0", to);
                    var gift = laid.EggMoves.First(m => m.Name is "Belly Drum" or "Dragon Dance" or "Bite").Id;
                    var hatched = laid.Places.Count > 0 ? laid.Places[laid.Places.Count / 2] : null;
                    Adapt(Red, "-1.0", to, "9.5", laid.Wish with { Moves = [.. laid.Wish.Moves.Where(m => m > 0).Take(2), gift], IVs = [31, 31, 31, 31, 31, 31], Nature = 3, Shiny = true, HatchedAt = hatched?.Id });
                    var born = See(to, "9.5");
                    var (legal, why, met) = lab.Catalog.Read(lab.Catalog.Find(lab.Id(to))!, s =>
                    {
                        if (s is not SaveEngineSession) return (true, "", (string?)null);
                        var report = new LegalityService().Analyze(s, 9, 5);
                        // O save de teste tem zeros depois do nome do treinador; o jogo de verdade grava 0xFF.
                        return (report.Valid || report.Lines.All(l => l.Contains("terminator")), string.Join("; ", report.Lines), s.GetMetInfo(9, 5).MetLocationName);
                    });
                    check($"adaptar: nascido de ovo no {name} ({hatched?.Name}, {laid.Places.Count} lugares) {why}", born.Species == "Charmander" && born.Level == level && born.Shiny && born.IVs.Sum() == 186 && born.Moves.Count == 3 && legal && met == hatched?.Name);
                }
                catch (RefusedException refused) { check($"adaptar: nascido de ovo no {name}: {refused.Message}", false); }
            }
            check("adaptar: romhack sem ovo recusa", Refuses(() => Egg(Red, "-1.0", Glass)) && Plan(Red, "-1.0", Glass).EggMoves.Count > 0);
            foreach (var (name, to) in new[] { ("Seaglass", Glass), ("Heart and Soul", Soul), ("Platinum", Platinum), ("Emerald", Emerald) })
            {
                Adapt(Red, "-1.0", to, "9.6", Plan(Red, "-1.0", to, level: 5, species: 4).Wish with { IVs = [1, 2, 3, 4, 5, 6], EVs = [10, 20, 30, 40, 50, 60], Nature = 10, Shiny = true });
                var now = See(to, "9.6");
                check($"adaptar: IVs, EVs, natureza e shiny à mão no {name}", now.Shiny && now.IVs.SequenceEqual([1, 2, 3, 4, 5, 6]) && now.EVs.SequenceEqual([10, 20, 30, 40, 50, 60]) && now.Nature == "Timid");
            }

            var young = Plan(Red, "-1.0", Glass, level: 5, species: 4);
            check("adaptar: volta para a primeira forma", young.Wish is { Species: 4, Level: 5, KeepEvs: false } && young.Line.Select(l => l.Name).SequenceEqual(["Charizard", "Charmeleon", "Charmander"]));
            check("adaptar: recomeçar zera os EVs", !lab.Mover.PlanAdapt(new(lab.Id(Red), lab.Hash(Red), ["0.0"], lab.Id(Glass), lab.Hash(Glass), default, Level: 60, First: true)).Single().Wish.KeepEvs);
            foreach (var (name, to) in new[] { ("Seaglass", Glass), ("Heart and Soul", Soul), ("Boundless Black 2", Boundless), ("Platinum", Platinum), ("Black 2", Black2) })
            {
                try
                {
                    var wish = Plan(Red, "-1.0", to, level: 5, species: 4).Wish;
                    Adapt(Red, "-1.0", to, "9.9", wish);
                    var now = See(to, "9.9");
                    var from = See(Red, "-1.0");
                    check($"adaptar: Charizard 42 vira Charmander 5 no {name}", now is { Species: "Charmander", Level: 5, Moves.Count: > 0 } && now.IVs.SequenceEqual(from.IVs) && now.EVs.Sum() == 0);
                    if (now.Nature != from.Nature) check($"adaptar: natureza mantida no {name}", false);
                }
                catch (RefusedException refused) { check($"adaptar: Charizard → {name}: {refused.Message}", false); }
            }
            foreach (var (name, from, item, to, species) in new[]
            {
                ("Seaglass → Heart and Soul, geração 9", Glass, "13.27", Soul, "Ceruledge"), ("Heart and Soul → Boundless, geração 9", Soul, "13.27", Boundless, "Ceruledge"),
                ("Boundless → Seaglass", Boundless, "0.0", Glass, "Lucario"), ("Platinum → Seaglass", Platinum, "0.0", Glass, "Garchomp"),
            })
            {
                try
                {
                    Adapt(from, item, to, from == Platinum ? "6.1" : "6.0");
                    var now = See(to, from == Platinum ? "6.1" : "6.0");
                    check($"adaptar: {name}", now.Species == species && now.Level == See(from, item).Level);
                }
                catch (RefusedException refused) { check($"adaptar: {name}: {refused.Message}", false); }
            }
            string[] both = [.. lab.In(Glass).Where(m => m.StartsWith("c14.")).Select(m => $"13.{int.Parse(m[4..m.IndexOf(':')]) - 1}")];
            lab.Mover.Adapt(new(lab.Id(Glass), lab.Hash(Glass), both, lab.Id(Soul), lab.Hash(Soul), new Place(9, 0), Level: 1, First: true, Shape: true));
            check("adaptar: caixa inteira recomeça no nível 1", both.All(b => See(Soul, "9." + b[3..]).Level == 1) && See(Soul, "9.27").Species == "Charcadet");
            var state = lab.State();
            check("adaptar: espécie que o jogo não tem", Refuses(() => Adapt(Glass, "13.27", Emerald, "7.0")) && lab.State() == state);
            check("adaptar: golpe que o jogo não tem", Refuses(() => Adapt(Glass, "-1.1", Emerald, "7.0", plan.Wish with { Moves = [585] })) && lab.State() == state);
            check("adaptar: habilidade impossível", Refuses(() => Adapt(Glass, "-1.1", Emerald, "7.0", plan.Wish with { Ability = 25 })) && lab.State() == state);
            check("adaptar: espécie de outra linha", Refuses(() => Adapt(Glass, "-1.1", Emerald, "7.0", plan.Wish with { Species = 150 })) && lab.State() == state);
            check("adaptar: vaga ocupada", Refuses(() => Adapt(Glass, "-1.1", Emerald, "8.0", plan.Wish)) && lab.State() == state);
        }
    }

    private static string Layout(WriteChecks.Lab lab) => string.Join(" ", lab.Bank.Layout().Boxes.SelectMany(b => b.Mons.Select(m => $"{b.Number}.{m.Slot}:{m.Species}")));

    /// <summary>Um save de DS inventado, com um Pokémon na equipe e um na caixa.</summary>
    internal static byte[] Ds(GameVersion version, Species species)
    {
        SaveFile save;
        if (version is GameVersion.D or GameVersion.P or GameVersion.Pt or GameVersion.HG or GameVersion.SS)
        {
            // Os rodapés do bloco geral e do das caixas, nas duas metades: tamanho e data do SDK, como o jogo grava.
            var raw = new byte[0x80000];
            var (general, start, storage) = version switch
            {
                GameVersion.D or GameVersion.P => (0xC100, 0xC100, 0x121E0), GameVersion.Pt => (0xCF2C, 0xCF2C, 0x121E4), _ => (0xF628, 0xF700, 0x12310),
            };
            foreach (var half in new[] { 0, 0x40000 })
            foreach (var (end, size) in new[] { (general, general), (start + storage, storage) })
            {
                var footer = raw.AsSpan(half + end - 0xC);
                BinaryPrimitives.WriteInt32LittleEndian(footer, size);
                BinaryPrimitives.WriteUInt32LittleEndian(footer[4..], 0x2006_0623);
            }
            save = version switch { GameVersion.D or GameVersion.P => new SAV4DP(raw), GameVersion.Pt => new SAV4Pt(raw), _ => new SAV4HGSS(raw) };
            (save.OT, save.Language) = ("TESTE", 2);
        }
        else save = BlankSaveFile.Get(version, "TESTE");
        PKM Mon(Species which, byte level)
        {
            var mon = save.BlankPKM;
            (mon.Species, mon.PID, mon.TID16, mon.SID16, mon.OriginalTrainerName, mon.Language, mon.Ball, mon.Version) = ((ushort)which, 0x1234_5678, 1234, 4321, "TESTE", 2, 4, version);
            mon.CurrentLevel = level;
            mon.ClearNickname();
            mon.SetMoves([(ushort)Move.Tackle]);
            mon.RefreshAbility(0);
            mon.ResetPartyStats();
            mon.RefreshChecksum();
            return mon;
        }
        save.SetPartySlotAtIndex(Mon(Species.Bidoof, 10), 0);
        save.SetBoxSlotAtIndex(Mon(species, 60), 0, 0);
        return save.Write().ToArray();
    }

    internal static byte[] BoundlessSave()
    {
        using var session = new BoundlessBlack2EngineSession(BoundlessBlack2Format.BlankImage(), null);
        var data = new byte[new PK5().SIZE_PARTY];
        var mon = new PK5 { Species = (ushort)Species.Lucario, PID = 0x1111_2222, TID16 = 1, OriginalTrainerName = "TESTE", Language = 2, Ball = 4, Version = GameVersion.B2, Nature = Nature.Adamant };
        mon.CurrentLevel = 33;
        mon.ClearNickname();
        mon.SetMoves([(ushort)Move.Tackle]);
        mon.RefreshAbility(0);
        mon.RefreshChecksum();
        mon.WriteDecryptedDataParty(data);
        if (!session.ImportSlot(-1, 0, data.ToArray(), "PK5") || !session.ImportSlot(0, 0, data.ToArray(), "PK5")) throw new InvalidOperationException("Boundless não aceitou o Pokémon de teste");
        return session.Serialize().ToArray();
    }

    private static bool Refuses(Action act)
    {
        try { act(); return false; }
        catch (RefusedException) { return true; }
    }
}
