using System.Buffers.Binary;
using System.Security.Cryptography;
using PKForge.Engine;
using PKHeX.Core;
using PKServer.Web;

// Uso: sem argumentos, roda as verificações. "--demo PASTA" só grava os saves sintéticos, e "--crystal ARQUIVO", um Crystal.
if (args is ["--crystal", var crystal])
{
    File.WriteAllBytes(crystal, Synthetic.Crystal());
    return 0;
}
if (args is ["--platinum", var real])
    return PlatinumChecks.Real(real);
if (args is ["--demo", var demo])
{
    Synthetic.Fill(demo);
    File.WriteAllBytes(Path.Combine(demo, "usuario", "saves", "gba", "12", "mgba", "Emerald Seaglass [2026-12-27].srm"), ExtraChecks.Hack());
    return 0;
}

var root = Directory.CreateTempSubdirectory("pkserver-").FullName;
var failures = 0;
void Check(string what, bool ok)
{
    Console.WriteLine($"{(ok ? "ok   " : "FALHA")} {what}");
    if (!ok) failures++;
}

try
{
    Synthetic.Fill(root);
    var outside = Path.Combine(Path.GetTempPath(), $"fora-{Guid.NewGuid():N}.sav");
    File.WriteAllBytes(outside, Synthetic.FireRed());
    File.CreateSymbolicLink(Path.Combine(root, "link.sav"), outside);

    var before = Fingerprint(root);
    var catalog = new SaveCatalog(new SaveEngine(), root);
    var result = catalog.List();
    SaveEntry Named(string name) => result.Saves.Single(s => s.FileName == name);

    foreach (var name in new[] { "FireRed.sav", "FireRed com sobra.srm" })
    {
        var entry = Named(name);
        Check($"{name}: reconhecido como FireRed/LeafGreen", entry.Description?.GameName is { } g && (g.Contains("FireRed") || g.Contains("LeafGreen")));
        Check($"{name}: sem aviso", entry.Problem is null);
        var view = catalog.Read(entry, SaveView.From);
        Check($"{name}: equipe na ordem", view.Party.Select(m => (m.Species, m.Level)).SequenceEqual([("Charizard", 42), ("Pikachu", 25)]));
        Check($"{name}: apelido e item", view.Party[1] is { Nickname: "FAISCA", Item: "Oran Berry" });
        Check($"{name}: golpes", view.Party[0].Moves.SequenceEqual(["Flamethrower", "Fly"]));
        Check($"{name}: 14 caixas", view.Boxes.Count == 14);
        Check($"{name}: caixa 1", view.Boxes[0].Mons.Select(m => (m.Slot, m.Species)).SequenceEqual([(1, "Bulbasaur"), (30, "Mewtwo")]));
        Check($"{name}: caixa 14", view.Boxes[13].Mons.Select(m => (m.Slot, m.Species)).SequenceEqual([(15, "Snorlax")]));
        Check($"{name}: total", view.Total == 5);
    }
    Check("tipo principal", catalog.Read(Named("FireRed.sav"), SaveView.From).Party.Select(m => m.Type).SequenceEqual([9, 12]));
    var fireRed = Named("FireRed.sav");
    var other = fireRed with { Id = "x", Folder = "outra" };
    var damagedOnes = result.Saves.Where(s => s.Description is null).ToList();
    var groups = new CatalogResult([fireRed, fireRed with { Id = "velho" }, other, .. damagedOnes], 0, null).Groups;
    Check("versões da mesma partida ficam juntas", groups[0].Latest.Id == fireRed.Id && groups[0].Older.Single().Id == "velho");
    var renamed = fireRed with { Id = "nome", Description = fireRed.Description! with { GameName = "FireRed / LeafGreen" } };
    Check("nome incerto do jogo não separa a partida", new CatalogResult([fireRed, renamed], 0, null).Groups.Count == 1);
    Check("pasta diferente é outra partida", groups[1].Latest.Id == "x" && groups[1].Older.Count == 0);
    Check("arquivos ilegíveis não são agrupados", groups.Count == 2 + damagedOnes.Count);
    Check("Emerald: reconhecido", Named("Emerald.sav").Description?.GameName.Contains("Emerald") == true);
    foreach (var name in new[] { "corrompido.sav", "cortado.sav", "vazio.sav", "nunca salvo.sav", "state disfarcado.sav", "enorme.sav" })
        Check($"{name}: recusado com motivo", Named(name) is { Description: null, Problem: not null });
    Check("save states contados e fora da lista", result.StatesIgnored == 1 && result.Saves.All(s => !s.Folder.Contains("states")));
    Check("link simbólico ignorado", result.Saves.All(s => s.FileName != "link.sav"));
    Check("id inventado não abre nada", catalog.Find("../../etc/passwd") is null);
    Check("pasta inexistente vira aviso", new SaveCatalog(new SaveEngine(), root + "-nao-existe").List().Problem is not null);
    Check("nenhum arquivo foi alterado", before == Fingerprint(root));

    File.WriteAllBytes(Path.Combine(root, "FireRed.sav"), Synthetic.Emerald());
    Check("arquivo trocado é relido", catalog.List().Saves.Single(s => s.FileName == "FireRed.sav").Description?.GameName.Contains("Emerald") == true);
    File.Delete(outside);
}
finally { Directory.Delete(root, recursive: true); }

