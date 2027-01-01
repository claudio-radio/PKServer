using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;
using PKServer.Web;

/// <summary>Editar, criar, duplicar, apagar e os recursos de cada jogo, em jogos originais, romhacks e banco.</summary>
internal static class EditorChecks
{
    private const string Red = "a/FireRed.sav", Emerald = "b/Emerald.sav", Glass = "c/Emerald Seaglass.srm", Soul = "d/Heart and Soul.srm",
        Platinum = "e/Platinum.sav", Black2 = "f/Black 2.sav", Boundless = "g/Boundless Black 2.sav";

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
        Add(Black2, BankChecks.Ds(GameVersion.B2, Species.Haxorus));
        Add(Boundless, BankChecks.BoundlessSave());
        var editor = new Editor(lab.Mover);
        void Works(string what, Func<bool> act)
        {
            try { check(what, act()); }
            catch (Exception error) { check($"{what}: {error.GetType().Name} {error.Message}", false); }
        }
        T Read<T>(string save, Func<ISaveEngineSession, T> read) => lab.Catalog.Read(lab.Catalog.Find(lab.Id(save))!, read);
        EntityDetail At(string save, Place p) => Read(save, s => s.ReadEntity(p.Box, p.Slot));
        void Clean() { foreach (var operation in lab.Ledger.History().Where(o => o is { Undoes: null, State: OperationState.Done } && lab.Ledger.History().All(h => h.Undoes != o.Id)).ToList()) lab.Ledger.Undo(operation.Id, false); }
        var origin = lab.State();

