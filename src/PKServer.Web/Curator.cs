using System.IO.Compression;
using System.Text.Json;
using PKForge.Domain;

namespace PKServer.Web;

/// <summary>Cuidar do banco: juntar cópias dos saves, ordenar, etiquetar e restaurar de um backup.</summary>
public sealed partial class Mover
{
    public const int MaxTags = 10, MaxTag = 20, MaxNote = 200;
    private const int MaxBackup = 25_000_000;

    public static readonly (string Value, string Label)[] BankOrders = [("dex", "Número"), ("nivel", "Nível"), ("iv", "Soma dos IVs"), ("nome", "Nome"), ("tipo", "Tipo"), ("shiny", "Shiny primeiro"), ("jogo", "Jogo de origem")];

    /// <summary>
    /// Copia para o banco os Pokémon destes saves que ainda não estão lá, em caixas novas com o nome do jogo.
    /// Os saves não mudam. Um Pokémon conta como o mesmo pelo número interno, treinador e linha evolutiva.
    /// </summary>
    /// <param name="prefer">Zero traz todas as versões. Um Pokémon que está em vários jogos vem do desta geração. Sem ela, da mais antiga: um de GBA vai para qualquer jogo depois, e o contrário não vale.</param>
    public Operation Collect(IReadOnlyList<SaveEntry> saves, int prefer = 3)
    {
        // Com 0, cada versão conta como outra: só não vem de novo a que está no banco igual, byte a byte.
        var every = prefer == 0;
        var known = bank.All().Select(bank.View).OfType<MonView>().Select(m => m.Key).ToHashSet();
        var stored = every ? bank.All().Select(e => Key(e.Data)).ToHashSet() : [];
        var names = bank.Names().ToList();
        List<FileChange> changes = [];
        var (now, count, skipped) = (DateTime.UtcNow, 0, 0);
        foreach (var save in saves.Where(s => WhyReadOnly(s) is null || OnlyCopies(s)).Select(s => (Save: s, Generation: catalog.Read(s, x => x.Snapshot.Generation)))
            .OrderBy(s => !every && s.Generation != prefer).ThenBy(s => s.Generation < 3).ThenBy(s => s.Generation).Select(s => s.Save))
        {
            var label = LabelOf(save);
            var fresh = catalog.Read(save, session => session.Snapshot.Slots.Where(s => s is { Species: not null, IsEgg: false }).Select(s =>
            {
                if (every ? !stored.Add(Key(session.ExportSlot(s.Box, s.Slot).Data)) : !known.Add(SaveView.Mon(session, s).Key)) return null;
                try { return Take(session, [new(s.Box, s.Slot)], leaving: false)[0]; }
                // Uma carta ou um dado estragado não impede os outros.
                catch (RefusedException)
                {
                    skipped++;
                    return null;
                }
            }).OfType<Traveler>().ToList());
            foreach (var (box, page) in fresh.Chunk(BoxView.Slots).Index())
            {
                if (names.Count >= Bank.MaxBoxes) throw new RefusedException("O banco está cheio.");
                var title = $"{label.Split(" (")[0]} {box + 1}";
                names.Add(title.Length <= Bank.MaxName ? title : $"{title[..(Bank.MaxName - 3)].TrimEnd()} {box + 1}");
                foreach (var (slot, mon) in page.Index())
                {
                    var entry = new BankEntry(Guid.NewGuid().ToString("N"), mon.Data, mon.Format, now.AddTicks(count++), label, names.Count - 1, slot);
                    changes.Add(new(Area.Bank, Bank.PathOf(entry.Id), $"{mon.Name} no banco", null, Bank.Serialize(entry)));
                }
            }
        }
        if (count == 0) throw new RefusedException("O banco já tem todos os Pokémon desses saves.");
        changes.Add(new(Area.Bank, Bank.NamesPath, "Caixas do banco", ledger.Current(Area.Bank, Bank.NamesPath), Bank.Serialize(names)));
        return ledger.Apply(skipped == 0 ? $"{count} Pokémon copiados para o banco" : $"{count} Pokémon copiados para o banco, {skipped} deixados de fora", changes);
    }

    /// <param name="box">Null para o banco inteiro, sem vagas entre eles.</param>
    public Operation SortBank(int? box, string order)
    {
        if (BankOrders.All(o => o.Value != order)) throw new RefusedException("Escolha uma ordem.");
        var entries = bank.All().Where(e => box is null || e.Box == box).Select(e => (Entry: e, Mon: bank.View(e))).ToList();
        // Um que não dá para ler fica onde está, e ninguém vai para a vaga dele.
        var stuck = entries.Where(e => e.Mon is null).Select(e => e.Entry.Place).ToHashSet();
        var sorted = InOrder(entries.Where(e => e.Mon is not null).Select(e => (e.Entry, Mon: e.Mon!)), order, e => e.Mon, e => e.Entry.From);
        var places = Enumerable.Range((box ?? 0) * BoxView.Slots, Bank.MaxBoxes * BoxView.Slots).Select(i => new Place(i / BoxView.Slots, i % BoxView.Slots)).Where(p => !stuck.Contains(p));
        var moves = sorted.Zip(places).Where(x => x.First.Entry.Place != x.Second).Select(x => new FileChange(Area.Bank, Bank.PathOf(x.First.Entry.Id), $"{x.First.Mon.Species} no banco",
            ledger.Current(Area.Bank, Bank.PathOf(x.First.Entry.Id)), Bank.Serialize(x.First.Entry with { Box = x.Second.Box, Slot = x.Second.Slot }))).ToList();
        if (moves.Count == 0) throw new RefusedException("Já está nessa ordem.");
        return ledger.Apply(box is { } b ? $"{bank.Names().ElementAtOrDefault(b)} ordenada no banco" : "Banco inteiro ordenado", moves);
    }

    private static List<T> InOrder<T>(IEnumerable<T> all, string order, Func<T, MonView> mon, Func<T, string>? from = null)
    {
        var mons = all.OrderBy(e => mon(e).Egg);
        return [.. (order switch
        {
            "nivel" => mons.ThenByDescending(e => mon(e).Level),
            "iv" => mons.ThenByDescending(e => mon(e).IVs.Sum()),
            "nome" => mons.ThenBy(e => mon(e).Species, StringComparer.Ordinal),
            "tipo" => mons.ThenBy(e => mon(e).Type),
            "shiny" => mons.ThenByDescending(e => mon(e).Shiny),
            "jogo" when from is not null => mons.ThenBy(from, StringComparer.Ordinal),
            _ => mons,
        }).ThenBy(e => mon(e).SpeciesId).ThenByDescending(e => mon(e).Level)];
    }

    /// <summary>As mesmas do banco, menos a de jogo de origem.</summary>
    public static IEnumerable<(string Value, string Label)> GameOrders => BankOrders.Where(o => o.Value != "jogo");

    /// <summary>Ordena as caixas de um jogo ou de uma romhack, trocando os Pokémon de vaga um a um.</summary>
    /// <param name="box">A partir de 0; null para todas, sem vagas entre eles.</param>
    public Operation SortGame(string id, string hash, int? box, string order) => Change(id, hash, session =>
    {
        var label = GameOrders.FirstOrDefault(o => o.Value == order).Label ?? throw new RefusedException("Escolha uma ordem.");
        var slots = session.Snapshot.Slots.Where(s => s.Box >= 0 && (box is null || s.Box == box)).OrderBy(s => s.Box).ThenBy(s => s.Slot)
            // Um que o app lê errado fica onde está, e ninguém vai para a vaga dele.
            .Where(s => s.Species is null || s.IsLegal && !SaveView.Misread(session, s.Box, s.Slot)).ToList();
        if (slots.Count == 0) throw new RefusedException("Essa caixa não existe neste jogo.");
        var places = slots.Select(s => new Place(s.Box, s.Slot)).ToList();
        // Quem está agora em cada vaga, pelo número da vaga em que estava no começo; -1 se ela está livre.
        var now = slots.Select((s, i) => s.Species is null ? -1 : i).ToList();
        var sorted = InOrder(slots.Select((s, i) => (Slot: s, Index: i)).Where(s => s.Slot.Species is not null).Select(s => (s.Index, Mon: SaveView.Mon(session, s.Slot))), order, s => s.Mon);
        HashSet<Place> touched = [];
        foreach (var (to, (who, _)) in sorted.Index())
        {
            var from = now.IndexOf(who);
            if (from == to) continue;
            session.MoveSlot(places[from].Box, places[from].Slot, places[to].Box, places[to].Slot);
            (now[from], now[to]) = (now[to], now[from]);
            touched.UnionWith([places[from], places[to]]);
        }
        if (touched.Count == 0) throw new RefusedException("Já está nessa ordem.");
        return ($"{(box is { } b ? $"{session.GetBoxName(b)} ordenada" : "Caixas ordenadas")} por {label.ToLowerInvariant()}", [.. touched]);
    }, rearranges: true, hacks: true);

    /// <param name="tags">Separadas por vírgula. Substitui as de antes; null deixa como estão.</param>
    public Operation Label(IReadOnlyList<string> ids, string? tags, string? note, bool add = false)
    {
        if (ids.Count is 0 or > MaxItems) throw new RefusedException($"Escolha de 1 a {MaxItems} Pokémon.");
        List<string> Clean(IEnumerable<string> all) => [.. all.Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct()];
        var wanted = Clean((tags ?? "").Split(','));
        if (wanted.Any(t => t.Length > MaxTag)) throw new RefusedException($"Cada etiqueta tem até {MaxTag} letras.");
        if (note?.Trim().Length > MaxNote) throw new RefusedException($"A anotação tem até {MaxNote} letras.");
        var entries = Entries(ids);
        return ledger.Apply($"Etiquetas de {BankNames(entries)}", [.. entries.Select(e =>
        {
            var final = tags is null ? e.Tags : add ? Clean([.. e.Tags ?? [], .. wanted]) : wanted;
            if (final?.Count > MaxTags) throw new RefusedException($"Cada Pokémon tem até {MaxTags} etiquetas.");
            return new FileChange(Area.Bank, Bank.PathOf(e.Id), $"{bank.View(e)?.Species} no banco", ledger.Current(Area.Bank, Bank.PathOf(e.Id)),
                Bank.Serialize(e with { Tags = final is { Count: > 0 } ? final : null, Note = note is null ? e.Note : note.Trim() is { Length: > 0 } text ? text : null }));
        })]);
    }

    /// <summary>O banco inteiro em um zip, com nomes, etiquetas e itens.</summary>
    public byte[] BackUpBank() => Exports.Zip([.. new[] { Bank.NamesPath, Bank.ItemsPath }.Select(p => (p, ledger.Current(Area.Bank, p))).Where(f => f.Item2 is not null).Select(f => (f.p, f.Item2!)),
        .. bank.All().Select(e => (Bank.PathOf(e.Id), Bank.Serialize(e)))]);

    /// <summary>Junta um backup ao banco. O que já está lá não muda nem repete.</summary>
    public Operation RestoreBank(Stream zip)
    {
        Dictionary<string, byte[]> files = [];
        try
        {
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            long total = 0;
            foreach (var file in archive.Entries.Where(f => f.Name.EndsWith(".json", StringComparison.Ordinal) && f.FullName == f.Name))
            {
                // O tamanho declarado no zip pode mentir: conta o que sai.
                using var from = file.Open();
                using var into = new MemoryStream();
                var buffer = new byte[8192];
                for (int read; (read = from.Read(buffer)) > 0; into.Write(buffer, 0, read))
                    if ((total += read) > MaxBackup) throw new RefusedException("Esse backup é grande demais.");
                files[file.Name] = into.ToArray();
            }
        }
        catch (InvalidDataException) { throw new RefusedException("Esse arquivo não é um backup do banco."); }

        var taken = bank.All().Select(e => e.Place).ToHashSet();
        List<FileChange> changes = [];
        foreach (var (name, bytes) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            BankEntry? entry;
            try { entry = JsonSerializer.Deserialize<BankEntry>(bytes); }
            catch (JsonException) { continue; }
            if (entry?.Data is null || name != Bank.PathOf(entry.Id ?? "") || !Guid.TryParseExact(entry.Id, "N", out _) || ledger.Current(Area.Bank, name) is not null || bank.View(entry) is not { } mon) continue;
            var place = entry.Place;
            if (place.Box is < 0 or >= Bank.MaxBoxes || place.Slot is < 0 or >= BoxView.Slots || !taken.Add(place))
            {
                place = Enumerable.Range(0, Bank.MaxBoxes * BoxView.Slots).Select(i => new Place(i / BoxView.Slots, i % BoxView.Slots)).Cast<Place?>().FirstOrDefault(p => !taken.Contains(p!.Value)) ?? throw new RefusedException("O banco está cheio.");
                taken.Add(place);
            }
            changes.Add(new(Area.Bank, name, $"{mon.Species} no banco", null, Bank.Serialize(entry with { Box = place.Box, Slot = place.Slot })));
        }
        var count = changes.Count;
        if (files.TryGetValue(Bank.NamesPath, out var named) && Try<List<string>>(named) is { } names)
        {
            var now = ledger.Current(Area.Bank, Bank.NamesPath);
            var current = now is null ? [] : bank.Names();
            if (names.Count > current.Count && names.Count <= Bank.MaxBoxes && names.All(n => n?.Length is > 0 and <= Bank.MaxName))
                changes.Add(new(Area.Bank, Bank.NamesPath, "Caixas do banco", now, Bank.Serialize([.. current, .. names.Skip(current.Count)])));
        }
        if (files.TryGetValue(Bank.ItemsPath, out var stored) && ledger.Current(Area.Bank, Bank.ItemsPath) is null && Try<ItemBank>(stored) is not null)
            changes.Add(new(Area.Bank, Bank.ItemsPath, "Banco de itens", null, stored));
        return changes.Count > 0 ? ledger.Apply($"{count} Pokémon restaurados do backup", changes) : throw new RefusedException("Não há nada novo nesse backup.");

        static T? Try<T>(byte[] json) where T : class
        {
            try { return JsonSerializer.Deserialize<T>(json); }
            catch (JsonException) { return null; }
        }
    }
}