WriteChecks.Run(Check);
ExtraChecks.Run(Check);
BankChecks.Run(Check);
EditorChecks.Run(Check);
PlatinumChecks.Run(Check);
SendChecks.Run(Check);
CuratorChecks.Run(Check);

foreach (var (code, box, moves) in new[] { ("en", "Box 7", "Psychic, Tackle"), ("es", "Caja 7", "Psíquico, Placaje") })
{
    var language = PKServer.Web.Language.For(code)!;
    Check($"idioma {code}: texto, trecho variável e título guardado", language.Text("Caixa 7") == box && language.Text("Desfeito: Cópia de Mew: FireRed → Banco") is var title && title.EndsWith(code == "en" ? "→ Bank" : "→ Banco") && !title.Contains("Desfeito"));
    Check($"idioma {code}: nomes dos golpes", language.Text("Psychic, Tackle") == moves);
    Check($"idioma {code}: apelido e marcação intactos", language.Page("<p>Banco</p><small translate=\"no\">Banco</small><input value=\"Banco\" /><b>&lt;Rei&gt;</b>") is var page && page.Contains("translate=\"no\">Banco<") && page.Contains("value=\"Banco\"") && page.Contains("&lt;Rei&gt;"));
}
Check("idioma: português não muda", PKServer.Web.Language.For("pt") is null);

Console.WriteLine(failures == 0 ? "Tudo certo." : $"{failures} falha(s).");
return failures == 0 ? 0 : 1;

static string Fingerprint(string root) => string.Join("\n", new DirectoryInfo(root)
    .EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName)
    .Select(f => $"{f.FullName}|{f.LastWriteTimeUtc.Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f.FullName)))}"));

/// <summary>Saves inventados. Nenhum save real entra no repositório, que é público.</summary>
internal static class Synthetic
{
    public static void Fill(string root)
    {
        // A mesma organização de pastas do RomM: usuário/saves/plataforma/rom/emulador.
        var saves = Directory.CreateDirectory(Path.Combine(root, "usuario", "saves", "gba", "12", "mgba")).FullName;
        var states = Directory.CreateDirectory(Path.Combine(root, "usuario", "states", "gba", "12", "mgba")).FullName;
        var fireRed = FireRed();
        File.WriteAllBytes(Path.Combine(root, "FireRed.sav"), fireRed);
        File.WriteAllBytes(Path.Combine(saves, "FireRed com sobra.srm"), [.. fireRed, .. new byte[16]]);
        File.WriteAllBytes(Path.Combine(saves, "Emerald.sav"), Emerald());
        var damaged = (byte[])fireRed.Clone();
        new Random(1).NextBytes(damaged);
        File.WriteAllBytes(Path.Combine(saves, "corrompido.sav"), damaged);
        File.WriteAllBytes(Path.Combine(saves, "cortado.sav"), fireRed[..50_000]);
        File.WriteAllBytes(Path.Combine(saves, "vazio.sav"), []);
        File.WriteAllBytes(Path.Combine(saves, "nunca salvo.sav"), [.. Enumerable.Repeat((byte)0xFF, 0x20000)]);
        File.WriteAllBytes(Path.Combine(saves, "state disfarcado.sav"), [.. "RASTATE\x01"u8, .. damaged, .. damaged, .. damaged]);
        File.WriteAllBytes(Path.Combine(saves, "enorme.sav"), new byte[SaveCatalog.MaxBytes + 1]);
        File.WriteAllBytes(Path.Combine(states, "FireRed.state"), new byte[400_000]);
    }

