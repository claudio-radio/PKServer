using PKForge.Domain;
using PKForge.Engine;
using PKHeX.Core;

namespace PKServer.Web;

/// <param name="Type">Tipo principal, na ordem do PKHeX (0 Normal … 17 Fairy).</param>
public sealed record MonView(int Slot, int Type, string Species, string? Nickname, int Level, bool Shiny, bool Egg, bool Readable,
    string? Item, string Nature, string Ability, string Trainer, IReadOnlyList<string> Moves,
    IReadOnlyList<int> IVs, IReadOnlyList<int> EVs, int SpeciesId, IReadOnlyList<int> Types, string? Icon = null, int Form = 0, string Key = "", string? Art = null, string? Met = null, int? TrainerId = null);

public sealed record BoxView(int Number, string Name, IReadOnlyList<MonView> Mons, int Size = BoxView.Slots)
{
    /// <summary>Do GBA em diante e no banco. As caixas do Game Boy têm 20.</summary>
    public const int Slots = 30;
}

public sealed record SaveView(IReadOnlyList<MonView> Party, IReadOnlyList<BoxView> Boxes)
{
    public int Total => Party.Count + Boxes.Sum(b => b.Mons.Count);

    public static SaveView From(ISaveEngineSession session)
    {
        var filled = session.Snapshot.Slots.Where(s => s.Species is not null).ToList();

        return new(
            [.. filled.Where(s => s.Box == -1).OrderBy(s => s.Slot).Select(s => Mon(session, s))],
            [.. session.Snapshot.Slots.Where(s => s.Box >= 0).Select(s => s.Box).Distinct().Order().Select(box =>
                new BoxView(box + 1, session.GetBoxName(box), [.. filled.Where(s => s.Box == box).OrderBy(s => s.Slot).Select(s => Mon(session, s))], session.Snapshot.Slots.Count(s => s.Box == box)))]);
    }

    /// <summary><see cref="MonView.Key"/> é o mesmo em toda cópia de um Pokémon: número interno, treinador e linha evolutiva. No Game Boy, que não tinha esse número, valem os IVs.</summary>
    public static MonView Mon(ISaveEngineSession session, SlotSummary slot)
    {
        var text = GameInfo.GetStrings("en");
        var items = session.GetHeldItemNames();
        var d = session.ReadEntity(slot.Box, slot.Slot);
        int[] moves = [d.Move1, d.Move2, d.Move3, d.Move4];
        return new(slot.Slot + 1, d.Types?.FirstOrDefault() ?? 0, d.SpeciesName, slot.Nickname, d.Level, slot.IsShiny, slot.IsEgg, slot.IsLegal && !Misread(session, slot.Box, slot.Slot),
            d.HeldItem == 0 ? null : Name(items, d.HeldItem),
            // Natureza e habilidade nasceram no GBA.
            session.Generation < 3 ? "" : Name(text.natures, d.Nature), session.Generation < 3 ? "" : d.AbilityName ?? Name(text.abilitylist, d.Ability), d.OriginalTrainer,
            [.. moves.Select((id, i) => d.MoveNames?.ElementAtOrDefault(i) ?? (id == 0 ? "" : Name(text.movelist, id))).Where(n => n != "")],
            d.IVs, d.EVs, d.Species, d.Types ?? [], Icons.Box(slot.IsEgg ? default : slot.Look), d.Form,
            $"{(session.Generation < 3 ? string.Join('.', d.IVs) : $"{session.GetRngInfo(slot.Box, slot.Slot).Pid:X8}")}/{d.OriginalTrainer}/{Family.First(d.Species)}", Icons.Of(slot.IsEgg ? default : slot.Look), slot.IsEgg ? null : Origin(session, slot.Box, slot.Slot), IdOf(session, slot.Box, slot.Slot));
    }

    private static int? IdOf(ISaveEngineSession session, int box, int slot)
    {
        try { return session.GetMetInfo(box, slot).Ids.ShownTid; }
        catch (Exception) { return null; }
    }

    /// <summary>Onde e em que nível ele foi encontrado, ou se nasceu de ovo. Null onde o jogo não guarda ou o app não sabe.</summary>
    public static string? Origin(ISaveEngineSession session, int box, int slot)
    {
        MetInfo met;
        try { met = session.GetMetInfo(box, slot); }
        catch (Exception) { return null; }
        if (session.Generation < 3) return null;
        var place = met.MetLocationName is { Length: > 0 } name && !name.StartsWith('#') ? name : null;
        // Na geração 3, quem nasceu de ovo tem nível 0 de encontro. Do DS em diante, há um campo para isso.
        var how = met.WasEgg || session.Generation == 3 && met.MetLevel == 0
            ? place is null ? "Nasceu de ovo" : $"Nasceu de ovo em {place}"
            : place is null ? $"Encontrado no nível {met.MetLevel}" : $"Encontrado no nível {met.MetLevel} em {place}";
        return met.Fateful ? $"{how}, em evento" : how;
    }

    /// <summary>Nos jogos originais de GBA, um Pokémon em 65.536 é lido errado pelo PKHeX. Mexer nele o estragaria.</summary>
    public static bool Misread(ISaveEngineSession session, int box, int slot) => Gen3Cipher.Misread(session, box, slot);

    private static string Name(IReadOnlyList<string> names, int id) =>
        id >= 0 && id < names.Count && names[id].Length > 0 ? names[id] : $"nº {id}";
}