        // Um registro cifrado cuja soma também fecha sem decifrar: o PKHeX o toma por decifrado.
        byte[] Coincidence(byte[] plain)
        {
            var sum = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(0x1C));
            for (uint pid = 1; ; pid++)
            {
                var mon = plain[..80].ToArray();
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(mon, pid);
                PokeCrypto.Encrypt3(mon);
                if (Checksums.Add16(mon.AsSpan(0x20, 0x30)) == sum) return mon;
            }
        }
        Works("coincidência na soma: a romhack lê certo", () =>
        {
            var plain = new byte[80];
            var seed = new PKForge.Engine.Expansion.ExpansionMon(plain, 0, false, PKForge.Engine.Expansion.ExpansionData.Instance);
            seed.InitializeHeader(0xD431_3039, "NEMO");
            seed.Pid = 77;
            seed.SetSpecies(937);
            seed.SetLevel(40);
            seed.SetMove(0, 85, 10);
            seed.Commit();
            PokeCrypto.Decrypt3(plain);
            var raw = Coincidence(plain);
            var read = new PKForge.Engine.Expansion.ExpansionMon(raw, 0, false, PKForge.Engine.Expansion.ExpansionData.Instance);
            return read is { Species: var species, Level: 40, LooksValid: true } && species == seed.Species;
        });
        Works("coincidência na soma: no jogo original, o app não mexe", () =>
        {
            var path = Path.Combine(lab.Saves, Red);
            var bytes = File.ReadAllBytes(path);
            SaveUtil.TryGetSaveFile(bytes.ToArray(), out var file);
            var save = (SAV3)file!;
            var raw = Coincidence(save.GetBoxSlotAtIndex(0, 0).Data[..80].ToArray());
            // Pelo próprio PKHeX, que cifra ao gravar: um PK3 com esse número interno.
            var mon = (PK3)save.GetBoxSlotAtIndex(0, 0).Clone();
            mon.PID = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw);
            save.SetBoxSlotAtIndex(mon, 12, 5, EntityImportSettings.None);
            var strange = save.Write().ToArray();
            File.WriteAllBytes(path, strange);
            try
            {
                bool Stops(Action act) { try { act(); return false; } catch (RefusedException) { return File.ReadAllBytes(path).SequenceEqual(strange); } }
                return !Read(Red, s => SaveView.Mon(s, s.Snapshot.Slots.First(x => x is { Box: 12, Slot: 5 }))).Readable
                    && Stops(() => editor.Edit(lab.Id(Red), lab.Hash(Red), new Place(12, 5), new(Level: 50), true))
                    && Stops(() => lab.Mover.Move(lab.Request(Red, ["12.5"], Mover.BankId, "0.0")));
            }
            finally { File.WriteAllBytes(path, bytes); }
        });

        (string Name, string Save, Place At)[] all = [("FireRed", Red, new(0, 0)), ("Seaglass", Glass, new(-1, 1)), ("Heart and Soul", Soul, new(13, 27)), ("Platinum", Platinum, new(0, 0)), ("Black 2", Black2, new(0, 0)), ("Boundless", Boundless, new(0, 0))];
        foreach (var (name, save, at) in all)
        {
            var was = At(save, at);
            void Field(string field, EntityEdit edit, Func<EntityDetail, bool> took) => Works($"{name}: {field}", () =>
            {
                editor.Edit(lab.Id(save), lab.Hash(save), at, edit, true);
                return took(At(save, at));
            });
            var nature = (was.Nature + 7) % 25;
            Field("natureza", new(Nature: nature), d => d.Nature == nature && d.IsShiny == was.IsShiny && d.IVs.SequenceEqual(was.IVs));
            Field("IVs", new(IVs: [31, 30, 29, 28, 27, 26]), d => d.IVs.SequenceEqual([31, 30, 29, 28, 27, 26]));
            Field("EVs", new(EVs: [252, 0, 4, 252, 0, 0]), d => d.EVs.SequenceEqual([252, 0, 4, 252, 0, 0]));
            Field("golpes", new(Move1: 85, Move2: 57, Move3: 89, Move4: 94), d => d is { Move1: 85, Move2: 57, Move3: 89, Move4: 94 });
            Field("apelido", new(Nickname: "Bidu"), d => d.Nickname == "Bidu");
            Field("item", new(HeldItem: Read(save, s => s.GetHeldItemNames().ToList().IndexOf("Leftovers"))), d => d.HeldItem > 0);
            Field("nível", new(Level: 77), d => d.Level == 77 && d.EVs.Sum() == 508);
            Field("shiny", new(IsShiny: !was.IsShiny), d => d.IsShiny == !was.IsShiny && d.Nature == nature);
            Field("espécie", new(Species: 149), d => d.Species == 149 && d.Nickname == "Bidu" && d.Level == 77 && d.Nature == nature);
            Field("amizade e bola", new(Friendship: 200, Ball: 2), d => d is { Friendship: 200, Ball: 2 });
            Field("tudo junto", new(Species: 130, Nickname: "Gyara", Level: 20, Nature: 3, HeldItem: 0, Move1: 33, Move2: 0, Move3: 0, Move4: 0, IVs: [1, 2, 3, 4, 5, 6], EVs: [0, 0, 0, 0, 0, 0], IsShiny: true), d => d is { Species: 130, Nickname: "Gyara", Level: 20, Nature: 3, HeldItem: 0, Move1: 33, Move2: 0, IsShiny: true } && d.IVs.SequenceEqual([1, 2, 3, 4, 5, 6]));
            Works($"{name}: PP no máximo", () => { editor.Edit(lab.Id(save), lab.Hash(save), [at.ToString()], new(new(), PPUps: [3, 3, 3, 3]), true); return Read(save, s => s.GetMoveDetails(at.Box, at.Slot)).Moves[0] is { PPUps: 3 } m && m.PP == m.MaxPP; });
            Works($"{name}: curar", () => 
            {
                lab.Mover.Change(lab.Id(save), lab.Hash(save), s => { s.ApplyMoveDetails(at.Box, at.Slot, new(PP: [1, 1, 1, 1])); return ("cansar", [at]); }, hacks: true);
                editor.Heal(lab.Id(save), lab.Hash(save), [at.ToString()]);
                return Read(save, s => s.GetMoveDetails(at.Box, at.Slot)).Moves[0] is var m && m.PP == m.MaxPP;
            });

            Works($"{name}: no banco", () =>
            {
                lab.Mover.Move(lab.Request(save, [at.ToString()], Mover.BankId, "9.9") with { Copy = true });
                var id = lab.Bank.Layout().At[new(9, 9)].Id;
                var format = lab.Bank.Find(id)!.Format;
                editor.Edit(Mover.BankId, Ledger.HashOf(lab.Bank.Find(id)!.Data)!, [id], new(new(Species: 6, Nickname: "Fogo", Level: 50, Nature: 10, IVs: [31, 31, 31, 31, 31, 31])), true);
                var now = lab.Bank.View(lab.Bank.Find(id)!)!;
                var same = now is { Species: "Charizard", Level: 50, Nickname: "Fogo" } && lab.Bank.Find(id)!.Format == format;
                lab.Mover.Move(new(Mover.BankId, "", [id], lab.Id(save), lab.Hash(save), new Place(5, 5)));
                return same && At(save, new(5, 5)) is { Species: 6, Level: 50, Nature: 10 };
            });
            if (name is "Seaglass" or "Heart and Soul")
                Works($"{name}: nomes com espaço, ponto e apóstrofo", () => new[] { 122, 83, 439, 772, 785, 984, 1006, 1009, 1021 }.All(species =>
                {
                    editor.Edit(lab.Id(save), lab.Hash(save), at, new(Species: species, Nickname: Collection.SpeciesName(species)), true);
                    return Collection.SameName(At(save, at).Nickname, Collection.SpeciesName(species));
                }));
            Works($"{name}: criar", () => { lab.Mover.Create(new(lab.Id(save), lab.Hash(save), new(7, 3), false, "", 25, 30, true, 4)); return At(save, new(7, 3)) is { Species: 25, Level: 30, IsShiny: true, Nature: 4 } d && d.Move1 > 0; });
            Works($"{name}: criar do Showdown", () =>
            {
                lab.Mover.Create(new(lab.Id(save), lab.Hash(save), new(7, 10), false, "Gengar @ Leftovers\nAbility: Levitate\nLevel: 60\nTimid Nature\n- Thunderbolt\n- Psychic\n\nSnorlax\nAbility: Immunity\nLevel: 50\nAdamant Nature\n- Body Slam"));
                return At(save, new(7, 10)) is { Species: 94, Level: 60 } && At(save, new(7, 11)) is { Species: 143, Level: 50 };
            });
            Works($"{name}: duplicar", () => { lab.Mover.Move(lab.Request(save, ["7.3"], save, "7.20") with { Copy = true }); return At(save, new(7, 20)).Species == 25 && At(save, new(7, 3)).Species == 25; });
            Works($"{name}: apagar vários", () => { lab.Mover.Delete(lab.Id(save), lab.Hash(save), ["7.3", "7.20"]); return Read(save, s => s.Snapshot.Slots.Where(x => x is { Box: 7, Slot: 3 or 20 }).All(x => x.Species is null)); });
            Works($"{name}: treinador", () =>
            {
                var t = Read(save, s => s.GetTrainer());
                var (tid, sid, sex) = name == "Boundless" ? (t.TID, t.SID, t.Gender) : (4242, 777, 1);
                editor.SetTrainer(lab.Id(save), lab.Hash(save), new("Claudio", tid, sid, 0, sex), new(), null, null);
                return Read(save, s => s.GetTrainer()) is { Name: "Claudio" } now && now.TID == tid && now.Money == t.Money;
            });
        }
        Works("vários: IVs no máximo e shiny", () =>
        {
            string[] ids = ["1.0", "1.1", "1.2"];
            editor.Edit(lab.Id(Red), lab.Hash(Red), [.. lab.In(Red).Where(m => m.StartsWith("c1.")).Select(m => $"0.{int.Parse(m[3..m.IndexOf(':')]) - 1}")], new(new(IVs: [31, 31, 31, 31, 31, 31], IsShiny: true)), true);
            return Read(Red, s => s.Snapshot.Slots.Where(x => x is { Box: 0, Species: not null }).All(x => x.IsShiny && s.ReadEntity(0, x.Slot).IVs.All(v => v == 31)));
        });
        Works("origem: ID, nível e data", () =>
        {
            editor.Edit(lab.Id(Platinum), lab.Hash(Platinum), ["0.0"], new(new(), Met: new(MetLevel: 12, MetDate: "2008-09-28", TID: 111, SID: 222)), true);
            return Read(Platinum, s => s.GetMetInfo(0, 0)) is { MetLevel: 12, TID: 111, SID: 222, MetDate: "2008-09-28" };
        });
        Works("concursos e fitas", () =>
        {
            editor.Edit(lab.Id(Emerald), lab.Hash(Emerald), ["-1.0"], new(new(), Looks: new(ContestStats: [10, 20, 30, 40, 50, 60]), Pokerus: PokerusStatus.Cured, Ribbons: new Dictionary<string, int> { ["RibbonChampionG3"] = 1 }), true);
            return Read(Emerald, s => s.GetCosmetics(-1, 0).ContestStats.SequenceEqual([10, 20, 30, 40, 50, 60]) && s.GetPokerus(-1, 0).Status == PokerusStatus.Cured && s.GetRibbons(-1, 0).Any(r => r is { Id: "RibbonChampionG3", Value: 1 }));
        });
        Works("criar no banco", () => { lab.Mover.Create(new(lab.Id(Glass), lab.Hash(Glass), new(2, 4), true, "", 937, 60, false)); return lab.Bank.Layout().At[new(2, 4)] is { Format: "PK3EX" } e && lab.Bank.View(e)!.Species == "Ceruledge"; });
        Works("ovo: fazer e chocar", () =>
        {
            lab.Mover.Create(new(lab.Id(Emerald), lab.Hash(Emerald), new(3, 0), false, "", 1, 5));
            try { editor.MakeEgg(lab.Id(Emerald), lab.Hash(Emerald), "3.0"); }
            catch (RefusedException refused) { Console.WriteLine($"      {refused.Message}"); return true; }
            editor.Hatch(lab.Id(Emerald), lab.Hash(Emerald), "3.0");
            return At(Emerald, new(3, 0)).Species == 1;
        });
        Works("tornar legal no banco", () =>
        {
            lab.Mover.Create(new(lab.Id(Emerald), lab.Hash(Emerald), new(4, 0), true, "", 25, 30));
            var id = lab.Bank.Layout().At[new(4, 0)].Id;
            editor.Edit(Mover.BankId, "", [id], new(new(Move1: 94)), true);
            editor.Legalize(Mover.BankId, "", [id]);
            return lab.Mover.Alone(lab.Bank.Find(id)!, s => new LegalityService().Analyze(s, 0, 0).Valid);
        });

        foreach (var (name, save) in new[] { ("FireRed", Red), ("Emerald", Emerald), ("Platinum", Platinum), ("Black 2", Black2), ("Boundless", Boundless), ("Seaglass", Glass), ("Heart and Soul", Soul) })
        {
            if (Read(save, Mover.IsOriginal))
                foreach (var gadget in Gadgets.All.Where(g => Read(save, g.Fits)))
                    Works($"{name}: {gadget.Title}", () => { editor.UseGadget(lab.Id(save), lab.Hash(save), gadget.Id, gadget.Max is null ? null : 10); Read(save, s => gadget.Now?.Invoke(s)); return true; });
            if (Read(save, s => Mover.IsOriginal(s) && BoxLayoutService.SupportsWallpapers(s))) Works($"{name}: papel de parede", () => { editor.SetWallpaper(lab.Id(save), lab.Hash(save), 2, 3); return Read(save, s => BoxLayoutService.GetBox(s, 2).Wallpaper) == 3; });
            if (Read(save, s => Mover.IsOriginal(s) && EventFlagService.IsSupported(s))) Works($"{name}: sinal", () =>
            {
                var flag = Read(save, s => EventFlagService.Load(s).Flags.First(f => f.Labeled && f.Bank == EventFlagBank.Event));
                editor.SetEventValue(lab.Id(save), lab.Hash(save), EventEntryKind.Flag, flag.Index, flag.IsOn ? 0 : 1);
                return Read(save, s => EventFlagService.Load(s).Flags.First(f => f.Index == flag.Index)).IsOn != flag.IsOn;
            });
            var entry = lab.Catalog.Find(lab.Id(save))!;
            var (bag, money, now, trains) = Read(save, s => (Mover.WhyBagLocked(entry, s), Mover.WhyMoneyLocked(entry, s), s.GetTrainer(), Mover.TakesTrainer(s)));
            Console.WriteLine($"      {name}: oficial {Mover.IsVanilla(entry)}, mochila {bag ?? "sim"}, dinheiro {money ?? "sim"}, treinador {trains}");
            if (trains && money is null) Works($"{name}: dados do save", () =>
            {
                var ids = Read(save, s => Mover.TakesTrainer(s, ids: true));
                var wanted = now with { Name = "CLAU", TID = ids ? 777 : now.TID, SID = ids ? 888 : now.SID, Gender = ids ? 1 : now.Gender, Money = 4321 };
                editor.SetBasics(lab.Id(save), lab.Hash(save), wanted, 4321);
                return Read(save, s => s.GetTrainer()) == wanted;
            });
            if (bag is null) Works($"{name}: mochila", () =>
            {
                var (pouch, item) = Read(save, s => s.GetBag().Where(p => p.Name != "KeyItems").Select(p => (p.Name, s.GetPouchLegalItems(p.Name).FirstOrDefault(i => p.Items.All(x => x.Id != i)))).First(p => p.Item2 > 0));
                editor.SetItems(lab.Id(save), lab.Hash(save), pouch, new Dictionary<int, int> { [item] = 1 });
                return Read(save, s => s.GetBag().First(p => p.Name == pouch).Items.Any(i => i.Id == item && i.Count == 1));
            });
            if (Read(save, Editor.TakesGifts)) Works($"{name}: presente", () =>
            {
                var gifts = Read(save, s => s.Generation == 3 ? OldGifts.All : new EventDatabaseService().GetGifts(s));
                var gift = gifts.Last(g => g.Species is > 0 && g.Kind == EventGiftKind.Pokemon && Read(save, s => Mover.Exists(s, g.Species)));
                Console.WriteLine($"      {gifts.Count} presentes, {gift.Title}");
                var had = lab.In(save).Count;
                if (Read(save, s => s.Generation == 3 && !Mover.IsOriginal(s)))
                    foreach (var each in gifts.Where(g => Read(save, s => OldGifts.Fits(s, g))).DistinctBy(g => g.Species))
                    {
                        editor.ReceiveGift(lab.Id(save), lab.Hash(save), each.Id);
                        lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
                    }
                editor.ReceiveGift(lab.Id(save), lab.Hash(save), gift.Id);
                return lab.In(save).Count == had + 1;
            });
        }
        Works("itens: guardar e levar a outro jogo", () =>
        {
            var (pouch, item) = Read(Red, s => s.GetBag().SelectMany(p => p.Items.Where(i => i.Count > 0 && ItemBankService.WhyKept(s, p.Name, i.Id) is null).Select(i => (p.Name, i))).FirstOrDefault());
            if (pouch is null)
            {
                pouch = "Items";
                editor.SetItems(lab.Id(Red), lab.Hash(Red), pouch, new Dictionary<int, int> { [68] = 5 });
                item = new(68, 5);
            }
            editor.MoveItem(lab.Id(Red), lab.Hash(Red), lab.Bank, true, pouch, item.Id, item.Count);
            var banked = lab.Bank.Items().Entries.Single();
            editor.MoveItem(lab.Id(Platinum), lab.Hash(Platinum), lab.Bank, false, banked.Key, 0, 1);
            return lab.Bank.Items().CountOf(banked.Key) == item.Count - 1 && Read(Platinum, s => s.GetBag().Sum(p => p.Items.Sum(i => i.Count))) > 0;
        });
        Works("lixo não grava", () =>
        {
            var state = lab.State();
            bool No(Action act) { try { act(); return false; } catch (RefusedException) { return lab.State() == state; } }
            return No(() => editor.Edit(lab.Id(Glass), lab.Hash(Glass), new(-1, 0), new(Level: 101), true)) && No(() => editor.Edit(lab.Id(Glass), lab.Hash(Glass), new(-1, 0), new(Species: 9999), true))
                && No(() => editor.Edit(lab.Id(Glass), lab.Hash(Glass), new(-1, 0), new(EVs: [252, 252, 252, 0, 0, 0]), true)) && No(() => editor.Edit(lab.Id(Glass), "velho", new(-1, 0), new(Level: 5), true))
                && No(() => lab.Mover.Create(new(lab.Id(Red), lab.Hash(Red), new(0, 0), false, "", 937, 5))) && No(() => lab.Mover.Delete(lab.Id(Red), lab.Hash(Red), ["-1.0", "-1.1", "-1.2", "-1.3", "-1.4", "-1.5"]))
                && No(() => editor.Edit(Mover.BankId, "velho", [lab.Bank.All()[0].Id], new(new(Level: 5)), true));
        });
        Works("editor: desfazer tudo volta ao começo", () => { Clean(); return lab.State() == origin; });

        Works("formato próprio: jogo bloqueado", () => new[] { "Emerald Rogue.srm", "Pokemon Emerald Rogue EX [2026].srm", "Pokemon Crown.sav", "Pokemon Inclement Emerald v1.13.srm" }.All(SaveCatalog.HasOwnFormat)
            && !new[] { "Pokemon - Emerald Version.srm", "Pokemon Unbound.srm", "Soulgold.srm", "Pokémon Journey.srm", "Generation 3 Evolved.srm" }.Any(n => SaveCatalog.HasOwnFormat(n) || SaveCatalog.HasFakemon(n)));

        // Todos os jogos oficiais de GBA e DS: abrir, editar, guardar no banco e trazer de volta igual.
        GameVersion[] official = [GameVersion.R, GameVersion.S, GameVersion.E, GameVersion.FR, GameVersion.LG, GameVersion.D, GameVersion.P, GameVersion.Pt, GameVersion.HG, GameVersion.SS, GameVersion.B, GameVersion.W, GameVersion.B2, GameVersion.W2];
        foreach (var version in official)
            Works($"oficial {version}: do save ao banco e de volta", () =>
            {
                var path = $"o/{version}.sav";
                Add(path, version switch
                {
                    GameVersion.E => Synthetic.Emerald(), GameVersion.R or GameVersion.S => Synthetic.RubySapphire(), GameVersion.FR or GameVersion.LG => Synthetic.FireRed(),
                    _ => BankChecks.Ds(version, Species.Snorlax),
                });
                try
                {
                    var entry = lab.Catalog.Find(lab.Id(path))!;
                    if (entry.Description is null || entry.Problem is not null || lab.Mover.WhyReadOnly(entry) is not null) { Console.WriteLine($"DIAG {version}: {entry.Description?.GameName} | {entry.Problem} | {lab.Mover.WhyReadOnly(entry)}"); return false; }
                    if (version is GameVersion.FR or GameVersion.LG) lab.Mover.Delete(lab.Id(path), lab.Hash(path), ["0.0"]);
                    if (Read(path, s => s.Generation) == 3) lab.Mover.Create(new(lab.Id(path), lab.Hash(path), new(0, 0), false, "", 143, 60, false, null));
                    editor.Edit(lab.Id(path), lab.Hash(path), new Place(0, 0), new(Level: 61, Nature: 3, IVs: [1, 2, 3, 4, 5, 6]), true);
                    var before = Read(path, s => Convert.ToHexString(s.ExportSlot(0, 0).Data.ToArray()));
                    lab.Mover.Move(lab.Request(path, ["0.0"], Mover.BankId, "20.0"));
                    var id = lab.Bank.Layout().At[new(20, 0)].Id;
                    lab.Mover.Move(new(Mover.BankId, "", [id], lab.Id(path), lab.Hash(path), new Place(3, 7)));
                    return At(path, new(3, 7)) is { Species: 143, Level: 61, Nature: 3 } && Read(path, s => Convert.ToHexString(s.ExportSlot(3, 7).Data.ToArray())) == before;
                }
                finally { File.Delete(Path.Combine(lab.Saves, path)); }
            });

        Works("Crystal: copiar para o banco e para outros jogos", () =>
        {
            const string crystal = "g/Pokemon Crystal.srm";
            Add(crystal, Synthetic.Crystal());
            try
            {
                var entry = lab.Catalog.Find(lab.Id(crystal))!;
                if (entry.Description is null || entry.Problem is not null) { Console.WriteLine($"DIAG crystal {entry.Description?.GameName} {entry.Problem}"); return false; }
                var bytes = File.ReadAllBytes(Path.Combine(lab.Saves, crystal));
                var view = Read(crystal, SaveView.From);
                Console.WriteLine($"      {entry.Description.GameName}: {view.Boxes.Count} caixas de {view.Boxes[0].Size}, {string.Join(", ", view.Party.Concat(view.Boxes.SelectMany(b => b.Mons)).Select(m => $"{m.Species} {m.Level}{(m.Shiny ? "*" : "")} {m.Slot} {string.Join("/", m.Moves)} {string.Join(",", m.IVs)}"))}");
                bool No(Action act) { try { act(); return false; } catch (RefusedException) { return true; } }
                var locked = lab.Mover.OnlyCopies(entry) && No(() => lab.Mover.Move(lab.Request(crystal, ["0.0"], Mover.BankId, "21.0"))) && No(() => lab.Mover.Delete(lab.Id(crystal), lab.Hash(crystal), ["0.0"])) && No(() => editor.Edit(lab.Id(crystal), lab.Hash(crystal), new(0, 0), new(Level: 9), true));
                lab.Mover.Move(lab.Request(crystal, ["0.0"], Mover.BankId, "21.0") with { Copy = true });
                var kept = lab.Bank.Layout().At[new(21, 0)];
                var seen = lab.Bank.View(kept)!;
                var ok = locked && seen is { Species: "Typhlosion", Shiny: true };
                foreach (var target in new[] { Red, Emerald, Glass, Soul, Platinum, Black2, Boundless })
                    foreach (var (source, item) in new[] { (crystal, "0.0"), (Mover.BankId, kept.Id) })
                    {
                        AdaptRequest ask = new(source == Mover.BankId ? source : lab.Id(source), source == Mover.BankId ? "" : lab.Hash(source), [item], lab.Id(target), lab.Hash(target), new Place(11, 3));
                        lab.Mover.Adapt(ask);
                        var now = At(target, new(11, 3));
                        if (now is not { Species: 157, Level: 44, IsShiny: true }) { Console.WriteLine($"DIAG {target} {now.Species} {now.Level} {now.IsShiny}"); ok = false; }
                        lab.Ledger.Undo(lab.Ledger.History()[0].Id, false);
                    }
                var had = lab.Bank.All().Count;
                lab.Mover.Collect([entry]);
                ok &= lab.Bank.All().Count == had + 2;
                return ok && File.ReadAllBytes(Path.Combine(lab.Saves, crystal)).SequenceEqual(bytes);
            }
            finally { File.Delete(Path.Combine(lab.Saves, crystal)); }
        });

        Works("fakemon: jogo bloqueado", () =>
        {
            const string ghost = "h/Pokemon - Ghost Grey (v1.2) [2026-12-28_01-00-00].srm";
            Add(ghost, File.ReadAllBytes(Path.Combine(lab.Saves, Red)));
            try { return lab.Catalog.Find(lab.Id(ghost)) is { Description: null } entry && lab.Mover.WhyReadOnly(entry) is not null && SaveCatalog.HasFakemon("Monomyth 1.0.sav") && !SaveCatalog.HasFakemon("seaglass v3.0.srm"); }
            finally { File.Delete(Path.Combine(lab.Saves, ghost)); }
        });

        Works("Platinum Emerald: mochila compactada", () =>
        {
            var block = new byte[0x900];
            void Put(int at, params int[] bytes) { foreach (var b in bytes) block[at++] = (byte)b; }
            Put(0x4D2, 0x01, 0x68, 0x21, 0x40, 0x01); // Poké Ball 90, Great Ball 5
            Put(0x4FA, 0x1C, 0x04, 0x00);
            Put(0x560, 0x7E, 0xFE, 0x79, 0x04, 0x80, 0x47, 0x00);
            Put(0x5D8, 0x7D, 0xFE, 0xC9, 0x02, 0x92, 0x03);
            Put(0x748, 0x02, 0x02, 0x7F, 0xAE);
            string Of(string name) => string.Join(" ", PKForge.Engine.Expansion.PackedBag.Read(block, 0xAE7D).Single(p => p.Name == name).Items.Select(i => $"{i.Id}x{i.Count}"));
            var read = (Of("Balls"), Of("PCItems"), Of("Items"), Of("KeyItems"), Of("Berries"));
            block[0x560] = 0;
            return read == ("1x90 2x5", "28x1", "121x1 120x1", "713x1 914x1", "514x2") && PKForge.Engine.Expansion.PackedBag.Read(block, 0xAE7D).Count == 0;
        });

        Works("Platinum Emerald: mudar a mochila", () =>
        {
            const int key = 0xAE7D;
            var block = new byte[0x900];
            new Random(5).NextBytes(block);
            block.AsSpan(0x4D2, 0x690 - 0x4D2).Clear();
            (block[0x560], block[0x561], block[0x5D8], block[0x5D9], block[0x5DA], block[0x5DB]) = (0x7E, 0xFE, 0x7D, 0xFE, 0xC9, 0x02);
            for (var o = 0x748; o < 0x848; o += 4) (block[o], block[o + 1], block[o + 2], block[o + 3]) = (0, 0, key & 255, key >> 8);
            var before = block.ToArray();
            int Put(string pouch, int id, int count) => PKForge.Engine.Expansion.PackedBag.Write(block, key, pouch, id, count);
            string Of(string name) => string.Join(" ", PKForge.Engine.Expansion.PackedBag.Read(block, key).Single(p => p.Name == name).Items.Select(i => $"{i.Id}x{i.Count}"));
            var ok = Put("Items", 28, 4) == 4 && Put("Items", 114, 45) == 45 && Put("Items", 461, 1) == 1 && Put("Balls", 1, 90) == 90 && Put("Balls", 4, 1) == 1 && Put("Berries", 514, 2) == 2 && Put("Berries", 520, 9) == 9;
            ok &= Of("Items") == "28x4 114x45 461x1" && Of("Balls") == "1x90 4x1" && Of("Berries") == "514x2 520x9" && Of("KeyItems") == "713x1";
            foreach (var pouch in new[] { "Items", "Berries", "KeyItems" }) PKForge.Engine.Expansion.PackedBag.Sort(block, key, pouch, (a, b) => b.Id.CompareTo(a.Id));
            ok &= Of("Items") == "461x1 114x45 28x4" && Of("Balls") == "1x90 4x1" && Of("Berries") == "520x9 514x2" && Of("KeyItems") == "713x1";
            foreach (var pouch in new[] { "Items", "Berries" }) PKForge.Engine.Expansion.PackedBag.Sort(block, key, pouch, (a, b) => a.Id.CompareTo(b.Id));
            ok &= Of("Items") == "28x4 114x45 461x1" && Of("Berries") == "514x2 520x9";
            // Fora do que o bolso aceita: nada muda.
            ok &= Put("Items", 28, 300) == 99 && Put("Items", 1, 5) == 0 && Put("KeyItems", 713, 0) == 0 && Put("PCItems", 28, 5) == 0 && Of("PCItems") == "";
            for (var id = 28; id < 200; id++) Put("Items", id, 1);
            ok &= PKForge.Engine.Expansion.PackedBag.Read(block, key).Single(p => p.Name == "Items").Items.Count == 30;
            foreach (var pouch in new[] { "Items", "Balls", "Berries" }) foreach (var item in PKForge.Engine.Expansion.PackedBag.Read(block, key).Single(p => p.Name == pouch).Items) Put(pouch, item.Id, 0);
            return ok && block.SequenceEqual(before);
        });

        Works("lista de golpes: força do GBA e como aprende", () => lab.Catalog.Read(lab.Catalog.Find(lab.Id(Red))!, session =>
        {
            var place = session.Snapshot.Slots.Where(s => s.Species is not null).Select(s => new Place(s.Box, s.Slot)).First();
            var rows = MoveRows.Of(session, place, null, [(33, "Tackle"), (53, "Flamethrower"), (44, "Bite")], [], [], [], MoveRows.Facts(session, place, null)).ToDictionary(r => r.Id);
            return rows[33] is { Power: 35, Accuracy: 95, Type: 0 } && rows[53] is { Power: 95, TypeName: "Fogo", CategoryName: "Especial" } && rows[44] is { TypeName: "Sombrio", CategoryName: "Especial" };
        }));

        Works("lista de golpes: ovo, nível, TM e tutor, também nas romhacks", () =>
        {
            string[] order = ["Egg", "Level", "Machine", "Tutor", "Special", "Other"];
            bool Sorted(List<MoveRow> rows) => rows.Select(r => (int)r.Group).SequenceEqual(rows.Select(r => (int)r.Group).Order()) && rows.Where(r => r.Group == MoveGroup.Level && r.How!.StartsWith("Nível")).Select(r => r.Rank) is var levels && levels.SequenceEqual(levels.Order());
            List<MoveRow> Rows(ISaveEngineSession s, Place at, int species)
            {
                List<AdaptMove> learned = [new(44, "Bite", 18), new(33, "Tackle", 1), new(209, "Spark", 13)];
                return MoveRows.Of(s, at, species, learned.Select(m => (m.Id, m.Name)).Concat([(85, "Thunderbolt"), (231, "Iron Tail"), (423, "Ice Fang"), (57, "Surf")]), learned, [], [new(423, "Ice Fang", null)], MoveRows.Facts(s, at, species));
            }
            var hack = Read(Glass, s => Rows(s, s.Snapshot.Slots.Where(x => x.Species is not null).Select(x => new Place(x.Box, x.Slot)).First(), 403));
            var red = Read(Red, s => Rows(s, s.Snapshot.Slots.Where(x => x.Species is not null).Select(x => new Place(x.Box, x.Slot)).First(), 25));
            MoveRow Of(List<MoveRow> rows, int id) => rows.First(r => r.Id == id);
            return Sorted(hack) && Sorted(red) && hack[0].Id == 423 && Of(hack, 85) is { How: "TM", Group: MoveGroup.Machine } && Of(hack, 57).How is null
                && Of(red, 231) is { How: "TM23", Group: MoveGroup.Machine } && order.Length == Enum.GetValues<MoveGroup>().Length;
        });

        Works("romhack que abre como o jogo original: só leitura", () =>
        {
            const string azoth = "h/Pokemon Azoth (v1.0) (Hack) [2026-12-28_01-00-00].srm", plus = "h/Pokemon FireRed & LeafGreen+ (FRLG+) (v1.5.1) (Hack) [2026-12-28_01-00-00].srm", red = "h/Pokemon - FireRed Version (USA) [2026-12-28_01-00-00].srm";
            foreach (var path in new[] { azoth, plus, red }) Add(path, File.ReadAllBytes(Path.Combine(lab.Saves, Red)));
            try
            {
                string? Why(string path) => lab.Mover.WhyReadOnly(lab.Catalog.Find(lab.Id(path))!);
                return Why(azoth) is not null && Mover.GameOf(lab.Catalog.Find(lab.Id(azoth))!) == "Pokemon Azoth" && Why(plus) is null && Why(red) is null
                    && SaveCatalog.HasFakemon("Pokemon Elysium.srm") && SaveCatalog.HasFakemon("Pokemon Odyssey (v4.1.1).srm") && !SaveCatalog.HasFakemon("Pokemon Lazarus.srm");
            }
            finally { foreach (var path in new[] { azoth, plus, red }) File.Delete(Path.Combine(lab.Saves, path)); }
        });

        Works("Emerald Flow: itens de evento", () =>
        {
            const string flow = "h/Emerald-Flow-v1.0.0-beta [2026-12-23_22-47-01].srm";
            Add(flow, Synthetic.Emerald());
            try
            {
                foreach (var each in new[] { "e-eon", "e-aurora", "e-oldseamap", "e-mystic" }) editor.EnableTicket(lab.Id(flow), lab.Hash(flow), each);
                return Read(flow, s => KeyItemEventService.GetEvents(s).All(e => e is { State: KeyItemEventState.Enabled, HasItem: true })) && !Mover.IsVanilla(lab.Catalog.Find(lab.Id(flow))!);
            }
            finally { File.Delete(Path.Combine(lab.Saves, flow)); }
        });

        Works("FRLG+: Pokémon sim, mochila não", () =>
        {
            const string plus = "h/Pokémon FireRed & LeafGreen+ (FRLG+) (v1.5.1) [2026-12-19_15-11-20].srm";
            Add(plus, File.ReadAllBytes(Path.Combine(lab.Saves, Red)));
            try
            {
                var bytes = File.ReadAllBytes(Path.Combine(lab.Saves, plus));
                bool Stops(Action act) { try { act(); return false; } catch (RefusedException) { return File.ReadAllBytes(Path.Combine(lab.Saves, plus)).SequenceEqual(bytes); } }
                // A mochila real do FRLG+ parece de romhack para o motor. Aqui, um item que não existe no FireRed.
                SaveUtil.TryGetSaveFile(bytes.ToArray(), out var file);
                var save = (SAV3)file!;
                save.SetPartySlotAtIndex(save.GetPartySlotAtIndex(0), 0, EntityImportSettings.None);
                for (var i = 0; i < 6; i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(save.Large[(0x310 + i * 4)..], 376);
                foreach (var name in new[] { plus, "h/FireRed estranho.sav" }) Add(name, save.Write().ToArray());
                var strange = lab.Catalog.Find(lab.Id("h/FireRed estranho.sav"))!;
                var fine = lab.Catalog.Find(lab.Id(plus))!;
                File.Delete(Path.Combine(lab.Saves, "h/FireRed estranho.sav"));
                if (strange.Problem is null || fine.Problem is not null) { Console.WriteLine($"DIAG estranho: {strange.Problem ?? "nada"}; frlg+: {fine.Problem ?? "nada"}"); return false; }
                bytes = File.ReadAllBytes(Path.Combine(lab.Saves, plus));
                var blocked = Stops(() => editor.SetMoney(lab.Id(plus), lab.Hash(plus), 5, null)) && Stops(() => editor.SetItems(lab.Id(plus), lab.Hash(plus), "Items", new Dictionary<int, int> { [13] = 1 }))
                    && Stops(() => editor.EnableTicket(lab.Id(plus), lab.Hash(plus), "frlg-aurora"));
                editor.Edit(lab.Id(plus), lab.Hash(plus), new Place(0, 0), new(Level: 33), true);
                // Tornar legal e arrumar caixas não passam pela mochila.
                editor.Edit(lab.Id(plus), lab.Hash(plus), new Place(0, 0), new(Species: 6, Level: 5), true);
                var repair = new Legalizer(lab.Mover, lab.Catalog, lab.Bank).Preview(lab.Id(plus), lab.Hash(plus), new Place(0, 0));
                blocked &= repair.After.Species == repair.Before.Species;
                editor.RenameBox(lab.Id(plus), lab.Hash(plus), 3, "TIME");
                return blocked && At(plus, new(0, 0)).Level == 5 && Mover.GameOf(lab.Catalog.Find(lab.Id(plus))!) == "Pokémon FireRed & LeafGreen+";
            }
            finally { File.Delete(Path.Combine(lab.Saves, plus)); }
        });
    }
}