    /// <summary>Um Crystal internacional, com um Typhlosion shiny na primeira vaga. O emulador ainda soma o relógio no fim.</summary>
    public static byte[] Crystal()
    {
        var save = new SAV2(new byte[0x8000], LanguageID.English, GameVersion.C) { OT = "ANA", TID16 = 1234, Money = 3000 };
        PK2 Mon(Species species, byte level, bool shiny, params Move[] moves)
        {
            var mon = new PK2 { Species = (ushort)species, CurrentLevel = level, OriginalTrainerName = "ANA", TID16 = 1234, Nickname = SpeciesName.GetSpeciesNameGeneration((ushort)species, 2, 2), OriginalTrainerFriendship = 70 };
            mon.SetIVs(shiny ? [10, 10, 10, 10, 10, 10] : [9, 8, 7, 6, 5, 5]);
            mon.SetMoves([.. moves.Select(m => (ushort)m).Concat(new ushort[4]).Take(4)]);
            mon.ResetPartyStats();
            return mon;
        }
        save.SetPartySlotAtIndex(Mon(Species.Meganium, 40, false, Move.RazorLeaf, Move.Synthesis), 0);
        save.SetBoxSlotAtIndex(Mon(Species.Typhlosion, 44, true, Move.FlameWheel, Move.Swift, Move.Cut), 0, 0);
        save.SetBoxSlotAtIndex(Mon(Species.Snorlax, 50, false, Move.BodySlam, Move.Rest), 3, 0);
        return [.. save.Write().ToArray(), .. new byte[16]];
    }

    public static byte[] FireRed(bool mail = false)
    {
        var save = new SAV3FRLG(Image(frlg: true));
        Trainer(save);
        Party(save, 0, Species.Charizard, 42, moves: [Move.Flamethrower, Move.Fly]);
        // No formato da geração 3, o Oran Berry é o item 139.
        Party(save, 1, Species.Pikachu, 25, "FAISCA", mail ? 121 : 139);
        save.SetBoxSlotAtIndex(Mon(save, Species.Bulbasaur, 5), 0, 0);
        save.SetBoxSlotAtIndex(Mon(save, Species.Mewtwo, 70), 0, 29);
        save.SetBoxSlotAtIndex(Mon(save, Species.Snorlax, 30), 13, 14);
        return save.Write().ToArray();
    }

    /// <summary>FireRed com mais um Pokémon na segunda vaga.</summary>
    public static byte[] With(Species species, byte level)
    {
        SaveUtil.TryGetSaveFile(FireRed(), out var file);
        var save = (SAV3)file!;
        save.SetBoxSlotAtIndex(Mon(save, species, level), 0, 1);
        return save.Write().ToArray();
    }

    public static byte[] Emerald()
    {
        var save = new SAV3E(Image(frlg: false));
        Trainer(save);
        Party(save, 0, Species.Sceptile, 50);
        return save.Write().ToArray();
    }

    public static byte[] RubySapphire()
    {
        var raw = Image(frlg: false);
        // Sem dados da Battle Tower e sem nada depois do que Ruby e Sapphire gravam.
        raw.AsSpan(0xAC, 4).Clear();
        raw[0x900] = 0;
        var save = new SAV3RS(raw);
        Trainer(save);
        Party(save, 0, Species.Blaziken, 50);
        return save.Write().ToArray();
    }

    private static void Trainer(SAV3 save) => (save.OT, save.TID16, save.SID16) = ("TESTE", 12345, 54321);

    private static void Party(SAV3 save, int slot, Species species, byte level, string? nickname = null, int item = 0, Move[]? moves = null) =>
        save.SetPartySlotAtIndex(Mon(save, species, level, nickname, item, moves), slot);

    private static PK3 Mon(SAV3 save, Species species, byte level, string? nickname = null, int item = 0, Move[]? moves = null)
    {
        var mon = new PK3
        {
            PID = 0x1234_5600u + (uint)species, TID16 = save.TID16, SID16 = save.SID16, OriginalTrainerName = save.OT,
            Language = (int)LanguageID.English, Species = (ushort)species, Ball = 4, Version = save.Version, HeldItem = item,
        };
        mon.CurrentLevel = level;
        mon.Nickname = nickname ?? SpeciesName.GetSpeciesNameGeneration((ushort)species, (int)LanguageID.English, 3);
        mon.IsNicknamed = nickname is not null;
        mon.SetMoves([.. (moves ?? [Move.Tackle]).Select(m => (ushort)m)]);
        mon.ResetPartyStats();
        mon.RefreshChecksum();
        return mon;
    }

    /// <summary>Um bloco completo de 14 setores com o rodapé que os jogos usam (como nos testes do PKForge).</summary>
    private static byte[] Image(bool frlg)
    {
        var raw = new byte[0x20000];
        for (var id = 0; id < 14; id++)
        {
            var sector = raw.AsSpan(id * 0x1000);
            BinaryPrimitives.WriteUInt16LittleEndian(sector[0xFF4..], (ushort)id);
            BinaryPrimitives.WriteUInt32LittleEndian(sector[0xFF8..], 0x08012025);
            BinaryPrimitives.WriteUInt32LittleEndian(sector[0xFFC..], 1);
        }
        raw[6] = raw[7] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(0xAC), frlg ? 1u : 0x1234_5678u);
        if (!frlg) raw[0x900] = 1;
        return raw;
    }
}
