using PKHeX.Core;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Expansion;
using PKServer.Web;

/// <summary>Platinum Emerald: 18 caixas compactadas em 73 bytes por Pokémon.</summary>
internal static class PlatinumChecks
{

    /// <summary>Lê um save real, que nunca vai para o repositório, e ensaia gravações em uma cópia.</summary>
    public static int Real(string path)
    {
        var failures = 0;
        void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok   " : "FALHA")} {what}"); if (!ok) failures++; }
        var bytes = File.ReadAllBytes(path);
        var engine = new SaveEngine();
        Console.WriteLine(engine.TryDescribe(bytes));
        Console.WriteLine($"risco: {engine.AssessLayoutRisk(bytes)}");
        using (var session = engine.OpenSession(bytes))
        {
            foreach (var slot in session.Snapshot.Slots.Where(s => s.Species is not null))
            {
                var mon = SaveView.Mon(session, slot);
                Console.WriteLine($"{session.GetBoxName(slot.Box)} vaga {slot.Slot + 1}: {mon.Species} '{mon.Nickname}' Nv.{mon.Level} {mon.Nature} {mon.Ability} item={mon.Item} OT={mon.Trainer} IV {string.Join("/", mon.IVs)} EV {string.Join("/", mon.EVs)} | {string.Join(", ", mon.Moves)} {(mon.Shiny ? "shiny" : "")} [{mon.Met}] atributos {string.Join("/", session.ReadEntity(slot.Box, slot.Slot).Stats ?? [])}");
            }
            Console.WriteLine($"{session.GetTrainer()} {string.Join(",", Enumerable.Range(0, 18).Select(session.GetBoxName))}");
            Check("abrir e fechar não muda um byte", session.Serialize().Span.SequenceEqual(bytes));
        }
        using (var session = new ExpansionEngineSession(bytes, null))
            Check("atributos da equipe batem com as tabelas", session.ReadEntity(-1, 0) is var lead && session.GetBaseStatsAt(-1, 0) is var stats
                && new ExpansionMon(session.ExportSlot(-1, 0).Data, 0, false, ExpansionData.PlatinumEmerald).ComputeStats() is var made && Show(made, lead.Stats!) && stats.Hp > 0);
        Tour(bytes, Check);
        return failures;
    }

    private static bool Show(IReadOnlyList<int> made, IReadOnlyList<int> kept) { Console.WriteLine($"      calculado {string.Join("/", made)}, no save {string.Join("/", kept)}"); return made.SequenceEqual(kept); }

    /// <summary>Encher, esvaziar e editar as caixas, conferindo que só muda o que devia.</summary>
    private static void Tour(byte[] bytes, Action<string, bool> check)
    {
        var engine = new SaveEngine();
        var format = "PK3PTE";
        byte[] full;
        using (var session = engine.OpenSession(bytes))
        {
            var sample = session.Snapshot.Slots.First(s => s.Species is not null);
            var mon = session.ExportSlot(sample.Box, sample.Slot);
            check("um Pokémon sai e volta igual", mon.Format == format && PackedBoxes.Normalize(mon.Data).SequenceEqual(mon.Data));
            // Fitas: o app lê e grava como se não houvesse nenhuma, e o resto do Pokémon fica igual.
            var ribboned = mon.Data.ToArray();
            PKHeX.Core.PokeCrypto.Decrypt3(ribboned);
            for (var bit = 0; bit < 27; bit++) ribboned[0x4C + bit / 8] |= (byte)(1 << bit % 8);
            ushort sum = 0;
            for (var at = 0x20; at < 80; at += 2) sum += BitConverter.ToUInt16(ribboned, at);
            BitConverter.TryWriteBytes(ribboned.AsSpan(0x1C), sum);
            PKHeX.Core.PokeCrypto.Encrypt3(ribboned);
            check("com fitas, entra sem elas", PackedBoxes.Normalize(ribboned).SequenceEqual(mon.Data));
            var added = 0;
            foreach (var free in session.Snapshot.Slots.Where(s => s.Box >= 0 && s.Species is null).ToList())
            {
                if (!session.ImportSlot(free.Box, free.Slot, mon.Data.ToArray(), format)) continue;
                // Habilidade e apelido variam, para passar por todos os bits do fim do registro.
                session.ApplyPotentialEdit(free.Box, free.Slot, new(AbilitySlot: added % 2));
                session.ApplyEdit(free.Box, free.Slot, new(Nickname: $"N{added++}", IVs: [added % 32, 31, 0, 31, 0, added % 32]));
            }
            full = session.Serialize().ToArray();
        }
        using (var session = engine.OpenSession(full))
        {
            var slots = session.Snapshot.Slots.Where(s => s.Box >= 0).ToList();
            check("as 540 vagas aceitam e guardam", slots.Count == 540 && slots.All(s => s.Species is not null && s.IsLegal));
            check("apelidos certos em cada vaga", slots.Select(s => session.ReadEntity(s.Box, s.Slot).Nickname).Where(n => n.StartsWith('N')).Distinct().Count() >= 530);
        }
        check("o save cheio passa nas travas", engine.Validate(full) && engine.CheckWriteSafety(bytes, full, new WriteScope([.. Enumerable.Range(0, 540).Select(i => new SlotRef(i / 30, i % 30))])) is null);
        check("uma vaga fora do pedido é barrada", engine.CheckWriteSafety(bytes, full, new WriteScope([new SlotRef(17, 29)])) is not null);
        // As duas leituras possíveis da soma dos três últimos setores precisam dar o mesmo.
        var live = PackedBoxes.Sections(full)!;
        check("soma igual nas duas leituras dos últimos setores", Enumerable.Range(12, 3).All(id => id >= live.Length || Same(full.AsSpan(live[id], 0x1000))));
        check("fora das caixas nada muda", Enumerable.Range(0, 5).All(id => full.AsSpan(live[id], 0x1000).SequenceEqual(bytes.AsSpan(live[id], 0x1000)))
            && Enumerable.Range(0, 32).Where(s => !live.Contains(s * 0x1000)).All(s => full.AsSpan(s * 0x1000, 0x1000).SequenceEqual(bytes.AsSpan(s * 0x1000, 0x1000))));

        static bool Same(ReadOnlySpan<byte> sector) => ExpansionFormat.Checksum(sector, 3940) == ExpansionFormat.Checksum(sector, 3968);
    }

    /// <summary>Um save inventado, no mesmo formato.</summary>
    public static byte[] Synthetic()
    {
        using var session = ExpansionEngineSession.Blank(ExpansionProfile.PlatinumEmerald, null);
        session.SetTrainer(new("ANA", 1234, 4321, 5000, 1));
        session.ApplyEdit(-1, 0, new(Species: 390, Level: 8));
        session.ApplyEdit(0, 0, new(Species: 396, Level: 5));
        session.ApplyEdit(0, 29, new(Species: 399, Level: 3));
        session.ApplyEdit(17, 0, new(Species: 254, Level: 50));
        var bytes = session.Serialize().ToArray();
        // Os nomes das caixas, que o motor não escreve.
        var tail = new byte[181];
        for (var box = 0; box < 18; box++)
        {
            var name = tail.AsSpan(1 + box * 9, 9);
            PKHeX.Core.StringConverter3.SetString(name, $"BOX{box + 1}", 8, 0, PKHeX.Core.StringConverterOption.ClearFF);
        }
        var sections = PackedBoxes.Sections(bytes)!;
        for (var i = 0; i < 7; i++)
        {
            tail.AsSpan(i * 26, Math.Min(26, tail.Length - i * 26)).CopyTo(bytes.AsSpan(sections[5 + i] + 3942));
            PackedBoxes.Stamp(bytes, sections, 5 + i);
        }
        return bytes;
    }

    public static void Run(Action<string, bool> check)
    {
        const string platinum = "p/Pokemon Platinum Emerald (Hack) [2026-12-28_16-39-28-449].srm";
        var bytes = Synthetic();
        Tour(bytes, (what, ok) => check($"Platinum Emerald: {what}", ok));
        using var lab = new WriteChecks.Lab();
        Directory.CreateDirectory(Path.Combine(lab.Saves, "p"));
        File.WriteAllBytes(Path.Combine(lab.Saves, platinum), bytes);
        var entry = lab.Catalog.Find(lab.Id(platinum))!;
        check("Platinum Emerald: reconhecido", entry is { Problem: null, Description.GameName: "Platinum Emerald" } && lab.Mover.WhyReadOnly(entry) is null && Mover.IsNew(entry));
        check("Platinum Emerald: equipe e caixas", lab.In(platinum).SequenceEqual(["e1:Chimchar", "c1.1:Starly", "c1.30:Bidoof", "c18.1:Sceptile"]));
        // O mesmo formato serve para muitas romhacks de FireRed: só o Radical Red é o Radical Red.
        const string amethyst = "p/Pokemon Amethyst (v1.4.3) [2026-12-28_17-17-28-094].srm", radical = "p/Radical Red.srm";
        using (var session = PKForge.Engine.RadicalRed.CfruEngineSession.Blank(PKForge.Engine.RadicalRed.RadicalRedEngineSession.Profile, PKForge.Engine.RadicalRed.CfruEntity.BlankImage(0x0801_2025), null))
        {
            var image = session.Serialize().ToArray();
            // Um dado além do que o FireRed original soma, que é o que denuncia o formato.
            image[4 * 0x1000 + 0xDA0] = 1;
            PKForge.Engine.RadicalRed.RadicalRedFormat.WriteChecksum(image, 4 * 0x1000, PKForge.Engine.RadicalRed.RadicalRedFormat.CfruWindows[4]);
            foreach (var path in new[] { amethyst, radical }) File.WriteAllBytes(Path.Combine(lab.Saves, path), image);
        }
        var (other, red) = (lab.Catalog.Find(lab.Id(amethyst))!, lab.Catalog.Find(lab.Id(radical))!);
        check("CFRU: o Amethyst não passa por Radical Red", lab.Mover.WhyReadOnly(other) is not null && Mover.GameOf(other) == "Pokemon Amethyst" && lab.Mover.WhyReadOnly(red) is null && Mover.GameOf(red) == "Radical Red");
        foreach (var path in new[] { amethyst, radical }) File.Delete(Path.Combine(lab.Saves, path));
        new Editor(lab.Mover).Restart(lab.Id(platinum), lab.Hash(platinum), ["17.0"], 5);
        check("Platinum Emerald: recomeçar vira nascido de ovo", lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => SaveView.Origin(s, 17, 0)) == "Nasceu de ovo");
        lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
        {
            var regions = lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, PKForge.Engine.Expansion.ExpansionOrigin.Places);
            var spot = regions.First(r => r.Name == "Platinum").Places.First(p => p.Name == "Route 201");
            var was = lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => s.ReadEntity(0, 0));
            new Editor(lab.Mover).Edit(lab.Id(platinum), lab.Hash(platinum), ["0.0"], new MonForm(new(OriginalTrainer: "BIA"), Met: new(MetLocation: spot.Id, MetLevel: 0, Version: 12, TID: 777, SID: 888)), true);
            var (now, met, how) = lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => (s.ReadEntity(0, 0), s.GetMetInfo(0, 0), SaveView.Origin(s, 0, 0)));
            Console.WriteLine($"      lugares: {string.Join(", ", regions.Select(r => $"{r.Name} {r.Places.Count}"))}; {how}");
            check("Platinum Emerald: lugar, treinador e ID pela edição", how == "Nasceu de ovo em Route 201" && (now.OriginalTrainer, met.TID, met.SID) == ("BIA", 777, 888) && now.IsShiny == was.IsShiny && now.Nature == was.Nature && now.IVs.SequenceEqual(was.IVs));
            lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
        }
        lab.Move(platinum, ["0.0"], Mover.BankId);
        lab.Move(Mover.BankId, [lab.Bank.All().Single().Id], platinum, "9.9");
        check("Platinum Emerald: pelo banco e de volta", lab.In(platinum).Contains("c10.10:Starly"));
        SortAll(lab, check);
        // Dois com origem de verdade: um pego cedo e outro no nível em que está.
        var grown = lab.Catalog.Read(lab.Catalog.Find(lab.Id(WriteChecks.Red))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null, IsEgg: false } && s.ReadEntity(x.Box, x.Slot).Level > 5).Take(2).Select(x => (Place: $"{x.Box}.{x.Slot}", Level: (int)s.ReadEntity(x.Box, x.Slot).Level)).ToList());
        lab.Mover.ChangeMons(lab.Id(WriteChecks.Red), lab.Hash(WriteChecks.Red), [.. grown.Select(g => g.Place)], "Origem", (s, p) => s.ApplyMetEdit(p.Box, p.Slot, p.ToString() == grown[0].Place ? new(MetLocation: 101, MetLevel: 3, Version: 4) : new(MetLocation: 102, MetLevel: grown[1].Level, Version: 4)));
        string[] spots = [GameInfo.GetLocationName(false, 101, 3, 3, GameVersion.FR), GameInfo.GetLocationName(false, 102, 3, 3, GameVersion.FR)];
        foreach (var from in lab.Catalog.List().Saves.Where(s => s.Id != entry.Id).ToList()) lab.Mover.Collect([from]);
        foreach (var mode in Enum.GetValues<StartMode>())
        {
            var report = lab.Mover.RehearseStart(new(lab.Id(platinum), lab.Hash(platinum), mode, []));
            var before = lab.In(platinum).Count();
            var done = lab.Mover.StartWithBank(report.Token);
            check($"Platinum Emerald: banco inteiro ({mode})", report.Guests.Count > 0 && lab.In(platinum).Count() == before + report.Guests.Count);
            Console.WriteLine($"      {mode}: {string.Join(", ", report.Guests.Take(4).Select(g => $"{g.Becomes} {g.Level}"))}; fora: {string.Join(" | ", report.Left.Take(3))}");
            {
                List<string> Met() => lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null }).Select(x => SaveView.Origin(s, x.Box, x.Slot) ?? "?").ToList());
                int Wrong() => lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => Mover.WithoutOrigin(s).Count);
                var good = Met();
                string Owners() => string.Join(" ", lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null }).Select(x => $"{s.ReadEntity(x.Box, x.Slot).OriginalTrainer}/{s.GetMetInfo(x.Box, x.Slot).Ids.Tid}/{(s.ReadEntity(x.Box, x.Slot).IsShiny ? "S" : "-")}").ToList()));
                var owners = Owners();
                Console.WriteLine($"      treinadores ({mode}): {string.Join(" | ", owners.Split(' ').Distinct())}");
                check($"Platinum Emerald: treinador de cada um ({mode})", owners.Split(' ').Select(o => o[..o.LastIndexOf('/')]).Distinct().Count() > 1);
                Console.WriteLine($"      origens ({mode}): {string.Join(" | ", good.Distinct().Take(8))}");
                // Só os três que o teste criou direto no motor não têm origem.
                var made = Wrong();
                check($"Platinum Emerald: origem de cada um ({mode})", made <= before && (mode == StartMode.Egg || good.Contains($"Encontrado no nível {(mode == StartMode.One ? 1 : 3)} em {spots[0]}") || mode == StartMode.One && good.Contains($"Nasceu de ovo em {spots[0]}"))
                    && good.Contains(mode == StartMode.Same ? $"Encontrado no nível {grown[1].Level} em {spots[1]}" : $"Nasceu de ovo em {spots[1]}"));
                // Como a versão antiga deixava.
                var spoil = lab.Mover.ChangeMons(lab.Id(platinum), lab.Hash(platinum), lab.Catalog.Read(lab.Catalog.Find(lab.Id(platinum))!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null, IsEgg: false }).Take(100).Select(x => $"{x.Box}.{x.Slot}").ToList()), "Origem",
                    (s, p) => { PKForge.Engine.Expansion.ExpansionOrigin.SetOwner(s, p.Box, p.Slot, 1234, 4321, "ANA", 1); s.ApplyMetEdit(p.Box, p.Slot, new(MetLocation: 0, MetLevel: 5, Version: 0)); });
                var broken = Wrong();
                var right = lab.Mover.FixOrigins(lab.Id(platinum), lab.Hash(platinum));
                Console.WriteLine($"      corrigidas ({mode}): {broken} → {Wrong()}; {string.Join(" | ", Met().Distinct().Take(8))}");
                check($"Platinum Emerald: corrigir origem ({mode})", broken > made && Wrong() == 0 && (mode == StartMode.Egg || Owners() == owners));
                lab.Ledger.Undo(right.Id, false);
                lab.Ledger.Undo(spoil.Id, false);
            }
            lab.Ledger.Undo(done.Id, false);
        }
        check("Platinum Emerald: sem Pokémon da geração 5", lab.Catalog.Read(entry, s => !Mover.Exists(s, 494) && Mover.Exists(s, 493) && Mover.Exists(s, 252)));
    }

    /// <summary>Ordena as caixas de cada jogo do laboratório, romhacks incluídas, e desfaz.</summary>
    public static void SortAll(WriteChecks.Lab lab, Action<string, bool> check)
    {
        // Ordenar as caixas em cada jogo, romhacks incluídas.
        foreach (var save in lab.Catalog.List().Saves.Where(s => lab.Mover.WhyReadOnly(s) is null).ToList())
        {
            string Now() => string.Join(" ", lab.Catalog.Read(lab.Catalog.Find(save.Id)!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null }).Select(x => $"{x.Box}.{x.Slot}:{s.ReadEntity(x.Box, x.Slot).Level}").ToList()));
            string Hash() => Ledger.HashOf(lab.Catalog.Bytes(lab.Catalog.Find(save.Id)!))!;
            var was = Now();
            if (was.Split(' ').Length < 2) continue;
            var (good, why) = (true, "");
            foreach (var order in new[] { "nivel", "nome", "dex" })
            {
                try
                {
                    var sort = lab.Mover.SortGame(save.Id, Hash(), null, order);
                    var levels = lab.Catalog.Read(lab.Catalog.Find(save.Id)!, s => s.Snapshot.Slots.Where(x => x is { Box: >= 0, Species: not null, IsEgg: false }).Select(x => (int)s.ReadEntity(x.Box, x.Slot).Level).ToList());
                    if (order == "nivel") good &= levels.SequenceEqual(levels.OrderDescending());
                    lab.Ledger.Undo(sort.Id, false);
                    good &= Now() == was;
                }
                catch (RefusedException refused) when (refused.Message.StartsWith("Já está")) { }
                catch (RefusedException refused) { (good, why) = (false, refused.Message); }
            }
            check($"ordenar caixas: {Mover.GameOf(save)}{(why.Length > 0 ? $" ({why})" : "")}", good);
        }
    }
}
