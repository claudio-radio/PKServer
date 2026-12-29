using PKForge.Engine;
using PKHeX.Core;
using PKServer.Web;

/// <summary>Movimentação, banco e desfazer, com falhas simuladas em cada acesso ao disco.</summary>
internal static class WriteChecks
{
    internal const string Red = "a/FireRed.sav", Emerald = "b/Emerald.sav";

    internal sealed class Lab : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("pkserver-mover-").FullName;
        public string Saves => Path.Combine(Root, "saves");
        public string Data => Path.Combine(Root, "dados");
        public SaveCatalog Catalog = null!;
        public Ledger Ledger = null!;
        public Bank Bank = null!;
        public Mover Mover = null!;

        public Lab()
        {
            foreach (var (path, bytes) in new[] { (Red, Synthetic.FireRed()), (Emerald, Synthetic.Emerald()) })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Saves, path))!);
                File.WriteAllBytes(Path.Combine(Saves, path), bytes);
            }
            Start(new DiskFiles());
        }

        /// <summary>Como reiniciar o app.</summary>
        public void Start(IFiles files)
        {
            Catalog = new(new SaveEngine(), Saves);
            Ledger = new(files, Saves, Data);
            Bank = new(Ledger, Catalog);
            Mover = new(Catalog, Ledger, Bank);
        }

        public string Id(string path) => Catalog.List().Saves.Single(s => Path.Combine(s.Folder, s.FileName) == path).Id;
        public string Hash(string path) => Ledger.HashOf(File.ReadAllBytes(Path.Combine(Saves, path)))!;

        public MoveRequest Request(string from, string[] items, string to, string? start) =>
            new(from == Mover.BankId ? from : Id(from), from == Mover.BankId ? "" : Hash(from), items,
                to == Mover.BankId ? to : Id(to), to == Mover.BankId ? "" : Hash(to), Place.Parse(start));

        public Operation Move(string from, string[] items, string to, string? start = null) => Mover.Move(Request(from, items, to, start));

        public void Move(string from, string[] items, string to, string start, bool swap, Action<string, bool> refuse, string what)
        {
            var before = State();
            try { Mover.Move(Request(from, items, to, start) with { Swap = swap }); }
            catch (RefusedException) { refuse(what, State() == before); return; }
            refuse(what, false);
        }

        public List<string> In(string path) => Catalog.Read(Catalog.Find(Id(path))!, s =>
        {
            var view = SaveView.From(s);
            return view.Party.Select(m => $"e{m.Slot}:{m.Species}").Concat(view.Boxes.SelectMany(b => b.Mons.Select(m => $"c{b.Number}.{m.Slot}:{m.Species}"))).ToList();
        });

        public List<string> InBank() => [.. Bank.All().Select(e => Bank.View(e)!.Species).Order()];

        /// <summary>Todos os Pokémon, onde quer que estejam, pelos bytes que os identificam.</summary>
        public string Census() => Everyone(Red, Emerald);

        public string Everyone(params string[] saves) => string.Join(",", saves.SelectMany(p => Catalog.Read(Catalog.Find(Id(p))!, s =>
                s.Snapshot.Slots.Where(x => x.Species is not null).Select(x => Convert.ToHexString(s.ExportSlot(x.Box, x.Slot).Data.AsSpan(0, 80))).ToList()))
            .Concat(Bank.All().Select(e => Convert.ToHexString(e.Data.AsSpan(0, 80)))).Order(StringComparer.Ordinal));

        /// <summary>Os bytes de saves e banco, sem o histórico.</summary>
        public string State() => string.Join("|", new[] { Saves, Ledger.BankFolder }.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Order(StringComparer.Ordinal).Select(f => Path.GetFileName(f) + Ledger.HashOf(File.ReadAllBytes(f))));

        public void Dispose() => Directory.Delete(Root, true);
    }

    private enum Fault { Before, After, Crash, CrashAfter }

    /// <summary>Falha na enésima alteração: sem efeito, com efeito, ou como queda (nada mais funciona).</summary>
    private sealed class Faulty(int at, Fault fault) : IFiles
    {
        private readonly DiskFiles _disk = new();
        private int _count;
        private bool _dead;
        public bool Fired { get; private set; }

        public byte[]? Read(string path) => _dead ? throw new IOException("queda") : _disk.Read(path);
        public void Write(string path, byte[] bytes) => Do(() => _disk.Write(path, bytes));
        public void Delete(string path) => Do(() => _disk.Delete(path));

        private void Do(Action action)
        {
            if (_dead) throw new IOException("queda");
            if (_count++ != at) { action(); return; }
            Fired = true;
            if (fault is Fault.After or Fault.CrashAfter) action();
            _dead = fault is Fault.Crash or Fault.CrashAfter;
            throw new IOException("falha simulada");
        }
    }

    public static void Run(Action<string, bool> check)
    {
        using (var lab = new Lab())
        {
            var census = lab.Census();
            var origin = lab.State();
            var within = lab.Move(Red, ["0.0"], Red, "4.7");
            check("mover: mesma partida", lab.In(Red).Contains("c5.8:Bulbasaur") && !lab.In(Red).Any(m => m.StartsWith("c1.1:")));
            lab.Move(Red, ["-1.0"], Red, "2.0");
            check("mover: equipe para caixa fecha o buraco", lab.In(Red).Take(1).Single() == "e1:Pikachu" && lab.In(Red).Contains("c3.1:Charizard"));
            lab.Move(Red, ["2.0"], Red, "-1.5");
            check("mover: caixa para equipe entra no fim", lab.In(Red).Contains("e2:Charizard"));
            var between = lab.Move(Red, ["0.29", "13.14"], Emerald, "0.3");
            check("mover: vários entre jogos", lab.In(Emerald).SequenceEqual(["e1:Sceptile", "c1.4:Mewtwo", "c1.5:Snorlax"]) && lab.In(Red).Count == 3);
            check("mover: ninguém some nem duplica", lab.Census() == census);
            lab.Move(Red, ["4.7"], Mover.BankId);
            check("banco: depositar", lab.InBank().SequenceEqual(["Bulbasaur"]) && !lab.In(Red).Any(m => m.EndsWith("Bulbasaur")));
            var item = lab.Bank.All().Single();
            check("banco: origem anotada", item.From.StartsWith("FireRed"));
            var withdraw = lab.Move(Mover.BankId, [item.Id], Emerald, "13.29");
            check("banco: retirar em outro jogo", lab.InBank().Count == 0 && lab.In(Emerald).Contains("c14.30:Bulbasaur") && lab.Census() == census);
            lab.Ledger.Undo(withdraw.Id, false);
            check("desfazer: retirada volta ao banco", lab.InBank().SequenceEqual(["Bulbasaur"]) && lab.Census() == census);

            check("desfazer: recusa se houve mudança depois", Refuses(() => lab.Ledger.Undo(between.Id, false), force: true));
            foreach (var operation in lab.Ledger.History().Where(o => o.Undoes is null && o.Id != withdraw.Id).ToList()) lab.Ledger.Undo(operation.Id, false);
            check("desfazer tudo devolve os bytes originais", lab.State() == origin);
            lab.Ledger.Undo(within.Id, force: true);
            check("desfazer: forçado sem nada a mudar não quebra", lab.State() == origin);
        }

        using (var lab = new Lab())
        {
            var origin = lab.State();
            void Refused(string what, Func<object> act) => check($"recusa: {what}", Refuses(() => act()) && lab.State() == origin);
            Refused("vaga ocupada", () => lab.Move(Red, ["0.0"], Red, "0.29"));
            Refused("mesma vaga", () => lab.Move(Red, ["0.0"], Red, "0.0"));
            Refused("vaga vazia", () => lab.Move(Red, ["5.0"], Emerald, "0.0"));
            Refused("equipe inteira", () => lab.Move(Red, ["-1.0", "-1.1"], Emerald, "0.0"));
            Refused("sem espaço depois da vaga", () => lab.Move(Red, ["0.0", "0.29"], Emerald, "13.29"));
            Refused("o mesmo duas vezes", () => lab.Move(Red, ["0.0", "0.0"], Emerald, "0.0"));
            Refused("vaga inventada", () => lab.Move(Red, ["99.0"], Emerald, "0.0"));
            Refused("destino sem vaga", () => lab.Move(Red, ["0.0"], Emerald, "0.99"));
            Refused("banco para banco", () => lab.Move(Mover.BankId, ["x"], Mover.BankId));
            Refused("id de banco inventado", () => lab.Move(Mover.BankId, ["../../saves/a/FireRed"], Emerald, "0.0"));
            Refused("operação inventada", () => lab.Ledger.Undo("../../saves", true));
            Refused("página antiga", () => lab.Mover.Move(lab.Request(Red, ["0.0"], Emerald, "0.0") with { TargetHash = "antigo" }));

            var mail = Synthetic.FireRed(mail: true);
            File.WriteAllBytes(Path.Combine(lab.Saves, Red), mail);
            origin = lab.State();
            Refused("Pokémon com carta", () => lab.Move(Red, ["-1.1"], Emerald, "0.0"));
            check("sem carta, o colega dele sai", lab.Move(Red, ["-1.0"], Emerald, "0.0").State == OperationState.Done);

            var blank = new byte[0x20000];
            File.WriteAllBytes(Path.Combine(lab.Saves, "a", "lixo.sav"), blank);
            check("recusa: destino ilegível", Refuses(() => lab.Move(Red, ["0.0"], "a/lixo.sav", "0.0")));
        }

        using (var lab = new Lab())
        {
            check("trava: sem marca não grava", !WriteMode.From(true, lab.Saves, lab.Data).On);
            File.WriteAllText(Path.Combine(lab.Saves, WriteMode.Marker), "");
            check("trava: com marca grava", WriteMode.From(true, lab.Saves, lab.Data).On);
            check("trava: desligada por padrão", !WriteMode.From(false, lab.Saves, lab.Data).On);
        }

        // Cada tipo de operação, com cada tipo de falha, em cada alteração de disco.
        var scenarios = new (string Name, Action<Lab> Prepare, Action<Lab> Act)[]
        {
            ("entre saves", _ => { }, l => l.Move(Red, ["0.0", "0.29"], Emerald, "0.0")),
            ("depósito", _ => { }, l => l.Move(Red, ["0.0", "-1.0"], Mover.BankId)),
            ("retirada", l => l.Move(Red, ["0.0", "0.29"], Mover.BankId), l => l.Move(Mover.BankId, [.. l.Bank.All().Select(e => e.Id)], Emerald, "0.0")),
            ("desfazer", l => l.Move(Red, ["0.0"], Emerald, "0.0"), l => l.Ledger.Undo(l.Ledger.History()[^1].Id, false)),
        };
        foreach (var (name, prepare, act) in scenarios)
        foreach (var fault in Enum.GetValues<Fault>())
        {
            var (points, good) = (0, true);
            for (var at = 0; ; at++)
            {
                using var lab = new Lab();
                prepare(lab);
                var (census, before) = (lab.Census(), lab.State());
                var faulty = new Faulty(at, fault);
                lab.Start(faulty);
                try { act(lab); }
                catch (Exception error) when (error is RefusedException or InvalidOperationException or IOException) { }
                if (!faulty.Fired) break;
                points++;
                lab.Start(new DiskFiles());
                lab.Ledger.Recover();
                var after = lab.State();
                // Ou tudo aconteceu, ou nada; e nada fica pendente.
                good &= lab.Census() == census && lab.Ledger.History().All(o => o.State is OperationState.Done or OperationState.Cancelled);
                if (after == before) act(lab); // Ficou como antes: repetir tem de funcionar.
                good &= lab.Census() == census && lab.State() != before;
            }
            check($"falhas ({name}, {fault}): {points} pontos sem perda nem cópia", good && points >= 6);
        }

        // Outro programa grava no save entre a queda e a volta do app.
        using (var lab = new Lab())
        {
            // 4 cópias e o registro, depois o destino: a queda vem na gravação da origem.
            lab.Start(new Faulty(6, Fault.Crash));
            try { lab.Move(Red, ["0.0"], Emerald, "0.0"); } catch (InvalidOperationException) { }
            var changed = Synthetic.FireRed(mail: true);
            File.WriteAllBytes(Path.Combine(lab.Saves, Red), changed);
            lab.Start(new DiskFiles());
            lab.Ledger.Recover();
            var stuck = lab.Ledger.History().Single();
            check("conflito: não sobrescreve o que outro programa gravou", stuck.State == OperationState.Conflict && lab.Hash(Red) == Ledger.HashOf(changed));
            check("conflito: prende os dois saves", Refuses(() => lab.Move(Red, ["0.29"], Emerald, "3.0")));
            lab.Ledger.Undo(stuck.Id, force: true);
            check("conflito: restaurar solta os dois", lab.In(Emerald).Count == 1 && lab.Move(Red, ["0.29"], Emerald, "3.0").State == OperationState.Done);
        }
    }

    private static bool Refuses(Action act, bool? force = null)
    {
        try { act(); return false; }
        catch (RefusedException refused) { return force is null || refused.CanForce == force; }
    }
}
