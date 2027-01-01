using System.Buffers.Binary;
using System.IO.Compression;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Engine.Expansion;
using PKHeX.Core;
using PKServer.Web;

/// <summary>Busca, Pokédex, edição, mochila, legalidade, exportação e romhacks.</summary>
internal static class ExtraChecks
{
    private const string Red = "a/FireRed.sav", Emerald = "b/Emerald.sav", Glass = "c/Emerald Seaglass (v3) [2026].srm", Lazarus = "d/Lazarus.srm";

    public static void Run(Action<string, bool> check)
    {
        using (var lab = new WriteChecks.Lab())
        {
            var editor = new Editor(lab.Mover);
            var origin = lab.State();
            Operation Do(string save, Func<string, string, Operation> act) => act(lab.Id(save), lab.Hash(save));
            T See<T>(string save, Func<ISaveEngineSession, T> read) => lab.Catalog.Read(lab.Catalog.Find(lab.Id(save))!, read);

            var collection = new Collection(lab.Catalog, new Provider(lab.Bank));
            check("busca: soma os saves", collection.All().Count == 6);
            check("pokédex: marca o que tem", collection.Dex()[6] == DexState.Owned && collection.Dex()[1] == DexState.Owned && collection.Dex()[151] == DexState.None);
            var cutter = new BoxIcons(Path.Combine(AppContext.BaseDirectory, "icones", "icons.png"));
            check("ícone de caixa: as 1025 espécies têm um, no mesmo tamanho", Enumerable.Range(1, 1025).All(n => Icons.Box(new(n, 0, false)) is { } at
                && at.StartsWith("/icones/caixa/") && cutter.Get(int.Parse(Path.GetFileNameWithoutExtension(at))) is { Length: > 150 } png && png[19] == 40 && png[23] == 30));
            check("ícone de caixa: formas têm o próprio", Icons.Box(new(19, 1, false)) != Icons.Box(new(19, 0, false)) && cutter.Get(-1) is null && cutter.Get(999999) is null);
            var where = collection.WhereToFind(25);
            check("pokédex: onde conseguir Pikachu", where.Count(g => g.Generation == 3) == 5 && where.Count > 5 && where.Any(g => g.Obtainable));

            var swap = lab.Mover.Move(lab.Request(Red, ["0.0"], Red, "0.29") with { Swap = true });
            check("troca: mesma partida", lab.In(Red).Contains("c1.30:Bulbasaur") && lab.In(Red).Contains("c1.1:Mewtwo"));
            lab.Ledger.Undo(swap.Id, false);
            lab.Move(Emerald, ["-1.0"], Red, "-1.0", swap: true, refuse: check, what: "troca: equipe entre saves recusada");
            var census = lab.Census();
            lab.Move(Red, ["0.29"], Emerald, "2.2");
            lab.Mover.Move(lab.Request(Red, ["0.0"], Emerald, "2.2") with { Swap = true });
            check("troca: entre saves", lab.In(Emerald).Contains("c3.3:Bulbasaur") && lab.In(Red).Contains("c1.1:Mewtwo") && lab.Census() == census);
            lab.Mover.Move(lab.Request(Red, ["-1.0"], Red, "13.14") with { Swap = true });
            check("troca: equipe com caixa", lab.In(Red).Contains("c14.15:Charizard") && lab.In(Red).Any(m => m.StartsWith('e') && m.EndsWith("Snorlax")) && lab.Census() == census);

            Do(Red, (id, h) => editor.Sort(id, h, SortCriteria.LevelDesc, null));
            check("ordenar: por nível", lab.In(Red).Where(m => m.StartsWith('c')).SequenceEqual(["c1.1:Mewtwo", "c1.2:Charizard"]) && lab.Census() == census);
            Do(Red, (id, h) => editor.SwapBoxes(id, h, 0, 4));
            check("trocar caixas", lab.In(Red).Contains("c5.1:Mewtwo") && lab.Census() == census);
            Do(Red, (id, h) => editor.RenameBox(id, h, 4, "FORTES"));
            check("nome da caixa", See(Red, s => s.GetBoxName(4)) == "FORTES");
            check("nome da caixa: letra que o jogo não tem", Refuses(() => Do(Red, (id, h) => editor.RenameBox(id, h, 4, "日本"))));

            Do(Red, (id, h) => editor.SetItems(id, h, "Balls", new Dictionary<int, int> { [4] = 50 }));
            Do(Red, (id, h) => editor.SetItems(id, h, "TMHMs", new Dictionary<int, int> { [300] = 1, [290] = 1 }));
            check("mochila: acrescenta", See(Red, s => s.GetBag().Single(p => p.Name == "Balls").Items.Single()) is { Id: 4, Count: 50 });
            check("mochila: TMs em ordem", See(Red, s => s.GetBag().Single(p => p.Name == "TMHMs").Items.Select(i => i.Id).SequenceEqual([290, 300])));
            var pocket = See(Red, s => { var legal = s.GetPouchLegalItems("Items"); var names = s.GetItemNames(); return new[] { "Leftovers", "Nugget", "Fire Stone", "Rare Candy", "Potion" }.Select(n => legal.First(i => names[i] == n)).ToArray(); });
            Do(Red, (id, h) => editor.SetItems(id, h, "Items", See(Red, s => s.GetBag().Single(p => p.Name == "Items").Items.ToDictionary(i => i.Id, _ => 0)).Concat(pocket.Select((item, n) => KeyValuePair.Create(item, n + 2))).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Last().Value)));
            string Pocket() => See(Red, s => string.Join(" ", s.GetBag().Single(p => p.Name == "Items").Items.Select(i => $"{s.GetItemNames()[i.Id]}x{i.Count}")));
            Do(Red, (id, h) => editor.SortBag(id, h, "Items", "tipo"));
            check("mochila: por tipo", Pocket() == "Potionx6 Rare Candyx5 Fire Stonex4 Leftoversx2 Nuggetx3");
            Do(Red, (id, h) => editor.SortBag(id, h, "Items", "quantidade"));
            check("mochila: por quantidade", Pocket() == "Potionx6 Rare Candyx5 Fire Stonex4 Nuggetx3 Leftoversx2");
            Do(Red, (id, h) => editor.SortBag(id, h, "Items", "nome"));
            check("mochila: por nome", Pocket() == "Fire Stonex4 Leftoversx2 Nuggetx3 Potionx6 Rare Candyx5");
            check("mochila: já em ordem, ou bolso do jogo", Refuses(() => Do(Red, (id, h) => editor.SortBag(id, h, "Items", "nome"))) && Refuses(() => Do(Red, (id, h) => editor.SortBag(id, h, "TMHMs", "nome"))));
            check("mochila: recusa item de outro bolso", Refuses(() => Do(Red, (id, h) => editor.SetItems(id, h, "Balls", new Dictionary<int, int> { [139] = 1 }))));
            check("mochila: recusa quantidade absurda", Refuses(() => Do(Red, (id, h) => editor.SetItems(id, h, "Balls", new Dictionary<int, int> { [4] = 100000 }))));
            var key = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => s.GetPouchLegalItems("KeyItems").Except(s.GetBag().First(p => p.Name == "KeyItems").Items.Select(x => x.Id)).First());
            Do(Red, (id, h) => editor.SetItems(id, h, "KeyItems", new Dictionary<int, int> { [key] = 1 }));
            check("mochila: põe item-chave no jogo original", lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => s.GetBag().First(p => p.Name == "KeyItems").Items.Any(x => x.Id == key && x.Count == 1)));
            check("presentes da geração 3: todos legais", OldGifts.All.Count > 230 && OldGifts.All.All(g => OldGifts.Make(g.Id, new("ANA", 1, 2, 0, 1)).Species == g.Species));
            Do(Red, (id, h) => editor.SetMoney(id, h, 123456, 777));
            check("dinheiro e fichas", See(Red, s => (s.GetTrainer().Money, s.GetTrainerStats().Coins, s.GetTrainer().Name)) == (123456u, 777, "TESTE"));
            check("nada disso mexeu nos Pokémon", lab.Census() == census);

            Do(Emerald, (id, h) => editor.RepairClock(id, h, ClockAction.ArmReset));
            check("relógio: acerto liberado", See(Emerald, ClockRepairService.GetState).ResetArmed);
            check("relógio: FireRed não tem", Refuses(() => Do(Red, (id, h) => editor.RepairClock(id, h, ClockAction.ArmReset))));
            Do(Emerald, (id, h) => editor.EnableTicket(id, h, "e-mystic"));
            Do(Emerald, (id, h) => editor.EnableTicket(id, h, "e-oldseamap"));
            check("Old Sea Map: item e sinais do Faraway Island", See(Emerald, s => (KeyItemEventService.GetEvents(s).Single(e => e.Id == "e-oldseamap").State, s.GetBag().First(p => p.Name == "KeyItems").Items.Any(i => i.Id == 376),
                SaveUtil.TryGetSaveFile(lab.Catalog.Bytes(lab.Catalog.Find(lab.Id(Emerald))!), out var file) && file is SAV3E save && save.GetEventFlag(0x8D6) && save.GetEventFlag(0x13C))) == (KeyItemEventState.Enabled, true, true));
            check("ingresso liberado", See(Emerald, s => KeyItemEventService.GetEvents(s).Single(e => e.Id == "e-mystic")).State == KeyItemEventState.Enabled);

            foreach (var operation in lab.Ledger.History().Where(o => o.Undoes is null && o.Id != swap.Id).ToList()) lab.Ledger.Undo(operation.Id, false);
            check("desfazer tudo devolve os bytes originais", lab.State() == origin);
        }

        using (var lab = new WriteChecks.Lab())
        {
            var editor = new Editor(lab.Mover);
            File.WriteAllBytes(Path.Combine(lab.Saves, Red), Synthetic.With(Species.Haunter, 30));
            var place = new Place(0, 1);
            var options = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => Editor.Evolutions(s, place));
            check("evoluir: por troca", options is [{ SpeciesName: "Gengar", IsTrade: true }]);
            editor.Evolve(lab.Id(Red), lab.Hash(Red), place.ToString(), options[0].Id);
            check("evoluir: Haunter virou Gengar", lab.In(Red).Contains("c1.2:Gengar"));
            check("evoluir: Bulbasaur ainda não", lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => Editor.Evolutions(s, new Place(0, 0))).Count == 0);

            var edit = new EntityEdit(Nickname: "SOMBRA", Level: 50, HeldItem: 200, Move1: 94, Move2: 0, Move3: 0, Move4: 0, IVs: [31, 30, 29, 28, 27, 26], EVs: [252, 0, 0, 252, 6, 0], Friendship: 200);
            editor.Edit(lab.Id(Red), lab.Hash(Red), place, edit, acceptIllegal: true);
            var now = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => s.ReadEntity(0, 1));
            check("editar: campos gravados", now is { Nickname: "SOMBRA", Level: 50, HeldItem: 200, Move1: 94, Move2: 0, Friendship: 200 } && now.IVs.SequenceEqual(edit.IVs!) && now.EVs.SequenceEqual(edit.EVs!));
            void Bad(string what, EntityEdit wrong) => check($"editar: recusa {what}", Refuses(() => editor.Edit(lab.Id(Red), lab.Hash(Red), place, wrong, true)));
            Bad("IV 32", edit with { IVs = [32, 0, 0, 0, 0, 0] });
            Bad("EVs demais", edit with { EVs = [255, 255, 1, 0, 0, 0] });
            Bad("sem golpes", edit with { Move1 = 0 });
            Bad("golpe repetido", edit with { Move2 = 94 });
            Bad("carta", edit with { HeldItem = 121 });
            Bad("apelido longo", edit with { Nickname = "ABCDEFGHIJK" });

            var legalizer = new Legalizer(lab.Mover, lab.Catalog, lab.Bank);
            var bulbasaur = new Place(0, 0);
            check("editar: avisa se deixa de ser legal", Refuses(() => editor.Edit(lab.Id(Red), lab.Hash(Red), bulbasaur, new(Move1: 94), acceptIllegal: false)));
            editor.Edit(lab.Id(Red), lab.Hash(Red), bulbasaur, new(Move1: 94), acceptIllegal: true);
            var before = lab.State();
            var repair = legalizer.Preview(lab.Id(Red), lab.Hash(Red), bulbasaur);
            check("tornar legal: a prévia não grava", lab.State() == before && repair.After.Species == "Bulbasaur" && !repair.After.Moves.Contains("Psychic"));
            legalizer.Commit(repair.Token);
            check("tornar legal: grava o que mostrou", lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, s => new LegalityService().Analyze(s, 0, 0).Valid && SaveView.From(s).Boxes[0].Mons[0].IVs.SequenceEqual(repair.After.IVs)));
            check("tornar legal: prévia velha recusada", Refuses(() => legalizer.Commit(repair.Token)));
            check("tornar legal: já é legal", Refuses(() => legalizer.Preview(lab.Id(Red), lab.Hash(Red), bulbasaur)));

            var files = lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, Exports.Mons);
            using var zip = new ZipArchive(new MemoryStream(Exports.Zip(files)));
            check("exportar: zip com todos", zip.Entries.Count == files.Count && files.All(f => f.Name.EndsWith(".pk3")));
            var again = Exports.ReadMon(files[^1].Data, "x.pk3")?.Data;
            check("importar: volta igual", again is not null && again.AsSpan(0, 80).SequenceEqual(files[^1].Data.AsSpan(0, 80)));
            check("importar: recusa lixo", Exports.ReadMon(new byte[80], "x.pk3")?.Data is null && Exports.ReadMon(new byte[79], "x.pk3")?.Data is null && Exports.ReadMon([.. Enumerable.Repeat((byte)7, 100)], "x.pk3")?.Data is null);
        }

        using (var lab = new WriteChecks.Lab())
        {
            foreach (var path in new[] { Glass, Lazarus })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(lab.Saves, path))!);
                File.WriteAllBytes(Path.Combine(lab.Saves, path), Hack());
            }
            var glass = lab.Catalog.Find(lab.Id(Glass))!;
            check("romhack: reconhecida e gravável", glass.Problem is null && lab.Mover.WhyReadOnly(glass) is null);
            check("romhack: nome vem do arquivo", Mover.GameOf(glass) == "Emerald Seaglass");
            check("romhack: sem edição", lab.Mover.WhyNotEditable(glass) is not null);
            check("romhack: lê equipe e caixas", lab.In(Glass).SequenceEqual(["e1:Sceptile", "e2:Gardevoir", "c1.1:Umbreon", "c1.2:Bulbasaur", "c14.28:Ceruledge", "c14.29:Lucario", "c14.30:Sylveon"]));

            const string Soul = "e/Heart and Soul.srm";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(lab.Saves, Soul))!);
            File.WriteAllBytes(Path.Combine(lab.Saves, Soul), HeartAndSoul());
            var soul = lab.Catalog.Find(lab.Id(Soul))!;
            check("Heart and Soul: reconhecido", soul is { Problem: null, Description.GameName: "Heart and Soul 2.0" } && lab.Mover.WhyReadOnly(soul) is null);
            var souls = lab.Everyone(Soul);
            lab.Move(Soul, ["0.0", "-1.1"], Soul, "3.3");
            lab.Move(Soul, ["13.29"], Mover.BankId);
            check("Heart and Soul: mover e guardar no banco", lab.In(Soul).Contains("c4.4:Umbreon") && lab.InBank().SequenceEqual(["Sylveon"]));
            var dex = new Collection(lab.Catalog, new Provider(lab.Bank)).Dex();
            check("pokédex: conta espécies acima da geração 3", dex[700] == DexState.Owned && dex[448] == DexState.Owned && dex[1025] == DexState.None);
            var before = lab.State();
            check("Heart and Soul ↔ Seaglass: recusa, os formatos são outros", Refuses(() => lab.Move(Soul, ["3.3"], Glass, "5.0")) && lab.State() == before);
            lab.Move(Mover.BankId, [lab.Bank.All().Single().Id], Soul, "13.29");
            check("Heart and Soul: volta do banco igual", lab.Everyone(Soul) == souls);
            lab.Mover.Move(lab.Request(Soul, ["3.3"], Emerald, "9.0") with { AcceptChanges = true });
            // Gardevoir com golpes de várias gerações: Moonblast (6), Tera Blast (9), Bitter Blade (9), Psychic (1).
            lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
            foreach (var (name, path) in new[] { ("Heart and Soul", Soul), ("Seaglass", Glass) })
            {
                var home = lab.State();
                MonView Star(string at) => lab.Catalog.Read(lab.Catalog.Find(lab.Id(at))!, s => SaveView.From(s) is var v ? v.Party.Concat(v.Boxes.SelectMany(b => b.Mons)).Single(m => m.Species == "Gardevoir") : null!);
                string[] moves = ["Moonblast", "Tera Blast", "Bitter Blade", "Psychic"];
                check($"golpes até a geração 9 ({name})", Star(path).Moves.SequenceEqual(moves));
                check($"espécie da geração 9 ({name})", lab.In(path).Contains("c14.28:Ceruledge"));
                var at = lab.In(path).Single(m => m.EndsWith("Gardevoir"));
                var from = at.StartsWith('e') ? $"-1.{int.Parse(at[1..].Split(':')[0]) - 1}" : $"{int.Parse(at[1..].Split('.')[0]) - 1}.{int.Parse(at.Split('.')[1].Split(':')[0]) - 1}";
                var lost = lab.Mover.Rehearse(lab.Request(path, [from], Emerald, "0.0")).Single();
                check($"prévia avisa os golpes que se perdem ({name})", moves[..3].All(m => lost.Changes.Concat(lost.Losses).Any(l => l.Contains(m))));
                lab.Move(path, [from], Mover.BankId);
                check($"golpes da geração 9 no banco ({name})", lab.Bank.View(lab.Bank.All().Single())!.Moves.SequenceEqual(moves));
                lab.Mover.Move(lab.Request(Mover.BankId, [lab.Bank.All().Single().Id], Emerald, "0.0") with { AcceptChanges = true });
                check($"no Emerald, os perdidos viram golpes de nível ({name})", Star(Emerald).Moves is ["Psychic", _, _, _] left && !left.Intersect(moves[..3]).Any());
                lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
                lab.Ledger.Undo(lab.Ledger.History().First(o => o.Undoes is null && o.Title.EndsWith("Banco")).Id, false);
                check($"desfazer devolve os golpes ({name})", lab.State() == home);
            }
            lab.Mover.Move(lab.Request(Soul, ["3.3"], Emerald, "9.0") with { AcceptChanges = true });
            check("Heart and Soul → Emerald: chega convertido", lab.In(Emerald).Contains("c10.1:Umbreon"));
            lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);

            var census = lab.Everyone(Glass, Lazarus);
            lab.Move(Glass, ["0.0"], Glass, "3.3");
            check("romhack: mover dentro", lab.In(Glass).Contains("c4.4:Umbreon") && lab.Everyone(Glass, Lazarus) == census);
            lab.Move(Glass, ["3.3", "-1.1"], Lazarus, "2.0");
            check("romhack: entre as do mesmo motor passa inteiro", lab.In(Lazarus).Contains("c3.1:Umbreon") && lab.In(Lazarus).Contains("c3.2:Gardevoir") && lab.Everyone(Glass, Lazarus) == census);
            lab.Move(Lazarus, ["2.0"], Mover.BankId);
            var item = lab.Bank.All().Single();
            check("romhack: banco guarda o registro dela", item.Format == "PK3EX" && lab.InBank().SequenceEqual(["Umbreon"]));
            lab.Move(Mover.BankId, [item.Id], Glass, "0.0");
            check("romhack: volta do banco igual", lab.In(Glass).Contains("c1.1:Umbreon") && lab.Everyone(Glass, Lazarus) == census);

            check("romhack → Emerald: espécie que a geração 3 não tem", Refuses(() => lab.Mover.Move(lab.Request(Glass, ["13.29"], Emerald, "0.0") with { AcceptChanges = true })));
            var state = lab.State();
            check("romhack: jogo original não entra nela", Refuses(() => lab.Move(Red, ["0.0"], Glass, "5.0")) && lab.State() == state);
            var request = lab.Request(Glass, ["0.0"], Emerald, "0.0");
            var crossing = lab.Mover.Rehearse(request);
            check("romhack → Emerald: prévia diz o que muda", crossing is [{ Name: "Umbreon" }] && crossing[0].Losses.Count + crossing[0].Changes.Count > 0 && lab.State() == state);
            check("romhack → Emerald: sem aceitar a prévia, recusa", Refuses(() => lab.Mover.Move(request)) && lab.State() == state);
            var crossed = lab.Mover.Move(request with { AcceptChanges = true });
            check("romhack → Emerald: chega convertido", lab.In(Emerald).Contains("c1.1:Umbreon") && !lab.In(Glass).Contains("c1.1:Umbreon"));
            var legalizer = new Legalizer(lab.Mover, lab.Catalog, lab.Bank);
            check("romhack → Emerald → legal", new Func<bool>(() =>
            {
                try { legalizer.Commit(legalizer.Preview(lab.Id(Emerald), lab.Hash(Emerald), new Place(0, 0)).Token); }
                catch (RefusedException refused) { Console.WriteLine($"      {refused.Message}"); return false; }
                return lab.Catalog.Read(lab.Catalog.Find(lab.Id(Emerald))!, s => new LegalityService().Analyze(s, 0, 0).Valid);
            })());
            lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
            lab.Ledger.Undo(crossed.Id, false);
            check("romhack → Emerald: desfazer devolve o original dela", lab.State() == state);
        }
    }

    /// <summary>Um save inventado no formato que Seaglass e Lazarus usam.</summary>
    public static byte[] Hack() => Hack(ExpansionProfile.StandardExpansion, "PK3EX");

    /// <summary>O mesmo no perfil do Heart and Soul 2.0, com a assinatura que ele grava no save.</summary>
    public static byte[] HeartAndSoul()
    {
        var bytes = Hack(ExpansionProfile.HeartAndSoul20, "PK3HNS");
        // Posição 0x10E0 do bloco, que cai no segundo setor dele.
        const int sector = 2 * 0x1000;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sector + 0x10E0 - 3968), 0xE8F8_28BC);
        ExpansionFormat.WriteChecksum(bytes, sector, 3968);
        return bytes;
    }

    private static byte[] Hack(ExpansionProfile profile, string format)
    {
        byte[] Mon(int species, int level, int move)
        {
            var bytes = new byte[80];
            var mon = new ExpansionMon(bytes, 0, false, ExpansionData.Instance);
            mon.InitializeHeader(0xD431_3039, "NEMO");
            mon.Pid = 0x5678_0000u + (uint)species;
            mon.SetSpecies(species);
            mon.SetLevel(level);
            mon.SetMove(0, move, 10);
            if (move == 585) foreach (var (slot, name) in new[] { (1, "Tera Blast"), (2, "Bitter Blade"), (3, "Psychic") }) mon.SetMove(slot, Named(name), 10);
            mon.SetIvs([20, 21, 22, 23, 24, 25]);
            mon.Nickname = ExpansionData.Instance.SpeciesName(species);
            mon.Commit();
            // O tipo Tera, que o motor sorteia em todo Pokémon e que prova o formato do save.
            var full = new byte[100];
            bytes.CopyTo(full, 0);
            var raw = new PK3(full);
            raw.Data[0x21] |= 1 << 3;
            raw.RefreshChecksum();
            raw.WriteEncryptedDataStored(bytes);
            return bytes;
        }
        static int Named(string name) => Enumerable.Range(1, 1000).First(m => ExpansionData.Instance.IsKnownMove(m) && ExpansionData.Instance.MoveName(m) == name);

        using var session = ExpansionEngineSession.Blank(profile, null);
        foreach (var (box, slot, species, level) in new[] { (-1, 0, 254, 50), (-1, 1, 282, 40), (0, 0, 197, 36), (0, 1, 1, 8), (13, 27, ExpansionData.Instance.SpeciesFromNational(937), 40), (13, 28, 448, 30), (13, 29, 700, 30) })
        {
            // Pulse de Fada, que a geração 3 não tem, em um; um golpe antigo nos outros.
            if (!session.ImportSlot(box, slot, Mon(species, level, species == 282 ? 585 : 98), format)) throw new InvalidOperationException($"não entrou: {species}");
        }
        return session.Serialize().ToArray();
    }

    private static bool Refuses(Action act)
    {
        try { act(); return false; }
        catch (RefusedException) { return true; }
    }

    internal sealed class Provider(Bank bank) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(Bank) ? bank : null;
    }
}
